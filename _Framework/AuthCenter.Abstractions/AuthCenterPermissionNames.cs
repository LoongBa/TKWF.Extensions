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

    /// <summary>认证中心账号迁移导出权限（v0.27.0 WP-D——导出<b>不含</b>口令哈希的账号迁移包；
    /// <c>IAccountMigrationService.ExportAsync</c> 显式 fail-closed 判定单源）。</summary>
    public const string MigrationExport = "AuthCenter.Migration.Export";

    /// <summary>认证中心账号迁移凭据导出权限（v0.27.0 WP-D——允许 <c>includePasswordHashes=true</c>，独立更高权限键；
    /// 未授予时即便有 <see cref="MigrationExport"/> 也不得导出可恢复口令哈希）。</summary>
    public const string MigrationExportCredentials = "AuthCenter.Migration.ExportCredentials";

    /// <summary>认证中心账号迁移导入权限（v0.27.0 WP-D——导入包预览与导入；
    /// <c>IAccountMigrationService.PreviewImportAsync</c>/<c>ImportAsync</c> 显式 fail-closed 判定单源）。</summary>
    public const string MigrationImport = "AuthCenter.Migration.Import";
}
