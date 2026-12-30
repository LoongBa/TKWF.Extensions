using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthServer;

namespace TKWF.Ext.AuthCenter;

/// <summary><c>/token</c> HTTP 绑定入参（Web 薄层已提取表单字段；客户端认证由框架
/// <c>OAuthClientAuthenticator</c> 完成——v0.29.0 2b §3.1 内部契约）。</summary>
internal sealed record OAuthTokenHttpRequest(
    string? GrantType, string? Code, string? RedirectUri, string? CodeVerifier,
    string? RefreshToken, string? Scope);

/// <summary><c>/token</c> 领域编排门面（v0.29.0 2b §3.1——internal 冻结签名；实现 <c>AuthCenterOAuthTokenService</c>）。</summary>
internal interface IAuthCenterOAuthTokenService : IDomainService
{
    /// <summary>POST /token 领域编排（客户端认证 → 限流 → <c>TokenIssuer.IssueAsync</c> → 200 JSON / 标准错误映射）。</summary>
    Task<OAuthEndpointResult> TokenAsync(
        ClientAuthenticationRequest auth,
        OAuthTokenHttpRequest request,
        string? remoteIp,
        CancellationToken ct = default);
}
