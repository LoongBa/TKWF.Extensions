using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Http;
using TKW.Framework.Utility.OAuthServer;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// <c>/authorize</c> 不可回跳错误页（v0.29.0 2b §2.2——最小 HTML、固定文案字典、<b>零入参回显</b>：
/// 不拼 <c>client_id</c>/<c>redirect_uri</c>/<c>error_description</c>/<c>state</c>，杜绝反射型 XSS）。
/// <para>响应头：<c>Content-Type: text/html; charset=utf-8</c>、<c>Content-Security-Policy: default-src 'none'</c>、
/// <c>X-Content-Type-Options: nosniff</c>；<c>Cache-Control: no-store</c> + <c>Pragma: no-cache</c> 由
/// <see cref="AuthCenterOAuthHttpBinding.WriteResultAsync"/> 统一写出（429 另带 <c>Retry-After</c>）。</para>
/// </summary>
internal static class OAuthAuthorizeErrorPage
{
    /// <summary>HTML 错误页内容类型。</summary>
    internal const string HtmlContentType = "text/html; charset=utf-8";

    private const string ContentSecurityPolicyValue = "default-src 'none'";
    private const string NoSniffValue = "nosniff";

    private static readonly (string Title, string Message) Fallback = ("请求无效", "授权请求无法处理。");

    private static readonly IReadOnlyDictionary<string, (string Title, string Message)> Messages =
        new Dictionary<string, (string Title, string Message)>(StringComparer.Ordinal)
        {
            [OAuthErrorCodes.InvalidRequest] = ("请求无效", "授权请求参数无效，无法继续处理。"),
            [OAuthErrorCodes.InvalidClient] = ("客户端无效", "授权请求的客户端无效或已停用。"),
            [OAuthErrorCodes.UnauthorizedClient] = ("客户端未授权", "该客户端无权使用授权码流程。"),
            [OAuthErrorCodes.UnsupportedResponseType] = ("不支持的响应类型", "授权端点仅支持 response_type=code。"),
            [OAuthErrorCodes.InvalidScope] = ("无效的权限范围", "请求的权限范围不被允许。"),
            [OAuthErrorCodes.TemporarilyUnavailable] = ("请求过于频繁", "请求过于频繁，请稍后再试。"),
        };

    /// <summary>400 最小 HTML 错误页（不可回跳：client 未知/停用、redirect_uri 缺失/失配/非法/含 fragment、重复参数）。</summary>
    internal static OAuthEndpointResult BadRequest(string? errorCode)
        => Build(StatusCodes.Status400BadRequest, errorCode, retryAfterSeconds: null);

    /// <summary>429 最小 HTML 错误页（限流；带 <c>Retry-After</c>）。</summary>
    internal static OAuthEndpointResult RateLimited(int retryAfterSeconds)
        => Build(StatusCodes.Status429TooManyRequests, OAuthErrorCodes.TemporarilyUnavailable, retryAfterSeconds);

    /// <summary>按错误码查固定文案渲染最小 HTML（未知错误码回落固定兜底文案；零入参回显）。</summary>
    internal static OAuthEndpointResult Build(int statusCode, string? errorCode, int? retryAfterSeconds = null)
    {
        var text = errorCode is not null && Messages.TryGetValue(errorCode, out var entry) ? entry : Fallback;
        var html = "<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">"
            + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
            + "<title>" + text.Title + "</title></head><body>"
            + "<h1>" + text.Title + "</h1><p>" + text.Message + "</p>"
            + "</body></html>";

        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Content-Security-Policy"] = ContentSecurityPolicyValue,
            ["X-Content-Type-Options"] = NoSniffValue,
        };

        return new OAuthEndpointResult(
            statusCode,
            html,
            RetryAfterSeconds: retryAfterSeconds,
            Headers: headers,
            ContentType: HtmlContentType);
    }
}
