using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// OAuth 会话过期清理单测（v0.28.0 §4.5/§7.1）：<see cref="OAuthSessionCleanupService"/>（分批删除 / 轮数上限 / 参数非法 fail-fast）
/// + <see cref="OAuthSessionCleanupJob"/>（Enabled=false 不动作 / SystemActor 缺失 → Warning 跳过不抛 / 正常执行经
/// <c>User.Use&lt;IOAuthSessionCleanupService&gt;()</c> 清理）。
/// </summary>
public class OAuthSessionCleanupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IOptions<AuthCenterOptions> CreateOptions(bool enabled, int batchSize = 500, int maxRounds = 100)
        => Options.Create(new AuthCenterOptions
        {
            OAuth = new OAuthProtocolOptions
            {
                Cleanup = new OAuthSessionCleanupOptions
                {
                    Enabled = enabled,
                    BatchSize = batchSize,
                    MaxRounds = maxRounds,
                },
            },
        });

    private static async Task SeedSessionAsync(StubDomainUser user, string sessionId, DateTime lastSeenUtc, DateTime expiresAtUtc)
        => await user.Use<OAuthSessionEntityDataService>().CreateAsync(new OAuthSessionEntity
        {
            SessionId = sessionId,
            Subject = "u-1",
            AuthTime = lastSeenUtc,
            Amr = "[]",
            LastSeenUtc = lastSeenUtc,
            ExpiresAt = expiresAtUtc,
            CreateTime = lastSeenUtc,
            UpdateTime = lastSeenUtc,
        }, Ct);

    [Fact]
    public async Task CleanupExpiredAsync_DeletesOnlyExpiredSessions_AcrossBatches()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var ds = user.Use<OAuthSessionEntityDataService>();
        var now = DateTime.UtcNow;
        for (var i = 0; i < 3; i++)
            await SeedSessionAsync(user, $"sid-exp-{i}", now.AddHours(-2), now.AddMinutes(-1 - i));
        for (var i = 0; i < 2; i++)
            await SeedSessionAsync(user, $"sid-live-{i}", now, now.AddMinutes(30 + i));

        var service = new OAuthSessionCleanupService(user);
        var deleted = await service.CleanupExpiredAsync(batchSize: 2, maxRounds: 10, Ct);

        Assert.Equal(3, deleted);
        var remaining = await ds.EntitySelectAsync(null, 0, 100, null, Ct);
        Assert.Equal(2, remaining.Count);
        Assert.All(remaining, r => Assert.StartsWith("sid-live-", r.SessionId));
    }

    [Fact]
    public async Task CleanupExpiredAsync_RespectsMaxRounds()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var ds = user.Use<OAuthSessionEntityDataService>();
        var now = DateTime.UtcNow;
        for (var i = 0; i < 3; i++)
            await SeedSessionAsync(user, $"sid-exp-{i}", now.AddHours(-2), now.AddMinutes(-1 - i));

        var service = new OAuthSessionCleanupService(user);
        var deleted = await service.CleanupExpiredAsync(batchSize: 2, maxRounds: 1, Ct);

        Assert.Equal(2, deleted);   // 至多 1 轮 × 2 条
        var remaining = await ds.EntitySelectAsync(r => r.ExpiresAt <= now, 0, 100, null, Ct);
        Assert.Single(remaining);   // 剩余留待下次/后续轮次
    }

    [Fact]
    public async Task CleanupExpiredAsync_NoExpiredRows_ReturnsZero()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        await SeedSessionAsync(user, "sid-live", DateTime.UtcNow, DateTime.UtcNow.AddMinutes(30));

        var deleted = await new OAuthSessionCleanupService(user).CleanupExpiredAsync(10, 10, Ct);

        Assert.Equal(0, deleted);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(-1, 10)]
    [InlineData(10, 0)]
    [InlineData(10, -5)]
    public async Task CleanupExpiredAsync_InvalidArguments_FailFast(int batchSize, int maxRounds)
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var service = new OAuthSessionCleanupService(user);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.CleanupExpiredAsync(batchSize, maxRounds, Ct));
    }

    /// <summary>
    /// P2-7：过期边界（<c>ExpiresAt &lt;= now</c>）随注入的 <see cref="TimeProvider"/> 变化（非 <c>DateTime.UtcNow</c>）。
    /// 过期点设在 2000-01-01T00:10Z——相对真实系统时钟早已过期，相对注入时钟（基准 2000-01-01T00:00Z）尚未过期 → 删 0；
    /// 注入时钟推进到过期点（含等号边界）→ 删 1。
    /// </summary>
    [Fact]
    public async Task CleanupExpiredAsync_UsesInjectedTimeProviderForExpiryBoundary()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var baseTime = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await SeedSessionAsync(user, "sid-boundary", baseTime, baseTime.AddMinutes(10));
        var ds = user.Use<OAuthSessionEntityDataService>();

        var beforeExpiry = new OAuthSessionCleanupService(user, new FixedTimeProvider(new DateTimeOffset(baseTime)));
        Assert.Equal(0, await beforeExpiry.CleanupExpiredAsync(10, 10, Ct));
        Assert.NotNull(await ds.GetBySessionIdAsync("sid-boundary", Ct));

        var atExpiry = new OAuthSessionCleanupService(
            user, new FixedTimeProvider(new DateTimeOffset(baseTime.AddMinutes(10))));
        Assert.Equal(1, await atExpiry.CleanupExpiredAsync(10, 10, Ct));
        Assert.Null(await ds.GetBySessionIdAsync("sid-boundary", Ct));
    }

    [Fact]
    public async Task CleanupJob_Disabled_DoesNothing()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var now = DateTime.UtcNow;
        // Provider 一旦被调用即抛异常——Enabled=false 必须在取系统用户之前返回
        var user = OAuthStoreTestHost.CreateStub(fsql, register: (services, u) =>
        {
            services.AddSingleton<IOAuthSessionCleanupService>(new OAuthSessionCleanupService(u));
            services.AddSingleton<IAuthCenterSystemUserProvider>(
                new DelegateAuthCenterSystemUserProvider(() => throw new InvalidOperationException("Enabled=false 不应取系统用户")));
        });
        await SeedSessionAsync(user, "sid-exp-job0", now.AddHours(-2), now.AddMinutes(-1));

        var job = new OAuthSessionCleanupJob(user.ServiceProvider!, CreateOptions(enabled: false, batchSize: 10, maxRounds: 5),
            NullLogger<OAuthSessionCleanupJob>.Instance);
        await job.ExecuteAsync(null!, Ct);

        Assert.NotNull(await user.Use<OAuthSessionEntityDataService>().GetBySessionIdAsync("sid-exp-job0", Ct));
    }

    [Fact]
    public async Task CleanupJob_SystemUserProviderMissing_LogsWarning_AndSkipsWithoutThrowing()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var now = DateTime.UtcNow;
        // 不注册 IAuthCenterSystemUserProvider → GetSystemUser 解析失败 → Warning 跳过（不抛）
        var user = OAuthStoreTestHost.CreateStub(fsql, register: (services, u) =>
            services.AddSingleton<IOAuthSessionCleanupService>(new OAuthSessionCleanupService(u)));
        await SeedSessionAsync(user, "sid-exp-job1", now.AddHours(-2), now.AddMinutes(-1));

        var job = new OAuthSessionCleanupJob(user.ServiceProvider!, CreateOptions(enabled: true, batchSize: 10, maxRounds: 5),
            NullLogger<OAuthSessionCleanupJob>.Instance);
        await job.ExecuteAsync(null!, Ct);

        Assert.NotNull(await user.Use<OAuthSessionEntityDataService>().GetBySessionIdAsync("sid-exp-job1", Ct));
    }

    [Fact]
    public async Task CleanupJob_WithSystemUser_DeletesExpiredSessions()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var now = DateTime.UtcNow;
        var user = OAuthStoreTestHost.CreateStub(fsql, register: (services, u) =>
        {
            services.AddSingleton<IAuthCenterSystemUserProvider>(new DelegateAuthCenterSystemUserProvider(() => u));
            services.AddSingleton<IOAuthSessionCleanupService>(new OAuthSessionCleanupService(u));
        });
        await SeedSessionAsync(user, "sid-exp-job2", now.AddHours(-2), now.AddMinutes(-1));
        await SeedSessionAsync(user, "sid-live-job2", now, now.AddMinutes(30));

        var job = new OAuthSessionCleanupJob(user.ServiceProvider!, CreateOptions(enabled: true, batchSize: 10, maxRounds: 5),
            NullLogger<OAuthSessionCleanupJob>.Instance);
        await job.ExecuteAsync(null!, Ct);

        var ds = user.Use<OAuthSessionEntityDataService>();
        Assert.Null(await ds.GetBySessionIdAsync("sid-exp-job2", Ct));
        Assert.NotNull(await ds.GetBySessionIdAsync("sid-live-job2", Ct));
    }

    // ── helpers ──

    /// <summary>固定时刻 <see cref="TimeProvider"/>（注入清理服务验证过期边界随注入时钟变化；对齐 Sms 测试同型）。</summary>
    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
