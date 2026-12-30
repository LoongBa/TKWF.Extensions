using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.FreeSql;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter.Tests;

public class AuthRelationModelTests
{
    private static (StubDomainUser User, CapturingSecurityLogSink Store) CreateHost(
        SecurityLoggingOptions? securityLog = null, AuthCenterOptions? authOptions = null)
    {
        var store = new CapturingSecurityLogSink();
        var securityOptions = securityLog ?? new SecurityLoggingOptions();
        var options = authOptions ?? AuthenticationTestHost.CreateOptions();
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var protector = new FakeCredentialProtector();

        var user = AuthenticationTestHost.CreateStub(fsql, register: (services, u) =>
        {
            services.AddSingleton<ISecurityLogSink>(store);
            services.AddSingleton<IAuthFactorService>(
                new AuthFactorService(u, Options.Create(securityOptions), NullLogger<AuthFactorService>.Instance));
            services.AddSingleton<IFreezeService>(
                new FreezeService(u, Options.Create(securityOptions), NullLogger<FreezeService>.Instance));
            services.AddSingleton<IFreezeStateProvider>(new FreezeStateProvider(u));
            services.AddSingleton<IAuthAccountService>(new AuthAccountService(
                u, Options.Create(new DomainOptions()), Options.Create(options), protector));
            services.AddSingleton<IAccountCredentialService>(sp => new AccountCredentialService(
                u, Options.Create(new DomainOptions()), Options.Create(options), protector, sp,
                NullLogger<AccountCredentialService>.Instance));
            services.AddSingleton<ICredentialWriteCore>(sp => (ICredentialWriteCore)sp.GetRequiredService<IAccountCredentialService>());
        });

        return (user, store);
    }

    private static async Task SeedAccountAsync(StubDomainUser user, string uid)
        => await user.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = uid });

    [Fact]
    public async Task Freeze_MultipleReasons_PartialRelease_KeepsFrozenUntilLastReasonReleased()
    {
        var (user, _) = CreateHost();
        await SeedAccountAsync(user, "u-frz-multi");
        var freezes = user.Use<IFreezeService>();

        await freezes.FreezeAsync("u-frz-multi", "spam", null, null, ct: TestContext.Current.CancellationToken);
        await freezes.FreezeAsync("u-frz-multi", "chargeback", null, null, ct: TestContext.Current.CancellationToken);

        var both = await freezes.ListActiveFreezesAsync("u-frz-multi", ct: TestContext.Current.CancellationToken);
        Assert.Equal(2, both.Count);

        await freezes.ReleaseFreezeAsync("u-frz-multi", "spam", "admin-op", ct: TestContext.Current.CancellationToken);
        Assert.True(await freezes.IsFrozenAsync("u-frz-multi", ct: TestContext.Current.CancellationToken));
        var remaining = await freezes.ListActiveFreezesAsync("u-frz-multi", ct: TestContext.Current.CancellationToken);
        Assert.Single(remaining);
        Assert.Equal("chargeback", remaining[0].Reason);

        await freezes.ReleaseFreezeAsync("u-frz-multi", "chargeback", "admin-op", ct: TestContext.Current.CancellationToken);
        Assert.False(await freezes.IsFrozenAsync("u-frz-multi", ct: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Freeze_SameReason_IsIdempotent()
    {
        var (user, _) = CreateHost();
        await SeedAccountAsync(user, "u-frz-idem");
        var freezes = user.Use<IFreezeService>();

        await freezes.FreezeAsync("u-frz-idem", "manual", null, null, ct: TestContext.Current.CancellationToken);
        await freezes.FreezeAsync("u-frz-idem", "manual", null, null, ct: TestContext.Current.CancellationToken);

        var active = await freezes.ListActiveFreezesAsync("u-frz-idem", ct: TestContext.Current.CancellationToken);
        Assert.Single(active);
    }

    // AC-15（B 档）：并发冻结幂等——无唯一约束下"查重→插入"非原子（并发双请求 → 双活跃行）。
    // 插入后复核 CAS：最小 Id 为胜者，败者自删刚插行并幂等返回胜者行——终态恰好 1 活跃行、不抛错
    [Fact]
    public async Task Freeze_ConcurrentSameReason_IsIdempotentSingleRow()
    {
        var (user, _) = CreateHost();
        await SeedAccountAsync(user, "u-frz-race");
        var freezes = user.Use<IFreezeService>();

        var results = await Task.WhenAll(
            freezes.FreezeAsync("u-frz-race", "manual", null, null, ct: TestContext.Current.CancellationToken),
            freezes.FreezeAsync("u-frz-race", "manual", null, null, ct: TestContext.Current.CancellationToken));

        var active = await freezes.ListActiveFreezesAsync("u-frz-race", ct: TestContext.Current.CancellationToken);
        Assert.Single(active);                                  // 终态单活跃行（重复冻结不叠加）
        Assert.Equal(active[0].Id, results[0].Id);              // 两调用任一返回即最终保留行（最小 Id 胜者）
        Assert.Equal(active[0].Id, results[1].Id);
        Assert.Equal("manual", active[0].Reason);
    }

    [Fact]
    public async Task Freeze_BlankReason_Rejected()
    {
        var (user, _) = CreateHost();
        await SeedAccountAsync(user, "u-frz-blank");

        await Assert.ThrowsAsync<ArgumentException>(
            () => user.Use<IFreezeService>().FreezeAsync("u-frz-blank", "  ", null, null, ct: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Freeze_MissingAccount_RejectedWithAccountNotFound()
    {
        var (user, _) = CreateHost();

        var ex = await Assert.ThrowsAsync<AuthenticationException>(
            () => user.Use<IFreezeService>().FreezeAsync("u-frz-missing", "manual", null, null, ct: TestContext.Current.CancellationToken));

        Assert.Equal("ACCOUNT_NOT_FOUND", ex.Message);
    }

    [Fact]
    public async Task FreezeStateProvider_SnapshotInvalidatedByFreezeAndReleaseWrites()
    {
        var (user, _) = CreateHost();
        await SeedAccountAsync(user, "u-frz-snap");
        var provider = user.Use<IFreezeStateProvider>();
        var freezes = user.Use<IFreezeService>();

        Assert.False(await provider.IsFrozenAsync("u-frz-snap", ct: TestContext.Current.CancellationToken));

        await freezes.FreezeAsync("u-frz-snap", "manual", null, null, ct: TestContext.Current.CancellationToken);
        Assert.True(await provider.IsFrozenAsync("u-frz-snap", ct: TestContext.Current.CancellationToken));

        await freezes.ReleaseAllFreezesAsync("u-frz-snap", "admin-op", ct: TestContext.Current.CancellationToken);
        Assert.False(await provider.IsFrozenAsync("u-frz-snap", ct: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Bind_SameIdentifier_IsIdempotent_SingleRowSingleEvent()
    {
        var (user, store) = CreateHost();
        await SeedAccountAsync(user, "u-bind-idem");
        var factors = user.Use<IAuthFactorService>();

        var first = await factors.BindAsync("u-bind-idem", AuthFactorTypes.Sms, "13800001001", ct: TestContext.Current.CancellationToken);
        var second = await factors.BindAsync("u-bind-idem", AuthFactorTypes.Sms, "13800001001", ct: TestContext.Current.CancellationToken);

        Assert.Equal(first.Id, second.Id);
        Assert.Single(await factors.ListByUIdAsync("u-bind-idem", ct: TestContext.Current.CancellationToken));

        var events = await user.Use<AuthFactorEventEntityDataService>()
            .EntitySelectAsync(e => e.UId == "u-bind-idem", ct: CancellationToken.None);
        Assert.Single(events);
        Assert.Equal((int)AuthFactorEventTypes.Bind, events[0].EventType);
        Assert.Single(store.Entries, e => e.EventType == SecurityLogEventTypes.Bind);
    }

    [Fact]
    public async Task Bind_TwoFactorTypes_WritesAuditCopyPerBind()
    {
        var (user, store) = CreateHost();
        await SeedAccountAsync(user, "u-bind-two");
        var factors = user.Use<IAuthFactorService>();

        await factors.BindAsync("u-bind-two", AuthFactorTypes.Sms, "13800001002", ct: TestContext.Current.CancellationToken);
        await factors.BindAsync("u-bind-two", AuthFactorTypes.Email, "User@Example.COM", ct: TestContext.Current.CancellationToken);

        var all = await factors.ListByUIdAsync("u-bind-two", ct: TestContext.Current.CancellationToken);
        Assert.Equal(2, all.Count);
        Assert.Equal("user@example.com", all.Single(f => f.FactorType == (int)AuthFactorTypes.Email).Identifier);
        Assert.Equal(2, store.Entries.Count(e => e.EventType == SecurityLogEventTypes.Bind));
    }

    [Fact]
    public async Task Bind_EventTypeFilterExcludingBind_WritesDomainEventButNoAuditCopy()
    {
        var securityLog = new SecurityLoggingOptions
        {
            EventTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { SecurityLogEventTypes.Login },
        };
        var (user, store) = CreateHost(securityLog);
        await SeedAccountAsync(user, "u-bind-gated");

        await user.Use<IAuthFactorService>().BindAsync("u-bind-gated", AuthFactorTypes.Sms, "13800001003", ct: TestContext.Current.CancellationToken);

        var events = await user.Use<AuthFactorEventEntityDataService>()
            .EntitySelectAsync(e => e.UId == "u-bind-gated", ct: CancellationToken.None);
        Assert.Single(events);
        Assert.Empty(store.Entries);
    }

    [Fact]
    public async Task Unbind_DeletesFactor_IncrementsTokenVersion_WritesEventAndAuditCopy()
    {
        var (user, store) = CreateHost();
        await SeedAccountAsync(user, "u-unbind-1");
        var factors = user.Use<IAuthFactorService>();

        var sms = await factors.BindAsync("u-unbind-1", AuthFactorTypes.Sms, "13800001004", ct: TestContext.Current.CancellationToken);
        await factors.BindAsync("u-unbind-1", AuthFactorTypes.Email, "keep@example.com", ct: TestContext.Current.CancellationToken);
        var before = (await user.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-unbind-1", ct: TestContext.Current.CancellationToken))!.TokenVersion;

        await factors.UnbindAsync("u-unbind-1", sms.Id, "admin-op", ct: TestContext.Current.CancellationToken);

        var remaining = await factors.ListByUIdAsync("u-unbind-1", ct: TestContext.Current.CancellationToken);
        Assert.Single(remaining);
        Assert.Equal((int)AuthFactorTypes.Email, remaining[0].FactorType);

        var after = (await user.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-unbind-1", ct: TestContext.Current.CancellationToken))!.TokenVersion;
        Assert.Equal(before + 1, after);

        var events = await user.Use<AuthFactorEventEntityDataService>()
            .EntitySelectAsync(e => e.UId == "u-unbind-1", ct: CancellationToken.None);
        Assert.Contains(events, e => e.EventType == (int)AuthFactorEventTypes.Unbind && e.Identifier == "13800001004");
        var audit = Assert.Single(store.Entries, e => e.EventType == SecurityLogEventTypes.Unbind);
        Assert.Equal("u-unbind-1", audit.UserName);
        Assert.Contains("admin-op", audit.Detail);
    }

    [Fact]
    public async Task Unbind_LastFactor_Rejected()
    {
        var (user, _) = CreateHost();
        await SeedAccountAsync(user, "u-unbind-last");
        var factors = user.Use<IAuthFactorService>();
        var only = await factors.BindAsync("u-unbind-last", AuthFactorTypes.Sms, "13800001005", ct: TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<AuthenticationException>(
            () => factors.UnbindAsync("u-unbind-last", only.Id, ct: TestContext.Current.CancellationToken));

        Assert.Equal(IAuthFactorService.LAST_FACTOR_CANNOT_UNBIND, ex.Message);
        Assert.Single(await factors.ListByUIdAsync("u-unbind-last", ct: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Bind_IdentifierTooLong_Rejected()
    {
        var (user, _) = CreateHost();
        await SeedAccountAsync(user, "u-bind-long");

        var ex = await Assert.ThrowsAsync<AuthenticationException>(
            () => user.Use<IAuthFactorService>().BindAsync(
                "u-bind-long", AuthFactorTypes.Sms, new string('1', 257), ct: TestContext.Current.CancellationToken));

        Assert.Equal(IAuthFactorService.IDENTIFIER_TOO_LONG, ex.Message);
    }

    [Fact]
    public async Task VerifyAndReset_WriteTheirDomainEvents()
    {
        var (user, _) = CreateHost();
        await SeedAccountAsync(user, "u-factor-life");
        var factors = user.Use<IAuthFactorService>();
        var bound = await factors.BindAsync("u-factor-life", AuthFactorTypes.Email, "life@example.com", ct: TestContext.Current.CancellationToken);

        await factors.VerifyAsync("u-factor-life", bound.Id, ct: TestContext.Current.CancellationToken);
        await factors.ResetAsync("u-factor-life", bound.Id, "new-secret", mustChange: true, ct: TestContext.Current.CancellationToken);

        var events = await user.Use<AuthFactorEventEntityDataService>()
            .EntitySelectAsync(e => e.UId == "u-factor-life", ct: CancellationToken.None);
        Assert.Equal(3, events.Count);
        Assert.Contains(events, e => e.EventType == (int)AuthFactorEventTypes.Bind);
        Assert.Contains(events, e => e.EventType == (int)AuthFactorEventTypes.Verify);
        Assert.Contains(events, e => e.EventType == (int)AuthFactorEventTypes.Reset);
    }

    private sealed class CapturingSecurityLogSink : ISecurityLogSink
    {
        public List<SecurityLogEntry> Entries { get; } = [];

        public Task SaveAsync(SecurityLogEntry entry, CancellationToken ct = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    // ── AC-14（V0.13.1）：ResetAsync 补 TokenVersion++（同 UoW——旧 Refresh 失效闭环） ──

    [Fact]
    public async Task ResetFactor_TokenVersionIncremented()
    {
        // 直调 IAuthFactorService.ResetAsync（非 WritePasswordAsync 链）→ TokenVersion +1 + Reset 事件写入（同 UoW 原子）
        var (user, store) = CreateHost();
        await SeedAccountAsync(user, "u-reset-tv");
        var before = (await user.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-reset-tv", ct: TestContext.Current.CancellationToken))!.TokenVersion;
        var factors = user.Use<IAuthFactorService>();
        var sms = await factors.BindAsync("u-reset-tv", AuthFactorTypes.Sms, "13800002001", ct: TestContext.Current.CancellationToken);

        await factors.ResetAsync("u-reset-tv", sms.Id, "new-secret-hash", ct: TestContext.Current.CancellationToken);

        var after = (await user.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-reset-tv", ct: TestContext.Current.CancellationToken))!.TokenVersion;
        Assert.Equal(before + 1, after);
        var events = await user.Use<AuthFactorEventEntityDataService>()
            .EntitySelectAsync(e => e.UId == "u-reset-tv", ct: CancellationToken.None);
        Assert.Contains(events, e => e.EventType == (int)AuthFactorEventTypes.Reset);
        // SecurityLog Reset 副本（审计对等——镜像 Bind/Unbind 调用点）
        Assert.Contains(store.Entries, e => e.EventType == "Reset");
    }

    [Fact]
    public async Task ResetFactor_OldRefreshStale()
    {
        // 重置前签发 refresh → 重置后旧 refresh 刷新 → REFRESH_STALE（TokenVersion 闭环实证——TokenService L244 断言行）
        var (user, _) = CreateHost();
        await SeedAccountAsync(user, "u-reset-stale");
        var factors = user.Use<IAuthFactorService>();
        await factors.BindAsync("u-reset-stale", AuthFactorTypes.Sms, "13800002002", ct: TestContext.Current.CancellationToken);

        // 完整签发链（TokenService 直建——dev 密钥 + RefreshToken/Blacklist DataService 经 stub.Use 直建）
        var options = AuthenticationTestHost.CreateOptions();
        var tokenService = new TokenService(user, TestSigningKeyRing.CreateDev(),
            Options.Create(options), new MemoryTokenBlacklistCache(new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())),
            NullLogger<TokenService>.Instance);
        var issued = await tokenService.IssueTokenAsync(
            new TokenIssueRequest("u-reset-stale", AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);

        // 重置（直调 ResetAsync——外链路径）→ TokenVersion++ → 旧 refresh 失效
        var smsFactor = (await factors.ListByUIdAsync("u-reset-stale", ct: TestContext.Current.CancellationToken))[0];
        await factors.ResetAsync("u-reset-stale", smsFactor.Id, "new-secret-hash", ct: TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<TKW.Framework.Domain.Exceptions.DomainException>(() =>
            tokenService.RefreshTokenAsync(new RefreshRequest(issued.RefreshToken), ct: TestContext.Current.CancellationToken));
        Assert.Equal("REFRESH_STALE", ex.ErrorCode);
    }

    [Fact]
    public async Task WritePassword_ResetPath_SingleBump()
    {
        // L148 外层 ++ 删除后的精确一次断言（防双递增回归）——SetPasswordAsync（Bind 分支一次 ++）与
        // ChangePasswordAsync（Reset 分支由 ResetAsync 内 ++）各恰一次递增
        var (user, _) = CreateHost();
        await SeedAccountAsync(user, "u-single-bump");
        var accountDs = user.Use<AuthAccountEntityDataService>();
        var accountSvc = user.Use<IAuthAccountService>();

        // SetPasswordAsync（首次——Bind 分支）→ TokenVersion 恰 +1
        var before1 = (await accountDs.GetByUIdAsync("u-single-bump", ct: TestContext.Current.CancellationToken))!.TokenVersion;
        var salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var clientHash = Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2("Secret123!", Convert.FromHexString(salt), 600_000, HashAlgorithmName.SHA256, 32));
        await accountSvc.SetPasswordAsync("u-single-bump", clientHash, salt, ct: TestContext.Current.CancellationToken);
        var after1 = (await accountDs.GetByUIdAsync("u-single-bump", ct: TestContext.Current.CancellationToken))!.TokenVersion;
        Assert.Equal(before1 + 1, after1);

        // ChangePasswordAsync（既有因素——Reset 分支，ResetAsync 内 ++）→ TokenVersion 恰 +1（非 +2）
        var before2 = after1;
        var newSalt = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var newHash = Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2("NewSecret456!", Convert.FromHexString(newSalt), 600_000, HashAlgorithmName.SHA256, 32));
        await accountSvc.ChangePasswordAsync("u-single-bump", clientHash, salt, newHash, newSalt, ct: TestContext.Current.CancellationToken);
        var after2 = (await accountDs.GetByUIdAsync("u-single-bump", ct: TestContext.Current.CancellationToken))!.TokenVersion;
        Assert.Equal(before2 + 1, after2);
    }
}
