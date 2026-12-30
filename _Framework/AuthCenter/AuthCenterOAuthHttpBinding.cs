using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthServer;

namespace TKWF.Ext.AuthCenter;

/// <summary>标准协议面响应缓存策略（Discovery/JWKS 短缓存；userinfo/introspect/revoke/end_session 一律 no-store）。</summary>
internal enum OAuthHttpCachePolicy
{
    /// <summary><c>Cache-Control: no-store</c> + <c>Pragma: no-cache</c>（成功与错误响应一致）。</summary>
    NoStore,

    /// <summary>200 时 <c>Cache-Control: public, max-age=300</c>（非 200 仍回落 no-store，避免缓存错误/限流响应）。</summary>
    PublicShort,
}

/// <summary><c>Authorization: Basic</c> 头解析结果。</summary>
internal enum OAuthBasicHeaderStatus
{
    /// <summary>无 Authorization 头（或空值）——不含 Basic 凭据。</summary>
    Absent,

    /// <summary>合法 Basic 头，已得 base64 解码后的原始 client_id/client_secret 串（未做 form-urlencoded 解码——归框架）。</summary>
    Valid,

    /// <summary>非法（非 Basic scheme / 非 base64 / 无冒号）——Web 层直接 401 <c>invalid_client</c>。</summary>
    Invalid,
}

/// <summary>表单/查询解析结果。</summary>
internal enum OAuthFormReadStatus
{
    Ok,
    InvalidRequest,
    TooLarge,
}

/// <summary>表单/查询解析结果（<see cref="Values"/> 单值化；关键参数重复已被拒为 <see cref="OAuthFormReadStatus.InvalidRequest"/>）。</summary>
internal readonly record struct OAuthFormReadResult(OAuthFormReadStatus Status, IReadOnlyDictionary<string, string?> Values);

/// <summary>
/// OAuth 标准协议面 Web 薄层 HTTP 绑定（v0.28.0 §5.2/§5.5——T3 独占新文件；<b>零业务逻辑</b>）：
/// <list type="bullet">
/// <item>IP 提取：仅 <c>HttpContext.Connection.RemoteIpAddress</c>（不读任何可伪造请求头）。</item>
/// <item>CORS（仅 <c>/userinfo</c>）：读取领域节 <see cref="AuthCenterOptions.OAuth"/> 的
/// <see cref="OAuthProtocolOptions.CorsAllowedOrigins"/> 精确 Origin 白名单（Ordinal；<c>*</c> 永不匹配），
/// 响应头在 handler 入口一次预置（<c>Access-Control-Allow-Origin</c> + <c>Vary: Origin</c>），
/// 全部成功/错误/异常分支统一经 <see cref="WriteResultAsync"/> 写出（P1-5 全响应一致）；未命中不输出任何 CORS 头。
/// 其余端点（introspect/revoke/end_session/discovery/jwks）不开放 CORS。</item>
/// <item>响应写出统一出口：<c>Cache-Control</c>/<c>Pragma</c>、<c>Content-Type: application/json; charset=utf-8</c>、
/// <c>WWW-Authenticate</c>/<c>Retry-After</c>/附加头（如 302 <c>Location</c>）、状态码与体；
/// 异常（<see cref="OperationCanceledException"/> 除外）收敛 500 <c>{"error":"server_error"}</c>（不泄细节）。</item>
/// <item>请求解析：POST form 仅接受 <c>application/x-www-form-urlencoded</c>（媒体类型大小写/参数容错），
/// 读体有界 64KB（超限 413 <c>invalid_request</c>）；关键参数重复 → 400 <c>invalid_request</c>（<c>state</c> 取首值）；
/// Basic 头 base64 解码失败/无冒号 → 401 <c>invalid_client</c> + <c>WWW-Authenticate: Basic realm="authcenter"</c>；
/// 同时携带 Basic 与表单凭据一律交框架 <see cref="ClientAuthenticationRequest"/>（HasBasic+HasPost → 框架 invalid_client）。</item>
/// </list>
/// </summary>
internal static class AuthCenterOAuthHttpBinding
{
    /// <summary>POST 表单体上限（64KB——不无限读）。</summary>
    internal const int MaxFormBodyBytes = 64 * 1024;

    internal const string JsonContentType = "application/json; charset=utf-8";
    internal const string PublicCacheControl = "public, max-age=300";
    internal const string NoStoreCacheControl = "no-store";
    internal const string NoCachePragma = "no-cache";
    internal const string BasicChallenge = "Basic realm=\"authcenter\"";

    /// <summary>单值语义关键参数（安全语义——重复即 400 <c>invalid_request</c>，防参数污染）。
    /// <para>v0.29.0 2b：全局扩 <c>/token</c> 表单键（<c>grant_type</c>/<c>code</c>/<c>redirect_uri</c>/<c>code_verifier</c>/
    /// <c>refresh_token</c>/<c>scope</c>）——2a 其它端点未用这些键，无行为影响（§3.1）。<c>/authorize</c> 另见
    /// <see cref="AuthorizeSingleValueKeys"/>。</para></summary>
    private static readonly HashSet<string> SingleValueKeys = new(StringComparer.Ordinal)
    {
        "client_id",
        "client_secret",
        "token",
        "token_type_hint",
        "id_token_hint",
        "post_logout_redirect_uri",
        "grant_type",
        "code",
        "redirect_uri",
        "code_verifier",
        "refresh_token",
        "scope",
    };

    /// <summary><c>/authorize</c> 单值语义关键参数（v0.29.0 2b §2.1：<see cref="SingleValueKeys"/> ∪ 授权请求参数——
    /// 重复关键参数 → 400 最小 HTML 错误页、不回跳；<c>state</c> 亦单值防回显歧义）。</summary>
    internal static readonly HashSet<string> AuthorizeSingleValueKeys = new(SingleValueKeys, StringComparer.Ordinal)
    {
        "response_type",
        "state",
        "nonce",
        "code_challenge",
        "code_challenge_method",
        "prompt",
        "max_age",
        "acr_values",
        "login_hint",
        "response_mode",
    };

    private static readonly IReadOnlyDictionary<string, string?> EmptyValues =
        new Dictionary<string, string?>(StringComparer.Ordinal);

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // ─── 基础提取 ───

    /// <summary>请求来源 IP（仅连接 RemoteIpAddress；依赖宿主 ForwardedHeaders 可信边界，不读伪造头）。</summary>
    internal static string? GetRemoteIp(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString();

    /// <summary>构造 OAuth 标准错误体 <c>{"error":"...","error_description":"..."}</c>（description 空白则省略键）。</summary>
    internal static string BuildErrorJson(string error, string? errorDescription = null)
    {
        var payload = new Dictionary<string, string>(StringComparer.Ordinal) { ["error"] = error };
        if (!string.IsNullOrEmpty(errorDescription))
            payload["error_description"] = errorDescription;
        return JsonSerializer.Serialize(payload);
    }

    /// <summary>400 <c>invalid_request</c> 结果（可覆写状态码，如 413 超限）。</summary>
    internal static OAuthEndpointResult InvalidRequestResult(string? description = null, int statusCode = StatusCodes.Status400BadRequest)
        => new(statusCode, BuildErrorJson(OAuthErrorCodes.InvalidRequest, description));

    // ─── 统一响应写出（单一出口） ───

    /// <summary>
    /// 统一响应写出：状态码 → 缓存头（200+PublicShort 短缓存，其余一律 no-store + Pragma: no-cache）→
    /// <c>WWW-Authenticate</c> / <c>Retry-After</c> / 附加头 → 体与 Content-Type。既有 CORS 头（入口预置）原样保留。
    /// </summary>
    internal static async Task WriteResultAsync(HttpContext ctx, OAuthEndpointResult result, OAuthHttpCachePolicy cachePolicy)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(result);

        var response = ctx.Response;
        response.StatusCode = result.StatusCode;

        if (result.StatusCode == StatusCodes.Status200OK && cachePolicy == OAuthHttpCachePolicy.PublicShort)
        {
            response.Headers["Cache-Control"] = PublicCacheControl;
        }
        else
        {
            response.Headers["Cache-Control"] = NoStoreCacheControl;
            response.Headers["Pragma"] = NoCachePragma;
        }

        if (!string.IsNullOrEmpty(result.WwwAuthenticate))
            response.Headers["WWW-Authenticate"] = result.WwwAuthenticate;
        if (result.RetryAfterSeconds.HasValue)
            response.Headers["Retry-After"] = result.RetryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture);
        if (result.Headers is not null)
        {
            foreach (var pair in result.Headers)
                response.Headers[pair.Key] = pair.Value;
        }

        if (result.Body is not null)
        {
            response.ContentType = result.ContentType ?? JsonContentType;
            await response.WriteAsync(result.Body, ctx.RequestAborted).ConfigureAwait(false);
        }
    }

    /// <summary>500 <c>{"error":"server_error"}</c>（不泄细节、不缓存；CORS 头保留）。</summary>
    internal static Task WriteServerErrorAsync(HttpContext ctx)
        => WriteResultAsync(
            ctx,
            new OAuthEndpointResult(StatusCodes.Status500InternalServerError, BuildErrorJson(OAuthErrorCodes.ServerError)),
            OAuthHttpCachePolicy.NoStore);

    /// <summary>
    /// 领域调用统一出口：<see cref="OperationCanceledException"/> 原样传播（请求中止不伪报 500），
    /// 其余异常一律收敛 500 <c>{"error":"server_error"}</c>（不泄内部细节/堆栈；领域层负责日志）。
    /// </summary>
    internal static async Task ExecuteAsync(
        HttpContext ctx,
        Func<CancellationToken, Task<OAuthEndpointResult>> call,
        OAuthHttpCachePolicy cachePolicy)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(call);

        OAuthEndpointResult result;
        try
        {
            result = await call(ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // P2-5：Web 层 catch-all 记录日志（ErrorCode/堆栈）后收敛 500 server_error（响应不泄细节）
            ctx.RequestServices?
                .GetService<ILoggerFactory>()?
                .CreateLogger("TKWF.Ext.AuthCenter.OAuthHttp")
                .LogError(ex, "OAuth 端点 Web 绑定层异常——收敛为 500 server_error（Path={Path}）", ctx.Request.Path);
            await WriteServerErrorAsync(ctx).ConfigureAwait(false);
            return;
        }

        await WriteResultAsync(ctx, result, cachePolicy).ConfigureAwait(false);
    }

    /// <summary>legacy Discovery/JWKS 响应写出（保持既有形状：<c>application/json</c>，无额外缓存头）。</summary>
    internal static async Task WriteLegacyJsonAsync(HttpContext ctx, string json)
    {
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync(json, ctx.RequestAborted).ConfigureAwait(false);
    }

    // ─── CORS（仅 /userinfo、/token） ───

    /// <summary>
    /// 入口预置 CORS 响应头（通用：<c>/userinfo</c> 与 <c>/token</c> 共用）：Origin 命中领域白名单
    /// （<see cref="OAuthProtocolOptions.CorsAllowedOrigins"/>，Ordinal 精确、拒 <c>*</c>）时写
    /// <c>Access-Control-Allow-Origin: &lt;origin&gt;</c> + <c>Vary: Origin</c>；未命中不输出任何 CORS 头。
    /// <b>绝不输出 <c>Access-Control-Allow-Credentials</c></b>（公共客户端无 cookie 凭据）。后续所有响应分支
    /// （成功/400/401/403/429/500）经统一写出保留这些头。返回是否命中。
    /// </summary>
    internal static bool ApplyCorsHeaders(HttpContext ctx)
    {
        var origin = ReadOrigin(ctx);
        if (!IsOriginAllowed(ctx, origin))
            return false;

        ctx.Response.Headers["Access-Control-Allow-Origin"] = origin;
        ctx.Response.Headers["Vary"] = "Origin";
        return true;
    }

    /// <summary><c>/userinfo</c> 入口预置 CORS 响应头（2a 既有签名；委托 <see cref="ApplyCorsHeaders"/>）。</summary>
    internal static bool ApplyUserInfoCorsHeaders(HttpContext ctx) => ApplyCorsHeaders(ctx);

    /// <summary>
    /// <c>OPTIONS /userinfo</c> 预检：一律 204；Origin 命中时输出 CORS 预检头
    /// （Allow-Methods: GET, POST、Allow-Headers: Authorization, Content-Type、Max-Age: 600）；未命中不输出任何 CORS 头。
    /// </summary>
    internal static Task WriteUserInfoPreflightAsync(HttpContext ctx)
    {
        if (ApplyCorsHeaders(ctx))
        {
            ctx.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST";
            ctx.Response.Headers["Access-Control-Allow-Headers"] = "Authorization, Content-Type";
            ctx.Response.Headers["Access-Control-Max-Age"] = "600";
        }
        ctx.Response.StatusCode = StatusCodes.Status204NoContent;
        return Task.CompletedTask;
    }

    /// <summary>
    /// <c>OPTIONS /token</c> 预检（v0.29.0 2b §3.1）：一律 204；Origin 命中时输出 CORS 预检头
    /// （Allow-Methods: POST, OPTIONS、Allow-Headers: Authorization, Content-Type、Max-Age: 600；
    /// <b>无 Allow-Credentials</b>）；未命中不输出任何 CORS 头。
    /// </summary>
    internal static Task WriteTokenPreflightAsync(HttpContext ctx)
    {
        if (ApplyCorsHeaders(ctx))
        {
            ctx.Response.Headers["Access-Control-Allow-Methods"] = "POST, OPTIONS";
            ctx.Response.Headers["Access-Control-Allow-Headers"] = "Authorization, Content-Type";
            ctx.Response.Headers["Access-Control-Max-Age"] = "600";
        }
        ctx.Response.StatusCode = StatusCodes.Status204NoContent;
        return Task.CompletedTask;
    }

    private static string? ReadOrigin(HttpContext ctx)
    {
        var values = ctx.Request.Headers["Origin"];
        return values.Count == 1 ? values[0] : null;
    }

    private static bool IsOriginAllowed(HttpContext ctx, string? origin)
    {
        if (string.IsNullOrEmpty(origin) || origin == "*")
            return false;

        // P13：领域安全配置（CORS 白名单）归领域节持有，Web 层只应用（不镜像、不可被 Web 开关放宽）。
        var options = ctx.RequestServices?.GetService<IOptions<AuthCenterOptions>>();
        if (options is null && ctx.Items["DomainUser"] is IDomainUser guest)
            options = guest.GetOptionalService<IOptions<AuthCenterOptions>>();

        var allowed = options?.Value?.OAuth?.CorsAllowedOrigins;
        if (allowed is null || allowed.Length == 0)
            return false;

        foreach (var candidate in allowed)
        {
            if (string.IsNullOrEmpty(candidate) || candidate == "*")
                continue;
            if (string.Equals(candidate, origin, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    // ─── Bearer / Basic 头解析 ───

    /// <summary>
    /// 提取 <c>Authorization: Bearer &lt;token&gt;</c> 中的 raw token（仅 Bearer 头；不读表单/查询回退）。
    /// 缺失/非 Bearer/空 token/格式非法 → null（由领域 handler 映射 400 <c>invalid_request</c>）。
    /// </summary>
    internal static string? ReadBearerToken(HttpContext ctx)
    {
        var headers = ctx.Request.Headers.Authorization;
        if (headers.Count != 1)
            return null;
        var raw = headers[0];
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        if (!AuthenticationHeaderValue.TryParse(raw, out var parsed) || parsed is null)
            return null;
        if (!string.Equals(parsed.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
            return null;
        return string.IsNullOrWhiteSpace(parsed.Parameter) ? null : parsed.Parameter;
    }

    /// <summary>
    /// 解析 <c>Authorization: Basic &lt;base64(client_id:client_secret)&gt;</c>：base64 解码（UTF-8 严格）→
    /// 按首个冒号切分原始 <c>client_id</c>/<c>client_secret</c>（<b>不做</b> form-urlencoded 解码——由框架
    /// <see cref="OAuthClientAuthenticator"/> 按 RFC 6749 §2.3.1 完成）。非 Basic scheme / base64 非法 / 无冒号 → Invalid。
    /// </summary>
    internal static OAuthBasicHeaderStatus TryReadBasicCredentials(HttpContext ctx, out string? clientId, out string? clientSecret)
    {
        clientId = null;
        clientSecret = null;

        var headers = ctx.Request.Headers.Authorization;
        if (headers.Count == 0)
            return OAuthBasicHeaderStatus.Absent;
        if (headers.Count > 1)
            return OAuthBasicHeaderStatus.Invalid;

        var raw = headers[0];
        if (string.IsNullOrWhiteSpace(raw))
            return OAuthBasicHeaderStatus.Absent;
        if (!AuthenticationHeaderValue.TryParse(raw, out var parsed) || parsed is null)
            return OAuthBasicHeaderStatus.Invalid;
        if (!string.Equals(parsed.Scheme, "Basic", StringComparison.OrdinalIgnoreCase))
            return OAuthBasicHeaderStatus.Invalid;
        if (string.IsNullOrWhiteSpace(parsed.Parameter))
            return OAuthBasicHeaderStatus.Invalid;

        string decoded;
        try
        {
            decoded = StrictUtf8.GetString(Convert.FromBase64String(parsed.Parameter));
        }
        catch (Exception ex) when (ex is FormatException or DecoderFallbackException)
        {
            return OAuthBasicHeaderStatus.Invalid;
        }

        var separator = decoded.IndexOf(':');
        if (separator < 0)
            return OAuthBasicHeaderStatus.Invalid;

        clientId = decoded[..separator];
        clientSecret = decoded[(separator + 1)..];
        return OAuthBasicHeaderStatus.Valid;
    }

    /// <summary>
    /// 构造框架 <see cref="ClientAuthenticationRequest"/>：Basic 优先保留；表单 <c>client_id</c>/<c>client_secret</c>
    /// 存在（键存在即算，含空值）即视为 post 凭据；两者同现一并传入（HasBasic+HasPost → 框架返回 invalid_client
    /// 多方法禁用）；都无 → <c>Post(null, null)</c>（框架返回 invalid_client 要求客户端认证）。
    /// </summary>
    internal static ClientAuthenticationRequest BuildClientAuthenticationRequest(
        OAuthBasicHeaderStatus basicStatus,
        string? basicClientId,
        string? basicClientSecret,
        IReadOnlyDictionary<string, string?> form)
    {
        ArgumentNullException.ThrowIfNull(form);

        var hasPostClientId = form.TryGetValue("client_id", out var postClientId);
        var hasPostClientSecret = form.TryGetValue("client_secret", out var postClientSecret);
        var hasBasic = basicStatus == OAuthBasicHeaderStatus.Valid;
        var hasPost = hasPostClientId || hasPostClientSecret;

        if (hasBasic && hasPost)
            return new ClientAuthenticationRequest(basicClientId, basicClientSecret, postClientId, postClientSecret);
        if (hasBasic)
            return ClientAuthenticationRequest.Basic(basicClientId, basicClientSecret);
        if (hasPost)
            return ClientAuthenticationRequest.Post(postClientId, postClientSecret);
        return ClientAuthenticationRequest.Post(null, null);
    }

    // ─── 表单 / 查询解析（有界读体 + 重复关键参数拒绝） ───

    /// <summary>
    /// POST form 解析：仅接受 <c>application/x-www-form-urlencoded</c>（媒体类型大小写/参数容错，charset 可省略）；
    /// 读体上限 64KB（有界读取，超限 → <see cref="OAuthFormReadStatus.TooLarge"/>，不无限读）；
    /// 关键参数重复 → <see cref="OAuthFormReadStatus.InvalidRequest"/>；其余参数取首值。
    /// </summary>
    internal static async Task<OAuthFormReadResult> ReadFormAsync(HttpContext ctx)
    {
        if (!IsFormUrlEncoded(ctx.Request.ContentType))
            return new OAuthFormReadResult(OAuthFormReadStatus.InvalidRequest, EmptyValues);

        if ((ctx.Request.ContentLength ?? 0) > MaxFormBodyBytes)
            return new OAuthFormReadResult(OAuthFormReadStatus.TooLarge, EmptyValues);

        // 走 ASP.NET Core FormFeature（经 Request.ReadFormAsync 读缓存/解析结果）——宿主会话键提取在管线前置已
        // 访问 Request.Form（WebAppBuilder.GetSessionKeyFromRequest），直接读 Request.Body 会得到空流。
        Microsoft.AspNetCore.Http.IFormCollection form;
        try
        {
            form = await ctx.Request.ReadFormAsync(ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
        {
            return new OAuthFormReadResult(OAuthFormReadStatus.InvalidRequest, EmptyValues);
        }

        // 体长兜底（ContentLength 缺失/分块传输）：按表单键值 UTF-8 字节估算，超上限按 TooLarge 拒绝。
        long totalBytes = 0;
        foreach (var pair in form)
        {
            totalBytes += Encoding.UTF8.GetByteCount(pair.Key);
            foreach (var value in pair.Value)
                totalBytes += Encoding.UTF8.GetByteCount(value ?? string.Empty);
            if (totalBytes > MaxFormBodyBytes)
                return new OAuthFormReadResult(OAuthFormReadStatus.TooLarge, EmptyValues);
        }

        return Materialize(form, SingleValueKeys);
    }
    /// <summary>GET 查询串解析（重复关键参数 → <see cref="OAuthFormReadStatus.InvalidRequest"/>；<c>state</c> 等回显取首值）。
    /// <para>v0.29.0 2b：可选 <paramref name="singleValueKeys"/>（<c>/authorize</c> 传 <see cref="AuthorizeSingleValueKeys"/>，
    /// 缺省 = 既有 <see cref="SingleValueKeys"/>，2a <c>/end_session</c> 行为零变化）。</para></summary>
    internal static OAuthFormReadResult ReadQuery(HttpContext ctx, IReadOnlySet<string>? singleValueKeys = null)
        => Materialize(ctx.Request.Query, singleValueKeys ?? SingleValueKeys);

    private static OAuthFormReadResult Materialize(IEnumerable<KeyValuePair<string, StringValues>> source, IReadOnlySet<string> singleValueKeys)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var pair in source)
        {
            if (singleValueKeys.Contains(pair.Key) && pair.Value.Count > 1)
                return new OAuthFormReadResult(OAuthFormReadStatus.InvalidRequest, EmptyValues);
            values[pair.Key] = pair.Value.Count > 0 ? pair.Value[0] : null;
        }
        return new OAuthFormReadResult(OAuthFormReadStatus.Ok, values);
    }

    /// <summary>取已单值化的参数（缺失 → null）。</summary>
    internal static string? GetValue(IReadOnlyDictionary<string, string?> values, string key)
        => values.TryGetValue(key, out var value) ? value : null;

    /// <summary>表单/查询解析失败 → OAuth 错误结果（超限 413 + <c>invalid_request</c>；其余 400 + <c>invalid_request</c>）。</summary>
    internal static OAuthEndpointResult ToErrorResult(OAuthFormReadStatus status)
        => status switch
        {
            OAuthFormReadStatus.TooLarge => InvalidRequestResult("request body too large", StatusCodes.Status413PayloadTooLarge),
            OAuthFormReadStatus.InvalidRequest => InvalidRequestResult("invalid request body"),
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "状态不是错误态"),
        };

    private static bool IsFormUrlEncoded(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return false;
        var semicolon = contentType.IndexOf(';');
        var mediaType = (semicolon >= 0 ? contentType[..semicolon] : contentType).Trim();
        return mediaType.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);
    }
}
