using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.BackgroundJobs;
using TKWF.Ext.SecurityLog;
using TKWF.Ext.Testing.Shared;
using Xunit;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.28.0（标准协议面 v1 2a）配置/调度/审计常量测试：
/// <c>TryScheduleSessionCleanupAsync</c>（OAuth.Cleanup：Enabled/Cron/BatchSize/MaxRounds 与 Provider 缺失告警路径）、
/// <c>SeedClients</c> 只读补缺校验与实体映射、<c>SecurityLogEventTypes</c> v0.28.0 加性常量。
/// <para>诊断 AC-DIAG-010~013 与 OAuth 配置校验见 <see cref="AuthCenterStartupDiagnosticsTests"/>。</para>
/// </summary>
public class OAuthProtocolDiagnosticsTests
{
    // ── OAuth 会话过期清理周期调度（TryScheduleSessionCleanupAsync） ──

    [Fact]
    public async Task TryScheduleSessionCleanupAsync_EnabledWithManager_EnqueuesOAuthSessionCleanupJob()
    {
        var manager = new FakeRecurringManager();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions<AuthCenterOptions>().Configure(o =>
        {
            o.OAuth.Cleanup.Enabled = true;
            o.OAuth.Cleanup.Cron = "0 4 * * *";
        });
        services.AddSingleton<IRecurringBackgroundJobManager>(manager);
        using var sp = services.BuildServiceProvider();

        Assert.True(await AuthCenterExtensionInitializer<TestUserInfo>.TryScheduleSessionCleanupAsync(sp));
        var enqueued = Assert.Single(manager.Enqueued);
        Assert.Equal(typeof(OAuthSessionCleanupJob), enqueued.JobType);
        Assert.Equal("0 4 * * *", enqueued.Cron);
    }

    [Fact]
    public async Task TryScheduleSessionCleanupAsync_Disabled_ReturnsFalseWithoutEnqueue()
    {
        var manager = new FakeRecurringManager();
        var services = new ServiceCollection();
        services.AddOptions<AuthCenterOptions>().Configure(o => o.OAuth.Cleanup.Enabled = false);
        services.AddSingleton<IRecurringBackgroundJobManager>(manager);
        using var sp = services.BuildServiceProvider();

        Assert.False(await AuthCenterExtensionInitializer<TestUserInfo>.TryScheduleSessionCleanupAsync(sp));
        Assert.Empty(manager.Enqueued);
    }

    [Fact]
    public async Task TryScheduleSessionCleanupAsync_NoManager_ReturnsFalseWithoutThrowing()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions<AuthCenterOptions>();
        using var sp = services.BuildServiceProvider();

        Assert.False(await AuthCenterExtensionInitializer<TestUserInfo>.TryScheduleSessionCleanupAsync(sp));
    }

    [Fact]
    public async Task TryScheduleSessionCleanupAsync_BlankCron_ThrowsArgumentException()
    {
        var services = new ServiceCollection();
        services.AddOptions<AuthCenterOptions>().Configure(o => o.OAuth.Cleanup.Cron = " ");
        using var sp = services.BuildServiceProvider();

        var ex = await Assert.ThrowsAsync<ArgumentException>(
            () => AuthCenterExtensionInitializer<TestUserInfo>.TryScheduleSessionCleanupAsync(sp));
        Assert.Contains("OAuth.Cleanup.Cron", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(500, 0)]
    public async Task TryScheduleSessionCleanupAsync_InvalidBatchParameters_ThrowsArgumentOutOfRange(int batchSize, int maxRounds)
    {
        var services = new ServiceCollection();
        services.AddOptions<AuthCenterOptions>().Configure(o =>
        {
            o.OAuth.Cleanup.BatchSize = batchSize;
            o.OAuth.Cleanup.MaxRounds = maxRounds;
        });
        using var sp = services.BuildServiceProvider();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => AuthCenterExtensionInitializer<TestUserInfo>.TryScheduleSessionCleanupAsync(sp));
    }

    // ── SeedClients 校验（不接受明文 secret；Public 规则；client_credentials 需 Audiences） ──

    private const string ValidHash = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void ValidateSeedClient_ValidConfidential_DoesNotThrow()
    {
        var seed = new OAuthSeedClientOptions
        {
            ClientId = "svc-a",
            ClientType = 1,
            SecretHash = ValidHash,
            AuthMethods = ["client_secret_post"],
            GrantTypes = ["client_credentials"],
            Audiences = ["api-a"],
        };

        AuthCenterExtensionInitializer<TestUserInfo>.ValidateSeedClient(seed);
    }

    [Fact]
    public void ValidateSeedClient_ValidPublic_DoesNotThrow()
    {
        var seed = new OAuthSeedClientOptions
        {
            ClientId = "spa-a",
            ClientType = 2,
            SecretHash = null,
            AuthMethods = ["none"],
            GrantTypes = ["authorization_code"],
            RedirectUris = ["https://app.example.com/callback"],
        };

        AuthCenterExtensionInitializer<TestUserInfo>.ValidateSeedClient(seed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateSeedClient_BlankClientId_Throws(string clientId)
    {
        var seed = new OAuthSeedClientOptions { ClientId = clientId, SecretHash = ValidHash };

        Assert.Throws<ArgumentException>(() => AuthCenterExtensionInitializer<TestUserInfo>.ValidateSeedClient(seed));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void ValidateSeedClient_InvalidClientType_Throws(int clientType)
    {
        var seed = new OAuthSeedClientOptions { ClientId = "c1", ClientType = clientType, SecretHash = ValidHash };

        Assert.Throws<ArgumentOutOfRangeException>(() => AuthCenterExtensionInitializer<TestUserInfo>.ValidateSeedClient(seed));
    }

    [Fact]
    public void ValidateSeedClient_PublicWithSecret_Throws()
    {
        var seed = new OAuthSeedClientOptions
        {
            ClientId = "spa-a",
            ClientType = 2,
            SecretHash = ValidHash,
            AuthMethods = ["none"],
        };

        var ex = Assert.Throws<ArgumentException>(() => AuthCenterExtensionInitializer<TestUserInfo>.ValidateSeedClient(seed));
        Assert.Contains("SecretHash", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateSeedClient_PublicWithoutNoneAuthMethod_Throws()
    {
        var seed = new OAuthSeedClientOptions
        {
            ClientId = "spa-a",
            ClientType = 2,
            AuthMethods = ["client_secret_post"],
        };

        var ex = Assert.Throws<ArgumentException>(() => AuthCenterExtensionInitializer<TestUserInfo>.ValidateSeedClient(seed));
        Assert.Contains("none", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("plain-text-secret")]
    [InlineData("sha256:short")]
    [InlineData("sha256:zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public void ValidateSeedClient_ConfidentialInvalidSecretHash_Throws(string? secretHash)
    {
        var seed = new OAuthSeedClientOptions
        {
            ClientId = "svc-a",
            ClientType = 1,
            SecretHash = secretHash,
            AuthMethods = ["client_secret_post"],
        };

        var ex = Assert.Throws<ArgumentException>(() => AuthCenterExtensionInitializer<TestUserInfo>.ValidateSeedClient(seed));
        Assert.Contains("sha256:", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateSeedClient_ConfidentialNoneAuthMethod_Throws()
    {
        var seed = new OAuthSeedClientOptions
        {
            ClientId = "svc-a",
            ClientType = 1,
            SecretHash = ValidHash,
            AuthMethods = ["none"],
        };

        Assert.Throws<ArgumentException>(() => AuthCenterExtensionInitializer<TestUserInfo>.ValidateSeedClient(seed));
    }

    [Fact]
    public void ValidateSeedClient_ClientCredentialsWithoutAudiences_Throws()
    {
        var seed = new OAuthSeedClientOptions
        {
            ClientId = "svc-a",
            ClientType = 1,
            SecretHash = ValidHash,
            AuthMethods = ["client_secret_post"],
            GrantTypes = ["client_credentials"],
            Audiences = [],
        };

        var ex = Assert.Throws<ArgumentException>(() => AuthCenterExtensionInitializer<TestUserInfo>.ValidateSeedClient(seed));
        Assert.Contains("Audiences", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateSeedClients_DuplicateClientId_Throws()
    {
        var seeds = new List<OAuthSeedClientOptions>
        {
            new() { ClientId = "dup", ClientType = 1, SecretHash = ValidHash, AuthMethods = ["client_secret_post"] },
            new() { ClientId = "dup", ClientType = 1, SecretHash = ValidHash, AuthMethods = ["client_secret_post"] },
        };

        var ex = Assert.Throws<ArgumentException>(
            () => AuthCenterExtensionInitializer<TestUserInfo>.ValidateSeedClients(seeds));
        Assert.Contains("dup", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateSeedClients_NullOrEmpty_DoesNotThrow()
    {
        AuthCenterExtensionInitializer<TestUserInfo>.ValidateSeedClients(null);
        AuthCenterExtensionInitializer<TestUserInfo>.ValidateSeedClients([]);
    }

    // ── SeedClients 实体映射（JSON 数组列固定序列化；Public SecretHash 为 null；UTC 时间） ──

    [Fact]
    public void ToSeedClientEntity_MapsAllFieldsAndSerializesJsonArrays()
    {
        var seed = new OAuthSeedClientOptions
        {
            ClientId = " svc-a ",
            ClientType = 1,
            SecretHash = ValidHash,
            AuthMethods = ["client_secret_basic", "client_secret_post"],
            RedirectUris = ["https://app.example.com/cb"],
            PostLogoutRedirectUris = ["https://app.example.com/logout"],
            GrantTypes = ["authorization_code", "refresh_token"],
            Scopes = ["openid", "profile"],
            Audiences = ["api-a"],
            RequirePkce = false,
            Trusted = true,
            IsEnabled = false,
        };

        var entity = AuthCenterExtensionInitializer<TestUserInfo>.ToSeedClientEntity(seed);

        Assert.Equal("svc-a", entity.ClientId);
        Assert.Equal(1, entity.ClientType);
        Assert.Equal(ValidHash, entity.SecretHash);
        Assert.Equal(new[] { "client_secret_basic", "client_secret_post" }, JsonSerializer.Deserialize<string[]>(entity.AuthMethods)!);
        Assert.Equal(new[] { "https://app.example.com/cb" }, JsonSerializer.Deserialize<string[]>(entity.RedirectUris)!);
        Assert.Equal(new[] { "https://app.example.com/logout" }, JsonSerializer.Deserialize<string[]>(entity.PostLogoutRedirectUris)!);
        Assert.Equal(new[] { "authorization_code", "refresh_token" }, JsonSerializer.Deserialize<string[]>(entity.GrantTypes)!);
        Assert.Equal(new[] { "openid", "profile" }, JsonSerializer.Deserialize<string[]>(entity.Scopes)!);
        Assert.Equal(new[] { "api-a" }, JsonSerializer.Deserialize<string[]>(entity.Audiences)!);
        Assert.False(entity.RequirePkce);
        Assert.True(entity.Trusted);
        Assert.False(entity.IsEnabled);
        Assert.Equal(DateTimeKind.Utc, entity.CreateTime.Kind);
        Assert.Equal(DateTimeKind.Utc, entity.UpdateTime.Kind);
    }

    [Fact]
    public void ToSeedClientEntity_PublicClient_SecretHashNull_EmptyArraysAsEmptyJson()
    {
        var seed = new OAuthSeedClientOptions
        {
            ClientId = "spa-a",
            ClientType = 2,
            SecretHash = null,
            AuthMethods = ["none"],
        };

        var entity = AuthCenterExtensionInitializer<TestUserInfo>.ToSeedClientEntity(seed);

        Assert.Null(entity.SecretHash);
        Assert.Equal("[\"none\"]", entity.AuthMethods);
        Assert.Equal("[]", entity.RedirectUris);
        Assert.Equal("[]", entity.PostLogoutRedirectUris);
        Assert.Equal("[]", entity.GrantTypes);
        Assert.Equal("[]", entity.Scopes);
        Assert.Equal("[]", entity.Audiences);
        Assert.True(entity.IsEnabled);
    }

    // ── SecurityLog.Abstractions 加性常量（v0.28.0 2a） ──

    [Fact]
    public void SecurityLogEventTypes_V0280AdditiveConstants_HaveExpectedValues()
    {
        Assert.Equal("TokenRevoked", SecurityLogEventTypes.TokenRevoked);
        Assert.Equal("SessionTerminated", SecurityLogEventTypes.SessionTerminated);
        Assert.Equal("ClientAuthFailed", SecurityLogEventTypes.ClientAuthFailed);
        Assert.Equal("ClientRegistered", SecurityLogEventTypes.ClientRegistered);
        Assert.Equal("ClientSecretRotated", SecurityLogEventTypes.ClientSecretRotated);
        Assert.Equal("ClientUpdated", SecurityLogEventTypes.ClientUpdated);
        Assert.Equal("ClientDeleted", SecurityLogEventTypes.ClientDeleted);
        // 既有值不变
        Assert.Equal("Login", SecurityLogEventTypes.Login);
        Assert.Equal("Failed", SecurityLogEventTypes.ResultFailed);
        Assert.Equal("Authorization", SecurityLogEventTypes.CategoryAuthorization);
    }

    // ── helpers ──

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
}
