using System;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Utility.OAuthServer.Spi;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// Token 状态检查 / 撤销适配器单测（v0.28.0 §4.6/§7.1）：<see cref="OAuthTokenStateAdapter"/>。
/// <para>覆盖：旧私有 token 隔离防线（<c>sub="user:..."</c> 或 <c>ClientId</c> 空 → <c>not_found</c> 且不查账号）、
/// 黑名单命中/行过期/未命中、账号缺失/禁用（<c>subject_disabled</c> 原因串）、<c>sid</c> 会话缺失/过期 → <c>session_terminated</c>、
/// refresh 查询 → <c>not_found</c>、TokenVersion 不比较（诚实限制断言）、<c>RevokeAsync</c> 幂等且 <c>UserId == ""</c>。</para>
/// </summary>
public class OAuthTokenStateAdapterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TokenInspectionQuery Query(
        string? jti = "jti-1",
        string? tokenHash = null,
        string? clientId = "client-1",
        string? subject = "u-1",
        string? sessionId = null,
        string? tokenVersion = null,
        bool isRefreshToken = false)
        => new(jti, tokenHash, clientId, subject, sessionId, tokenVersion, isRefreshToken);

    private static async Task SeedAccountAsync(StubDomainUser user, string uid, bool isEnabled = true, int tokenVersion = 0)
        => await user.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity
        {
            UId = uid,
            IsEnabled = isEnabled,
            TokenVersion = tokenVersion,
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, Ct);

    private static async Task SeedSessionAsync(StubDomainUser user, string sessionId, DateTime expiresAtUtc)
        => await user.Use<OAuthSessionEntityDataService>().CreateAsync(new OAuthSessionEntity
        {
            SessionId = sessionId,
            Subject = "u-1",
            AuthTime = DateTime.UtcNow.AddHours(-1),
            Amr = "[]",
            LastSeenUtc = DateTime.UtcNow.AddMinutes(-5),
            ExpiresAt = expiresAtUtc,
            CreateTime = DateTime.UtcNow.AddHours(-1),
            UpdateTime = DateTime.UtcNow.AddMinutes(-5),
        }, Ct);

    private static async Task SeedBlacklistRowAsync(StubDomainUser user, string jti, DateTime expiresAtUtc)
        => await user.Use<AuthTokenBlacklistEntityDataService>().CreateAsync(new AuthTokenBlacklistEntity
        {
            Jti = jti,
            UserId = "",
            ExpiresAt = expiresAtUtc,
            RevokedAt = DateTime.UtcNow,
            Reason = "revoked",
        }, Ct);

    // ── 旧私有 token 隔离防线（P0-1） ────────────────────────────────────────

    [Fact]
    public async Task InspectAsync_LegacyPrivateToken_UserPrefixSubject_ReturnsNotFound_WithoutQueryingAccount()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        // 刻意不注册 AuthAccountEntity DAC：若防线未生效而查询账号 → 解析 DAC 失败（异常暴露缺陷）
        var user = OAuthStoreTestHost.CreateStub(fsql, includeAccountDac: false);
        var inspector = new OAuthTokenStateAdapter(user);

        var result = await inspector.InspectAsync(Query(jti: "jti-legacy", subject: "user:u-1", clientId: "client-1"), Ct);

        Assert.False(result.Active);
        Assert.Equal(new[] { TokenInactiveReasons.NotFound }, result.InactiveReasons);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task InspectAsync_MissingClientId_ReturnsNotFound_WithoutQueryingAccount(string? clientId)
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql, includeAccountDac: false);
        var inspector = new OAuthTokenStateAdapter(user);

        var result = await inspector.InspectAsync(Query(jti: "jti-noclient", subject: "u-1", clientId: clientId), Ct);

        Assert.False(result.Active);
        Assert.Equal(new[] { TokenInactiveReasons.NotFound }, result.InactiveReasons);
    }

    // ── 黑名单 ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task InspectAsync_BlacklistHit_ReturnsBlacklisted()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        await SeedAccountAsync(user, "u-1");
        await SeedBlacklistRowAsync(user, "jti-revoked", DateTime.UtcNow.AddHours(1));

        var result = await new OAuthTokenStateAdapter(user).InspectAsync(Query(jti: "jti-revoked"), Ct);

        Assert.False(result.Active);
        Assert.Equal(new[] { TokenInactiveReasons.Blacklisted }, result.InactiveReasons);
    }

    [Fact]
    public async Task InspectAsync_BlacklistRowExpired_ReturnsExpired()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        await SeedAccountAsync(user, "u-1");
        await SeedBlacklistRowAsync(user, "jti-expired-row", DateTime.UtcNow.AddMinutes(-5));

        var result = await new OAuthTokenStateAdapter(user).InspectAsync(Query(jti: "jti-expired-row"), Ct);

        Assert.False(result.Active);
        Assert.Equal(new[] { TokenInactiveReasons.Expired }, result.InactiveReasons);
    }

    // ── 账号 ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task InspectAsync_AccountMissing_ReturnsNotFound()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);

        var result = await new OAuthTokenStateAdapter(user).InspectAsync(Query(subject: "u-missing"), Ct);

        Assert.False(result.Active);
        Assert.Equal(new[] { TokenInactiveReasons.NotFound }, result.InactiveReasons);
    }

    [Fact]
    public async Task InspectAsync_AccountDisabled_ReturnsSubjectDisabledReason()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        await SeedAccountAsync(user, "u-disabled", isEnabled: false);

        var result = await new OAuthTokenStateAdapter(user).InspectAsync(Query(subject: "u-disabled"), Ct);

        Assert.False(result.Active);
        Assert.Equal(new[] { OAuthTokenStateAdapter.SubjectDisabledReason }, result.InactiveReasons);
        Assert.Equal(new[] { "subject_disabled" }, result.InactiveReasons);
    }

    // ── 会话 sid ────────────────────────────────────────────────────────────

    [Fact]
    public async Task InspectAsync_SessionMissing_ReturnsSessionTerminated()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        await SeedAccountAsync(user, "u-1");

        var result = await new OAuthTokenStateAdapter(user).InspectAsync(Query(sessionId: "sid-missing"), Ct);

        Assert.False(result.Active);
        Assert.Equal(new[] { TokenInactiveReasons.SessionTerminated }, result.InactiveReasons);
    }

    [Fact]
    public async Task InspectAsync_SessionExpired_ReturnsSessionTerminated()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        await SeedAccountAsync(user, "u-1");
        await SeedSessionAsync(user, "sid-expired", DateTime.UtcNow.AddMinutes(-1));

        var result = await new OAuthTokenStateAdapter(user).InspectAsync(Query(sessionId: "sid-expired"), Ct);

        Assert.False(result.Active);
        Assert.Equal(new[] { TokenInactiveReasons.SessionTerminated }, result.InactiveReasons);
    }

    [Fact]
    public async Task InspectAsync_SessionAlive_ReturnsActive()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        await SeedAccountAsync(user, "u-1");
        await SeedSessionAsync(user, "sid-alive", DateTime.UtcNow.AddMinutes(30));

        var result = await new OAuthTokenStateAdapter(user).InspectAsync(Query(sessionId: "sid-alive"), Ct);

        Assert.True(result.Active);
        Assert.Empty(result.InactiveReasons);
    }

    // ── refresh 查询 / 诚实限制 / 正常 active ───────────────────────────────

    [Fact]
    public async Task InspectAsync_RefreshTokenQuery_ReturnsNotFound()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        await SeedAccountAsync(user, "u-1");

        var result = await new OAuthTokenStateAdapter(user).InspectAsync(
            Query(tokenHash: "refresh-hash", isRefreshToken: true), Ct);

        Assert.False(result.Active);
        Assert.Equal(new[] { TokenInactiveReasons.NotFound }, result.InactiveReasons);
    }

    [Fact]
    public async Task InspectAsync_TokenVersion_IsNotCompared_HonestLimitation()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        await SeedAccountAsync(user, "u-1", tokenVersion: 0);

        // 内核 Access JWT 不含 tokenVersion claim；即便调用方传入不同 TokenVersion 也不作为失效维度（不假绿宣称）
        var result = await new OAuthTokenStateAdapter(user).InspectAsync(Query(tokenVersion: "999"), Ct);

        Assert.True(result.Active);
        Assert.Empty(result.InactiveReasons);
    }

    [Fact]
    public async Task InspectAsync_ValidAccessToken_ReturnsActive_EmptyReasons()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        await SeedAccountAsync(user, "u-1");

        var result = await new OAuthTokenStateAdapter(user).InspectAsync(Query(jti: "jti-ok"), Ct);

        Assert.True(result.Active);
        Assert.Empty(result.InactiveReasons);
    }

    // ── RevokeAsync ─────────────────────────────────────────────────────────

    [Fact]
    public async Task RevokeAsync_WritesBlacklistRow_WithEmptyUserId_AndIsIdempotent()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var inspector = new OAuthTokenStateAdapter(user);
        var expiresAt = new DateTimeOffset(DateTime.UtcNow.AddMinutes(30).Ticks
            - DateTime.UtcNow.AddMinutes(30).Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

        await inspector.RevokeAsync("jti-new", expiresAt, "revoked_by_test", Ct);
        // 重复撤销（不同 reason）→ 唯一索引冲突幂等吞并，不抛、不产生第二行、不改写首次行
        await inspector.RevokeAsync("jti-new", expiresAt, "second_call_ignored", Ct);

        var ds = user.Use<AuthTokenBlacklistEntityDataService>();
        var row = await ds.GetByJtiAsync("jti-new", Ct);
        Assert.NotNull(row);
        Assert.Equal("", row!.UserId);                    // P1-4：SPI 无 subject 参数 → UserId 固定空串
        Assert.Equal("revoked_by_test", row.Reason);
        Assert.Equal(expiresAt.UtcDateTime, row.ExpiresAt);
        Assert.True(row.RevokedAt > DateTime.UtcNow.AddMinutes(-1));

        var rows = await ds.EntitySelectAsync(b => b.Jti == "jti-new", 0, 10, null, Ct);
        Assert.Single(rows);

        // 撤销后 InspectAsync 立即判定 blacklisted
        var inspection = await inspector.InspectAsync(Query(jti: "jti-new"), Ct);
        Assert.False(inspection.Active);
        Assert.Equal(new[] { TokenInactiveReasons.Blacklisted }, inspection.InactiveReasons);
    }

    [Fact]
    public async Task RevokeAsync_WithoutReason_DefaultsToRevoked()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var inspector = new OAuthTokenStateAdapter(user);

        await inspector.RevokeAsync("jti-noreason", DateTimeOffset.UtcNow.AddHours(1), reason: null, Ct);

        var row = await user.Use<AuthTokenBlacklistEntityDataService>().GetByJtiAsync("jti-noreason", Ct);
        Assert.NotNull(row);
        Assert.Equal("", row!.UserId);
        Assert.Equal("revoked", row.Reason);
    }

    [Fact]
    public async Task RevokeAsync_BlankJti_IsNoOp()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);

        await new OAuthTokenStateAdapter(user).RevokeAsync("   ", DateTimeOffset.UtcNow.AddHours(1), null, Ct);

        var rows = await user.Use<AuthTokenBlacklistEntityDataService>().EntitySelectAsync(null, 0, 10, null, Ct);
        Assert.Empty(rows);
    }
}
