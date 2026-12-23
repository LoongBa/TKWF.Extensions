namespace TKWF.Ext.AuditLogging
{
    /// <summary>
    /// 审计权限键常量（对齐 Permissions 扩展）。Permissions 未启用时由 <see cref="IAuditAccessPolicy"/> 默认策略兜底
    /// （默认拒绝；仅 <c>AllowWithoutPermissions=true</c> 显式放行）。
    /// <para>V0.10.0：`QueryOwn` 维持认证级（不按权限判定），故移除未使用的 `Query` 死键；其余 5 键由
    /// <c>AuditLoggingPermissionDefinitionContributor</c> 在 Permissions 侧声明（单源）。</para>
    /// </summary>
    public static class AuditPermissionNames
    {
        /// <summary>全量查询（跨域）。</summary>
        public const string QueryAll = "AuditLogging.QueryAll";

        /// <summary>读取详情（含敏感字段）。</summary>
        public const string Detail = "AuditLogging.Detail";

        /// <summary>导出。</summary>
        public const string Export = "AuditLogging.Export";

        /// <summary>特权删除。</summary>
        public const string Delete = "AuditLogging.Delete";

        /// <summary>保留期清理。</summary>
        public const string Purge = "AuditLogging.Purge";
    }
}
