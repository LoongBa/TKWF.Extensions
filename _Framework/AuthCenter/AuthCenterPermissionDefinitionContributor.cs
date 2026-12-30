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
    }
}
