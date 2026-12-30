using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using FreeSql;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.Permissions.Abstractions;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.28.0 收口用例：① P1-A 权限守卫经生产 <c>AddConstructibleService</c> 守卫工厂 + <c>User.Use&lt;T&gt;()</c> 解析
/// （真实 <see cref="DomainUser{TUserInfo}"/> + <c>BindScope</c>，不绕过 CurrentAopUser）；② P2-C SeedClients 只读补缺幂等。
/// </summary>
public class OAuthAdminGuardAndSeedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OAuthClientAdminService_PermissionChecker_ViaGuardFactory_IsGranted()
    {
        var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IFreeSql>(fsql);
            services.AddSingleton<UnitOfWorkManager>();
            services.AddSingleton<DomainScopeConcurrencyGuard>();
            services.AddSingleton<IEntityDAC<OAuthClientEntity>, FreeSqlEntityDAC<OAuthClientEntity>>();
            services.AddConstructibleService<IPermissionChecker, GuardedPermissionChecker>();
            services.AddConstructibleService<IOAuthClientAdminService, OAuthClientAdminService>();

            using var sp = services.BuildServiceProvider();
            DomainUser<TestUserInfo>.BindScope(sp);
            try
            {
                var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("u-guard", "权限守卫") };
                var service = user.Use<IOAuthClientAdminService>();
                var page = await service.ListAsync(Ct);
                Assert.NotNull(page);
            }
            finally
            {
                DomainUser<TestUserInfo>.UnBindScope();
            }
        }
        finally
        {
            fsql.Dispose();
        }
    }

    [Fact]
    public async Task OAuthClientAdminService_PermissionCheckerMissing_FailClosed_Forbidden()
    {
        var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IFreeSql>(fsql);
            services.AddSingleton<UnitOfWorkManager>();
            services.AddSingleton<DomainScopeConcurrencyGuard>();
            services.AddSingleton<IEntityDAC<OAuthClientEntity>, FreeSqlEntityDAC<OAuthClientEntity>>();
            services.AddConstructibleService<IOAuthClientAdminService, OAuthClientAdminService>();

            using var sp = services.BuildServiceProvider();
            DomainUser<TestUserInfo>.BindScope(sp);
            try
            {
                var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("u-guard2", "权限守卫") };
                var service = user.Use<IOAuthClientAdminService>();
                var ex = await Assert.ThrowsAsync<TKW.Framework.Domain.Exceptions.DomainException>(() => service.ListAsync(Ct));
                Assert.Equal(TKW.Framework.Domain.Exceptions.DomainException.ErrorCodes.Forbidden, ex.ErrorCode);
            }
            finally
            {
                DomainUser<TestUserInfo>.UnBindScope();
            }
        }
        finally
        {
            fsql.Dispose();
        }
    }

    [Fact]
    public async Task SeedOAuthClients_PreexistingClientId_SkipsWithoutOverwriting()
    {
        using var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql);
        var ds = user.Use<OAuthClientEntityDataService>();
        var now = DateTime.UtcNow;
        await ds.EntityCreateAsync(new OAuthClientEntity
        {
            ClientId = "seed-1",
            ClientType = 1,
            SecretHash = "sha256:" + new string('1', 64),
            AuthMethods = "[\"client_secret_basic\"]",
            RedirectUris = "[]",
            PostLogoutRedirectUris = "[]",
            GrantTypes = "[]",
            Scopes = "[]",
            Audiences = "[]",
            RequirePkce = true,
            Trusted = false,
            IsEnabled = false,   // 既有行禁用；seed 写 IsEnabled=true 也不得覆盖
            CreateTime = now,
            UpdateTime = now,
        }, Ct);

        var options = new AuthCenterOptions
        {
            OAuth = new OAuthProtocolOptions
            {
                SeedClients =
                [
                    new OAuthSeedClientOptions
                    {
                        ClientId = "seed-1",
                        ClientType = 1,
                        SecretHash = "sha256:" + new string('2', 64),
                        AuthMethods = ["client_secret_post"],
                        IsEnabled = true,
                    },
                ],
            },
        };

        var inserted = await AuthCenterExtensionInitializer<TestUserInfo>.SeedOAuthClientsAsync(user, options, null, Ct);

        Assert.Equal(0, inserted);
        var row = await ds.EntityGetAsync(r => r.ClientId == "seed-1", Ct);
        Assert.NotNull(row);
        Assert.False(row!.IsEnabled);
        Assert.Equal("sha256:" + new string('1', 64), row.SecretHash);   // 既有行权威，seed 不覆盖
        Assert.Equal("[\"client_secret_basic\"]", row.AuthMethods);
    }

    private sealed class GuardedPermissionChecker(IDomainUser user) : DomainServiceBase(user), IPermissionChecker
    {
        public Task<bool> IsGrantedAsync(string permissionName) => Task.FromResult(true);

        public Task<Dictionary<string, bool>> IsGrantedAsync(params string[] permissionNames)
        {
            var result = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (var name in permissionNames)
                result[name] = true;
            return Task.FromResult(result);
        }
    }
}
