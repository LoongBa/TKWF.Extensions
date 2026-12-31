namespace TKWF.Ext.AuditLogging
{
    /// <summary>
    /// 业务审计写入器可用性标记（非领域服务投影——普通 DI 单例；仅当 AuditLogging 扩展启用并执行
    /// <c>ConfigureServices</c> 钩子时注册）。
    /// <para><b>用途</b>：可选消费方（如 AuthCenter AC-DIAG-009、SCIM/迁移可选审计）用
    /// <c>User.GetOptionalService&lt;IBusinessAuditWriterAvailability&gt;()</c> 判定是否已装配业务审计写入器，
    /// 避免直接探测守卫工厂接口 <see cref="IBusinessAuditWriter"/>（守卫工厂未注册/帧外解析均抛
    /// <see cref="TKW.Framework.Domain.DomainGuardException"/>，且构造期 DI 失败同类型化——catch 会误判为未装配）。
    /// 判定可用后再经 <c>User.Use&lt;IBusinessAuditWriter&gt;()</c> 解析（真实装配损坏错误原样传播，不吞）。</para>
    /// </summary>
    public interface IBusinessAuditWriterAvailability
    {
    }
}
