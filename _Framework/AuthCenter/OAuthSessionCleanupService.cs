using System;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// OAuth 会话过期清理服务实现（v0.28.0 §4.5——委托 <see cref="OAuthSessionEntityDataService"/>，红线合规；对齐
/// <see cref="TokenBlacklistCleanupService"/> 先例）。
/// <para>分批物理删除（<c>ExpiresAt &lt;= now</c>，<c>now</c> 取注入的 <see cref="TimeProvider"/>（默认
/// <see cref="TimeProvider.System"/>）——对齐 <see cref="OAuthSessionStoreAdapter"/> 同型，测试可注入假时钟锁定过期边界）；
/// 至多 maxRounds 轮防长事务；参数非法 fail-fast 抛
/// <see cref="ArgumentOutOfRangeException"/>。<c>[DiContractIgnore]</c>：运行时手写注册（<c>AddConstructibleService</c>）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class OAuthSessionCleanupService : DomainServiceBase, IOAuthSessionCleanupService
{
    private readonly TimeProvider _timeProvider;
    private OAuthSessionEntityDataService? _dataService;
    private OAuthSessionEntityDataService DataService => _dataService ??= User.Use<OAuthSessionEntityDataService>();

    public OAuthSessionCleanupService(IDomainUser user, TimeProvider? timeProvider = null) : base(user)
        => _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<int> CleanupExpiredAsync(int batchSize = 500, int maxRounds = 100, CancellationToken ct = default)
    {
        if (batchSize < 1)
            throw new ArgumentOutOfRangeException(nameof(batchSize), batchSize, "batchSize 必须 >= 1");
        if (maxRounds < 1)
            throw new ArgumentOutOfRangeException(nameof(maxRounds), maxRounds, "maxRounds 必须 >= 1");

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var total = 0;
        for (var round = 0; round < maxRounds; round++)
        {
            var ids = await DataService.GetExpiredIdsAsync(now, batchSize, ct);
            if (ids.Count == 0) break;
            total += await DataService.EntityDeleteBatchAsync(ids, ct);
            if (ids.Count < batchSize) break;
        }
        return total;
    }
}
