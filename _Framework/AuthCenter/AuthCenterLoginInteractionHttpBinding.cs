using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 登录交互步骤 API Web 薄层 HTTP 绑定（v0.26.0 WP-C §5.1——internal static；<b>零业务编排</b>）：
/// <list type="bullet">
/// <item>路由模板常量（宿主根 <c>OnHostRoot()</c> 下，由 <c>AuthCenterWebExtension.DeclareProtocolEndpoints</c> 按
/// master + <see cref="AuthCenterEndpointOptions.LoginInteractionEndpointsEnabled"/> 双门控映射）：
/// <c>/login-interaction/{authRequest}</c>（GET）与 <c>/challenge</c>｜<c>/verify</c>｜<c>/complete</c>（POST）。</item>
/// <item>请求解析：POST 仅接受 <c>application/json</c>（媒体类型大小写/参数容错）；体上限 <b>16 KB</b>（超限 413）；
/// 畸形 JSON/非对象 → 400；<c>complete</c> 允许空体（或 <c>{}</c>）。</item>
/// <item>同源强制（POST 三端点）：<c>Origin</c> 头必须存在且其 origin（scheme+host+port）与
/// <see cref="AuthCenterOptions.Issuer"/> 的 origin 一致，否则 403 <c>INVALID_REQUEST</c>（缺 Origin 亦拒，fail-closed）；
/// GET 元数据无 Origin 要求；<b>绝不输出 CORS 头</b>。</item>
/// <item>Cookie：读取 <c>__Secure-ac-lr</c> 原值（校验归领域）；响应 <c>Set-Cookie</c> 支持多条
/// （<c>__Secure-ac-lr</c> 轮换/清除 + <c>__Secure-ac-sess</c>）。</item>
/// <item>响应写出统一出口：成功 JSON（<c>application/json; charset=utf-8</c>）；失败 RFC 9457 ProblemDetails
/// （<c>application/problem+json; charset=utf-8</c> + <c>errorCode</c>，不泄内部细节）；全部响应
/// <c>Cache-Control: no-store</c> + <c>Pragma: no-cache</c>；非取消异常收敛 500 <c>SERVER_ERROR</c>。</item>
/// </list>
/// </summary>
internal static class AuthCenterLoginInteractionHttpBinding
{
    /// <summary>GET 元数据路由模板（宿主根下）。</summary>
    internal const string RouteTemplate = "/login-interaction/{authRequest}";

    /// <summary>POST 挑战路由模板（宿主根下）。</summary>
    internal const string ChallengeRouteTemplate = "/login-interaction/{authRequest}/challenge";

    /// <summary>POST 校验路由模板（宿主根下）。</summary>
    internal const string VerifyRouteTemplate = "/login-interaction/{authRequest}/verify";

    /// <summary>POST 完成路由模板（宿主根下）。</summary>
    internal const string CompleteRouteTemplate = "/login-interaction/{authRequest}/complete";

    /// <summary>路由值键（<c>{authRequest}</c> 句柄明文，不落日志）。</summary>
    internal const string AuthRequestRouteKey = "authRequest";

    /// <summary>POST JSON 体上限（16 KB——有界读取，不无限读）。</summary>
    internal const int MaxJsonBodyBytes = 16 * 1024;

    /// <summary>成功响应内容类型。</summary>
    internal const string JsonContentType = "application/json; charset=utf-8";

    /// <summary>ProblemDetails 内容类型（RFC 9457）。</summary>
    internal const string ProblemJsonContentType = "application/problem+json; charset=utf-8";

    private const string NoStoreCacheControl = "no-store";
    private const string NoCachePragma = "no-cache";
    private const string DomainUserItemsKey = "DomainUser";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private enum LoginInteractionJsonReadStatus
    {
        Ok,
        InvalidRequest,
        TooLarge,
    }

    private readonly record struct LoginInteractionBody(string? Json, LoginInteractionJsonReadStatus Status);

    // ────────────────────────────── Handler 入口（可由 AuthCenterWebExtension 直接作 RequestDelegate 调用） ──────────────────────────────

    /// <summary><c>GET /login-interaction/{authRequest}</c>：元数据（无 Origin 要求；凭 cookie 校验句柄）。</summary>
    internal static Task HandleGetMetadataAsync(HttpContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var guest = GetGuest(ctx);
        var authRequest = ReadRouteAuthRequest(ctx);
        var bindingCookie = ReadBindingCookie(ctx);
        var remoteIp = AuthCenterOAuthHttpBinding.GetRemoteIp(ctx);
        var userAgent = ReadUserAgent(ctx);
        return ExecuteAsync(ctx, ct => guest.Use<ILoginInteractionStepService>()
            .GetMetadataAsync(authRequest, bindingCookie, remoteIp, userAgent, ct));
    }

    /// <summary><c>POST /login-interaction/{authRequest}/challenge</c>：同源 + JSON 体解析 → 领域 challenge。</summary>
    internal static Task HandleChallengeAsync(HttpContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var guest = GetGuest(ctx);
        return ExecuteAsync(ctx, async ct =>
        {
            if (!IsSameOriginRequest(ctx))
                return ProblemResult(StatusCodes.Status403Forbidden, LoginInteractionErrorCodes.InvalidRequest);

            var body = await ReadJsonBodyAsync(ctx).ConfigureAwait(false);
            if (body.Status != LoginInteractionJsonReadStatus.Ok)
                return ToProblemResult(body.Status);
            if (string.IsNullOrWhiteSpace(body.Json))
                return ProblemResult(StatusCodes.Status400BadRequest, LoginInteractionErrorCodes.InvalidRequest);

            var input = ParseChallengeInput(body.Json!);
            if (input is null)
                return ProblemResult(StatusCodes.Status400BadRequest, LoginInteractionErrorCodes.InvalidRequest);

            return await guest.Use<ILoginInteractionStepService>().ChallengeAsync(
                ReadRouteAuthRequest(ctx), ReadBindingCookie(ctx), input,
                AuthCenterOAuthHttpBinding.GetRemoteIp(ctx), ReadUserAgent(ctx), ct).ConfigureAwait(false);
        });
    }

    /// <summary><c>POST /login-interaction/{authRequest}/verify</c>：同源 + JSON 体解析 → 领域 verify。</summary>
    internal static Task HandleVerifyAsync(HttpContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var guest = GetGuest(ctx);
        return ExecuteAsync(ctx, async ct =>
        {
            if (!IsSameOriginRequest(ctx))
                return ProblemResult(StatusCodes.Status403Forbidden, LoginInteractionErrorCodes.InvalidRequest);

            var body = await ReadJsonBodyAsync(ctx).ConfigureAwait(false);
            if (body.Status != LoginInteractionJsonReadStatus.Ok)
                return ToProblemResult(body.Status);
            if (string.IsNullOrWhiteSpace(body.Json))
                return ProblemResult(StatusCodes.Status400BadRequest, LoginInteractionErrorCodes.InvalidRequest);

            var input = ParseVerifyInput(body.Json!);
            if (input is null)
                return ProblemResult(StatusCodes.Status400BadRequest, LoginInteractionErrorCodes.InvalidRequest);

            return await guest.Use<ILoginInteractionStepService>().VerifyAsync(
                ReadRouteAuthRequest(ctx), ReadBindingCookie(ctx), input,
                AuthCenterOAuthHttpBinding.GetRemoteIp(ctx), ReadUserAgent(ctx), ct).ConfigureAwait(false);
        });
    }

    /// <summary><c>POST /login-interaction/{authRequest}/complete</c>：同源 + 空体/JSON 对象（可选）→ 领域 complete。</summary>
    internal static Task HandleCompleteAsync(HttpContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var guest = GetGuest(ctx);
        return ExecuteAsync(ctx, async ct =>
        {
            if (!IsSameOriginRequest(ctx))
                return ProblemResult(StatusCodes.Status403Forbidden, LoginInteractionErrorCodes.InvalidRequest);

            var body = await ReadJsonBodyAsync(ctx).ConfigureAwait(false);
            if (body.Status != LoginInteractionJsonReadStatus.Ok)
                return ToProblemResult(body.Status);
            if (!string.IsNullOrWhiteSpace(body.Json) && !IsJsonObject(body.Json!))
                return ProblemResult(StatusCodes.Status400BadRequest, LoginInteractionErrorCodes.InvalidRequest);

            return await guest.Use<ILoginInteractionStepService>().CompleteAsync(
                ReadRouteAuthRequest(ctx), ReadBindingCookie(ctx),
                AuthCenterOAuthHttpBinding.GetRemoteIp(ctx), ReadUserAgent(ctx), ct).ConfigureAwait(false);
        });
    }

    // ────────────────────────────── 响应写出（统一出口） ──────────────────────────────

    /// <summary>构造错误结果（Web 薄层据此渲染 ProblemDetails；不携带内部细节）。</summary>
    internal static LoginInteractionEndpointResult ProblemResult(int statusCode, string errorCode, int? retryAfterSeconds = null)
        => new(statusCode, ErrorCode: errorCode, RetryAfterSeconds: retryAfterSeconds);

    /// <summary>
    /// 统一响应写出：状态码 → <c>Cache-Control: no-store</c> + <c>Pragma: no-cache</c> → <c>Retry-After</c> /
    /// <c>Location</c> / 多条 <c>Set-Cookie</c> → 体（结果带 <see cref="LoginInteractionEndpointResult.ErrorCode"/>
    /// 时渲染 RFC 9457 ProblemDetails <c>application/problem+json; charset=utf-8</c>；否则写成功 JSON）。
    /// 绝不输出 <c>Access-Control-Allow-Origin</c> 等 CORS 头。
    /// </summary>
    internal static async Task WriteResultAsync(HttpContext ctx, LoginInteractionEndpointResult result)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(result);

        var response = ctx.Response;
        response.StatusCode = result.StatusCode;
        response.Headers["Cache-Control"] = NoStoreCacheControl;
        response.Headers["Pragma"] = NoCachePragma;

        if (result.RetryAfterSeconds.HasValue)
            response.Headers["Retry-After"] = result.RetryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(result.Location))
            response.Headers[HeaderNames.Location] = result.Location;
        if (result.SetCookieHeaders is not null)
        {
            foreach (var cookie in result.SetCookieHeaders)
                response.Headers.Append(HeaderNames.SetCookie, cookie);
        }

        if (result.ErrorCode is not null)
        {
            response.ContentType = ProblemJsonContentType;
            var problem = BuildProblemDetailsJson(result.StatusCode, result.ErrorCode, $"{ctx.Request.PathBase}{ctx.Request.Path}");
            await response.WriteAsync(problem, ctx.RequestAborted).ConfigureAwait(false);
            return;
        }

        if (result.Body is not null)
        {
            response.ContentType = result.ContentType ?? JsonContentType;
            await response.WriteAsync(result.Body, ctx.RequestAborted).ConfigureAwait(false);
        }
    }

    /// <summary>构造 RFC 9457 ProblemDetails JSON：
    /// <c>{"type":"about:blank","title":"…","status":401,"errorCode":"INVALID_CREDENTIALS","detail":"…","instance":"&lt;path&gt;"}</c>
    /// （固定文案字典，不含任何内部原因/入参回显）。</summary>
    internal static string BuildProblemDetailsJson(int statusCode, string errorCode, string? instance)
    {
        var (title, detail) = DescribeProblem(errorCode);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "about:blank");
            writer.WriteString("title", title);
            writer.WriteNumber("status", statusCode);
            writer.WriteString("errorCode", errorCode);
            writer.WriteString("detail", detail);
            if (!string.IsNullOrEmpty(instance))
                writer.WriteString("instance", instance);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static (string Title, string Detail) DescribeProblem(string errorCode) => errorCode switch
    {
        LoginInteractionErrorCodes.InvalidRequest => ("Invalid Request", "The request is invalid."),
        LoginInteractionErrorCodes.InvalidCredentials => ("Invalid Credentials", "Authentication failed."),
        LoginInteractionErrorCodes.UnmetAuthenticationRequirements => ("Unmet Authentication Requirements", "Authentication requirements are not satisfied."),
        LoginInteractionErrorCodes.UnauthorizedClient => ("Unauthorized Client", "The client is not authorized."),
        LoginInteractionErrorCodes.CaptchaFailed => ("Captcha Failed", "Captcha verification failed."),
        LoginInteractionErrorCodes.RateLimited => ("Rate Limited", "Too many requests."),
        LoginInteractionErrorCodes.EmailSenderNotConfigured => ("Email Sender Not Configured", "Email delivery is not available."),
        LoginInteractionErrorCodes.SmsCodeEngineNotEnabled => ("SMS Code Engine Not Enabled", "SMS verification is not available."),
        LoginInteractionErrorCodes.SmsSenderUnavailable => ("SMS Sender Unavailable", "SMS delivery is not available."),
        LoginInteractionErrorCodes.AuthorizationServiceUnavailable => ("Authorization Service Unavailable", "Authorization service is unavailable."),
        LoginInteractionErrorCodes.ServerError => ("Server Error", "An unexpected error occurred."),
        _ => ("Error", "The request could not be completed."),
    };

    private static async Task ExecuteAsync(HttpContext ctx, Func<CancellationToken, Task<LoginInteractionEndpointResult>> call)
    {
        LoginInteractionEndpointResult result;
        try
        {
            result = await call(ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 非取消异常统一收敛 500 SERVER_ERROR（不泄内部细节/堆栈；日志留排障要点）
            ctx.RequestServices?
                .GetService<ILoggerFactory>()?
                .CreateLogger("TKWF.Ext.AuthCenter.LoginInteractionHttp")
                .LogError(ex, "登录交互端点 Web 绑定层异常——收敛为 500 SERVER_ERROR（Path={Path}）", ctx.Request.Path);
            await WriteResultAsync(ctx, ProblemResult(StatusCodes.Status500InternalServerError, LoginInteractionErrorCodes.ServerError))
                .ConfigureAwait(false);
            return;
        }

        await WriteResultAsync(ctx, result).ConfigureAwait(false);
    }

    // ────────────────────────────── 请求解析（JSON 有界 / Origin 同源 / cookie） ──────────────────────────────

    /// <summary>Origin 同源判定（POST 三端点）：<c>Origin</c> 头存在且 scheme+host+port 与 <see cref="AuthCenterOptions.Issuer"/>
    /// 一致（缺失/多值/畸形/跨源一律 false → 403，fail-closed）。</summary>
    internal static bool IsSameOriginRequest(HttpContext ctx)
    {
        var headers = ctx.Request.Headers.Origin;
        if (headers.Count != 1 || string.IsNullOrWhiteSpace(headers[0]))
            return false;

        var originText = headers[0]!.Trim();
        if (!Uri.TryCreate(originText, UriKind.Absolute, out var originUri))
            return false;
        // Origin 头只允许 scheme://host[:port]（不得带路径/查询/用户信息）
        if (originUri.AbsolutePath != "/" || !string.IsNullOrEmpty(originUri.Query) || !string.IsNullOrEmpty(originUri.UserInfo))
            return false;

        var issuerText = ResolveOptions(ctx)?.Issuer;
        if (string.IsNullOrWhiteSpace(issuerText) || !Uri.TryCreate(issuerText, UriKind.Absolute, out var issuerUri))
            return false;

        return string.Equals(originUri.Scheme, issuerUri.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(originUri.Host, issuerUri.Host, StringComparison.OrdinalIgnoreCase)
            && originUri.Port == issuerUri.Port;
    }

    private static AuthCenterOptions? ResolveOptions(HttpContext ctx)
    {
        var options = ctx.RequestServices?.GetService<IOptions<AuthCenterOptions>>()?.Value;
        if (options is not null)
            return options;
        return (ctx.Items[DomainUserItemsKey] as IDomainUser)?.GetOptionalService<IOptions<AuthCenterOptions>>()?.Value;
    }

    private static async Task<LoginInteractionBody> ReadJsonBodyAsync(HttpContext ctx)
    {
        if (!IsJsonContentType(ctx.Request.ContentType))
            return new LoginInteractionBody(null, LoginInteractionJsonReadStatus.InvalidRequest);

        if (ctx.Request.ContentLength is > MaxJsonBodyBytes)
            return new LoginInteractionBody(null, LoginInteractionJsonReadStatus.TooLarge);

        var stream = ctx.Request.Body;
        if (stream is null)
            return new LoginInteractionBody(string.Empty, LoginInteractionJsonReadStatus.Ok);

        var buffer = new byte[MaxJsonBodyBytes + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ctx.RequestAborted).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                return new LoginInteractionBody(null, LoginInteractionJsonReadStatus.InvalidRequest);
            }
            if (read <= 0)
                break;
            total += read;
        }

        if (total > MaxJsonBodyBytes)
            return new LoginInteractionBody(null, LoginInteractionJsonReadStatus.TooLarge);

        try
        {
            var json = StrictUtf8.GetString(buffer, 0, total);
            return new LoginInteractionBody(json, LoginInteractionJsonReadStatus.Ok);
        }
        catch (DecoderFallbackException)
        {
            return new LoginInteractionBody(null, LoginInteractionJsonReadStatus.InvalidRequest);
        }
    }

    private static LoginInteractionEndpointResult ToProblemResult(LoginInteractionJsonReadStatus status) => status switch
    {
        LoginInteractionJsonReadStatus.TooLarge => ProblemResult(StatusCodes.Status413PayloadTooLarge, LoginInteractionErrorCodes.InvalidRequest),
        _ => ProblemResult(StatusCodes.Status400BadRequest, LoginInteractionErrorCodes.InvalidRequest),
    };

    /// <summary>媒体类型判定：仅 <c>application/json</c>（参数容错、大小写容错；不读 charset）。</summary>
    internal static bool IsJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return false;
        var semicolon = contentType.IndexOf(';');
        var mediaType = (semicolon >= 0 ? contentType[..semicolon] : contentType).Trim();
        return mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsJsonObject(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static LoginInteractionChallengeInput? ParseChallengeInput(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var parameters = ReadParameters(root);
            if (parameters is null)
                return null;
            return new LoginInteractionChallengeInput(
                ReadString(root, "method"),
                ReadString(root, "identifier"),
                ReadString(root, "captchaToken"),
                parameters);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static LoginInteractionVerifyInput? ParseVerifyInput(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var parameters = ReadParameters(root);
            if (parameters is null)
                return null;
            return new LoginInteractionVerifyInput(
                ReadString(root, "method"),
                ReadString(root, "identifier"),
                ReadString(root, "credential"),
                ReadString(root, "challengeId"),
                ReadString(root, "secondFactorProof"),
                parameters);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ReadString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element))
            return null;
        return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    }

    private static IReadOnlyDictionary<string, string?>? ReadParameters(JsonElement root)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (!root.TryGetProperty("parameters", out var element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return values;
        if (element.ValueKind != JsonValueKind.Object)
            return null;

        foreach (var property in element.EnumerateObject())
        {
            values[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Null => null,
                _ => property.Value.GetRawText(),
            };
        }
        return values;
    }

    private static string? ReadRouteAuthRequest(HttpContext ctx)
    {
        if (ctx.Request.RouteValues is null)
            return null;
        return ctx.Request.RouteValues.TryGetValue(AuthRequestRouteKey, out var value) ? value?.ToString() : null;
    }

    private static string? ReadBindingCookie(HttpContext ctx)
    {
        if (ctx.Request.Cookies.TryGetValue(LoginInteractionService.BindingCookieName, out var value))
            return value;
        return null;
    }

    private static string? ReadUserAgent(HttpContext ctx)
    {
        StringValues values = ctx.Request.Headers.UserAgent;
        return values.Count == 0 ? null : values.ToString();
    }

    private static IDomainUser GetGuest(HttpContext ctx)
        => ctx.Items[DomainUserItemsKey] as IDomainUser
            ?? throw new InvalidOperationException(
                "游客帧缺失——登录交互端点须与 UseWebSession 同装配（ContextExtraction 写游客 DomainUser）。");
}
