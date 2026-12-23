using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心管理端领域门面（V0.21.0——账号/因素管理 + 令牌批量撤销）。
/// <para>所有方法首行显式权限判定 <c>AuthCenter.Admin</c>（经可选 <c>IPermissionChecker</c>；未启用 Permissions
/// 或未授予 → <c>DomainException FORBIDDEN</c> fail-closed——与 <c>[RequirePermission]</c> 属性形成双保险，
/// 门面显式判定为未装配 Permissions 场景的权威兜底）。</para>
/// <para>安全投影：返回 DTO 不含 SecretHash/Metadata；级联删除先撤销令牌，保留审计/黑名单/登录尝试留痕。</para>
/// </summary>
public interface IAuthAccountAdminService : IDomainService
{
    /// <summary>账号分页列表（skip &gt;= 0；take 1..200；keyword 对 UId 包含匹配；isEnabled 可空）。</summary>
    Task<AdminAccountPageDto> ListAccountsAsync(int skip = 0, int take = 20, string? keyword = null, bool? isEnabled = null, CancellationToken ct = default);

    /// <summary>账号详情（账号 + 档案 + 派生认证强度 + 因素安全视图；不存在返回 null）。</summary>
    Task<AdminAccountDetailDto?> GetAccountAsync(string uid, CancellationToken ct = default);

    /// <summary>删除账号（先撤销全部令牌 → 删因素 → 删档案 → 删账号；同一可选事务）。</summary>
    Task<bool> DeleteAccountAsync(string uid, CancellationToken ct = default);

    /// <summary>按 UserId 批量撤销全部令牌（委托 <see cref="ITokenService.RevokeAllForUserAsync"/>；返回新写黑名单条数）。</summary>
    Task<int> RevokeTokensAsync(string uid, string? reason = null, CancellationToken ct = default);

    /// <summary>账号认证因素列表（安全视图：不含 SecretHash/Metadata）。</summary>
    Task<IReadOnlyList<AdminFactorViewDto>> ListFactorsAsync(string uid, CancellationToken ct = default);

    /// <summary>解绑认证因素（委托 <see cref="IAuthFactorService.UnbindAsync"/>——最后因素守卫/TokenVersion++ 单源保留）。</summary>
    Task<bool> UnbindFactorAsync(string uid, long factorId, CancellationToken ct = default);
}
