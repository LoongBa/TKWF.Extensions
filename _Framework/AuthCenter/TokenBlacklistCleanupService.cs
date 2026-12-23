using System;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 令牌黑名单过期清理服务实现（V0.21.0——委托 <see cref="AuthTokenBlacklistEntityDataService"/>，红线合规）。
/// <para>分批物理删除（ExpiresAt &lt;= UtcNow）；至多 maxRounds 轮防长事务；参数非法 fail-fast 抛 ArgumentOutOfRangeException。</para>
/// </summary>
[DiContractIgnore]
internal sealed class TokenBlacklistCleanupService : DomainServiceBase, ITokenBlacklistCleanupService
{
    private AuthTokenBlacklistEntityDataService? _dataService;
    private AuthTokenBlacklistEntityDataService DataService => _dataService ??= User.Use<AuthTokenBlacklistEntityDataService>();

    public TokenBlacklistCleanupService(IDomainUser user) : base(user) { }

    /// <inheritdoc />
    public async Task<int> CleanupExpiredAsync(int batchSize = 500, int maxRounds = 100, CancellationToken ct = default)
    {
        if (batchSize < 1)
            throw new ArgumentOutOfRangeException(nameof(batchSize), batchSize, "batchSize 必须 >= 1");
        if (maxRounds < 1)
            throw new ArgumentOutOfRangeException(nameof(maxRounds), maxRounds, "maxRounds 必须 >= 1");

        var now = DateTime.UtcNow;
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
