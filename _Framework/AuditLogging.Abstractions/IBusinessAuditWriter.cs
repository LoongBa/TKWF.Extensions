using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuditLogging
{
    /// <summary>
    /// 业务事实审计写入门面（领域服务门面——<c>: IDomainService</c>，继承 <c>DomainServiceBase</c>）。
    /// <para><b>注册</b>：<c>AddConstructibleService&lt;IBusinessAuditWriter, BusinessAuditWriter&gt;()</c>（接口可构造守卫工厂 + 实现类 throw-factory；
    /// 仅 AuditLogging 扩展启用时注册）；内部 DataService 经 <c>User.Use&lt;BusinessAuditEntityDataService&gt;()</c> 懒加载。</para>
    /// <para><b>消费</b>：域帧 <c>User.Use&lt;IBusinessAuditWriter&gt;()</c>（域服务方法内懒加载）；系统帧
    /// <c>await using var sys = await host.BeginSystemScopeAsync(); sys.System.Use&lt;IBusinessAuditWriter&gt;()</c>。
    /// 可选消费方判定是否装配请用 <see cref="IBusinessAuditWriterAvailability"/>（普通 DI 投影，避免探测守卫工厂）；禁直接 DI 解析本接口。</para>
    /// <para>写失败语义：<see cref="SaveAsync"/>/<see cref="SaveBatchAsync"/> 按 <see cref="AuditFailurePolicyOptions.FailOpen"/> 决定吞/抛
    /// （缺省 <c>FailOpen=false</c> fail-closed：失败抛出并触发 <see cref="IAuditFailureHook"/>，不静默丢失）；<see cref="SaveStrictAsync"/> 恒抛出。</para>
    /// </summary>
    public interface IBusinessAuditWriter : IDomainService
    {
        /// <summary>追加写入一条业务审计事实。</summary>
        Task SaveAsync(BusinessAuditEntry entry, CancellationToken ct = default);

        /// <summary>批量追加写入。</summary>
        Task SaveBatchAsync(IReadOnlyList<BusinessAuditEntry> entries, CancellationToken ct = default);

        /// <summary>
        /// 严格追加写入——写失败<b>必定抛出</b>（不受 <c>FailOpen</c> 影响），用于特权删除、AuthCenter 口令写核等"留痕失败即中止"的场景。
        /// </summary>
        Task SaveStrictAsync(BusinessAuditEntry entry, CancellationToken ct = default);
    }
}
