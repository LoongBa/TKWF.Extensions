using System;
using System.Collections.Generic;
using System.Data;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.Transactions;
using TKWF.Ext.AuthCenter.DTOs;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.25.0 WP-E：<see cref="IAccountProvisioningService"/>（单 UoW 幂等账号供应门面）与
/// <see cref="IAuthAccountService.SetPasswordAsync(string, string, string, bool, CancellationToken)"/> 新重载用例。
/// <para>事务断言按本仓约定走 Recording 模式（docs/测试约定-SQLite物理事务与Noop限制.md §2.2：SQLite 单写者锁 +
/// uow/池连接不一致 → 不搭真实 FreeSqlTransactionManager；物理原子性归 PostgreSQL/生产路径）——
/// 只断言 <c>BeginAsync/CommitAsync/RollbackAsync</c> 调用序列，不断言 SQLite 上的「无孤儿账号」。</para>
/// </summary>
public class AccountProvisioningServiceTests
{
    // ── 辅助 ──────────────────────────────────────────────────────────

    private static string ClientHash(string password, string saltHex)
        => Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromHexString(saltHex), 600_000, HashAlgorithmName.SHA256, 32));

    private static string NewSalt() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static TestHost CreateHost(
        Action<AuthCenterOptions>? configure = null,
        bool withRecordingTransaction = false,
        Func<IAuthFactorService, IAuthFactorService>? replaceFactors = null)
    {
        var authOptions = new AuthCenterOptions();
        configure?.Invoke(authOptions);
        var domainOptions = new DomainOptions();
        var protector = new FakeCredentialProtector();
        var recording = withRecordingTransaction ? new RecordingTransactionManager() : null;
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var user = new StubDomainUser();

        AuthenticationTestHost.CreateStub(fsql, user, register: (services, u) =>
        {
            IAuthFactorService factors = new AuthFactorService(
                u, Options.Create(new SecurityLoggingOptions()), NullLogger<AuthFactorService>.Instance);
            services.AddSingleton<IAuthFactorService>(replaceFactors?.Invoke(factors) ?? factors);
            services.AddSingleton<IFreezeService>(new FreezeService(
                u, Options.Create(new SecurityLoggingOptions()), NullLogger<FreezeService>.Instance));
            services.AddSingleton<IFreezeStateProvider>(new FreezeStateProvider(u));
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(u));
            services.AddSingleton<IAuthAccountService>(new AuthAccountService(
                u, Options.Create(domainOptions), Options.Create(authOptions), protector));
            // v0.26.0 WP-C：写核经 User.Use<IAccountCredentialService>/ICredentialWriteCore 懒加载（单实现双注册）
            services.AddSingleton<IAccountCredentialService>(sp => new AccountCredentialService(
                u, Options.Create(domainOptions), Options.Create(authOptions), protector, sp,
                NullLogger<AccountCredentialService>.Instance));
            services.AddSingleton<ICredentialWriteCore>(sp => (ICredentialWriteCore)sp.GetRequiredService<IAccountCredentialService>());
            if (recording is not null)
                services.AddSingleton<ITransactionManager>(recording);
        });

        return new TestHost
        {
            Stub = user,
            AuthOptions = authOptions,
            DomainOptions = domainOptions,
            Protector = protector,
            Recording = recording,
        };
    }

    private sealed class TestHost
    {
        public required StubDomainUser Stub { get; init; }
        public required AuthCenterOptions AuthOptions { get; init; }
        public required DomainOptions DomainOptions { get; init; }
        public required ICredentialProtector Protector { get; init; }
        public RecordingTransactionManager? Recording { get; init; }

        public AccountProvisioningService CreateService(ILogger<AccountProvisioningService>? logger = null)
            => new(Stub, Options.Create(DomainOptions), Options.Create(AuthOptions), logger ?? NullLogger<AccountProvisioningService>.Instance);

        public PasswordVerificationService CreateVerifier()
            => new(Stub, Protector, NullLogger<PasswordVerificationService>.Instance);

        public IAuthAccountService Accounts => Stub.ServiceProvider!.GetRequiredService<IAuthAccountService>();
    }

    // ── 主路径 ────────────────────────────────────────────────────────

    [Fact]
    public async Task ProvisionAsync_WithPhoneAndInitialPassword_CreatesAccountFactorsAndHistory()
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;

        var result = await host.CreateService().ProvisionAsync(
            new ProvisionAccountRequest("u-ap-1", Phone: "138-0000-1001", InitialPassword: "InitPass1!", MustChangePassword: true), ct);

        Assert.True(result.Created);
        Assert.Equal("u-ap-1", result.Uid);
        Assert.True(result.PasswordSet);
        Assert.True(result.PhoneBound);
        Assert.Null(result.ConflictReason);

        var account = await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-ap-1", ct);
        Assert.NotNull(account);
        Assert.True(account!.IsEnabled);
        Assert.Equal(1, account.TokenVersion);   // 建号 0 → 设密写入路径 TokenVersion++

        var factors = await host.Stub.Use<AuthFactorEntityDataService>().EntitySelectAsync(f => f.UId == "u-ap-1", ct: ct);
        Assert.Equal(2, factors.Count);
        var sms = factors.Single(f => f.FactorType == (int)AuthFactorTypes.Sms);
        Assert.Equal("13800001001", sms.Identifier);   // IAuthFactorService 规范化（Sms 去空格/横线）
        Assert.Null(sms.SecretHash);
        var password = factors.Single(f => f.FactorType == (int)AuthFactorTypes.Password);
        Assert.Equal("u-ap-1", password.Identifier);
        Assert.False(string.IsNullOrEmpty(password.SecretHash));   // 服务端哈希后经保护器落库（非明文）
        Assert.NotEqual("InitPass1!", password.SecretHash);
        Assert.True(password.MustChange);

        var history = await host.Stub.Use<PasswordHistoryEntityDataService>().GetRecentAsync("u-ap-1", 10, ct);
        Assert.Single(history);

        var events = await host.Stub.Use<AuthFactorEventEntityDataService>().EntitySelectAsync(e => e.UId == "u-ap-1", ct: ct);
        var smsBind = events.Single(e => e.FactorType == (int)AuthFactorTypes.Sms && e.EventType == (int)AuthFactorEventTypes.Bind);
        Assert.Equal((int)AuthFactorSources.Provisioning, smsBind.Source);
        // P2-4：供应侧写初始口令的来源须如实标 Provisioning（不得记成 Manual）
        var passwordBind = events.Single(e => e.FactorType == (int)AuthFactorTypes.Password && e.EventType == (int)AuthFactorEventTypes.Bind);
        Assert.Equal((int)AuthFactorSources.Provisioning, passwordBind.Source);
    }

    [Fact]
    public async Task ProvisionAsync_ExistingAccount_ReturnsAccountExists_WithoutMutation()
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;
        var service = host.CreateService();
        await service.ProvisionAsync(new ProvisionAccountRequest("u-ap-dup", Phone: "13800001101", InitialPassword: "InitPass1!"), ct);

        var accountBefore = await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-ap-dup", ct);
        var factorsBefore = await host.Stub.Use<AuthFactorEntityDataService>().EntitySelectAsync(f => f.UId == "u-ap-dup", ct: ct);
        var historyBefore = await host.Stub.Use<PasswordHistoryEntityDataService>().GetRecentAsync("u-ap-dup", 10, ct);

        var result = await service.ProvisionAsync(
            new ProvisionAccountRequest("u-ap-dup", Phone: "13800001102", InitialPassword: "OtherPass2!"), ct);

        Assert.False(result.Created);
        Assert.Equal(AccountProvisioningConflictCodes.AccountExists, result.ConflictReason);
        Assert.False(result.PasswordSet);
        Assert.False(result.PhoneBound);

        var accountAfter = await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-ap-dup", ct);
        var factorsAfter = await host.Stub.Use<AuthFactorEntityDataService>().EntitySelectAsync(f => f.UId == "u-ap-dup", ct: ct);
        var historyAfter = await host.Stub.Use<PasswordHistoryEntityDataService>().GetRecentAsync("u-ap-dup", 10, ct);
        Assert.Equal(accountBefore!.TokenVersion, accountAfter!.TokenVersion);
        Assert.Equal(factorsBefore.Count, factorsAfter.Count);
        Assert.Equal(historyBefore.Count, historyAfter.Count);
        Assert.Null(await host.Stub.Use<IAuthFactorService>().GetByPhoneAsync("13800001102", ct));   // 第二次请求未产生绑定
    }

    [Fact]
    public async Task ProvisionAsync_PhoneBoundToOtherAccount_ReturnsPhoneAlreadyBound()
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;
        var service = host.CreateService();
        await service.ProvisionAsync(new ProvisionAccountRequest("u-ap-phone-a", Phone: "13800001201"), ct);

        var result = await service.ProvisionAsync(new ProvisionAccountRequest("u-ap-phone-b", Phone: "138 0000 1201"), ct);

        Assert.False(result.Created);
        Assert.Equal(AccountProvisioningConflictCodes.PhoneAlreadyBound, result.ConflictReason);
        Assert.False(result.PhoneBound);
        Assert.Null(await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-ap-phone-b", ct));
    }

    [Fact]
    public async Task ProvisionAsync_NoInitialPassword_CreatesAccountOnly()
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;

        var result = await host.CreateService().ProvisionAsync(new ProvisionAccountRequest("u-ap-nopwd"), ct);

        Assert.True(result.Created);
        Assert.False(result.PasswordSet);
        Assert.False(result.PhoneBound);
        Assert.Null(result.ConflictReason);

        var account = await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-ap-nopwd", ct);
        Assert.NotNull(account);
        Assert.Equal(0, account!.TokenVersion);
        var factors = await host.Stub.Use<AuthFactorEntityDataService>().EntitySelectAsync(f => f.UId == "u-ap-nopwd", ct: ct);
        Assert.Empty(factors);
    }

    // ── 输入校验 / 策略 ───────────────────────────────────────────────

    [Theory]
    [InlineData("", null, null)]
    [InlineData("   ", null, null)]
    [InlineData("u-ap-invalid", "   ", null)]
    [InlineData("u-ap-invalid", null, "   ")]
    public async Task ProvisionAsync_InvalidArguments_ThrowsArgumentException(string uid, string? phone, string? password)
    {
        var host = CreateHost();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            host.CreateService().ProvisionAsync(new ProvisionAccountRequest(uid, phone, password), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ProvisionAsync_PasswordTooShort_ThrowsPolicyViolation_NoAccountCreated()
    {
        var host = CreateHost(configure: o => { o.PasswordPolicy.MinLength = 12; o.PasswordPolicy.MinCategories = 1; });
        var ct = TestContext.Current.CancellationToken;

        var ex = await Assert.ThrowsAsync<AuthenticationException>(() =>
            host.CreateService().ProvisionAsync(new ProvisionAccountRequest("u-ap-pol1", InitialPassword: "Short1!"), ct));

        Assert.Equal("PASSWORD_POLICY_VIOLATION", ex.Message);
        Assert.Null(await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-ap-pol1", ct));
    }

    [Fact]
    public async Task ProvisionAsync_PasswordTooFewCategories_ThrowsPolicyViolation()
    {
        var host = CreateHost(configure: o => { o.PasswordPolicy.MinLength = 8; o.PasswordPolicy.MinCategories = 4; });

        var ex = await Assert.ThrowsAsync<AuthenticationException>(() =>
            host.CreateService().ProvisionAsync(new ProvisionAccountRequest("u-ap-pol2", InitialPassword: "abcdefg1"), TestContext.Current.CancellationToken));

        Assert.Equal("PASSWORD_POLICY_VIOLATION", ex.Message);
    }

    // ── 与 IPasswordVerificationService 串联（D1 服务端哈希可验） ──────

    [Fact]
    public async Task ProvisionAsync_ServerHashedPassword_VerifiableByPasswordVerificationService()
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;
        await host.CreateService().ProvisionAsync(new ProvisionAccountRequest("u-ap-chain", InitialPassword: "InitPass1!"), ct);
        var verifier = host.CreateVerifier();

        var ok = await verifier.VerifyAsync("u-ap-chain", "InitPass1!", ct);
        Assert.True(ok.Verified);
        Assert.Null(ok.FailureCode);

        var wrong = await verifier.VerifyAsync("u-ap-chain", "WrongPass1!", ct);
        Assert.False(wrong.Verified);
        Assert.Equal(PasswordVerificationFailureCodes.PasswordMismatch, wrong.FailureCode);
    }

    // ── SetPasswordAsync 新重载（mustChange）与旧 3 参关系 ────────────

    [Fact]
    public async Task SetPasswordAsync_MustChangeOverload_SetsFlag_LegacyOverloadStaysFalse()
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;
        await host.Stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = "u-ap-sp" }, ct: ct);

        var salt1 = NewSalt();
        await host.Accounts.SetPasswordAsync("u-ap-sp", ClientHash("FirstPass1!", salt1), salt1, mustChange: true, ct);
        var factor = await FindPasswordFactorAsync(host.Stub, "u-ap-sp");
        Assert.True(factor!.MustChange);

        var salt2 = NewSalt();
        await host.Accounts.SetPasswordAsync("u-ap-sp", ClientHash("SecondPass2!", salt2), salt2, ct);
        factor = await FindPasswordFactorAsync(host.Stub, "u-ap-sp");
        Assert.False(factor!.MustChange);   // 旧 3 参重载 = mustChange:false
    }

    private static Task<AuthFactorEntity?> FindPasswordFactorAsync(StubDomainUser stub, string uid)
        => stub.Use<AuthFactorEntityDataService>().EntityGetAsync(
            f => f.UId == uid && f.FactorType == (int)AuthFactorTypes.Password);

    // ── 事务结构（Recording 模式——物理原子性归 PG/生产路径） ──────────

    [Fact]
    public async Task ProvisionAsync_Success_CommitsInSingleTransaction()
    {
        var host = CreateHost(withRecordingTransaction: true);
        var ct = TestContext.Current.CancellationToken;

        var result = await host.CreateService().ProvisionAsync(
            new ProvisionAccountRequest("u-ap-tx1", Phone: "13800001301", InitialPassword: "InitPass1!"), ct);

        Assert.True(result.Created);
        Assert.Equal(1, host.Recording!.BeginCount);
        Assert.Equal(1, host.Recording.CommitCount);
        Assert.Equal(0, host.Recording.RollbackCount);
    }

    [Fact]
    public async Task ProvisionAsync_UnexpectedFailure_RollsBackAndPropagates()
    {
        var host = CreateHost(
            withRecordingTransaction: true,
            replaceFactors: inner => new BindFailingFactorService(inner, new InvalidOperationException("bind boom")));
        var ct = TestContext.Current.CancellationToken;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.CreateService().ProvisionAsync(new ProvisionAccountRequest("u-ap-tx2", Phone: "13800001302"), ct));

        Assert.Equal("bind boom", ex.Message);   // 非唯一约束异常不吞、不改写
        Assert.Equal(1, host.Recording!.BeginCount);
        Assert.Equal(0, host.Recording.CommitCount);
        Assert.Equal(1, host.Recording.RollbackCount);
    }

    [Fact]
    public async Task ProvisionAsync_ConcurrentPhoneConflict_MapsToPhoneAlreadyBound_AndRollsBack()
    {
        // 并发手机号占用：BindAsync 已把因素唯一约束映射为 FACTOR_ALREADY_BOUND → 本门面映射为 PhoneAlreadyBound
        var host = CreateHost(
            withRecordingTransaction: true,
            replaceFactors: inner => new BindFailingFactorService(inner, new AuthenticationException(IAuthFactorService.FACTOR_ALREADY_BOUND)));
        var ct = TestContext.Current.CancellationToken;

        var result = await host.CreateService().ProvisionAsync(
            new ProvisionAccountRequest("u-ap-tx3", Phone: "13800001303"), ct);

        Assert.False(result.Created);
        Assert.Equal(AccountProvisioningConflictCodes.PhoneAlreadyBound, result.ConflictReason);
        Assert.Equal(1, host.Recording!.BeginCount);
        Assert.Equal(0, host.Recording.CommitCount);
        Assert.Equal(1, host.Recording.RollbackCount);
    }

    /// <summary>tm=null 降级路径（宿主未注册 ITransactionManager）：LogWarning 明示无事务保护，行为仍顺序完成。</summary>
    [Fact]
    public async Task ProvisionAsync_WithoutTransactionManager_LogsWarningAndSucceeds()
    {
        var host = CreateHost();
        var logger = new CapturingLogger<AccountProvisioningService>();
        var ct = TestContext.Current.CancellationToken;

        var result = await host.CreateService(logger).ProvisionAsync(
            new ProvisionAccountRequest("u-ap-notx", InitialPassword: "InitPass1!"), ct);

        Assert.True(result.Created);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("ITransactionManager", StringComparison.Ordinal));
    }

    // ── 测试桩 ───────────────────────────────────────────────────────

    /// <summary>记录型事务管理器（结构断言——只统计 Begin/Commit/Rollback 调用；未提交的 Scope 释放计入回滚）。</summary>
    private sealed class RecordingTransactionManager : ITransactionManager
    {
        private int _begins;
        private int _commits;
        private int _rollbacks;

        public int BeginCount => Volatile.Read(ref _begins);
        public int CommitCount => Volatile.Read(ref _commits);
        public int RollbackCount => Volatile.Read(ref _rollbacks);

        public bool IsActive => false;

        public ITransactionScope Begin(IsolationLevel isolationLevel = IsolationLevel.Serializable)
        {
            Interlocked.Increment(ref _begins);
            return new Scope(this);
        }

        public Task<ITransactionScope> BeginAsync(IsolationLevel isolationLevel = IsolationLevel.Serializable, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _begins);
            return Task.FromResult<ITransactionScope>(new Scope(this));
        }

        private sealed class Scope(RecordingTransactionManager owner) : ITransactionScope
        {
            private bool _completed;

            public bool IsActive => !_completed;

            public void Commit()
            {
                if (_completed) return;
                _completed = true;
                Interlocked.Increment(ref owner._commits);
            }

            public Task CommitAsync(CancellationToken ct = default)
            {
                Commit();
                return Task.CompletedTask;
            }

            public Task RollbackAsync(CancellationToken ct = default)
            {
                Rollback();
                return Task.CompletedTask;
            }

            public void Rollback()
            {
                if (_completed) return;
                _completed = true;
                Interlocked.Increment(ref owner._rollbacks);
            }

            public void Dispose()
            {
                if (_completed) return;
                _completed = true;
                Interlocked.Increment(ref owner._rollbacks);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>因素服务装饰器——BindAsync 恒抛指定异常（覆盖回滚与并发唯一冲突映射）。</summary>
    private sealed class BindFailingFactorService(IAuthFactorService inner, Exception failure) : IAuthFactorService
    {
        public Task<AuthFactorEntityDto> BindAsync(string uid, AuthFactorTypes factorType, string identifier, string? secretHash = null, bool mustChange = false, AuthFactorSources source = AuthFactorSources.Manual, CancellationToken ct = default)
            => throw failure;
        public Task UnbindAsync(string uid, long factorId, string? operatorName = null, CancellationToken ct = default)
            => inner.UnbindAsync(uid, factorId, operatorName, ct);
        public Task<AuthFactorEntityDto> VerifyAsync(string uid, long factorId, CancellationToken ct = default)
            => inner.VerifyAsync(uid, factorId, ct);
        public Task<AuthFactorEntityDto> ResetAsync(string uid, long factorId, string? newSecretHash, bool? mustChange = null, AuthFactorSources source = AuthFactorSources.Manual, CancellationToken ct = default, bool incrementTokenVersion = true)
            => inner.ResetAsync(uid, factorId, newSecretHash, mustChange, source, ct, incrementTokenVersion);
        public Task<IReadOnlyList<AuthFactorEntityDto>> ListByUIdAsync(string uid, CancellationToken ct = default)
            => inner.ListByUIdAsync(uid, ct);
        public Task<bool> HasAnyActiveAsync(string uid, CancellationToken ct = default)
            => inner.HasAnyActiveAsync(uid, ct);
        public Task<string?> GetPrimaryPhoneAsync(string uid, CancellationToken ct = default)
            => inner.GetPrimaryPhoneAsync(uid, ct);
        public Task<int> GetAuthLevelAsync(string uid, CancellationToken ct = default)
            => inner.GetAuthLevelAsync(uid, ct);
        public Task<bool> IsBoundToChannelAsync(string uid, string channelPrefix, CancellationToken ct = default)
            => inner.IsBoundToChannelAsync(uid, channelPrefix, ct);
        public Task<AuthFactorEntityDto?> GetByExternalIdAsync(string channelId, string externalUserId, CancellationToken ct = default)
            => inner.GetByExternalIdAsync(channelId, externalUserId, ct);
        public Task<AuthFactorEntityDto?> GetByPhoneAsync(string phone, CancellationToken ct = default)
            => inner.GetByPhoneAsync(phone, ct);
        public Task<AuthFactorEntityDto?> GetByEmailAsync(string email, CancellationToken ct = default)
            => inner.GetByEmailAsync(email, ct);
    }

    /// <summary>日志捕获桩（tm=null 降级路径的 Warning 断言）。</summary>
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }
}
