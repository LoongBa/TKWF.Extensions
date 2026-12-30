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
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// SCIM 2.0 Web 薄层 HTTP 绑定（v0.27.0 WP-D §2.2.4/§2.9——<b>零业务逻辑</b>）：
/// <list type="bullet">
/// <item>只做协议形态：路由参数/查询串/头解析、<c>Content-Type</c> 检查（写操作 415）、请求体有界读取
/// （上限来自 <see cref="IAuthCenterScimProtocolService.MaxRequestBodyBytes"/>，超限 413 SCIM Error）、读取
/// <c>Authorization: Bearer</c> 原文、调领域协议门面；把领域返回的 <see cref="ScimEndpointResult"/> 原样写出
/// （<c>Content-Type: application/scim+json; charset=utf-8</c>、<c>Cache-Control: no-store</c>、<c>WWW-Authenticate</c>、
/// <c>Retry-After</c>、201 <c>Location</c>）。</item>
/// <item>不比对允许列表、不读凭证表、不校验 secret、不解析 SCIM 语义（全部归领域 <see cref="AuthCenterScimProtocolService"/> + <see cref="ScimUserService"/>）。</item>
/// </list>
/// <para>路由表（9 条，挂在 <c>hostRoot = builder.OnHostRoot()</c> 下，默认匿名——协议面由应用层静态 Bearer 验证强制 401）：
/// <c>GET/POST /scim/v2/Users</c>、<c>GET/PUT/PATCH/DELETE /scim/v2/Users/{id}</c>、
/// <c>GET /scim/v2/ServiceProviderConfig</c>、<c>GET /scim/v2/ResourceTypes</c>、<c>GET /scim/v2/Schemas</c>。</para>
/// </summary>
internal static class AuthCenterScimHttpBinding
{
    internal const string ScimContentType = "application/scim+json; charset=utf-8";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // ─── 路由处理器（RequestDelegate 形态：internal static Task Handler(HttpContext ctx)） ───

    internal static Task HandleListUsersAsync(HttpContext ctx)
        => ExecuteAsync(ctx, (guest, protocol, ct) =>
            protocol.ListUsersAsync(
                AuthCenterOAuthHttpBinding.ReadBearerToken(ctx),
                ReadQuery(ctx, "filter"),
                ReadQuery(ctx, "startIndex"),
                ReadQuery(ctx, "count"),
                AuthCenterOAuthHttpBinding.GetRemoteIp(ctx),
                ct));

    internal static Task HandleCreateUserAsync(HttpContext ctx)
        => ExecuteWriteAsync(ctx,
            (protocol, bearer, _id, body, ip, ct) => protocol.CreateUserAsync(bearer, body, ip, ct));

    internal static Task HandleGetUserAsync(HttpContext ctx)
        => ExecuteAsync(ctx, (guest, protocol, ct) =>
            protocol.GetUserAsync(
                AuthCenterOAuthHttpBinding.ReadBearerToken(ctx),
                ReadRouteId(ctx),
                AuthCenterOAuthHttpBinding.GetRemoteIp(ctx),
                ct));

    internal static Task HandleReplaceUserAsync(HttpContext ctx)
        => ExecuteWriteAsync(ctx,
            (protocol, bearer, id, body, ip, ct) => protocol.ReplaceUserAsync(bearer, id, body, ip, ct));

    internal static Task HandlePatchUserAsync(HttpContext ctx)
        => ExecuteWriteAsync(ctx,
            (protocol, bearer, id, body, ip, ct) => protocol.PatchUserAsync(bearer, id, body, ip, ct));

    internal static Task HandleDeleteUserAsync(HttpContext ctx)
        => ExecuteAsync(ctx, (guest, protocol, ct) =>
            protocol.DeleteUserAsync(
                AuthCenterOAuthHttpBinding.ReadBearerToken(ctx),
                ReadRouteId(ctx),
                AuthCenterOAuthHttpBinding.GetRemoteIp(ctx),
                ct));

    internal static Task HandleServiceProviderConfigAsync(HttpContext ctx)
        => ExecuteAsync(ctx, (guest, protocol, ct) =>
            protocol.GetServiceProviderConfigAsync(
                AuthCenterOAuthHttpBinding.ReadBearerToken(ctx),
                AuthCenterOAuthHttpBinding.GetRemoteIp(ctx),
                ct));

    internal static Task HandleResourceTypesAsync(HttpContext ctx)
        => ExecuteAsync(ctx, (guest, protocol, ct) =>
            protocol.GetResourceTypesAsync(
                AuthCenterOAuthHttpBinding.ReadBearerToken(ctx),
                AuthCenterOAuthHttpBinding.GetRemoteIp(ctx),
                ct));

    internal static Task HandleSchemasAsync(HttpContext ctx)
        => ExecuteAsync(ctx, (guest, protocol, ct) =>
            protocol.GetSchemasAsync(
                AuthCenterOAuthHttpBinding.ReadBearerToken(ctx),
                AuthCenterOAuthHttpBinding.GetRemoteIp(ctx),
                ct));

    // ─── 通用骨架 ───

    private static Task ExecuteWriteAsync(
        HttpContext ctx,
        Func<IAuthCenterScimProtocolService, string?, string?, string?, string?, CancellationToken, Task<ScimEndpointResult>> call)
        => ExecuteAsync(ctx, async (guest, protocol, ct) =>
        {
            if (!IsScimJsonContentType(ctx.Request.ContentType))
                return ScimErrorBodies.Result(415, null, "unsupported media type");

            var (body, bodyError) = await ReadBodyAsync(ctx, protocol.MaxRequestBodyBytes, ct).ConfigureAwait(false);
            if (bodyError is not null)
                return bodyError;

            var bearer = AuthCenterOAuthHttpBinding.ReadBearerToken(ctx);
            var ip = AuthCenterOAuthHttpBinding.GetRemoteIp(ctx);
            return await call(protocol, bearer, ReadRouteId(ctx), body, ip, ct).ConfigureAwait(false);
        });

    private static async Task ExecuteAsync(
        HttpContext ctx,
        Func<IDomainUser, IAuthCenterScimProtocolService, CancellationToken, Task<ScimEndpointResult>> handler)
    {
        try
        {
            var guest = GetGuest(ctx);
            var protocol = guest.Use<IAuthCenterScimProtocolService>();
            var result = await handler(guest, protocol, ctx.RequestAborted).ConfigureAwait(false);
            await WriteScimResultAsync(ctx, result, ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ctx.RequestServices?
                .GetService<ILoggerFactory>()?
                .CreateLogger("TKWF.Ext.AuthCenter.ScimHttp")
                .LogError(ex, "SCIM 端点 Web 绑定层异常——收敛为 500 SCIM Error（Path={Path}）", ctx.Request.Path);
            await WriteScimResultAsync(
                ctx,
                ScimErrorBodies.Result(500, null, "server error"),
                ctx.RequestAborted).ConfigureAwait(false);
        }
    }

    internal static async Task WriteScimResultAsync(HttpContext ctx, ScimEndpointResult result, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(result);

        var response = ctx.Response;
        response.StatusCode = result.StatusCode;
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Pragma"] = "no-cache";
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
            response.ContentType = ScimContentType;
            await response.WriteAsync(result.Body, ct).ConfigureAwait(false);
        }
    }

    private static IDomainUser GetGuest(HttpContext ctx)
    {
        if (ctx.Items["DomainUser"] is not IDomainUser guest)
            throw new InvalidOperationException(
                "游客帧缺失——AuthCenterWebExtension SCIM 端点须与 UseWebSession 同装配（ContextExtraction 写游客 DomainUser）。");
        return guest;
    }

    private static string? ReadQuery(HttpContext ctx, string name)
        => ctx.Request.Query.TryGetValue(name, out var values) && values.Count > 0 ? values[0] : null;

    private static string? ReadRouteId(HttpContext ctx)
    {
        if (ctx.Request.RouteValues.TryGetValue("id", out var value) && value is not null)
            return value.ToString();

        // 直接调用 handler（无路由中间件）时的路径段兜底：/scim/v2/Users/{id}
        var path = ctx.Request.Path.Value;
        const string marker = "/scim/v2/Users/";
        if (!string.IsNullOrEmpty(path))
        {
            var index = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index >= 0)
            {
                var rest = path[(index + marker.Length)..].Trim('/');
                if (rest.Length > 0 && !rest.Contains('/'))
                    return Uri.UnescapeDataString(rest);
            }
        }
        return null;
    }

    private static bool IsScimJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return false;
        var semicolon = contentType.IndexOf(';');
        var mediaType = (semicolon >= 0 ? contentType[..semicolon] : contentType).Trim();
        return mediaType.Equals("application/scim+json", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(string? Body, ScimEndpointResult? Error)> ReadBodyAsync(
        HttpContext ctx, int maxBytes, CancellationToken ct)
    {
        if (ctx.Request.ContentLength is long contentLength && contentLength > maxBytes)
            return (null, ScimErrorBodies.Result(413, null, "request body too large"));

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await ctx.Request.Body.ReadAsync(chunk.AsMemory(0, chunk.Length), ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
                return (null, ScimErrorBodies.Result(413, null, "request body too large"));
            buffer.Write(chunk, 0, read);
        }

        try
        {
            var body = StrictUtf8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            return (body, null);
        }
        catch (DecoderFallbackException)
        {
            return (null, ScimErrorBodies.Result(400, "invalidSyntax", "request body must be UTF-8"));
        }
    }
}
