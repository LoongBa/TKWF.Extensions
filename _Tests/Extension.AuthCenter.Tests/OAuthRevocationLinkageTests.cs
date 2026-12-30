using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Transactions;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKWF.Ext.SecurityLog;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.28.0 §4.6 撤销联动（code-reviewer P0-1/P0-A 闭环）：
/// 账号停用/冻结 → 标准会话删除 + refresh 族吊销 <c>SubjectDisabled</c>；
/// 登出全量/管理撤销（TokenService.RevokeAllForUserAsync）→ <c>SessionTerminated</c>。
/// <para><b>生产装配路径</b>：全部领域接口经 <c>AddConstructibleService</c> 守卫工厂注册，测试使用真实
/// <see cref="DomainUser{TUserInfo}"/> + <c>BindScope</c> + <c>user.Use&lt;T&gt;()</c> 解析（禁止用普通 singleton 绕过守卫，
/// 否则会掩盖「帧外解析 AddConstructibleService 接口抛 DomainGuardException」类缺陷）。</para>
/// </summary>
public class OAuthRevocationLinkageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class LinkageHost : IDisposable
    {
        public required ServiceProvider Provider { get; init; }
        public required DomainUser<TestUserInfo> User { get; init; }
        public required IFreeSql Fsql { get; init; }

        public void Dispose()
        {
            DomainUser<TestUserInfo>.UnBindScope();
            Provider.Dispose();
            Fsql.Dispose();
        }
    }

    private static LinkageHost CreateHost()
    {
        var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<AuthRefreshTokenEntity>();
        fsql.CodeFirst.SyncStructure<AuthAccountFreezeEntity>();

        var authOptions = new AuthCenterOptions
        {
            Issuer = "https://auth.example.com/auth",
            OAuth = new OAuthProtocolOptions { SessionIdleTimeoutMinutes = 60 },
        };

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        services.AddSingleton<IEntityDAC<OAuthAuthorizationCodeEntity>, FreeSqlEntityDAC<OAuthAuthorizationCodeEntity>>();
        services.AddSingleton<IEntityDAC<OAuthRefreshTokenEntity>, FreeSqlEntityDAC<OAuthRefreshTokenEntity>>();
        services.AddSingleton<IEntityDAC<OAuthSessionEntity>, FreeSqlEntityDAC<OAuthSessionEntity>>();
        services.AddSingleton<IEntityDAC<OAuthClientEntity>, FreeSqlEntityDAC<OAuthClientEntity>>();
        services.AddSingleton<IEntityDAC<AuthTokenBlacklistEntity>, FreeSqlEntityDAC<AuthTokenBlacklistEntity>>();
        services.AddSingleton<IEntityDAC<AuthAccountEntity>, FreeSqlEntityDAC<AuthAccountEntity>>();
        services.AddSingleton<IEntityDAC<AuthRefreshTokenEntity>, FreeSqlEntityDAC<AuthRefreshTokenEntity>>();
        services.AddSingleton<IEntityDAC<AuthAccountFreezeEntity>, FreeSqlEntityDAC<AuthAccountFreezeEntity>>();
        services.AddSingleton<IOptions<AuthCenterOptions>>(Options.Create(authOptions));
        services.AddSingleton<IOptions<DomainOptions>>(Options.Create(new DomainOptions()));
        services.AddSingleton<IOptions<SecurityLoggingOptions>>(Options.Create(new SecurityLoggingOptions { Enabled = false }));
        services.AddSingleton<ICredentialProtector, FakeCredentialProtector>();
        services.AddSingleton<ISigningKeyRing>(_ => TestSigningKeyRing.CreateDev());
        services.AddSingleton<ITokenBlacklistCache>(_ =>
            new MemoryTokenBlacklistCache(new MemoryCache(new MemoryCacheOptions())));

        // 生产装配路径：AddConstructibleService 守卫工厂（CurrentAopUser 守卫）
        services.AddConstructibleService<IAuthCenterOAuthRefreshTokenStore, OAuthRefreshTokenStoreAdapter>();
        services.AddConstructibleService<IAuthCenterOAuthSessionStore, OAuthSessionStoreAdapter>();
        services.AddConstructibleService<IAuthCenterOAuthTokenStateInspector, OAuthTokenStateAdapter>();
        services.AddConstructibleService<IAuthAccountService, AuthAccountService>();
        services.AddConstructibleService<IFreezeStateProvider, FreezeStateProvider>();
        services.AddConstructibleService<IFreezeService, FreezeService>();
        services.AddConstructibleService<ITokenService, TokenService>();

        var provider = services.BuildServiceProvider();
        DomainUser<TestUserInfo>.BindScope(provider);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("u-linkage", "联动测试") };
        return new LinkageHost { Provider = provider, User = user, Fsql = fsql };
    }

    private static RefreshTokenRecord NewRefresh(string tokenHash, string subject, string clientId = "c1", string? sessionId = "sid-1")
        => new(
            TokenHash: tokenHash,
            FamilyId: "fam-" + tokenHash,
            ClientId: clientId,
            Subject: subject,
            Scope: "openid profile",
            SessionId: sessionId,
            IssuedAt: DateTimeOffset.UtcNow,
            ExpiresAt: DateTimeOffset.UtcNow.AddDays(1),
            ConsumedAt: null,
            ReplacedByHash: null,
            RevokedAt: null,
            RevokedReason: null,
            FamilyExpiresAt: null);

    private static OidcSession NewSession(string sessionId, string subject)
        => new(
            SessionId: sessionId,
            Subject: subject,
            AuthTime: DateTimeOffset.UtcNow,
            Amr: new[] { "pwd" },
            Acr: "1",
            LastSeenUtc: DateTimeOffset.UtcNow);

    [Fact]
    public async Task TokenService_RevokeAllForUser_RevokesSessionsAndRefreshFamily_WithSessionTerminated()
    {
        using var host = CreateHost();
        var user = host.User;
        var sessions = user.Use<IAuthCenterOAuthSessionStore>();
        var refresh = user.Use<IAuthCenterOAuthRefreshTokenStore>();

        await sessions.SaveAsync(NewSession("sid-1", "u-link-1"), Ct);
        await refresh.StoreAsync(NewRefresh("hash-link-1", "u-link-1"), Ct);

        await user.Use<ITokenService>().RevokeAllForUserAsync("u-link-1", "admin-revoke", Ct);

        Assert.Null(await sessions.FindAsync("sid-1", Ct));
        var row = await user.Use<OAuthRefreshTokenEntityDataService>().GetByTokenHashAsync("hash-link-1", Ct);
        Assert.NotNull(row);
        Assert.NotNull(row!.RevokedAt);
        Assert.Equal("SessionTerminated", row.RevokedReason);
    }

    [Fact]
    public async Task AccountDisable_UpdateAsync_RevokesSessionsAndRefreshFamily_WithSubjectDisabled()
    {
        using var host = CreateHost();
        var user = host.User;
        var sessions = user.Use<IAuthCenterOAuthSessionStore>();
        var refresh = user.Use<IAuthCenterOAuthRefreshTokenStore>();
        var accounts = user.Use<IAuthAccountService>();

        var account = new AuthAccountEntity { UId = "u-link-2", IsEnabled = true, TokenVersion = 0 };
        await user.Use<AuthAccountEntityDataService>().CreateAsync(account, Ct);
        await sessions.SaveAsync(NewSession("sid-2", "u-link-2"), Ct);
        await refresh.StoreAsync(NewRefresh("hash-link-2", "u-link-2"), Ct);

        account.IsEnabled = false;
        await accounts.UpdateAsync(account, Ct);

        Assert.Null(await sessions.FindAsync("sid-2", Ct));
        var row = await user.Use<OAuthRefreshTokenEntityDataService>().GetByTokenHashAsync("hash-link-2", Ct);
        Assert.NotNull(row);
        Assert.NotNull(row!.RevokedAt);
        Assert.Equal("SubjectDisabled", row.RevokedReason);
    }

    [Fact]
    public async Task Freeze_FreezeAsync_RevokesSessionsAndRefreshFamily_WithSubjectDisabled()
    {
        using var host = CreateHost();
        var user = host.User;
        var sessions = user.Use<IAuthCenterOAuthSessionStore>();
        var refresh = user.Use<IAuthCenterOAuthRefreshTokenStore>();
        var accounts = user.Use<IAuthAccountService>();
        var freeze = user.Use<IFreezeService>();

        await user.Use<AuthAccountEntityDataService>().CreateAsync(
            new AuthAccountEntity { UId = "u-link-3", IsEnabled = true, TokenVersion = 0 }, Ct);
        await sessions.SaveAsync(NewSession("sid-3", "u-link-3"), Ct);
        await refresh.StoreAsync(NewRefresh("hash-link-3", "u-link-3"), Ct);

        Assert.NotNull(await accounts.GetByUIdAsync("u-link-3", Ct));
        await freeze.FreezeAsync("u-link-3", "risk", null, "linkage-test", "test", Ct);

        Assert.Null(await sessions.FindAsync("sid-3", Ct));
        var row = await user.Use<OAuthRefreshTokenEntityDataService>().GetByTokenHashAsync("hash-link-3", Ct);
        Assert.NotNull(row);
        Assert.NotNull(row!.RevokedAt);
        Assert.Equal("SubjectDisabled", row.RevokedReason);
    }
}
