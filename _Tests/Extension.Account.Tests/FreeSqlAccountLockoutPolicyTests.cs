using System;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Core.AuthController;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.Account.Tests;

/// <summary>
/// FreeSqlAccountLockoutPolicy 测试（V0.6.0 帧内修复后）——锁定判定/失败递增/成功重置/解锁/过期。
/// <para>不手工注册 DataService：真实 DI + FreeSql SQLite 基础设施 + DomainUser.BindScope，
/// 策略经 StaticDomainInterceptor 真实拦截器帧内 ambient 域用户解析具体 DataService。</para>
/// </summary>
public class FreeSqlAccountLockoutPolicyTests
{
    private sealed class Fixture : IDisposable
    {
        public IFreeSql Fsql { get; }
        public ServiceProvider Provider { get; }
        public DomainUser<TestUserInfo> User { get; }
        public IAccountLockoutPolicy Policy { get; }

        public Fixture(AccountOptions? options = null)
        {
            Fsql = new FreeSql.FreeSqlBuilder()
                .UseConnectionString(FreeSql.DataType.Sqlite, "Data Source=:memory:")
                .UseAutoSyncStructure(true)
                .Build();
            Fsql.CodeFirst.SyncStructure<AccountLockoutEntity>();

            var services = new ServiceCollection();
            services.AddLogging();
            new AccountExtensionInitializer<TestUserInfo>().ConfigureServices(services);
            services.Configure<AccountOptions>(o =>
            {
                if (options is null) return;
                o.MaxFailedAttempts = options.MaxFailedAttempts;
                o.DefaultLockoutMinutes = options.DefaultLockoutMinutes;
                o.ResetCodeValidityMinutes = options.ResetCodeValidityMinutes;
                o.IsEnabled = options.IsEnabled;
            });
            services.AddSingleton<IFreeSql>(Fsql);
            services.AddSingleton<UnitOfWorkManager>();
            services.AddSingleton<DomainScopeConcurrencyGuard>();
            services.AddSingleton<IEntityDAC<AccountLockoutEntity>, FreeSqlEntityDAC<AccountLockoutEntity>>();

            Provider = services.BuildServiceProvider();
            DomainUser<TestUserInfo>.BindScope(Provider);
            User = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };
            Policy = Provider.GetRequiredService<IAccountLockoutPolicy>();
        }

        public Task<T> InFrame<T>(Func<IAccountLockoutPolicy, Task<T>> action)
            => AccountTestHost.RunInFrameAsync(Provider, User, () => action(Policy));

        public Task InFrame(Func<IAccountLockoutPolicy, Task> action)
            => AccountTestHost.RunInFrameAsync(Provider, User, () => action(Policy));

        public AccountLockoutEntityDataService DataService => User.Use<AccountLockoutEntityDataService>();

        public void Dispose()
        {
            DomainUser<TestUserInfo>.UnBindScope();
            Provider.Dispose();
            Fsql.Dispose();
        }
    }

    [Fact]
    public async Task IsLocked_NoRecord_ReturnsFalse()
    {
        using var f = new Fixture();
        Assert.False(await f.InFrame(p => p.IsLockedAsync("alice", CancellationToken.None)));
    }

    [Fact]
    public async Task FailedLogin_BelowThreshold_NotLocked()
    {
        using var f = new Fixture(new AccountOptions { MaxFailedAttempts = 5 });
        await f.InFrame(async p =>
        {
            await p.OnFailedLoginAsync("alice", CancellationToken.None);
            await p.OnFailedLoginAsync("alice", CancellationToken.None);
        });

        Assert.False(await f.InFrame(p => p.IsLockedAsync("alice", CancellationToken.None)));
        var rec = await f.DataService.GetByUserNameAsync("alice", CancellationToken.None);
        Assert.NotNull(rec);
        Assert.Equal(2, rec!.FailedCount);
        Assert.Null(rec.LockoutEnd);
    }

    [Fact]
    public async Task FailedLogin_ReachesThreshold_Locks()
    {
        using var f = new Fixture(new AccountOptions { MaxFailedAttempts = 3, DefaultLockoutMinutes = 15 });
        await f.InFrame(async p =>
        {
            for (var i = 0; i < 3; i++)
                await p.OnFailedLoginAsync("alice", CancellationToken.None);
        });

        Assert.True(await f.InFrame(p => p.IsLockedAsync("alice", CancellationToken.None)));
        var rec = await f.DataService.GetByUserNameAsync("alice", CancellationToken.None);
        Assert.NotNull(rec);
        Assert.NotNull(rec!.LockoutEnd);
        Assert.True(rec.LockoutEnd > DateTime.Now);
    }

    [Fact]
    public async Task SuccessfulLogin_ResetsLockout()
    {
        using var f = new Fixture(new AccountOptions { MaxFailedAttempts = 3 });
        await f.InFrame(async p =>
        {
            for (var i = 0; i < 4; i++)
                await p.OnFailedLoginAsync("alice", CancellationToken.None);
            Assert.True(await p.IsLockedAsync("alice", CancellationToken.None));
            await p.OnSuccessfulLoginAsync("alice", CancellationToken.None);
        });

        Assert.False(await f.InFrame(p => p.IsLockedAsync("alice", CancellationToken.None)));
        Assert.Null(await f.DataService.GetByUserNameAsync("alice", CancellationToken.None));
    }

    [Fact]
    public async Task Unlock_DeletesRecord()
    {
        using var f = new Fixture(new AccountOptions { MaxFailedAttempts = 2 });
        await f.InFrame(async p =>
        {
            await p.OnFailedLoginAsync("alice", CancellationToken.None);
            await p.OnFailedLoginAsync("alice", CancellationToken.None);
            Assert.True(await p.IsLockedAsync("alice", CancellationToken.None));
            await p.UnlockAsync("alice", CancellationToken.None);
        });

        Assert.False(await f.InFrame(p => p.IsLockedAsync("alice", CancellationToken.None)));
        Assert.Null(await f.DataService.GetByUserNameAsync("alice", CancellationToken.None));
    }

    [Fact]
    public async Task IsLocked_ExpiredLockout_ReturnsFalse()
    {
        using var f = new Fixture();
        await f.DataService.UpsertAsync(new AccountLockoutEntity
        {
            UserName = "alice",
            FailedCount = 1,
            LockoutEnd = DateTime.Now.AddMinutes(-1)
        }, CancellationToken.None);

        Assert.False(await f.InFrame(p => p.IsLockedAsync("alice", CancellationToken.None)));
    }

    [Fact]
    public async Task FailedLogin_AfterLockoutExpiry_StartsCountingAgain()
    {
        using var f = new Fixture(new AccountOptions { MaxFailedAttempts = 2 });
        await f.DataService.UpsertAsync(new AccountLockoutEntity
        {
            UserName = "alice",
            FailedCount = 1,
            LockoutEnd = DateTime.Now.AddMinutes(-1)
        }, CancellationToken.None);

        await f.InFrame(p => p.OnFailedLoginAsync("alice", CancellationToken.None));

        var rec = await f.DataService.GetByUserNameAsync("alice", CancellationToken.None);
        Assert.NotNull(rec);
        Assert.Equal(2, rec!.FailedCount);
    }

    [Fact]
    public async Task OutOfFrame_IsLockedAsync_ThrowsFailClosed()
    {
        using var f = new Fixture();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.Policy.IsLockedAsync("alice", CancellationToken.None));
    }
}
