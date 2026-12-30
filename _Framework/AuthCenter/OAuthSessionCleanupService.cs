using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// OAuth 会话过期清理服务实现（v0.28.0 §4.5——委托 <see cref="OAuthSessionEntityDataService"/>，红线合规；对齐
/// <see cref="TokenBlacklistCleanupService"/> 先例）。
/// <para>v0.26.0 WP-C §2.2：本作业同时清理登录交互两张新表的过期行——<see cref="AuthRequestEntity"/>
/// （<c>TKWF_AuthRequest</c>）与 <see cref="AuthLoginChallengeEntity"/>（<c>TKWF_AuthLoginChallenge</c>），
/// 同名周期作业 <see cref="OAuthSessionCleanupJob"/> 不新建 Job/不新增配置。</para>
/// <para>分批物理删除（<c>ExpiresAt &lt;= now</c>，<c>now</c> 取注入的 <see cref="TimeProvider"/>（默认
/// <see cref="TimeProvider.System"/>）——对齐 <see cref="OAuthSessionStoreAdapter"/> 同型，测试可注入假时钟锁定过期边界）；
/// 每表至多 maxRounds 轮防长事务；参数非法 fail-fast 抛
/// <see cref="ArgumentOutOfRangeException"/>。<c>[DiContractIgnore]</c>：运行时手写注册（<c>AddConstructibleService</c>）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class OAuthSessionCleanupService : DomainServiceBase, IOAuthSessionCleanupService
{
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<OAuthSessionCleanupService>? _logger;

    private OAuthSessionEntityDataService? _dataService;
    private OAuthSessionEntityDataService DataService => _dataService ??= User.Use<OAuthSessionEntityDataService>();

    private AuthRequestEntityDataService? _authRequests;
    private AuthRequestEntityDataService AuthRequests => _authRequests ??= User.Use<AuthRequestEntityDataService>();

    private AuthLoginChallengeEntityDataService? _challenges;
    private AuthLoginChallengeEntityDataService Challenges => _challenges ??= User.Use<AuthLoginChallengeEntityDataService>();

    public OAuthSessionCleanupService(
        IDomainUser user,
        TimeProvider? timeProvider = null,
        ILogger<OAuthSessionCleanupService>? logger = null) : base(user)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<int> CleanupExpiredAsync(int batchSize = 500, int maxRounds = 100, CancellationToken ct = default)
    {
        if (batchSize < 1)
            throw new ArgumentOutOfRangeException(nameof(batchSize), batchSize, "batchSize 必须 >= 1");
        if (maxRounds < 1)
            throw new ArgumentOutOfRangeException(nameof(maxRounds), maxRounds, "maxRounds 必须 >= 1");

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var total = 0;
        total += await CleanupSessionsAsync(now, batchSize, maxRounds, ct).ConfigureAwait(false);
        total += await CleanupAuthRequestsAsync(now, batchSize, maxRounds, ct).ConfigureAwait(false);
        total += await CleanupLoginChallengesAsync(now, batchSize, maxRounds, ct).ConfigureAwait(false);
        return total;
    }

    private async Task<int> CleanupSessionsAsync(DateTime now, int batchSize, int maxRounds, CancellationToken ct)
    {
        var total = 0;
        for (var round = 0; round < maxRounds; round++)
        {
            var ids = await DataService.GetExpiredIdsAsync(now, batchSize, ct).ConfigureAwait(false);
            if (ids.Count == 0) break;
            total += await DataService.EntityDeleteBatchAsync(ids, ct).ConfigureAwait(false);
            if (ids.Count < batchSize) break;
        }
        return total;
    }

    /// <summary>清理过期 <see cref="AuthRequestEntity"/>（<c>ExpiresAt &lt;= now</c>，分批物理删）。</summary>
    private async Task<int> CleanupAuthRequestsAsync(DateTime now, int batchSize, int maxRounds, CancellationToken ct)
    {
        AuthRequestEntityDataService dataService;
        try
        {
            dataService = AuthRequests;
        }
        catch (Exception ex) when (ex is InvalidOperationException)
        {
            // 装配守卫/DAC 缺失（如测试宿主只注册了部分实体）：告警跳过该表，不阻断其余清理
            _logger?.LogWarning(ex, "登录交互 AuthRequest 过期清理跳过：AuthRequestEntityDataService 不可解析（装配未注册该表）");
            return 0;
        }

        var total = 0;
        for (var round = 0; round < maxRounds; round++)
        {
            var rows = await dataService.EntitySelectAsync(
                r => r.ExpiresAt <= now, 0, batchSize, q => q.OrderBy(r => r.Id), ct).ConfigureAwait(false);
            if (rows.Count == 0) break;
            total += await dataService.EntityDeleteBatchAsync(rows.Select(r => r.Id), ct).ConfigureAwait(false);
            if (rows.Count < batchSize) break;
        }
        return total;
    }

    /// <summary>清理过期 <see cref="AuthLoginChallengeEntity"/>（<c>ExpiresAt &lt;= now</c>，分批物理删）。</summary>
    private async Task<int> CleanupLoginChallengesAsync(DateTime now, int batchSize, int maxRounds, CancellationToken ct)
    {
        AuthLoginChallengeEntityDataService dataService;
        try
        {
            dataService = Challenges;
        }
        catch (Exception ex) when (ex is InvalidOperationException)
        {
            _logger?.LogWarning(ex, "登录交互 AuthLoginChallenge 过期清理跳过：AuthLoginChallengeEntityDataService 不可解析（装配未注册该表）");
            return 0;
        }

        var total = 0;
        for (var round = 0; round < maxRounds; round++)
        {
            var rows = await dataService.EntitySelectAsync(
                r => r.ExpiresAt <= now, 0, batchSize, q => q.OrderBy(r => r.Id), ct).ConfigureAwait(false);
            if (rows.Count == 0) break;
            total += await dataService.EntityDeleteBatchAsync(rows.Select(r => r.Id), ct).ConfigureAwait(false);
            if (rows.Count < batchSize) break;
        }
        return total;
    }
}
