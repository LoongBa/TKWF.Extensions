using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.BackgroundJobs;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Utility.Caching;
using TKWF.Ext.Permissions.Abstractions;
using TKWF.Ext.Testing.Shared;
using Xunit;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>V0.21.0 遗留契约与安全面收口测试——Grants 完整返回 / 交换 authLevel 派生 / 批量撤销 / 清理 / 缓存抽象 / 管理端门面。</summary>
public class LegacySecurityClosureTests
{
    private static readonly DateTime UtcA = new(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc);

    // ── 1. GetGrantsByUserAsync 完整返回（>100 行不截断） ──

    [Fact]
    public async Task GetGrantsByUserAsync_MoreThan100_ReturnsAll_AndAmbientGrantsToo()
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var stub = AuthenticationTestHost.CreateStub(fsql);
        var command = new AuthGrantCommandService(stub);
        for (var i = 0; i < 120; i++)
            await command.RecordGrantAsync("u-many", $"app-{i:D3}", AuthGrantSources.Redeem, UtcA, TestContext.Current.CancellationToken);

        var query = new AuthGrantQueryService(stub, new FakeTokenVerificationContext("u-many"));
        var all = await query.GetGrantsByUserAsync("u-many", null, TestContext.Current.CancellationToken);
        Assert.Equal(120, all.Count);

        var ambient = await query.GetGrantsAsync(null, TestContext.Current.CancellationToken);
        Assert.Equal(120, ambient.Grants.Count);
    }

    // ── 2. ExchangeAsync authLevel 派生 ──

    [Fact]
    public async Task Exchange_FederatedFactor_DerivesAuthLevel2()
    {
        var options = AuthenticationTestHost.CreateOptions();
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var stub = AuthenticationTestHost.CreateStub(fsql, register: (services, user) =>
        {
            var tokenService = new TokenService(
                user, TestSigningKeyRing.CreateDev(), Options.Create(options),
                new MemoryTokenBlacklistCache(new MemoryCache(new MemoryCacheOptions())),
                NullLogger<TokenService>.Instance);
            services.AddSingleton<ITokenService>(tokenService);
            services.AddSingleton<IAuthGrantCommandService>(new AuthGrantCommandService(user));
            services.AddSingleton<IAuthGrantQueryService>(new AuthGrantQueryService(user, new FakeTokenVerificationContext("u-fed")));
            AuthenticationTestHost.AddAuthRelationSupport(services, user);
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(user));
        });
        fsql.Insert(new AuthAccountEntity { UId = "u-fed" }).ExecuteAffrows();
        await stub.Use<IAuthFactorService>().BindAsync("u-fed", AuthFactorTypes.Federated, "wechat_mp|openid-fed", ct: TestContext.Current.CancellationToken);

        var service = new OAuthTicketService(stub, Options.Create(options), NullLogger<OAuthTicketService>.Instance);
        var ticket = await service.IssueAsync(new OAuthTicketIssueRequest("app-1", "https://app.example.com/callback", AuthTypes.Sms, UserId: "u-fed"), ct: TestContext.Current.CancellationToken);
        var result = await service.ExchangeAsync(new TicketExchangeRequest(ticket, null, "app-1", null), ct: TestContext.Current.CancellationToken);

        var validation = await stub.Use<ITokenService>().ValidateTokenAsync(result.AccessToken, ct: TestContext.Current.CancellationToken);
        Assert.Equal((int)AuthLevel.Federated, validation.AuthLevel);
        Assert.Equal(AuthTypes.Sms, validation.AuthType);   // 票载 authType 原样透传
    }

    // ── 3. 批量黑名单撤销 ──

    private static (TokenService Service, StubDomainUser Stub, FakeBlacklistCache Cache) CreateTokenService()
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var cache = new FakeBlacklistCache();
        var stub = AuthenticationTestHost.CreateStub(fsql, register: AuthenticationTestHost.AddAuthRelationSupport);
        var service = new TokenService(stub, TestSigningKeyRing.CreateDev(),
            Options.Create(AuthenticationTestHost.CreateOptions()), cache, NullLogger<TokenService>.Instance);
        return (service, stub, cache);
    }

    [Fact]
    public async Task RevokeAllForUserAsync_InvalidatesAllTokensOfUser_NotOtherUser_AndIsIdempotent()
    {
        var (service, stub, _) = CreateTokenService();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = "u-revoke-1", IsEnabled = true }, TestContext.Current.CancellationToken);
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = "u-revoke-2", IsEnabled = true }, TestContext.Current.CancellationToken);

        var a1 = await service.IssueTokenAsync(new TokenIssueRequest("u-revoke-1", AuthTypes.Sms, 1), TestContext.Current.CancellationToken);
        var a2 = await service.IssueTokenAsync(new TokenIssueRequest("u-revoke-1", AuthTypes.Sms, 1), TestContext.Current.CancellationToken);
        var b1 = await service.IssueTokenAsync(new TokenIssueRequest("u-revoke-2", AuthTypes.Sms, 1), TestContext.Current.CancellationToken);

        var written = await service.RevokeAllForUserAsync("u-revoke-1", "admin-revoke", TestContext.Current.CancellationToken);
        Assert.Equal(2, written);

        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() =>
            service.ValidateTokenAsync(a1.AccessToken, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() =>
            service.ValidateTokenAsync(a2.AccessToken, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<DomainException>(() =>
            service.RefreshTokenAsync(new RefreshRequest(a1.RefreshToken), TestContext.Current.CancellationToken));
        // 他用户不受影响
        var validated = await service.ValidateTokenAsync(b1.AccessToken, TestContext.Current.CancellationToken);
        Assert.Equal("u-revoke-2", validated.UserId);

        // 幂等：二次 0；不存在用户 0
        Assert.Equal(0, await service.RevokeAllForUserAsync("u-revoke-1", "admin-revoke", TestContext.Current.CancellationToken));
        Assert.Equal(0, await service.RevokeAllForUserAsync("u-missing", "admin-revoke", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => service.RevokeAllForUserAsync(" ", "x", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RevokeAllForUserAsync_IncludesRotatedOldAccessJti()
    {
        var (service, stub, _) = CreateTokenService();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = "u-rotate-1", IsEnabled = true }, TestContext.Current.CancellationToken);
        var first = await service.IssueTokenAsync(new TokenIssueRequest("u-rotate-1", AuthTypes.Sms, 1), TestContext.Current.CancellationToken);
        // rotation：旧 refresh 置撤销；旧 access token 在其 exp 前仍有效（需被批量撤销覆盖）
        var refreshed = await service.RefreshTokenAsync(new RefreshRequest(first.RefreshToken), TestContext.Current.CancellationToken);
        var oldValidation = await service.ValidateTokenAsync(first.AccessToken, TestContext.Current.CancellationToken);
        Assert.Equal("u-rotate-1", oldValidation.UserId);

        var written = await service.RevokeAllForUserAsync("u-rotate-1", "admin-revoke", TestContext.Current.CancellationToken);
        Assert.Equal(2, written);   // 旧（已轮转）+ 新两行 jti 均进黑名单
        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() =>
            service.ValidateTokenAsync(first.AccessToken, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() =>
            service.ValidateTokenAsync(refreshed.AccessToken, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AuthCenterPermissionDefinitionContributor_DeclaresAdminPermission()
    {
        var ctx = new TKWF.Ext.Permissions.Abstractions.PermissionDefinitionContext();
        new AuthCenterPermissionDefinitionContributor().Define(ctx);
        Assert.Collection(ctx.Definitions,
            admin =>
            {
                Assert.Equal(AuthCenterPermissionNames.Admin, admin.Name);
                Assert.Equal("AuthCenter", admin.Group);
            },
            clients =>
            {
                Assert.Equal(AuthCenterPermissionNames.ClientsManage, clients.Name);
                Assert.Equal("AuthCenter", clients.Group);
            },
            migrationExport =>
            {
                Assert.Equal(AuthCenterPermissionNames.MigrationExport, migrationExport.Name);
                Assert.Equal("AuthCenter", migrationExport.Group);
            },
            migrationExportCredentials =>
            {
                Assert.Equal(AuthCenterPermissionNames.MigrationExportCredentials, migrationExportCredentials.Name);
                Assert.Equal("AuthCenter", migrationExportCredentials.Group);
            },
            migrationImport =>
            {
                Assert.Equal(AuthCenterPermissionNames.MigrationImport, migrationImport.Name);
                Assert.Equal("AuthCenter", migrationImport.Group);
            });
    }

    // ── 4. 黑名单缓存抽象 ──

    [Fact]
    public async Task MemoryBlacklistCache_SetContains_AndSkipsExpired()
    {
        using var mem = new MemoryCache(new MemoryCacheOptions());
        var cache = new MemoryTokenBlacklistCache(mem);
        Assert.False(await cache.ContainsAsync("jti-1", TestContext.Current.CancellationToken));
        await cache.SetAsync("jti-1", DateTime.UtcNow.AddMinutes(5), TestContext.Current.CancellationToken);
        Assert.True(await cache.ContainsAsync("jti-1", TestContext.Current.CancellationToken));

        await cache.SetAsync("jti-expired", DateTime.UtcNow.AddSeconds(-1), TestContext.Current.CancellationToken);
        Assert.False(await cache.ContainsAsync("jti-expired", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.ContainsAsync(" ", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.SetAsync("", DateTime.UtcNow, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TokenService_UsesReplaceableBlacklistCache_RevokeSets_DbHitBackfills()
    {
        var (service, stub, cache) = CreateTokenService();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = "u-cache-1", IsEnabled = true }, TestContext.Current.CancellationToken);
        var issued = await service.IssueTokenAsync(new TokenIssueRequest("u-cache-1", AuthTypes.Sms, 1), TestContext.Current.CancellationToken);
        var validation = await service.ValidateTokenAsync(issued.AccessToken, TestContext.Current.CancellationToken);

        // DB 命中（绕过缓存）→ SetAsync 回填
        cache.ContainsResult = false;
        await stub.Use<AuthTokenBlacklistEntityDataService>().CreateAsync(new AuthTokenBlacklistEntity
        {
            Jti = validation.Jti,
            UserId = "u-cache-1",
            ExpiresAt = DateTime.UtcNow.AddHours(2),
            Reason = "test",
        }, TestContext.Current.CancellationToken);
        cache.SetCalls.Clear();
        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() =>
            service.ValidateTokenAsync(issued.AccessToken, TestContext.Current.CancellationToken));
        Assert.Contains(cache.SetCalls, c => c.Jti == validation.Jti);

        // 缓存命中 → 直接拒绝（无需 DB）
        cache.ContainsResult = true;
        cache.ContainsCalls.Clear();
        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() =>
            service.ValidateTokenAsync(issued.AccessToken, TestContext.Current.CancellationToken));
        Assert.Equal(1, cache.ContainsCalls.Count(c => c == validation.Jti));
    }

    // ── 5. 清理服务 + 作业 + 调度 ──

    [Fact]
    public async Task TokenBlacklistCleanupService_DeletesOnlyExpired_Batched_AndValidatesArgs()
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var stub = AuthenticationTestHost.CreateStub(fsql);
        var ds = stub.Use<AuthTokenBlacklistEntityDataService>();
        for (var i = 0; i < 5; i++)
            await ds.CreateAsync(new AuthTokenBlacklistEntity { Jti = $"expired-{i}", UserId = "u", ExpiresAt = DateTime.UtcNow.AddMinutes(-5) }, TestContext.Current.CancellationToken);
        for (var i = 0; i < 3; i++)
            await ds.CreateAsync(new AuthTokenBlacklistEntity { Jti = $"alive-{i}", UserId = "u", ExpiresAt = DateTime.UtcNow.AddMinutes(30) }, TestContext.Current.CancellationToken);

        var cleanup = new TokenBlacklistCleanupService(stub);
        var deleted = await cleanup.CleanupExpiredAsync(batchSize: 2, maxRounds: 10, ct: TestContext.Current.CancellationToken);
        Assert.Equal(5, deleted);

        var remaining = await ds.EntitySelectAsync(null, 0, 100, null, TestContext.Current.CancellationToken);
        Assert.Equal(3, remaining.Count);
        Assert.All(remaining, r => Assert.StartsWith("alive-", r.Jti));

        // 空表 0
        Assert.Equal(0, await cleanup.CleanupExpiredAsync(ct: TestContext.Current.CancellationToken));
        // 非法参数 fail-loud
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => cleanup.CleanupExpiredAsync(0, 1, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => cleanup.CleanupExpiredAsync(1, 0, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CleanupJob_UsesSystemUserProvider_AndCallsCleanupWithOptions()
    {
        var fakeCleanup = new FakeCleanupService();
        var services = new ServiceCollection();
        var stub = new StubDomainUser();
        stub.ServiceProvider = new ServiceCollection().AddSingleton<ITokenBlacklistCleanupService>(fakeCleanup).BuildServiceProvider();
        services.AddSingleton<IAuthCenterSystemUserProvider>(new FakeSystemUserProvider(stub));
        var sp = services.BuildServiceProvider();
        var options = new AuthCenterOptions();
        options.BlacklistCleanup.BatchSize = 77;
        options.BlacklistCleanup.MaxRounds = 3;
        var job = new AuthTokenBlacklistCleanupJob(sp, Options.Create(options));

        await job.ExecuteAsync(null!, TestContext.Current.CancellationToken);

        Assert.Equal(1, fakeCleanup.Calls);
        Assert.Equal((77, 3), fakeCleanup.LastArgs);

        // Enabled=false → no-op
        options.BlacklistCleanup.Enabled = false;
        await job.ExecuteAsync(null!, TestContext.Current.CancellationToken);
        Assert.Equal(1, fakeCleanup.Calls);

        // System 帧缺失（帧外）→ 不抛（记 Warning 跳过）
        options.BlacklistCleanup.Enabled = true;
        var throwing = new AuthTokenBlacklistCleanupJob(
            new ServiceCollection().AddSingleton<IAuthCenterSystemUserProvider>(new ThrowingSystemUserProvider()).BuildServiceProvider(),
            Options.Create(options));
        await throwing.ExecuteAsync(null!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Scheduler_EnabledWithManager_EnqueuesRecurring_DisabledSkips_NoManagerWarns()
    {
        var fakeManager = new FakeRecurringManager();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions<AuthCenterOptions>().Configure(o =>
        {
            o.BlacklistCleanup.Enabled = true;
            o.BlacklistCleanup.Cron = "0 3 * * *";
        });
        services.AddSingleton<IRecurringBackgroundJobManager>(fakeManager);
        var sp = services.BuildServiceProvider();

        Assert.True(await AuthCenterExtensionInitializer<TestUserInfo>.TryScheduleBlacklistCleanupAsync(sp));
        Assert.Single(fakeManager.Enqueued);
        Assert.Equal(typeof(AuthTokenBlacklistCleanupJob), fakeManager.Enqueued[0].JobType);
        Assert.Equal("0 3 * * *", fakeManager.Enqueued[0].Cron);

        // Disabled → false（不调 manager）
        var disabledServices = new ServiceCollection();
        disabledServices.AddLogging();
        disabledServices.AddOptions<AuthCenterOptions>().Configure(o => o.BlacklistCleanup.Enabled = false);
        var disabled = disabledServices.BuildServiceProvider();
        Assert.False(await AuthCenterExtensionInitializer<TestUserInfo>.TryScheduleBlacklistCleanupAsync(disabled));

        // No manager (Default background jobs) → Warning 不抛 false
        var noManagerServices = new ServiceCollection();
        noManagerServices.AddLogging();
        noManagerServices.AddOptions<AuthCenterOptions>();
        var noManager = noManagerServices.BuildServiceProvider();
        Assert.False(await AuthCenterExtensionInitializer<TestUserInfo>.TryScheduleBlacklistCleanupAsync(noManager));

        // Blank cron → fail-fast
        var badCronServices = new ServiceCollection();
        badCronServices.AddLogging();
        badCronServices.AddOptions<AuthCenterOptions>().Configure(o => o.BlacklistCleanup.Cron = " ");
        var badCron = badCronServices.BuildServiceProvider();
        await Assert.ThrowsAsync<ArgumentException>(() => AuthCenterExtensionInitializer<TestUserInfo>.TryScheduleBlacklistCleanupAsync(badCron));
    }

    // ── 6. 管理端门面 + 权限双保险 ──

    private static (AuthAccountAdminService Service, StubDomainUser Stub, FakeTokenService TokenService, AuthFactorEntityDataService FactorDs) CreateAdmin(
        bool? granted = null, bool withChecker = true)
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var token = new FakeTokenService();
        var stub = AuthenticationTestHost.CreateStub(fsql, register: (services, user) =>
        {
            services.AddSingleton<ITokenService>(token);
            services.AddSingleton<IAuthAccountService>(new AuthAccountService(
                user, Options.Create(new TKW.Framework.Core.Hosting.DomainOptions()), Options.Create(new AuthCenterOptions()), new FakeCredentialProtector()));
            if (withChecker)
                services.AddSingleton<IPermissionChecker>(new FakePermissionChecker(granted ?? true));
            AuthenticationTestHost.AddAuthRelationSupport(services, user);
        });
        return (new AuthAccountAdminService(stub), stub, token, stub.Use<AuthFactorEntityDataService>());
    }

    [Fact]
    public async Task Admin_PermissionCheckerMissing_FailClosed_EveryMethod()
    {
        var (service, stub, _, _) = CreateAdmin(withChecker: false);
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = "u-adm-0" }, TestContext.Current.CancellationToken);

        var listEx = await Assert.ThrowsAsync<DomainException>(() => service.ListAccountsAsync(0, 10, null, null, TestContext.Current.CancellationToken));
        Assert.Equal(DomainException.ErrorCodes.Forbidden, listEx.ErrorCode);
        var getEx = await Assert.ThrowsAsync<DomainException>(() => service.GetAccountAsync("u-adm-0", TestContext.Current.CancellationToken));
        Assert.Equal(DomainException.ErrorCodes.Forbidden, getEx.ErrorCode);
        var delEx = await Assert.ThrowsAsync<DomainException>(() => service.DeleteAccountAsync("u-adm-0", TestContext.Current.CancellationToken));
        Assert.Equal(DomainException.ErrorCodes.Forbidden, delEx.ErrorCode);
        var revEx = await Assert.ThrowsAsync<DomainException>(() => service.RevokeTokensAsync("u-adm-0", null, TestContext.Current.CancellationToken));
        Assert.Equal(DomainException.ErrorCodes.Forbidden, revEx.ErrorCode);
        var listFEx = await Assert.ThrowsAsync<DomainException>(() => service.ListFactorsAsync("u-adm-0", TestContext.Current.CancellationToken));
        Assert.Equal(DomainException.ErrorCodes.Forbidden, listFEx.ErrorCode);
        var unbindEx = await Assert.ThrowsAsync<DomainException>(() => service.UnbindFactorAsync("u-adm-0", 1, TestContext.Current.CancellationToken));
        Assert.Equal(DomainException.ErrorCodes.Forbidden, unbindEx.ErrorCode);
    }

    [Fact]
    public async Task Admin_PermissionDenied_FailClosed()
    {
        var (service, stub, token, _) = CreateAdmin(granted: false);
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = "u-adm-1" }, TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.ListAccountsAsync(0, 10, null, null, TestContext.Current.CancellationToken));
        Assert.Equal(DomainException.ErrorCodes.Forbidden, ex.ErrorCode);
        Assert.Equal(0, token.RevokeAllCalls);
    }

    [Fact]
    public async Task Admin_ListDetailFactors_MapsSafeProjection_NoSecretHash()
    {
        var (service, stub, _, _) = CreateAdmin(granted: true);
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = "u-adm-2", IsEnabled = true }, TestContext.Current.CancellationToken);
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = "u-adm-3", IsEnabled = false }, TestContext.Current.CancellationToken);
        await stub.Use<UserProfileEntityDataService>().CreateOrUpdateAsync(new UserProfileEntity { UId = "u-adm-2", Nickname = "Alice" }, TestContext.Current.CancellationToken);
        await stub.Use<IAuthFactorService>().BindAsync("u-adm-2", AuthFactorTypes.Password, "u-adm-2", "encrypted-secret-blob", ct: TestContext.Current.CancellationToken);

        var page = await service.ListAccountsAsync(0, 10, "u-adm", null, TestContext.Current.CancellationToken);
        Assert.Equal(2, page.Total);
        var onlyEnabled = await service.ListAccountsAsync(0, 10, null, true, TestContext.Current.CancellationToken);
        Assert.Equal(1, onlyEnabled.Total);
        Assert.Equal("u-adm-2", onlyEnabled.Items[0].UId);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.ListAccountsAsync(0, 0, null, null, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.ListAccountsAsync(0, 201, null, null, TestContext.Current.CancellationToken));

        var detail = await service.GetAccountAsync("u-adm-2", TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        Assert.Equal("Alice", detail!.Nickname);
        var factor = Assert.Single(detail.Factors);
        Assert.Equal("u-adm-2", factor.Identifier);
        // 安全投影：DTO 无 SecretHash 属性且值不出现在序列化
        Assert.Null(typeof(AdminFactorViewDto).GetProperty("SecretHash"));
        var json = System.Text.Json.JsonSerializer.Serialize(detail);
        Assert.DoesNotContain("encrypted-secret-blob", json);

        var factors = await service.ListFactorsAsync("u-adm-2", TestContext.Current.CancellationToken);
        Assert.Single(factors);
        Assert.Null(await service.GetAccountAsync("u-missing", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Admin_DeleteAccount_CascadesFactorsProfile_AndRevokesTokens()
    {
        var (service, stub, token, _) = CreateAdmin(granted: true);
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = "u-adm-del", IsEnabled = true }, TestContext.Current.CancellationToken);
        await stub.Use<UserProfileEntityDataService>().CreateOrUpdateAsync(new UserProfileEntity { UId = "u-adm-del", Nickname = "X" }, TestContext.Current.CancellationToken);
        await stub.Use<IAuthFactorService>().BindAsync("u-adm-del", AuthFactorTypes.Password, "u-adm-del", "blob", ct: TestContext.Current.CancellationToken);

        await stub.Use<AuthFactorEntityDataService>().EntityCreateAsync(new AuthFactorEntity
        {
            UId = "u-adm-del", FactorType = (int)AuthFactorTypes.Federated, Identifier = "wechat_mp|openid-del", State = 0,
        }, TestContext.Current.CancellationToken);
        await stub.Use<PlatformAccountMapEntityDataService>().EntityCreateAsync(new PlatformAccountMapEntity
        {
            PlatformAccountId = "u-adm-del", BusinessAppId = "app-1", BusinessLocalId = "local-1",
        }, TestContext.Current.CancellationToken);
        await stub.Use<AuthAccountFreezeEntityDataService>().EntityCreateAsync(new AuthAccountFreezeEntity
        {
            UId = "u-adm-del", Reason = "manual", Scope = 0, Source = "test", CreatedAt = DateTime.UtcNow,
        }, TestContext.Current.CancellationToken);
        await stub.Use<PasswordHistoryEntityDataService>().EntityCreateAsync(new PasswordHistoryEntity
        {
            UId = "u-adm-del", ClientHash = "600000.x.y", CreateTime = DateTime.UtcNow,
        }, TestContext.Current.CancellationToken);
        await stub.Use<PasswordResetCodeEntityDataService>().EntityCreateAsync(new PasswordResetCodeEntity
        {
            UId = "u-adm-del", Channel = "SMS", CodeHash = "hash", ExpireAt = DateTime.UtcNow.AddMinutes(5),
        }, TestContext.Current.CancellationToken);
        await stub.Use<AuthRefreshTokenEntityDataService>().EntityCreateAsync(new AuthRefreshTokenEntity
        {
            Jti = "jti-adm-del", UserId = "u-adm-del", AuthType = AuthTypes.Sms, TokenHash = "th", ExpiresAt = DateTime.UtcNow.AddDays(1), CreateTime = DateTime.UtcNow,
        }, TestContext.Current.CancellationToken);

        Assert.True(await service.DeleteAccountAsync("u-adm-del", TestContext.Current.CancellationToken));
        Assert.Equal(1, token.RevokeAllCalls);
        Assert.Equal("admin-delete", token.LastReason);
        Assert.Null(await stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-adm-del", TestContext.Current.CancellationToken));
        Assert.Null(await stub.Use<UserProfileEntityDataService>().GetByUIdAsync("u-adm-del", TestContext.Current.CancellationToken));
        Assert.Empty(await stub.Use<AuthFactorEntityDataService>().EntitySelectAsync(f => f.UId == "u-adm-del", 0, 10, null, TestContext.Current.CancellationToken));
        Assert.Empty(await stub.Use<PlatformAccountMapEntityDataService>().EntitySelectAsync(m => m.PlatformAccountId == "u-adm-del", 0, 10, null, TestContext.Current.CancellationToken));
        Assert.Empty(await stub.Use<AuthAccountFreezeEntityDataService>().EntitySelectAsync(f => f.UId == "u-adm-del", 0, 10, null, TestContext.Current.CancellationToken));
        Assert.Empty(await stub.Use<PasswordHistoryEntityDataService>().EntitySelectAsync(h => h.UId == "u-adm-del", 0, 10, null, TestContext.Current.CancellationToken));
        Assert.Empty(await stub.Use<PasswordResetCodeEntityDataService>().EntitySelectAsync(r => r.UId == "u-adm-del", 0, 10, null, TestContext.Current.CancellationToken));
        Assert.Empty(await stub.Use<AuthRefreshTokenEntityDataService>().EntitySelectAsync(r => r.UserId == "u-adm-del", 0, 10, null, TestContext.Current.CancellationToken));
        Assert.False(await service.DeleteAccountAsync("u-adm-del", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Admin_RevokeTokens_And_UnbindFactor_Delegation()
    {
        var (service, stub, token, _) = CreateAdmin(granted: true);
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = "u-adm-4" }, TestContext.Current.CancellationToken);
        var f1 = await stub.Use<IAuthFactorService>().BindAsync("u-adm-4", AuthFactorTypes.Sms, "13800009001", ct: TestContext.Current.CancellationToken);
        await stub.Use<IAuthFactorService>().BindAsync("u-adm-4", AuthFactorTypes.Federated, "wechat_mp|openid-x", ct: TestContext.Current.CancellationToken);

        token.RevokeAllResult = 3;
        Assert.Equal(3, await service.RevokeTokensAsync("u-adm-4", "ops", TestContext.Current.CancellationToken));
        Assert.Equal("ops", token.LastReason);
        await Assert.ThrowsAsync<ArgumentException>(() => service.RevokeTokensAsync("u-adm-4", new string('x', 51), TestContext.Current.CancellationToken));

        Assert.True(await service.UnbindFactorAsync("u-adm-4", f1.Id, TestContext.Current.CancellationToken));
        Assert.Single(await stub.Use<IAuthFactorService>().ListByUIdAsync("u-adm-4", TestContext.Current.CancellationToken));

        // 最后因素守卫透传（解绑最后一个 → DomainException 400 + ErrorCode，不得泄漏 AuthenticationException 误映射 401）
        var last = Assert.Single(await stub.Use<IAuthFactorService>().ListByUIdAsync("u-adm-4", TestContext.Current.CancellationToken));
        var ex = await Assert.ThrowsAsync<DomainException>(() => service.UnbindFactorAsync("u-adm-4", last.Id, TestContext.Current.CancellationToken));
        Assert.Equal("LAST_FACTOR_CANNOT_UNBIND", ex.ErrorCode);
        // 不存在因素 → FACTOR_NOT_FOUND
        var nf = await Assert.ThrowsAsync<DomainException>(() => service.UnbindFactorAsync("u-adm-4", 99999, TestContext.Current.CancellationToken));
        Assert.Equal("FACTOR_NOT_FOUND", nf.ErrorCode);
    }

    [Fact]
    public void AdminEndpointSlice_Metadata_AllGraphQlFalse_PermissionAdmin_6Endpoints()
    {
        var methods = typeof(IAdminAccountsEndpoint).GetMethods(BindingFlags.Public | BindingFlags.Instance);
        Assert.Equal(6, methods.Length);
        foreach (var m in methods)
        {
            var expose = m.GetCustomAttribute<ApiExposeAttribute>();
            Assert.NotNull(expose);
            Assert.False(expose!.ExposeGraphQL);
            Assert.True(expose.ExposeRest);
            Assert.NotNull(expose.RestRoute);
            var perms = m.GetCustomAttributes<RequirePermissionAttribute>().SelectMany(a => a.Permissions).ToArray();
            Assert.Equal(new[] { AuthCenterPermissionNames.Admin }, perms);
        }
        // 所有主包领域接口零 [ApiExpose]（端点元数据只在 Abstractions 切片）
        foreach (var t in typeof(IAuthAccountAdminService).Assembly.GetTypes().Where(t => t.IsInterface))
        {
            Assert.DoesNotContain(t.GetMethods(), m => m.GetCustomAttribute<ApiExposeAttribute>() is not null);
        }
        // 适配器 public sealed + DomainServiceBase + [GenerateController]
        var adapter = typeof(AdminAccountsEndpointAdapter);
        Assert.True(adapter.IsPublic && adapter.IsSealed);
        Assert.True(typeof(DomainServiceBase).IsAssignableFrom(adapter));
        Assert.NotNull(adapter.GetCustomAttribute<GenerateControllerAttribute>());
    }

    // ── Fakes ──

    private sealed class FakeBlacklistCache : ITokenBlacklistCache
    {
        public bool ContainsResult { get; set; }
        public List<(string Jti, DateTime ExpiresAt)> SetCalls { get; } = new();
        public List<string> ContainsCalls { get; } = new();

        public Task<bool> ContainsAsync(string jti, CancellationToken ct = default)
        {
            ContainsCalls.Add(jti);
            return Task.FromResult(ContainsResult);
        }

        public Task SetAsync(string jti, DateTime expiresAtUtc, CancellationToken ct = default)
        {
            SetCalls.Add((jti, expiresAtUtc));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCleanupService : ITokenBlacklistCleanupService
    {
        public int Calls { get; private set; }
        public (int BatchSize, int MaxRounds)? LastArgs { get; private set; }

        public Task<int> CleanupExpiredAsync(int batchSize = 500, int maxRounds = 100, CancellationToken ct = default)
        {
            Calls++;
            LastArgs = (batchSize, maxRounds);
            return Task.FromResult(0);
        }
    }

    private sealed class FakeSystemUserProvider(StubDomainUser user) : IAuthCenterSystemUserProvider
    {
        public IDomainUser GetSystemUser() => user;
    }

    private sealed class ThrowingSystemUserProvider : IAuthCenterSystemUserProvider
    {
        public IDomainUser GetSystemUser() => throw new InvalidOperationException("no system frame");
    }

    private sealed class FakeRecurringManager : IRecurringBackgroundJobManager
    {
        public List<(Type JobType, string Cron)> Enqueued { get; } = new();

        public Task<string> EnqueueAsync<TJob>(object args, TimeSpan? delay = null, long? tenantId = null) where TJob : IBackgroundJob
            => Task.FromResult("single");

        public Task ExecuteAsync<TJob>(object args) where TJob : IBackgroundJob => Task.CompletedTask;

        public Task<string> EnqueueRecurringAsync<TJob>(string cron, object? args = null, long? tenantId = null,
            bool runImmediately = false, CancellationToken ct = default) where TJob : IBackgroundJob
        {
            Enqueued.Add((typeof(TJob), cron));
            return Task.FromResult("recurring-1");
        }

        public Task<bool> RemoveRecurringAsync(string jobId, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class FakeTokenService : ITokenService
    {
        public int RevokeAllCalls { get; private set; }
        public string? LastReason { get; private set; }
        public int RevokeAllResult { get; set; }

        public Task<int> RevokeAllForUserAsync(string userId, string reason = "security", CancellationToken ct = default)
        {
            RevokeAllCalls++;
            LastReason = reason;
            return Task.FromResult(RevokeAllResult);
        }

        public Task<TokenIssueResult> IssueTokenAsync(TokenIssueRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TokenValidationResult> ValidateTokenAsync(string accessToken, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TokenResponse> RefreshTokenAsync(RefreshRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RevokeTokenAsync(string jti, string reason, string? userId = null, DateTime? tokenExpiresAt = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task<VerifyResponse> GetCurrentTokenInfoAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task RevokeCurrentSessionAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakePermissionChecker(bool granted) : IPermissionChecker
    {
        public Task<bool> IsGrantedAsync(string permissionName) => Task.FromResult(granted);
        public Task<Dictionary<string, bool>> IsGrantedAsync(params string[] permissionNames)
            => Task.FromResult(permissionNames.ToDictionary(n => n, _ => granted));
    }
}
