using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary><c>/authorize</c> HTTP 绑定入参（Web 已单值化提取；语义解析在领域——v0.29.0 2b §2.1.1 内部契约）。</summary>
internal sealed record OAuthAuthorizeHttpRequest(
    string? ClientId, string? RedirectUri, string? ResponseType, string? Scope, string? State,
    string? Nonce, string? CodeChallenge, string? CodeChallengeMethod, string? Prompt,
    string? MaxAge, string? AcrValues, string? LoginHint, string? ResponseMode, string? SsoCookieValue);

/// <summary><c>/authorize</c> 领域编排门面（v0.29.0 2b §2.1.1——internal 冻结签名；实现
/// <c>AuthCenterOAuthAuthorizeService</c> 同时实现 WP-C 冻结端口 <see cref="IAuthorizationCodeIssuer"/>）。</summary>
internal interface IAuthCenterOAuthAuthorizeService : IDomainService
{
    /// <summary>GET /authorize 领域编排（v0.29.0 2b §2.2）。</summary>
    Task<OAuthEndpointResult> AuthorizeAsync(
        OAuthAuthorizeHttpRequest request, string? remoteIp, CancellationToken ct = default);
}

/// <summary>OIDC 授权端点错误码（框架 <c>OAuthErrorCodes</c> 无这些值；不改框架）。</summary>
internal static class OidcAuthorizeErrorCodes
{
    /// <summary><c>prompt=none</c> 且无会话/会话超龄。</summary>
    public const string LoginRequired = "login_required";

    /// <summary><c>acr_values</c> 未满足（<c>prompt=none</c>）。</summary>
    public const string UnmetAuthenticationRequirements = "unmet_authentication_requirements";

    // 保留（v1 不产出，见 v0.29.0 §2.3）：ConsentRequired = "consent_required"；InteractionRequired = "interaction_required"
}
