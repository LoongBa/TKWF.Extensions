using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Transactions;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// 标准协议面存储 SPI 适配器单测（v0.28.0 §4.3/§4.4/§4.5/§7.1）：授权码 / refresh token / 会话三适配器。
/// <para>生产路径：真实 FreeSqlEntityDAC + 真实 SG1 DataService（经 <c>User.Use&lt;...DataService&gt;()</c>）。
/// 并发/UoW 用例用 <b>SQLite 文件库 + 真实 FreeSqlTransactionManager</b>（方案 §4.4 定稿；每个并行任务独立
/// ServiceCollection/UoWManager/并发守卫 = 独立请求作用域，共享同一 SQLite 文件）。</para>
/// </summary>
public class OAuthStoresAdapterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset WholeSecond(DateTimeOffset value)
        => new(value.UtcDateTime.Ticks - value.UtcDateTime.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

    // ── 授权码（§4.3） ──────────────────────────────────────────────────────

    private static AuthorizationCodeRecord NewCode(
        string hash = "hash-1",
        string clientId = "client-1",
        string subject = "u-1",
        DateTimeOffset? expiresAt = null,
        IReadOnlyCollection<string>? amr = null)
        => new(
            CodeHash: hash,
            ClientId: clientId,
            Subject: subject,
            RedirectUri: "https://app.example.com/callback",
            Scope: "openid profile",
            Nonce: "nonce-1",
            CodeChallenge: "challenge-1",
            CodeChallengeMethod: "S256",
            SessionId: "sid-1",
            AuthTime: new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero),
            Amr: amr ?? new[] { "pwd", "mfa" },
            Acr: "acr-1",
            IssuedAt: new DateTimeOffset(2026, 12, 30, 8, 0, 1, TimeSpan.Zero),
            ExpiresAt: expiresAt ?? DateTimeOffset.UtcNow.AddMinutes(2));

    [Fact]
    public async Task AuthorizationCode_FindAsync_IsPureRead_DoesNotConsume()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthAuthorizationCodeStoreAdapter(user);

        await store.StoreAsync(NewCode("hash-find"), Ct);

        var first = await store.FindAsync("hash-find", Ct);
        var second = await store.FindAsync("hash-find", Ct);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal("u-1", second!.Subject);
        Assert.Equal("client-1", second.ClientId);
        Assert.Equal("https://app.example.com/callback", second.RedirectUri);
        Assert.Equal("S256", second.CodeChallengeMethod);
        Assert.Equal(new[] { "pwd", "mfa" }, second.Amr);
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero), second.AuthTime);

        // 纯读预检：库中 ConsumedAt 仍为 null（不烧码）
        var row = await user.Use<OAuthAuthorizationCodeEntityDataService>().GetByCodeHashAsync("hash-find", Ct);
        Assert.NotNull(row);
        Assert.Null(row!.ConsumedAt);
    }

    [Fact]
    public async Task AuthorizationCode_TryConsume_SucceedsOnce_ThenAlreadyConsumed()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthAuthorizationCodeStoreAdapter(user);
        await store.StoreAsync(NewCode("hash-c1"), Ct);

        var consumption = await store.TryConsumeAsync("hash-c1", Ct);

        Assert.True(consumption.Consumed);
        Assert.Equal(AuthorizationCodeConsumeFailure.None, consumption.Failure);
        Assert.NotNull(consumption.Record);
        Assert.Equal("hash-c1", consumption.Record!.CodeHash);
        Assert.Equal("u-1", consumption.Record.Subject);
        Assert.Equal("nonce-1", consumption.Record.Nonce);
        Assert.Equal("acr-1", consumption.Record.Acr);
        Assert.Equal(new[] { "pwd", "mfa" }, consumption.Record.Amr);

        var row = await user.Use<OAuthAuthorizationCodeEntityDataService>().GetByCodeHashAsync("hash-c1", Ct);
        Assert.NotNull(row!.ConsumedAt);
        Assert.Equal("[\"pwd\",\"mfa\"]", row.Amr);

        var again = await store.TryConsumeAsync("hash-c1", Ct);
        Assert.False(again.Consumed);
        Assert.Null(again.Record);
        Assert.Equal(AuthorizationCodeConsumeFailure.AlreadyConsumed, again.Failure);
    }

    [Fact]
    public async Task AuthorizationCode_TryConsume_Expired_ReturnsExpired_AndDoesNotBurnCode()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthAuthorizationCodeStoreAdapter(user);
        await store.StoreAsync(NewCode("hash-exp", expiresAt: DateTimeOffset.UtcNow.AddSeconds(-10)), Ct);

        var result = await store.TryConsumeAsync("hash-exp", Ct);

        Assert.False(result.Consumed);
        Assert.Null(result.Record);
        Assert.Equal(AuthorizationCodeConsumeFailure.Expired, result.Failure);

        // 过期不烧码：未 CAS、未写库、ConsumedAt 仍为 null
        var row = await user.Use<OAuthAuthorizationCodeEntityDataService>().GetByCodeHashAsync("hash-exp", Ct);
        Assert.Null(row!.ConsumedAt);
    }

    [Fact]
    public async Task AuthorizationCode_TryConsume_Unknown_ReturnsNotFound()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthAuthorizationCodeStoreAdapter(user);

        var result = await store.TryConsumeAsync("hash-missing", Ct);

        Assert.False(result.Consumed);
        Assert.Null(result.Record);
        Assert.Equal(AuthorizationCodeConsumeFailure.NotFound, result.Failure);
    }

    [Fact]
    public async Task AuthorizationCode_Store_DuplicateHash_FailsLoud()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthAuthorizationCodeStoreAdapter(user);
        await store.StoreAsync(NewCode("hash-dup"), Ct);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.StoreAsync(NewCode("hash-dup"), Ct));

        Assert.Contains("hash-dup", ex.Message);
    }

    [Fact]
    public async Task AuthorizationCode_Amr_EmptyStoredAsEmptyJsonArray_InvalidJsonFailsLoud()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthAuthorizationCodeStoreAdapter(user);
        var ds = user.Use<OAuthAuthorizationCodeEntityDataService>();

        await store.StoreAsync(NewCode("hash-noamr", amr: Array.Empty<string>()), Ct);
        var row = await ds.GetByCodeHashAsync("hash-noamr", Ct);
        Assert.Equal("[]", row!.Amr);
        var found = await store.FindAsync("hash-noamr", Ct);
        Assert.NotNull(found);
        Assert.Empty(found!.Amr);

        // 库中非法 JSON → 反序列化 fail-loud（不当空数组吞）
        await ds.CreateAsync(new OAuthAuthorizationCodeEntity
        {
            CodeHash = "hash-badamr",
            ClientId = "client-1",
            Subject = "u-1",
            RedirectUri = "https://app.example.com/callback",
            AuthTime = DateTime.UtcNow,
            IssuedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddMinutes(2),
            Amr = "not-json",
        }, Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.FindAsync("hash-badamr", Ct));
    }

    [Fact]
    public async Task AuthorizationCode_RevokeBySubject_MarksOnlyMatchingUnconsumedRows()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthAuthorizationCodeStoreAdapter(user);
        var ds = user.Use<OAuthAuthorizationCodeEntityDataService>();

        await store.StoreAsync(NewCode("h-a1", subject: "u-a", clientId: "c-1"), Ct);
        await store.StoreAsync(NewCode("h-a2", subject: "u-a", clientId: "c-1"), Ct);
        await store.StoreAsync(NewCode("h-a3", subject: "u-a", clientId: "c-2"), Ct);
        await store.StoreAsync(NewCode("h-a4", subject: "u-b", clientId: "c-1"), Ct);
        await store.StoreAsync(NewCode("h-a5", subject: "u-a", clientId: "c-1"), Ct);
        Assert.True((await store.TryConsumeAsync("h-a5", Ct)).Consumed);
        var consumedBefore = (await ds.GetByCodeHashAsync("h-a5", Ct))!.ConsumedAt;

        await store.RevokeBySubjectAsync("u-a", "c-1", Ct);

        // 匹配 (Subject, ClientId) 的未消费行被置 ConsumedAt（不物理删——保留审计痕迹）
        var a1 = await ds.GetByCodeHashAsync("h-a1", Ct);
        var a2 = await ds.GetByCodeHashAsync("h-a2", Ct);
        Assert.NotNull(a1);
        Assert.NotNull(a1!.ConsumedAt);
        Assert.NotNull(a2!.ConsumedAt);
        // 其它 client / 其它 subject 不受影响
        Assert.Null((await ds.GetByCodeHashAsync("h-a3", Ct))!.ConsumedAt);
        Assert.Null((await ds.GetByCodeHashAsync("h-a4", Ct))!.ConsumedAt);
        // 已消费行时间戳不被覆盖
        Assert.Equal(consumedBefore, (await ds.GetByCodeHashAsync("h-a5", Ct))!.ConsumedAt);
    }

    [Fact]
    public async Task AuthorizationCode_ConcurrentConsume_ExactlyOneSucceeds()
    {
        var fsql = OAuthStoreTestHost.CreateFileFreeSql(out var dbPath);
        try
        {
            var seeding = OAuthStoreTestHost.CreateStub(fsql);
            await new OAuthAuthorizationCodeStoreAdapter(seeding).StoreAsync(NewCode("hash-race"), Ct);

            var tasks = Enumerable.Range(0, 20)
                .Select(_ => Task.Run(async () =>
                {
                    // 每条并行分支独立作用域（独立 ServiceCollection / UoWManager / 并发守卫）
                    var user = OAuthStoreTestHost.CreateStub(fsql);
                    return await new OAuthAuthorizationCodeStoreAdapter(user).TryConsumeAsync("hash-race", Ct);
                }))
                .ToArray();

            var results = await Task.WhenAll(tasks);

            Assert.Equal(1, results.Count(r => r.Consumed));
            Assert.All(results.Where(r => !r.Consumed),
                r => Assert.Equal(AuthorizationCodeConsumeFailure.AlreadyConsumed, r.Failure));
            var row = await seeding.Use<OAuthAuthorizationCodeEntityDataService>().GetByCodeHashAsync("hash-race", Ct);
            Assert.NotNull(row!.ConsumedAt);
        }
        finally
        {
            fsql.Dispose();
            OAuthStoreTestHost.TryDeleteDbFiles(dbPath);
        }
    }

    // ── refresh token（§4.4） ───────────────────────────────────────────────

    private static RefreshTokenRecord NewRefresh(
        string hash,
        string familyId = "fam-1",
        string clientId = "client-1",
        string subject = "u-1",
        DateTimeOffset? expiresAt = null,
        DateTimeOffset? consumedAt = null,
        string? replacedByHash = null,
        DateTimeOffset? revokedAt = null,
        RefreshTokenRevokedReason? revokedReason = null,
        DateTimeOffset? familyExpiresAt = null)
        => new(
            TokenHash: hash,
            FamilyId: familyId,
            ClientId: clientId,
            Subject: subject,
            Scope: "openid profile",
            SessionId: "sid-1",
            IssuedAt: new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero),
            ExpiresAt: expiresAt ?? DateTimeOffset.UtcNow.AddDays(14),
            ConsumedAt: consumedAt,
            ReplacedByHash: replacedByHash,
            RevokedAt: revokedAt,
            RevokedReason: revokedReason,
            FamilyExpiresAt: familyExpiresAt);

    [Fact]
    public async Task RefreshToken_StoreAndFind_RoundTrip_IncludingFamilyExpiresAt()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthRefreshTokenStoreAdapter(user);
        var familyExpiresAt = new DateTimeOffset(2035, 1, 2, 3, 4, 5, TimeSpan.Zero);

        await store.StoreAsync(NewRefresh("rt-1", familyId: "fam-1", familyExpiresAt: familyExpiresAt), Ct);
        await store.StoreAsync(NewRefresh("rt-nullfam", familyId: "fam-2", familyExpiresAt: null), Ct);

        var found = await store.FindAsync("rt-1", Ct);
        Assert.NotNull(found);
        Assert.Equal("fam-1", found!.FamilyId);
        Assert.Equal("u-1", found.Subject);
        Assert.Equal("client-1", found.ClientId);
        Assert.Equal("sid-1", found.SessionId);
        Assert.Equal(familyExpiresAt, found.FamilyExpiresAt);
        Assert.Null(found.ConsumedAt);
        Assert.Null(found.RevokedAt);
        Assert.Null(found.RevokedReason);

        // FamilyExpiresAt 为 null 仍保留 null（由内核按 IssuedAt + 策略兜底）
        var nullFam = await store.FindAsync("rt-nullfam", Ct);
        Assert.NotNull(nullFam);
        Assert.Null(nullFam!.FamilyExpiresAt);

        // RevokedReason 名称↔枚举往返
        await store.StoreAsync(NewRefresh("rt-rev", familyId: "fam-3", revokedAt: DateTimeOffset.UtcNow, revokedReason: RefreshTokenRevokedReason.SubjectDisabled), Ct);
        var revoked = await store.FindAsync("rt-rev", Ct);
        Assert.Equal(RefreshTokenRevokedReason.SubjectDisabled, revoked!.RevokedReason);
        var row = await user.Use<OAuthRefreshTokenEntityDataService>().GetByTokenHashAsync("rt-rev", Ct);
        Assert.Equal("SubjectDisabled", row!.RevokedReason);
    }

    [Fact]
    public async Task RefreshToken_Find_UnknownRevokedReasonName_FailsLoud()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthRefreshTokenStoreAdapter(user);
        var now = DateTime.UtcNow;
        await user.Use<OAuthRefreshTokenEntityDataService>().CreateAsync(new OAuthRefreshTokenEntity
        {
            TokenHash = "rt-badreason",
            FamilyId = "fam-bad",
            ClientId = "client-1",
            Subject = "u-1",
            IssuedAt = now,
            ExpiresAt = now.AddDays(14),
            RevokedAt = now,
            RevokedReason = "NotAReason",
        }, Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.FindAsync("rt-badreason", Ct));
    }

    [Fact]
    public async Task RefreshToken_TryRotate_WithoutTransactionManager_FailsClosed()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql, withTransactionManager: false);
        var store = new OAuthRefreshTokenStoreAdapter(user);
        await store.StoreAsync(NewRefresh("rt-noitm"), Ct);

        var ex = await Assert.ThrowsAsync<ServiceNotConfiguredException>(() => store.TryRotateAsync(
            NewRefresh("rt-noitm") with { ConsumedAt = DateTimeOffset.UtcNow, ReplacedByHash = "rt-noitm-new" },
            NewRefresh("rt-noitm-new"),
            Ct));

        Assert.Equal("ITransactionManager", ex.ServiceName);
        // fail-closed：旧行未被消费（无降级顺序执行分支）
        Assert.Null((await store.FindAsync("rt-noitm", Ct))!.ConsumedAt);
    }

    [Fact]
    public async Task RefreshToken_TryRotate_Success_ConsumesOld_AndInsertsReplacementSameFamily()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql, withTransactionManager: true);
        var store = new OAuthRefreshTokenStoreAdapter(user);
        var familyExpiresAt = new DateTimeOffset(2035, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var old = NewRefresh("rt-old", familyId: "fam-r", familyExpiresAt: familyExpiresAt);
        await store.StoreAsync(old, Ct);
        var consumedAt = DateTimeOffset.UtcNow;
        var replacement = NewRefresh("rt-new", familyId: "fam-r", familyExpiresAt: familyExpiresAt);

        var outcome = await store.TryRotateAsync(
            old with { ConsumedAt = consumedAt, ReplacedByHash = "rt-new" }, replacement, Ct);

        Assert.True(outcome.Succeeded);
        Assert.Equal(RefreshTokenRotationConflict.None, outcome.Conflict);
        Assert.NotNull(outcome.Replacement);
        Assert.Equal("rt-new", outcome.Replacement!.TokenHash);

        var oldRow = await user.Use<OAuthRefreshTokenEntityDataService>().GetByTokenHashAsync("rt-old", Ct);
        Assert.NotNull(oldRow!.ConsumedAt);
        Assert.Equal("rt-new", oldRow.ReplacedByHash);

        var newRecord = await store.FindAsync("rt-new", Ct);
        Assert.NotNull(newRecord);
        Assert.Equal("fam-r", newRecord!.FamilyId);
        Assert.Equal(familyExpiresAt, newRecord.FamilyExpiresAt);
        Assert.Null(newRecord.ConsumedAt);
    }

    [Fact]
    public async Task RefreshToken_TryRotate_InsertFailure_RollsBackWholeUow_OldRowCanRotateAgain()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql, withTransactionManager: true);
        var store = new OAuthRefreshTokenStoreAdapter(user);
        var old = NewRefresh("rt-rb-old", familyId: "fam-rb");
        await store.StoreAsync(old, Ct);
        // 注入插入失败：预先占用 replacement 的 TokenHash（唯一索引冲突）
        await store.StoreAsync(NewRefresh("rt-rb-taken", familyId: "fam-other"), Ct);

        await Assert.ThrowsAnyAsync<Exception>(() => store.TryRotateAsync(
            old with { ConsumedAt = DateTimeOffset.UtcNow, ReplacedByHash = "rt-rb-taken" },
            NewRefresh("rt-rb-taken", familyId: "fam-rb"),
            Ct));

        // 整 UoW 回滚：旧行 ConsumedAt/ReplacedByHash 不留痕（无补偿逻辑、无半成功）
        var afterFailure = await store.FindAsync("rt-rb-old", Ct);
        Assert.NotNull(afterFailure);
        Assert.Null(afterFailure!.ConsumedAt);
        Assert.Null(afterFailure.ReplacedByHash);

        // 旧行可再次轮换
        var retry = await store.TryRotateAsync(
            old with { ConsumedAt = DateTimeOffset.UtcNow, ReplacedByHash = "rt-rb-next" },
            NewRefresh("rt-rb-next", familyId: "fam-rb"),
            Ct);
        Assert.True(retry.Succeeded);
        Assert.Equal("rt-rb-next", (await store.FindAsync("rt-rb-old", Ct))!.ReplacedByHash);
    }

    [Fact]
    public async Task RefreshToken_TryRotate_ConflictClassification_NotFound_RevokedPriority_AlreadyConsumed_Expired()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql, withTransactionManager: true);
        var store = new OAuthRefreshTokenStoreAdapter(user);
        var past = DateTimeOffset.UtcNow.AddDays(-1);

        // NotFound
        var notFound = await store.TryRotateAsync(
            NewRefresh("rt-none") with { ConsumedAt = DateTimeOffset.UtcNow, ReplacedByHash = "rt-x-none" },
            NewRefresh("rt-x-none"),
            Ct);
        Assert.False(notFound.Succeeded);
        Assert.Null(notFound.Replacement);
        Assert.Equal(RefreshTokenRotationConflict.NotFound, notFound.Conflict);

        // Expired（未吊销、未消费、已过期）
        await store.StoreAsync(NewRefresh("rt-exp", familyId: "fam-exp", expiresAt: past), Ct);
        var expired = await store.TryRotateAsync(
            NewRefresh("rt-exp") with { ConsumedAt = DateTimeOffset.UtcNow, ReplacedByHash = "rt-x-exp" },
            NewRefresh("rt-x-exp", familyId: "fam-exp"),
            Ct);
        Assert.Equal(RefreshTokenRotationConflict.Expired, expired.Conflict);

        // Revoked 优先于 Expired（已吊销且已过期 → Revoked）
        await store.StoreAsync(NewRefresh("rt-rev-exp", familyId: "fam-revexp", expiresAt: past,
            revokedAt: DateTimeOffset.UtcNow.AddDays(-2), revokedReason: RefreshTokenRevokedReason.RevokedByClient), Ct);
        var revoked = await store.TryRotateAsync(
            NewRefresh("rt-rev-exp") with { ConsumedAt = DateTimeOffset.UtcNow, ReplacedByHash = "rt-x-revexp" },
            NewRefresh("rt-x-revexp", familyId: "fam-revexp"),
            Ct);
        Assert.Equal(RefreshTokenRotationConflict.Revoked, revoked.Conflict);

        // AlreadyConsumed（已消费、未吊销、未过期）
        await store.StoreAsync(NewRefresh("rt-consumed", familyId: "fam-consumed",
            consumedAt: DateTimeOffset.UtcNow.AddMinutes(-1), replacedByHash: "rt-prev"), Ct);
        var consumed = await store.TryRotateAsync(
            NewRefresh("rt-consumed") with { ConsumedAt = DateTimeOffset.UtcNow, ReplacedByHash = "rt-x-consumed" },
            NewRefresh("rt-x-consumed", familyId: "fam-consumed"),
            Ct);
        Assert.Equal(RefreshTokenRotationConflict.AlreadyConsumed, consumed.Conflict);

        // 冲突分支均未写入 replacement（已回滚）
        Assert.Null(await store.FindAsync("rt-x-exp", Ct));
        Assert.Null(await store.FindAsync("rt-x-revexp", Ct));
        Assert.Null(await store.FindAsync("rt-x-consumed", Ct));
    }

    [Fact]
    public async Task RefreshToken_TryRotate_Concurrent20_ExactlyOneSucceeds_Other19AlreadyConsumed()
    {
        var fsql = OAuthStoreTestHost.CreateFileFreeSql(out var dbPath);
        try
        {
            var seeding = OAuthStoreTestHost.CreateStub(fsql, withTransactionManager: true);
            var familyExpiresAt = new DateTimeOffset(2035, 1, 2, 3, 4, 5, TimeSpan.Zero);
            await new OAuthRefreshTokenStoreAdapter(seeding).StoreAsync(
                NewRefresh("rt-race", familyId: "fam-race", familyExpiresAt: familyExpiresAt), Ct);

            var tasks = Enumerable.Range(0, 20)
                .Select(i => Task.Run(async () =>
                {
                    // 每条并行分支独立作用域（独立 ServiceCollection / UoWManager / 事务 / 并发守卫）
                    var user = OAuthStoreTestHost.CreateStub(fsql, withTransactionManager: true);
                    var store = new OAuthRefreshTokenStoreAdapter(user);
                    return await store.TryRotateAsync(
                        NewRefresh("rt-race", familyId: "fam-race", familyExpiresAt: familyExpiresAt)
                            with { ConsumedAt = DateTimeOffset.UtcNow, ReplacedByHash = $"rt-race-new-{i}" },
                        NewRefresh($"rt-race-new-{i}", familyId: "fam-race", familyExpiresAt: familyExpiresAt),
                        Ct);
                }))
                .ToArray();

            var outcomes = await Task.WhenAll(tasks);

            Assert.Equal(1, outcomes.Count(o => o.Succeeded));
            Assert.All(outcomes.Where(o => !o.Succeeded),
                o => Assert.Equal(RefreshTokenRotationConflict.AlreadyConsumed, o.Conflict));

            var ds = seeding.Use<OAuthRefreshTokenEntityDataService>();
            var oldRow = await ds.GetByTokenHashAsync("rt-race", Ct);
            Assert.NotNull(oldRow!.ConsumedAt);
            var familyRows = await ds.EntitySelectAsync(r => r.FamilyId == "fam-race", 0, 100, null, Ct);
            Assert.Equal(2, familyRows.Count);   // 旧行 + 恰 1 条 replacement（未胜者无写入）
        }
        finally
        {
            fsql.Dispose();
            OAuthStoreTestHost.TryDeleteDbFiles(dbPath);
        }
    }

    [Fact]
    public async Task RefreshToken_RevokeFamily_Idempotent_RevokesAllGenerations()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthRefreshTokenStoreAdapter(user);
        await store.StoreAsync(NewRefresh("rt-gen1", familyId: "fam-x"), Ct);
        await store.StoreAsync(NewRefresh("rt-gen2", familyId: "fam-x"), Ct);
        await store.StoreAsync(NewRefresh("rt-otherfam", familyId: "fam-y"), Ct);

        await store.RevokeFamilyAsync("fam-x", RefreshTokenRevokedReason.RevokedByClient, Ct);
        var firstGen1 = await store.FindAsync("rt-gen1", Ct);
        Assert.NotNull(firstGen1!.RevokedAt);
        Assert.Equal(RefreshTokenRevokedReason.RevokedByClient, firstGen1.RevokedReason);

        // 幂等：第二次（不同 reason）不改写已吊销行（RevokedAt != null 被条件排除）
        await store.RevokeFamilyAsync("fam-x", RefreshTokenRevokedReason.ReuseDetected, Ct);

        var gen1 = await store.FindAsync("rt-gen1", Ct);
        var gen2 = await store.FindAsync("rt-gen2", Ct);
        Assert.Equal(RefreshTokenRevokedReason.RevokedByClient, gen1!.RevokedReason);
        Assert.Equal(RefreshTokenRevokedReason.RevokedByClient, gen2!.RevokedReason);
        Assert.Equal(firstGen1.RevokedAt, gen1.RevokedAt);
        Assert.Equal(firstGen1.RevokedAt, gen2.RevokedAt);   // 同族多代同刻吊销
        Assert.Null((await store.FindAsync("rt-otherfam", Ct))!.RevokedAt);

        // 落库为枚举名
        var row = await user.Use<OAuthRefreshTokenEntityDataService>().GetByTokenHashAsync("rt-gen1", Ct);
        Assert.Equal("RevokedByClient", row!.RevokedReason);
    }

    [Fact]
    public async Task RefreshToken_RevokeBySubject_ReasonNames_SubjectDisabled_And_SessionTerminated()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthRefreshTokenStoreAdapter(user);
        var ds = user.Use<OAuthRefreshTokenEntityDataService>();

        await store.StoreAsync(NewRefresh("rt-sd-1", familyId: "fam-sd", subject: "u-sd", clientId: "c-1"), Ct);
        await store.StoreAsync(NewRefresh("rt-sd-2", familyId: "fam-sd2", subject: "u-sd", clientId: "c-2"), Ct);
        await store.StoreAsync(NewRefresh("rt-sd-other", familyId: "fam-other", subject: "u-other", clientId: "c-1"), Ct);

        // 领域联动带 reason 重载（账号停用/冻结 → SubjectDisabled）
        await store.RevokeBySubjectAsync("u-sd", null, RefreshTokenRevokedReason.SubjectDisabled, Ct);
        Assert.Equal("SubjectDisabled", (await ds.GetByTokenHashAsync("rt-sd-1", Ct))!.RevokedReason);
        Assert.Equal("SubjectDisabled", (await ds.GetByTokenHashAsync("rt-sd-2", Ct))!.RevokedReason);
        Assert.Null((await ds.GetByTokenHashAsync("rt-sd-other", Ct))!.RevokedAt);

        // 框架 SPI 无 reason 重载 → 映射 SessionTerminated；clientId 限定生效
        await store.StoreAsync(NewRefresh("rt-st-1", familyId: "fam-st", subject: "u-st", clientId: "c-9"), Ct);
        await store.StoreAsync(NewRefresh("rt-st-2", familyId: "fam-st", subject: "u-st", clientId: "c-8"), Ct);
        IRefreshTokenStore spi = store;
        await spi.RevokeBySubjectAsync("u-st", "c-9", Ct);
        Assert.Equal("SessionTerminated", (await ds.GetByTokenHashAsync("rt-st-1", Ct))!.RevokedReason);
        Assert.Null((await ds.GetByTokenHashAsync("rt-st-2", Ct))!.RevokedAt);

        // clientId=null → 该 subject 全部
        await spi.RevokeBySubjectAsync("u-st", null, Ct);
        Assert.Equal("SessionTerminated", (await ds.GetByTokenHashAsync("rt-st-2", Ct))!.RevokedReason);
    }

    // ── 会话存储 + 空闲 TTL（§4.5） ────────────────────────────────────────

    private static OidcSession NewSession(string sessionId, string subject = "u-1", DateTimeOffset? lastSeen = null)
    {
        var seen = lastSeen ?? WholeSecond(DateTimeOffset.UtcNow);
        return new OidcSession(
            SessionId: sessionId,
            Subject: subject,
            AuthTime: new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero),
            Amr: new[] { "pwd" },
            Acr: "acr-1",
            LastSeenUtc: seen);
    }

    [Fact]
    public async Task SessionStore_Save_Inserts_WritesExpiresAt_ThenUpdatesInPlace()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var options = Options.Create(new AuthCenterOptions
        {
            OAuth = new OAuthProtocolOptions { SessionIdleTimeoutMinutes = 60 },
        });
        var store = new OAuthSessionStoreAdapter(user, options);
        var ds = user.Use<OAuthSessionEntityDataService>();

        await store.SaveAsync(NewSession("sid-1"), Ct);

        var row = await ds.GetBySessionIdAsync("sid-1", Ct);
        Assert.NotNull(row);
        Assert.Equal("[\"pwd\"]", row!.Amr);
        Assert.Equal("acr-1", row.Acr);
        var now = DateTime.UtcNow;
        Assert.InRange(row.ExpiresAt, now.AddMinutes(58), now.AddMinutes(62));

        var found = await store.FindAsync("sid-1", Ct);
        Assert.NotNull(found);
        Assert.Equal("u-1", found!.Subject);
        Assert.Equal("acr-1", found.Acr);
        Assert.Equal(new[] { "pwd" }, found.Amr);

        // 再次 Save：按 SessionId 更新（不产生新行）
        await store.SaveAsync(NewSession("sid-1", subject: "u-1"), Ct);
        var rows = await ds.EntitySelectAsync(r => r.SessionId == "sid-1", 0, 10, null, Ct);
        Assert.Single(rows);
        Assert.Equal(row.Id, rows[0].Id);
        Assert.Equal(row.CreateTime, rows[0].CreateTime);
        Assert.True(rows[0].ExpiresAt >= row.ExpiresAt);
    }

    [Fact]
    public async Task SessionStore_Save_EmptyAmr_StoredAsEmptyJsonArray()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthSessionStoreAdapter(user);
        var ds = user.Use<OAuthSessionEntityDataService>();

        await store.SaveAsync(NewSession("sid-noamr") with { Amr = Array.Empty<string>() }, Ct);

        var row = await ds.GetBySessionIdAsync("sid-noamr", Ct);
        Assert.Equal("[]", row!.Amr);
        Assert.Empty((await store.FindAsync("sid-noamr", Ct))!.Amr);
    }

    [Fact]
    public async Task SessionStore_Touch_ExtendsExpiryByLastSeen_AndDoesNotReviveExpiredSession()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var options = Options.Create(new AuthCenterOptions
        {
            OAuth = new OAuthProtocolOptions { SessionIdleTimeoutMinutes = 30 },
        });
        var store = new OAuthSessionStoreAdapter(user, options);
        var ds = user.Use<OAuthSessionEntityDataService>();

        // 有效会话：Touch 顺延 LastSeenUtc + ExpiresAt=lastSeenUtc+timeout + UpdateTime
        await store.SaveAsync(NewSession("sid-touch"), Ct);
        var lastSeen = WholeSecond(DateTimeOffset.UtcNow.AddMinutes(5));
        await store.TouchAsync("sid-touch", lastSeen, Ct);

        var touched = await ds.GetBySessionIdAsync("sid-touch", Ct);
        Assert.Equal(lastSeen.UtcDateTime, touched!.LastSeenUtc);
        Assert.Equal(lastSeen.AddMinutes(30).UtcDateTime, touched.ExpiresAt);

        // 已过期会话（ExpiresAt <= lastSeenUtc）→ Touch 受影响 0，不复活
        var now = DateTime.UtcNow;
        await ds.CreateAsync(new OAuthSessionEntity
        {
            SessionId = "sid-expired",
            Subject = "u-1",
            AuthTime = now.AddHours(-3),
            Amr = "[]",
            LastSeenUtc = now.AddHours(-2),
            ExpiresAt = now.AddMinutes(-10),
            CreateTime = now.AddHours(-2),
            UpdateTime = now.AddHours(-2),
        }, Ct);
        var expiredBefore = (await ds.GetBySessionIdAsync("sid-expired", Ct))!.ExpiresAt;

        await store.TouchAsync("sid-expired", WholeSecond(DateTimeOffset.UtcNow), Ct);

        var expiredAfter = await ds.GetBySessionIdAsync("sid-expired", Ct);
        Assert.NotNull(expiredAfter);   // Touch 不删除、不顺延
        Assert.Equal(expiredBefore, expiredAfter!.ExpiresAt);
        // 过期会话经 FindAsync 视为无效（并懒删该行）
        Assert.Null(await store.FindAsync("sid-expired", Ct));
    }

    [Fact]
    public async Task SessionStore_FindAsync_Expired_ReturnsNull_AndLazilyDeletesRow()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthSessionStoreAdapter(user);
        var ds = user.Use<OAuthSessionEntityDataService>();
        var now = DateTime.UtcNow;
        await ds.CreateAsync(new OAuthSessionEntity
        {
            SessionId = "sid-old",
            Subject = "u-1",
            AuthTime = now.AddHours(-3),
            Amr = "[]",
            LastSeenUtc = now.AddHours(-2),
            ExpiresAt = now.AddMinutes(-1),
            CreateTime = now.AddHours(-2),
            UpdateTime = now.AddHours(-2),
        }, Ct);

        var found = await store.FindAsync("sid-old", Ct);

        Assert.Null(found);
        Assert.Null(await ds.GetBySessionIdAsync("sid-old", Ct));   // best-effort 懒删
    }

    [Fact]
    public async Task SessionStore_Delete_And_DeleteBySubject_RemoveRows()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var store = new OAuthSessionStoreAdapter(user);
        var ds = user.Use<OAuthSessionEntityDataService>();

        await store.SaveAsync(NewSession("sid-d1", subject: "u-d"), Ct);
        await store.SaveAsync(NewSession("sid-d2", subject: "u-d"), Ct);
        await store.SaveAsync(NewSession("sid-d3", subject: "u-keep"), Ct);

        await store.DeleteAsync("sid-d1", Ct);
        Assert.Null(await ds.GetBySessionIdAsync("sid-d1", Ct));
        Assert.NotNull(await ds.GetBySessionIdAsync("sid-d2", Ct));

        await store.DeleteBySubjectAsync("u-d", Ct);
        Assert.Null(await ds.GetBySessionIdAsync("sid-d2", Ct));
        Assert.NotNull(await ds.GetBySessionIdAsync("sid-d3", Ct));
    }

    [Fact]
    public async Task SessionStore_Save_Concurrent_SameSessionId_KeepsSingleRow()
    {
        var fsql = OAuthStoreTestHost.CreateFileFreeSql(out var dbPath);
        try
        {
            var tasks = Enumerable.Range(0, 2)
                .Select(_ => Task.Run(async () =>
                {
                    var user = OAuthStoreTestHost.CreateStub(fsql);
                    await new OAuthSessionStoreAdapter(user).SaveAsync(NewSession("sid-race"), Ct);
                }))
                .ToArray();

            await Task.WhenAll(tasks);

            var check = OAuthStoreTestHost.CreateStub(fsql);
            var rows = await check.Use<OAuthSessionEntityDataService>()
                .EntitySelectAsync(r => r.SessionId == "sid-race", 0, 10, null, Ct);
            Assert.Single(rows);   // SessionId 唯一索引兜底 + 冲突后重读更新一次
        }
        finally
        {
            fsql.Dispose();
            OAuthStoreTestHost.TryDeleteDbFiles(dbPath);
        }
    }
}

/// <summary>
/// OAuth 存储适配器测试宿主（v0.28.0 T1 自建 helper——不改 AuthenticationTestHost，因 4 张新表不在其 13 实体注册内）：
/// SQLite（内存/文件）+ 6 实体建表（4 新表 + 黑名单 + 账号）+ 真实 FreeSqlEntityDAC（经 <c>IEntityDAC&lt;T&gt;</c> DI）+
/// 可选真实 <see cref="FreeSqlTransactionManager"/>（与 DAC 共享同一 <see cref="UnitOfWorkManager"/> 单例，C-1）。
/// </summary>
internal static class OAuthStoreTestHost
{
    private static readonly Type[] OAuthEntityTypes =
    [
        typeof(OAuthAuthorizationCodeEntity),
        typeof(OAuthRefreshTokenEntity),
        typeof(OAuthSessionEntity),
        typeof(OAuthClientEntity),
    ];

    /// <summary>建表（4 新表 + 黑名单 + 账号；SQLite 方言）。</summary>
    public static void SyncSchema(IFreeSql fsql)
    {
        fsql.CodeFirst.SyncStructure<OAuthAuthorizationCodeEntity>();
        fsql.CodeFirst.SyncStructure<OAuthRefreshTokenEntity>();
        fsql.CodeFirst.SyncStructure<OAuthSessionEntity>();
        fsql.CodeFirst.SyncStructure<OAuthClientEntity>();
        fsql.CodeFirst.SyncStructure<AuthTokenBlacklistEntity>();
        fsql.CodeFirst.SyncStructure<AuthAccountEntity>();
    }

    /// <summary>SQLite 内存库（经框架 TestFreeSqlFactory 规范化——独立临时库）。</summary>
    public static IFreeSql CreateInMemoryFreeSql()
    {
        var fsql = TestFreeSqlFactory.CreateSqlite("Data Source=:memory:", isDevelopment: true);
        SyncSchema(fsql);
        return fsql;
    }

    /// <summary>SQLite 文件库（并发/UoW 用例：多连接共享同一库文件）。</summary>
    public static IFreeSql CreateFileFreeSql(out string dbPath)
    {
        dbPath = Path.Combine(Path.GetTempPath(), "tkwf-oauth-" + Guid.NewGuid().ToString("N") + ".db");
        var fsql = TestFreeSqlFactory.CreateSqlite($"Data Source={dbPath}", isDevelopment: true);
        SyncSchema(fsql);
        return fsql;
    }

    /// <summary>删除 SQLite 文件（含 -wal/-shm 侧车；失败忽略）。</summary>
    public static void TryDeleteDbFiles(string dbPath)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var path = dbPath + suffix;
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // best-effort 清理临时文件
            }
        }
    }

    /// <summary>构建测试域用户桩（独立 ServiceCollection——每次调用 = 独立 DI 作用域）。</summary>
    /// <param name="fsql">共享的 FreeSql 实例（文件库并发用例多分支共享）。</param>
    /// <param name="includeAccountDac">是否注册 <see cref="AuthAccountEntity"/> DAC（旧私有 token 防线用例可设 false：误查账号即解析失败暴露缺陷）。</param>
    /// <param name="withTransactionManager">是否注册真实 <see cref="FreeSqlTransactionManager"/>（与 DAC 共享同一 UoWManager 单例）。</param>
    /// <param name="register">附加注册回调。</param>
    public static StubDomainUser CreateStub(
        IFreeSql fsql,
        bool includeAccountDac = true,
        bool withTransactionManager = false,
        Action<IServiceCollection, StubDomainUser>? register = null)
    {
        var user = new StubDomainUser();
        var services = new ServiceCollection();
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        foreach (var entityType in OAuthEntityTypes)
            RegisterDac(services, entityType);
        RegisterDac(services, typeof(AuthTokenBlacklistEntity));
        if (includeAccountDac)
            RegisterDac(services, typeof(AuthAccountEntity));
        if (withTransactionManager)
        {
            services.AddSingleton<ITransactionManager>(sp => new FreeSqlTransactionManager(
                sp.GetRequiredService<UnitOfWorkManager>(),
                sp.GetRequiredService<DomainScopeConcurrencyGuard>()));
        }
        register?.Invoke(services, user);
        user.ServiceProvider = services.BuildServiceProvider();
        return user;
    }

    private static void RegisterDac(IServiceCollection services, Type entityType)
    {
        var dacType = typeof(IEntityDAC<>).MakeGenericType(entityType);
        var implType = typeof(FreeSqlEntityDAC<>).MakeGenericType(entityType);
        services.AddSingleton(dacType, implType);
    }
}
