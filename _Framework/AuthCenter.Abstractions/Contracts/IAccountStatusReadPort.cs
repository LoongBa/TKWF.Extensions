using System;
using System.Threading;
using System.Threading.Tasks;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 无 AOP 帧只读账号状态端口（AuthCenter v0.31.0 / Abstractions v0.9.0——EduPlatform A″ restorer 需求）。
/// <para><b>定位</b>：接线型只读端口（非 <c>IDomainService</c>，普通 DI 解析）——供 Web 身份恢复点（如框架
/// <c>BearerTokenAuthenticationMiddleware</c> restorer）在**无域作用域帧**（不可 <c>User.Use&lt;T&gt;()</c>）时
/// 以 fail-closed 方式一次性获取账号存在/启用/活跃冻结三态；不影响域内热路径（域内仍用 <c>IFreezeStateProvider</c> 帧内快照，
/// 两者共享同一活跃冻结谓词单源）。</para>
/// <para><b>语义</b>：纯只读（不写库、不递增 TokenVersion、不发令牌、无频控/审计）；<c>uid</c> 空白 fail-loud
/// （<see cref="ArgumentException"/>）；账号不存在 → <see cref="AccountStatus.Exists"/> false（冻结字段 false；
/// 与域内 <c>IFreezeStateProvider.IsFrozenAsync</c> 在孤儿冻结行场景有意不同——账号不存在即不可用，冻结字段无意义）；
/// 活跃冻结谓词与 <c>IFreezeService</c> 同源（<c>ReleasedAt == null &amp;&amp; (FreezeEnd == null || FreezeEnd &gt; now)</c>，与 scope 无关的任一原因命中）。
/// <b>非事务快照</b>：账号与冻结为两次独立只读查询，二者之间不保证事务一致——仅供认证只读判定（建议每请求一次调用），
/// 不得作为强一致写入门控。</para>
/// <para><b>消费</b>：<c>services.GetRequiredService&lt;IAccountStatusReadPort&gt;()</c>（扩展启用即注册；Scoped）。</para>
/// </summary>
public interface IAccountStatusReadPort
{
    /// <summary>读取账号只读状态快照（存在/启用/是否处于活跃冻结；非事务快照——详见接口注释）。</summary>
    Task<AccountStatus> GetStatusAsync(string uid, CancellationToken ct = default);
}

/// <summary>账号只读状态快照（<see cref="IAccountStatusReadPort"/> 返回值；不可变）。</summary>
/// <param name="Exists">账号行是否存在。</param>
/// <param name="IsEnabled">账号是否启用（不存在时为 false）。</param>
/// <param name="IsFrozen">是否处于任一原因活跃冻结（不存在时为 false）。</param>
public sealed record AccountStatus(bool Exists, bool IsEnabled, bool IsFrozen)
{
    /// <summary>可用于身份恢复的组合判定：存在且启用且未冻结（消费方不得另写组合谓词）。</summary>
    public bool IsActive => Exists && IsEnabled && !IsFrozen;
}
