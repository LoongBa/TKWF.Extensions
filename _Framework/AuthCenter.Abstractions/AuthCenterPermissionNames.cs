namespace TKWF.Ext.AuthCenter;

/// <summary>
/// AuthCenter 权限键常量（V0.21.0——管理端 API 权限；`[RequirePermission]` 与门面显式校验共用同一单源）。
/// <para>接线前提：消费方启用 Permissions 扩展并授予 `AuthCenter.Admin`（或 `Permissions.Admin.All`）；
/// 未启用 Permissions 时管理门面显式校验 fail-closed 拒绝（`DomainException FORBIDDEN`）。</para>
/// </summary>
public static class AuthCenterPermissionNames
{
    /// <summary>认证中心管理权限（账号列表/详情/删除、令牌撤销、因素查看/解绑——高危运维面）。</summary>
    public const string Admin = "AuthCenter.Admin";

    /// <summary>认证中心 OAuth 客户端管理权限（v0.28.0——<c>/admin/clients</c> CRUD + secret 轮换；
    /// 与 <c>[RequirePermission]</c> 及 <c>IOAuthClientAdminService</c> 显式 fail-closed 判定共用单源）。</summary>
    public const string ClientsManage = "AuthCenter.Clients.Manage";
}
