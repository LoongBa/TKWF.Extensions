using TKWF.Ext.Permissions.Abstractions;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// AuthCenter 权限定义贡献者（V0.21.0）——声明 manage 权限键 <c>AuthCenter.Admin</c>（管理端 API 与
/// <see cref="IAuthAccountAdminService"/> 共用单源 <see cref="AuthCenterPermissionNames.Admin"/>）。
/// <para>经 Permissions 扩展 SG1 编译期接口判定收集（ProjectMetaContext.Contributors[Permission] +
/// CreateContributorInstances，零手动注册）；未装配 Permissions 时管理门面显式 fail-closed 拒绝。</para>
/// </summary>
public sealed class AuthCenterPermissionDefinitionContributor : IPermissionDefinitionContributor
{
    /// <inheritdoc />
    public void Define(PermissionDefinitionContext context)
    {
        context.Add(new PermissionDefinition
        {
            Name = AuthCenterPermissionNames.Admin,
            DisplayName = "认证中心管理权限",
            Group = "AuthCenter",
            Description = "认证中心管理端 API（账号列表/详情/删除、令牌批量撤销、因素查看/解绑）",
        });

        context.Add(new PermissionDefinition
        {
            Name = AuthCenterPermissionNames.ClientsManage,
            DisplayName = "认证中心 OAuth 客户端管理权限",
            Group = "AuthCenter",
            Description = "认证中心 OAuth 客户端管理端 API（/admin/clients CRUD + secret 轮换，v0.28.0）",
        });

        context.Add(new PermissionDefinition
        {
            Name = AuthCenterPermissionNames.MigrationExport,
            DisplayName = "认证中心账号迁移导出权限",
            Group = "AuthCenter",
            Description = "导出不含口令哈希的账号迁移包（v0.27.0，默认不授予）",
        });

        context.Add(new PermissionDefinition
        {
            Name = AuthCenterPermissionNames.MigrationExportCredentials,
            DisplayName = "认证中心账号迁移凭据导出权限",
            Group = "AuthCenter",
            Description = "允许 includePasswordHashes=true 导出可恢复口令哈希的迁移包（独立更高权限键，v0.27.0，默认不授予）",
        });

        context.Add(new PermissionDefinition
        {
            Name = AuthCenterPermissionNames.MigrationImport,
            DisplayName = "认证中心账号迁移导入权限",
            Group = "AuthCenter",
            Description = "迁移包预检与导入（v0.27.0，默认不授予）",
        });
    }
}
