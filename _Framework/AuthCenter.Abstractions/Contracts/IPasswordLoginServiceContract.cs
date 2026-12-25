using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Interception.Filters;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 密码登录契约基接口（V0.3.0 契约包提取；v0.20.0 Phase 3：REST 端点切片为 <c>IPasswordLoginEndpoint</c>，位于本契约包）。
/// <para>鉴权语义：先认证后断言；本契约不提供裸凭据校验原语（B2 安全约定）。</para>
/// <remarks>v0.20.0 Phase 3：REST 端点契约切片为 <c>IPasswordLoginEndpoint</c>；跨程序集门面契约须经 WebExtension <c>MapGenerated&lt;T&gt;(registrationAssembly)</c> 显式传入主包程序集（F3-1/ADR161）。</remarks>
/// </summary>
public interface IPasswordLoginServiceContract : IDomainService
{
    /// <summary>密码登录（凭据校验 → 查账号 → 签发令牌）——返回 TokenResponse；
    /// 前置频控命中抛 RateLimitedException（RATE_LIMITED + 真实 RetryAfterSeconds）。</summary>
    [AllowAnonymousFlag]
    Task<TokenResponse> LoginAsync(PasswordLoginRequest request, CancellationToken ct = default);
}
