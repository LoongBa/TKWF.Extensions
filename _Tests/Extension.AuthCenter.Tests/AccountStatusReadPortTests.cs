using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// C4（EduPlatform A″ restorer）：无 AOP 帧只读账号状态端口 <see cref="IAccountStatusReadPort"/> 用例——
/// 真实 SQLite 内存 + 真实 FreeSqlEntityDAC（可经 DI 解析，无 DomainUser/BindScope/无 AOP 帧）；
/// 另锁 port 活跃冻结判定与 <see cref="FreezeService"/>（谓词单源 <see cref="AccountFreezePredicates"/>）语义等价。
/// </summary>
public class AccountStatusReadPortTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static (IFreeSql Fsql, FreeSqlEntityDAC<AuthAccountEntity> Accounts, FreeSqlEntityDAC<AuthAccountFreezeEntity> Freezes, AccountStatusReadPort Port) CreateHost()
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var uow = new UnitOfWorkManager(fsql);
        var guard = new DomainScopeConcurrencyGuard();
        var accounts = new FreeSqlEntityDAC<AuthAccountEntity>(uow, guard);
        var freezes = new FreeSqlEntityDAC<AuthAccountFreezeEntity>(uow, guard);
        return (fsql, accounts, freezes, new AccountStatusReadPort(accounts, freezes));
    }

    private static Task SeedAccountAsync(FreeSqlEntityDAC<AuthAccountEntity> dac, string uid, bool enabled = true)
        => dac.InsertAsync(new AuthAccountEntity { UId = uid, IsEnabled = enabled });

    private static Task SeedFreezeAsync(
        FreeSqlEntityDAC<AuthAccountFreezeEntity> dac, string uid, DateTime? freezeEnd = null,
        DateTime? releasedAt = null, int scope = 0, string reason = "manual")
        => dac.InsertAsync(new AuthAccountFreezeEntity
        {
            UId = uid,
            Reason = reason,
            Scope = scope,
            Source = "test",
            FreezeEnd = freezeEnd,
            ReleasedAt = releasedAt,
            CreatedAt = Now.AddMinutes(-1),
        });

    [Fact]
    public async Task GetStatusAsync_NoAopFrame_ResolvesAccountState()
    {
        var (_, accounts, freezes, port) = CreateHost();
        await SeedAccountAsync(accounts, "u-enabled");
        await SeedAccountAsync(accounts, "u-disabled", enabled: false);

        // 直接调用（无 DomainUser、无 BindScope、无 User.Use 域帧）
        Assert.True((await port.GetStatusAsync("u-enabled", TestContext.Current.CancellationToken)).IsActive);
        var disabled = await port.GetStatusAsync("u-disabled", TestContext.Current.CancellationToken);
        Assert.False(disabled.IsActive);
        Assert.True(disabled.Exists);
        Assert.False(disabled.IsEnabled);
        var missing = await port.GetStatusAsync("u-missing", TestContext.Current.CancellationToken);
        Assert.False(missing.Exists);
        Assert.False(missing.IsActive);
        Assert.False(missing.IsFrozen);
    }

    [Fact]
    public async Task GetStatusAsync_ActiveFreeze_FailsActive_ExpiredOrReleasedIgnored()
    {
        var (_, accounts, freezes, port) = CreateHost();
        foreach (var uid in new[] { "u-active", "u-expired", "u-released", "u-future", "u-other-freeze" })
            await SeedAccountAsync(accounts, uid);

        await SeedFreezeAsync(freezes, "u-active");                               // 永久冻结
        await SeedFreezeAsync(freezes, "u-expired", freezeEnd: DateTime.UtcNow.AddMinutes(-5));
        await SeedFreezeAsync(freezes, "u-released", releasedAt: DateTime.UtcNow.AddMinutes(-1));
        await SeedFreezeAsync(freezes, "u-future", freezeEnd: DateTime.UtcNow.AddHours(1));
        await SeedFreezeAsync(freezes, "u-elsewhere");                            // 其他账号冻结不影响

        Assert.True((await port.GetStatusAsync("u-active", TestContext.Current.CancellationToken)).IsFrozen);
        Assert.False((await port.GetStatusAsync("u-expired", TestContext.Current.CancellationToken)).IsFrozen);
        Assert.False((await port.GetStatusAsync("u-released", TestContext.Current.CancellationToken)).IsFrozen);
        Assert.True((await port.GetStatusAsync("u-future", TestContext.Current.CancellationToken)).IsFrozen);
        Assert.False((await port.GetStatusAsync("u-other-freeze", TestContext.Current.CancellationToken)).IsFrozen);
        Assert.False((await port.GetStatusAsync("u-elsewhere", TestContext.Current.CancellationToken)).IsActive); // 其他账号的冻结不影响本账号（u-elsewhere 自身冻结）
    }

    /// <summary>生产 DI 形态回归：开放泛型 SetEntityDAC（IEntityDAC&lt;&gt; + IEntityReadOnlyDAC&lt;&gt; forwarder）+ 能力组真实注册
    /// + ValidateScopes/ValidateOnBuild → scope 解析 <see cref="IAccountStatusReadPort"/>（无帧）并可用（锁 forwarder 表达式翻译与生命周期）。</summary>
    [Fact]
    public async Task ProductionDi_SetEntityDAC_And_CapabilityRegistration_ResolvesScopedPort_NoFrame()
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var services = new ServiceCollection();
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        services.SetEntityDAC(typeof(FreeSqlEntityDAC<>));

        var reg = AuthCenterCapabilityGroups.Registrations.Single(r => r.ServiceType == typeof(IAccountStatusReadPort));
        reg.Register(services);

        using var sp = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });
        Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<IAccountStatusReadPort>()); // Scoped 不可从根解析（生命周期守卫）

        using (var seedScope = sp.CreateScope())
        {
            var dac = seedScope.ServiceProvider.GetRequiredService<IEntityDAC<AuthAccountEntity>>();
            await dac.InsertAsync(new AuthAccountEntity { UId = "u-di", IsEnabled = true });
        }

        using var scope = sp.CreateScope();
        var port = scope.ServiceProvider.GetRequiredService<IAccountStatusReadPort>();
        Assert.IsType<AccountStatusReadPort>(port);
        var status = await port.GetStatusAsync("u-di", TestContext.Current.CancellationToken);
        Assert.True(status.IsActive);
    }

    [Fact]
    public async Task GetStatusAsync_EmptyUid_FailsLoud()
    {
        var (_, _, _, port) = CreateHost();
        await Assert.ThrowsAsync<ArgumentException>(() => port.GetStatusAsync("  ", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetStatusAsync_IsFrozen_MatchesFreezeServiceSemantics()
    {
        var (fsql, accounts, freezes, port) = CreateHost();
        await SeedAccountAsync(accounts, "u-matrix");
        await SeedAccountAsync(accounts, "u-matrix-2");

        // 矩阵：无冻结 / 活跃永久 / 活跃未到期 / 已过期 / 已释放 / 其他账号
        await SeedFreezeAsync(freezes, "u-matrix-2");
        await SeedFreezeAsync(freezes, "u-matrix-2", reason: "risk", freezeEnd: DateTime.UtcNow.AddMinutes(-1));
        await SeedFreezeAsync(freezes, "u-matrix-2", reason: "released", releasedAt: DateTime.UtcNow.AddMinutes(-1));
        await SeedFreezeAsync(freezes, "u-matrix-2", reason: "future", freezeEnd: DateTime.UtcNow.AddMinutes(30));

        var stub = AuthenticationTestHost.CreateStub(fsql, register: (services, user) =>
            services.AddSingleton<IFreezeService>(new FreezeService(
                user, Options.Create(new SecurityLoggingOptions()), NullLogger<FreezeService>.Instance)));
        var freezeService = stub.GetService<IFreezeService>();

        foreach (var uid in new[] { "u-matrix", "u-matrix-2" })
        {
            var portResult = await port.GetStatusAsync(uid, TestContext.Current.CancellationToken);
            var freezeResult = await freezeService.IsFrozenAsync(uid, scope: null, TestContext.Current.CancellationToken);
            Assert.Equal(freezeResult, portResult.IsFrozen);
        }
    }

    [Fact]
    public async Task CapabilityGroup_Registers_IAccountStatusReadPort_Scoped_ResolvableWithoutFrame()
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var services = new ServiceCollection();
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        services.AddSingleton<IEntityReadOnlyDAC<AuthAccountEntity>>(sp =>
            new FreeSqlEntityDAC<AuthAccountEntity>(
                sp.GetRequiredService<UnitOfWorkManager>(), sp.GetRequiredService<DomainScopeConcurrencyGuard>()));
        services.AddSingleton<IEntityReadOnlyDAC<AuthAccountFreezeEntity>>(sp =>
            new FreeSqlEntityDAC<AuthAccountFreezeEntity>(
                sp.GetRequiredService<UnitOfWorkManager>(), sp.GetRequiredService<DomainScopeConcurrencyGuard>()));

        var reg = AuthCenterCapabilityGroups.Registrations.Single(r => r.ServiceType == typeof(IAccountStatusReadPort));
        Assert.Equal(AuthCenterCapabilityGroups.Account, reg.Group);
        Assert.Equal(typeof(AccountStatusReadPort), reg.ImplementationType);

        reg.Register(services);
        var registration = services.Single(d => d.ServiceType == typeof(IAccountStatusReadPort));
        Assert.Equal(ServiceLifetime.Scoped, registration.Lifetime);

        using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var port = scope.ServiceProvider.GetRequiredService<IAccountStatusReadPort>();
        Assert.IsType<AccountStatusReadPort>(port);
        var status = await port.GetStatusAsync("u-none", TestContext.Current.CancellationToken);
        Assert.False(status.Exists);
    }
}
