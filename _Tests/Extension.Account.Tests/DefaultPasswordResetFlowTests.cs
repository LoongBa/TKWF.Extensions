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
/// DefaultPasswordResetFlow 测试（V0.6.0 帧内修复后）——发起/完成/防枚举/过期/幂等 + 密码管理器缺失容错。
/// <para>不手工注册 DataService：真实 DI + SQLite 基础设施 + DomainUser.BindScope，Flow 在真实拦截器帧内
/// 经 ambient 域用户解析具体 DataService；普通 DI 服务 IAccountPasswordManager 仍可缺失返回 false。</para>
/// </summary>
public class DefaultPasswordResetFlowTests
{
    private sealed class Fixture : IDisposable
    {
        public IFreeSql Fsql { get; }
        public ServiceProvider Provider { get; }
        public DomainUser<TestUserInfo> User { get; }
        public IPasswordResetFlow Flow { get; }
        public FakePasswordManager? Manager { get; }

        public Fixture(FakePasswordManager? manager = null)
        {
            Manager = manager;
            Fsql = new FreeSql.FreeSqlBuilder()
                .UseConnectionString(FreeSql.DataType.Sqlite, "Data Source=:memory:")
                .UseAutoSyncStructure(true)
                .Build();
            Fsql.CodeFirst.SyncStructure<PasswordResetCodeEntity>();

            var services = new ServiceCollection();
            services.AddLogging();
            new AccountExtensionInitializer<TestUserInfo>().ConfigureServices(services);
            if (manager is not null) services.AddSingleton<IAccountPasswordManager>(manager);
            services.AddSingleton<IFreeSql>(Fsql);
            services.AddSingleton<UnitOfWorkManager>();
            services.AddSingleton<DomainScopeConcurrencyGuard>();
            services.AddSingleton<IEntityDAC<PasswordResetCodeEntity>, FreeSqlEntityDAC<PasswordResetCodeEntity>>();

            Provider = services.BuildServiceProvider();
            DomainUser<TestUserInfo>.BindScope(Provider);
            User = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };
            Flow = Provider.GetRequiredService<IPasswordResetFlow>();
        }

        public Task<bool> InitiateAsync(string userName)
            => AccountTestHost.RunInFrameAsync(Provider, User, () => Flow.InitiateResetAsync(userName, CancellationToken.None));

        public Task<ResetResult> CompleteAsync(string userName, string code, string hash = "HASH", string salt = "SALT")
            => AccountTestHost.RunInFrameAsync(Provider, User, () => Flow.CompleteResetAsync(userName, code, hash, salt, CancellationToken.None));

        public PasswordResetCodeEntityDataService DataService => User.Use<PasswordResetCodeEntityDataService>();

        public void Dispose()
        {
            DomainUser<TestUserInfo>.UnBindScope();
            Provider.Dispose();
            Fsql.Dispose();
        }
    }

    private sealed class FakePasswordManager : IAccountPasswordManager
    {
        public bool UserExists { get; set; } = true;
        public bool SetResult { get; set; } = true;
        public string? SavedUserName { get; private set; }
        public string? SavedHash { get; private set; }

        public Task<bool> UserExistsAsync(string userName, CancellationToken ct) => Task.FromResult(UserExists);

        public Task<bool> SetPasswordAsync(string userName, string newClientHash, string salt, CancellationToken ct)
        {
            SavedUserName = userName;
            SavedHash = newClientHash;
            return Task.FromResult(SetResult);
        }
    }

    [Fact]
    public async Task InitiateReset_GeneratesCode_StoresToDatabase()
    {
        using var f = new Fixture(new FakePasswordManager());

        Assert.True(await f.InitiateAsync("alice"));
        Assert.Equal(1, f.Fsql.Select<PasswordResetCodeEntity>().Count());
        var saved = f.Fsql.Select<PasswordResetCodeEntity>().First();
        Assert.Equal("alice", saved.UserName);
        Assert.Equal(8, saved.ResetCode.Length);
    }

    [Fact]
    public async Task InitiateReset_NonExistentUser_ReturnsTrue_AntiEnumeration()
    {
        using var f = new Fixture(new FakePasswordManager { UserExists = false });

        Assert.True(await f.InitiateAsync("nobody"));
        Assert.Equal(0, f.Fsql.Select<PasswordResetCodeEntity>().Count());
    }

    [Fact]
    public async Task InitiateReset_NoPasswordManager_ReturnsFalse()
    {
        using var f = new Fixture();

        Assert.False(await f.InitiateAsync("alice"));
        Assert.Equal(0, f.Fsql.Select<PasswordResetCodeEntity>().Count());
    }

    [Fact]
    public async Task CompleteReset_ValidCode_SetsPassword_MarksUsed()
    {
        var manager = new FakePasswordManager();
        using var f = new Fixture(manager);
        await f.InitiateAsync("alice");
        var saved = f.Fsql.Select<PasswordResetCodeEntity>().First();

        var result = await f.CompleteAsync("alice", saved.ResetCode, "CLIENT_HASH", "SALT");

        Assert.True(result.Success, $"重置失败: {result.Message}");
        Assert.Equal("alice", manager.SavedUserName);
        Assert.Equal("CLIENT_HASH", manager.SavedHash);
        var updated = await f.DataService.GetByUserNameAndCodeAsync("alice", saved.ResetCode, CancellationToken.None);
        Assert.NotNull(updated);
        Assert.True(updated!.IsUsed);
    }

    [Fact]
    public async Task CompleteReset_WrongCode_ReturnsFailure()
    {
        using var f = new Fixture(new FakePasswordManager());
        await f.InitiateAsync("alice");

        var result = await f.CompleteAsync("alice", "WRONG000");

        Assert.False(result.Success);
        Assert.NotNull(result.Message);
    }

    [Fact]
    public async Task CompleteReset_UsedCode_ReturnsFailure_NoDoubleConsume()
    {
        var manager = new FakePasswordManager();
        using var f = new Fixture(manager);
        await f.InitiateAsync("alice");
        var saved = f.Fsql.Select<PasswordResetCodeEntity>().First();

        await f.CompleteAsync("alice", saved.ResetCode, "HASH1");
        var second = await f.CompleteAsync("alice", saved.ResetCode, "HASH2");

        Assert.False(second.Success);
        Assert.NotEqual("HASH2", manager.SavedHash);
    }

    [Fact]
    public async Task CompleteReset_ExpiredCode_ReturnsFailure()
    {
        using var f = new Fixture(new FakePasswordManager());
        await f.DataService.SaveAsync(new PasswordResetCodeEntity
        {
            UserName = "alice",
            ResetCode = "EXPIRED1",
            ExpireTime = DateTime.Now.AddMinutes(-1)
        }, CancellationToken.None);

        Assert.False((await f.CompleteAsync("alice", "EXPIRED1")).Success);
    }

    [Fact]
    public async Task CompleteReset_SetPasswordFails_CodeStillMarkedUsed_NoReplay()
    {
        var manager = new FakePasswordManager { SetResult = false };
        using var f = new Fixture(manager);
        await f.InitiateAsync("alice");
        var saved = f.Fsql.Select<PasswordResetCodeEntity>().First();

        var result = await f.CompleteAsync("alice", saved.ResetCode);

        Assert.False(result.Success);
        var updated = await f.DataService.GetByUserNameAndCodeAsync("alice", saved.ResetCode, CancellationToken.None);
        Assert.NotNull(updated);
        Assert.True(updated!.IsUsed);
    }

    [Fact]
    public async Task CompleteReset_NoPasswordManager_ReturnsFailure()
    {
        using var f = new Fixture();

        var result = await f.CompleteAsync("alice", "ANY");

        Assert.False(result.Success);
        Assert.Equal("密码重置未启用", result.Message);
    }

    [Fact]
    public async Task OutOfFrame_Initiate_ThrowsFailClosed()
    {
        using var f = new Fixture(new FakePasswordManager());
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Flow.InitiateResetAsync("alice", CancellationToken.None));
    }

    [Fact]
    public async Task OutOfFrame_Complete_ThrowsFailClosed()
    {
        using var f = new Fixture(new FakePasswordManager());
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.Flow.CompleteResetAsync("alice", "ANY", "HASH", "SALT", CancellationToken.None));
    }
}
