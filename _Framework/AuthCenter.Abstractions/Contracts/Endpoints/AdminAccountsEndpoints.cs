using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.Permissions.Abstractions;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心管理端 API 契约切片（V0.21.0——账号/因素管理运维面）。
/// <para>安全边界：全部端点 `[RequirePermission(AuthCenterPermissionNames.Admin)]` + `ExposeGraphQL=false`
/// （最小暴露面）；Web 暴露开关 <c>TKWF:AuthCenter:Web:AdminAccountsEndpointsEnabled</c> 默认 **false**（opt-in）；
/// 领域门面 `IAuthAccountAdminService` 另做显式 IPermissionChecker fail-closed 双保险（Permissions 未装配时
/// `[RequirePermission]` 拦截缺位，门面为权威判定）。</para>
/// <para>响应 DTO 均为安全投影（AdminFactorViewDto 不含 SecretHash/Metadata）。</para>
/// </summary>
public interface IAdminAccountsEndpoint : IDomainService
{
    /// <summary>账号分页列表（按 Id 降序；keyword 对 UId 包含匹配；isEnabled 可空过滤；take 1..200）。</summary>
    [RequirePermission(AuthCenterPermissionNames.Admin)]
    [ApiExpose(RestRoute = "/admin/accounts", RestMethod = "GET", ExposeGraphQL = false)]
    Task<AdminAccountPageDto> ListAccountsAsync(
        int skip = 0, int take = 20, string? keyword = null, bool? isEnabled = null, CancellationToken ct = default);

    /// <summary>账号详情（账号 + 档案 + 派生认证强度 + 因素安全视图；不存在返回 null）。</summary>
    [RequirePermission(AuthCenterPermissionNames.Admin)]
    [ApiExpose(RestRoute = "/admin/accounts/{uid}", RestMethod = "GET", ExposeGraphQL = false)]
    Task<AdminAccountDetailDto?> GetAccountAsync(string uid, CancellationToken ct = default);

    /// <summary>删除账号（物理删除账号 + 因素 + 档案；先撤销全部令牌；登录尝试/黑名单等审计留痕保留）。</summary>
    [RequirePermission(AuthCenterPermissionNames.Admin)]
    [ApiExpose(RestRoute = "/admin/accounts/{uid}", RestMethod = "DELETE", ExposeGraphQL = false)]
    Task<bool> DeleteAccountAsync(string uid, CancellationToken ct = default);

    /// <summary>按 UserId 批量撤销全部令牌（黑名单落库 + 全部 refresh 撤销 + TokenVersion++；返回新写入黑名单条数）。</summary>
    [RequirePermission(AuthCenterPermissionNames.Admin)]
    [ApiExpose(RestRoute = "/admin/accounts/{uid}/revoke-tokens", RestMethod = "POST", ExposeGraphQL = false)]
    Task<int> RevokeTokensAsync(string uid, AdminRevokeTokensRequest request, CancellationToken ct = default);

    /// <summary>账号认证因素列表（安全投影，无 SecretHash/Metadata）。</summary>
    [RequirePermission(AuthCenterPermissionNames.Admin)]
    [ApiExpose(RestRoute = "/admin/accounts/{uid}/factors", RestMethod = "GET", ExposeGraphQL = false)]
    Task<IReadOnlyList<AdminFactorViewDto>> ListFactorsAsync(string uid, CancellationToken ct = default);

    /// <summary>解绑账号认证因素（委托 IAuthFactorService.UnbindAsync——最后因素守卫/TokenVersion++ 单源保留）。</summary>
    [RequirePermission(AuthCenterPermissionNames.Admin)]
    [ApiExpose(RestRoute = "/admin/accounts/{uid}/factors/{factorId}", RestMethod = "DELETE", ExposeGraphQL = false)]
    Task<bool> UnbindFactorAsync(string uid, long factorId, CancellationToken ct = default);
}
