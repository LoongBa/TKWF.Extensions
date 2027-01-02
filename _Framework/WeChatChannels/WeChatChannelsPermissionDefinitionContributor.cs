using TKWF.Ext.Permissions.Abstractions;

namespace TKWF.Ext.WeChatChannels;

/// <summary>
/// 微信通道底座权限定义贡献者（V0.3.0）——声明 <c>WeChatChannels.Query</c> / <c>WeChatChannels.Manage</c>
/// （权限键单源归扩展；消费方不再重复声明，避免重复定义）。
/// <para>经 Permissions 扩展 SG1 接口判定收集（编译期 <c>ProjectMetaContext.Contributors[Permission]</c> +
/// <c>CreateContributorInstances</c>，零手动注册；对齐 AuditLogging/AuthCenter 贡献者先例）。</para>
/// </summary>
public sealed class WeChatChannelsPermissionDefinitionContributor : IPermissionDefinitionContributor
{
    /// <inheritdoc />
    public void Define(PermissionDefinitionContext context)
    {
        context.Add(new PermissionDefinition
        {
            Name = "WeChatChannels.Query",
            DisplayName = "查询微信通道配置",
            Group = "WeChatChannels",
        });
        context.Add(new PermissionDefinition
        {
            Name = "WeChatChannels.Manage",
            DisplayName = "管理微信通道配置",
            Group = "WeChatChannels",
        });
    }
}
