namespace TKWF.Ext.AuditLogging
{
    /// <summary>
    /// <see cref="IBusinessAuditWriterAvailability"/> 默认实现——仅当 AuditLogging 扩展启用并执行
    /// <c>ConfigureServices</c> 钩子时注册（<c>TryAddSingleton</c>）；不承载任何行为。
    /// </summary>
    internal sealed class BusinessAuditWriterAvailability : IBusinessAuditWriterAvailability
    {
    }
}
