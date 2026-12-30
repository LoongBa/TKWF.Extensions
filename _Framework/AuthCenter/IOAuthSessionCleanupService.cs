using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// OAuth 会话过期清理服务契约（v0.28.0 §4.5——对齐 <see cref="ITokenBlacklistCleanupService"/> 先例）：
/// 按 <c>ExpiresAt &lt;= UtcNow</c> 分批物理删除 <c>TKWF_OAuthSession</c> 过期行（空闲 TTL 滑动过期点列）。
/// <para>可手工调用（<c>User.Use&lt;IOAuthSessionCleanupService&gt;().CleanupExpiredAsync()</c>）或由
/// <see cref="OAuthSessionCleanupJob"/> 经 <c>IRecurringBackgroundJobManager</c> 周期调度（领域节
/// <c>TKWF:AuthCenter:OAuth:Cleanup</c>）。</para>
/// </summary>
public interface IOAuthSessionCleanupService : IDomainService
{
    /// <summary>清理过期会话行（分批物理删除循环至多 <paramref name="maxRounds"/> 轮，防长事务；幂等）。</summary>
    /// <param name="batchSize">每批删除条数（默认 500；&lt;1 抛 <see cref="System.ArgumentOutOfRangeException"/>）。</param>
    /// <param name="maxRounds">最多轮数（默认 100；&lt;1 抛 <see cref="System.ArgumentOutOfRangeException"/>）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>删除总行数（0 = 无过期行；达到 maxRounds 仍未清空则剩余留待下次/后续轮次）。</returns>
    Task<int> CleanupExpiredAsync(int batchSize = 500, int maxRounds = 100, CancellationToken ct = default);
}
