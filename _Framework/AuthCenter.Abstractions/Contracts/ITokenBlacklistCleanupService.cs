using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 令牌黑名单过期清理服务契约（V0.21.0）——按 <c>ExpiresAt &lt;= UtcNow</c> 分批物理删除过期黑名单行
/// （黑名单条目 TTL = token 自然过期时间；过期即不再影响验签）。
/// <para>可手工调用（<c>User.Use&lt;ITokenBlacklistCleanupService&gt;().CleanupExpiredAsync()</c>）或由
/// <c>AuthTokenBlacklistCleanupJob</c> 经 <c>IRecurringBackgroundJobManager</c> 周期调度（Options：<c>TKWF:AuthCenter:BlacklistCleanup</c>）。</para>
/// </summary>
public interface ITokenBlacklistCleanupService : IDomainService
{
    /// <summary>清理过期黑名单行（分批删除循环至多 <paramref name="maxRounds"/> 轮，防长事务）。</summary>
    /// <param name="batchSize">每批删除条数（默认 500；&lt;1 抛 ArgumentException）。</param>
    /// <param name="maxRounds">最多轮数（默认 100；&lt;1 抛 ArgumentException）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>删除总行数（0 = 无过期行；达到 maxRounds 仍未清空则剩余留待下次/后续轮次）。</returns>
    Task<int> CleanupExpiredAsync(int batchSize = 500, int maxRounds = 100, CancellationToken ct = default);
}
