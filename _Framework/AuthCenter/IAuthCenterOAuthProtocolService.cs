using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthServer;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// OAuth 标准协议面端点领域结果（Web 薄层只做 HTTP 绑定/状态码/头；不承载业务编排）。
/// <para><see cref="StatusCode"/> 已映射后的 HTTP 状态码；<see cref="Body"/> 为 JSON 字符串或 null（无响应体）；
/// <see cref="WwwAuthenticate"/> 为 <c>WWW-Authenticate</c> 头值（UserInfo / client 认证 401 的 Basic 质询）；
/// <see cref="RetryAfterSeconds"/> 为 429 的 <c>Retry-After</c> 秒数；<see cref="Headers"/> 为附加响应头
/// （如 EndSession 302 的 <c>Location</c>）；<see cref="ContentType"/> 为可选响应内容类型覆盖
/// （null = 默认 <c>application/json; charset=utf-8</c>；v0.29.0 2b 的 HTML 错误页等使用）。</para>
/// </summary>
internal sealed record OAuthEndpointResult(
    int StatusCode,
    string? Body,
    string? WwwAuthenticate = null,
    int? RetryAfterSeconds = null,
    IReadOnlyDictionary<string, string>? Headers = null,
    string? ContentType = null);

/// <summary>
/// 认证中心 OAuth 标准协议面领域门面（v0.28.0 §4.0/§5.5——internal 冻结签名，供 T3 Web 薄层对接）。
/// <para>承载 Discovery / JWKS / UserInfo / Introspect / Revoke / EndSession 的领域操作：限流 → 复用框架处理器
/// （<c>DiscoveryDocumentBuilder</c>/<c>JwksBuilder</c>/<c>OAuthClientAuthenticator</c>/<c>UserInfoHandler</c>/
/// <c>IntrospectionHandler</c>/<c>RevocationHandler</c>/<c>EndSessionHandler</c>）→ SecurityLog 审计 → 返回
/// <see cref="OAuthEndpointResult"/>。</para>
/// <para>2a 只实现资源服务器/机器侧端点；<c>/authorize</c>、<c>/token</c> 不在此门面（2b）。</para>
/// </summary>
internal interface IAuthCenterOAuthProtocolService : IDomainService
{
    /// <summary>OIDC Discovery（2a 字段：issuer/jwks_uri/userinfo/introspection/revocation/end_session +
    /// subject_types_supported/scopes_supported/claims_supported；不声明 2b 端点与能力）。</summary>
    Task<OAuthEndpointResult> GetDiscoveryAsync(string? remoteIp, CancellationToken ct = default);

    /// <summary>JWKS（同一 KeyRing 的 Active+Passive 公开密钥；不含私钥参数）。</summary>
    Task<OAuthEndpointResult> GetJwksAsync(string? remoteIp, CancellationToken ct = default);

    /// <summary>UserInfo（Bearer access token；成功 200 JSON claims，失败 400/401/403 + <c>WWW-Authenticate</c>）。
    /// <paramref name="remoteIp"/> 为 Web 薄层传入的对端 IP（限流分区 <c>oauth:userinfo:{ip}</c>，与其它端点同构）。</summary>
    Task<OAuthEndpointResult> GetUserInfoAsync(string? bearerAccessToken, string? remoteIp, CancellationToken ct = default);

    /// <summary>
    /// 客户端认证解析失败（如 Basic 头非法/无冒号）——统一经领域门面走 <c>oauth:auth:{ip}</c> 限流 +
    /// <c>ClientAuthFailed</c> 审计（与认证失败分支同口径；Web 层不自行短路）。
    /// </summary>
    Task<OAuthEndpointResult> RejectClientAuthenticationAsync(
        string endpoint,
        string? remoteIp,
        string? clientId = null,
        CancellationToken ct = default);

    /// <summary>Introspect（RFC 7662；client 认证 → 拒绝 Public client → 限流 → 框架处理器）。</summary>
    Task<OAuthEndpointResult> IntrospectAsync(
        ClientAuthenticationRequest auth,
        string? token,
        string? tokenTypeHint,
        string? remoteIp,
        CancellationToken ct = default);

    /// <summary>Revoke（RFC 7009；client 认证 → 拒绝 Public client → 限流 → 框架处理器；成功 200 空体）。</summary>
    Task<OAuthEndpointResult> RevokeAsync(
        ClientAuthenticationRequest auth,
        string? token,
        string? tokenTypeHint,
        string? remoteIp,
        CancellationToken ct = default);

    /// <summary>EndSession（OIDC RP-Initiated Logout；有回跳 302 + <c>Headers["Location"]</c>，无回跳 200 <c>{"logged_out":true}</c>，失败 400）。</summary>
    Task<OAuthEndpointResult> EndSessionAsync(
        string? idTokenHint,
        string? postLogoutRedirectUri,
        string? state,
        string? remoteIp,
        CancellationToken ct = default);
}
