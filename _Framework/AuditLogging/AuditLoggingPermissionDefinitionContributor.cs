using TKWF.Ext.Permissions.Abstractions;

namespace TKWF.Ext.AuditLogging
{
    /// <summary>
    /// 审计权限定义贡献者（V0.10.0）——声明 5 个敏感操作权限键（`QueryOwn` 为认证级、不设权限键）。
    /// <para>经 Permissions 扩展 SG1 编译期接口判定收集（`ProjectMetaContext.Contributors[Permission]` +
    /// `CreateContributorInstances`，零手动注册）；权限名常量单源 <see cref="AuditPermissionNames"/>。</para>
    /// </summary>
    public sealed class AuditLoggingPermissionDefinitionContributor : IPermissionDefinitionContributor
    {
        /// <inheritdoc />
        public void Define(PermissionDefinitionContext context)
        {
            context.Add(new PermissionDefinition
            {
                Name = AuditPermissionNames.QueryAll,
                DisplayName = "查询全量审计日志",
                Group = "AuditLogging",
                Description = "跨域/全量查询审计日志（REST/GraphQL 列表）",
            });
            context.Add(new PermissionDefinition
            {
                Name = AuditPermissionNames.Detail,
                DisplayName = "查看审计详情",
                Group = "AuditLogging",
                Description = "查看审计详情（含脱敏前参数/业务 Before/After/Attributes 受控字段）",
            });
            context.Add(new PermissionDefinition
            {
                Name = AuditPermissionNames.Export,
                DisplayName = "导出审计日志",
                Group = "AuditLogging",
                Description = "导出审计日志（CSV/JSONL）",
            });
            context.Add(new PermissionDefinition
            {
                Name = AuditPermissionNames.Delete,
                DisplayName = "特权删除审计记录",
                Group = "AuditLogging",
                Description = "不可变模式例外——带留痕的特权删除（默认未注册能力）",
            });
            context.Add(new PermissionDefinition
            {
                Name = AuditPermissionNames.Purge,
                DisplayName = "清理过期审计日志",
                Group = "AuditLogging",
                Description = "按保留天数清理过期审计日志",
            });
        }
    }
}
