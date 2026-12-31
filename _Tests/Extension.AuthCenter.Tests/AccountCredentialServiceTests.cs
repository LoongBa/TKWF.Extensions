using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Utility.Cryptography;
using TKWF.Ext.AuditLogging;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.26.0 WP-C §4.3/§4.5/§7.1：D1 单一服务端写核 <see cref="IAccountCredentialService"/>（+ internal
/// <see cref="ICredentialWriteCore"/>）与 <see cref="PasswordCredentialVerifier"/> 只读扩展用例——
/// 服务端哈希 / 策略与历史 / 预哈希恢复白名单与 TokenVersion 语义 / rehash 判定与只读断言 / 审计脱敏。
/// </summary>
public class AccountCredentialServiceTests
{
    private static readonly byte[] TestProtectionKey = new byte[32];

    // ── 宿主 ──────────────────────────────────────────────────────────

    private sealed class Host
    {
        public required StubDomainUser Stub { get; init; }
        public required AccountCredentialService Service { get; init; }
        public required AuthCenterOptions AuthOptions { get; init; }
        public required DomainOptions DomainOptions { get; init; }
        public required ICredentialProtector Protector { get; init; }
        public required CapturingSecurityLogSink Sink { get; init; }
        public RecordingBusinessAuditWriter? Audit { get; init; }
        public IAuthAccountService Accounts => Stub.Use<IAuthAccountService>();
    }

    private static Host CreateHost(
        Action<AuthCenterOptions>? configureAuth = null,
        bool withBusinessAudit = false,
        Action<RecordingBusinessAuditWriter>? configureAudit = null)
    {
        var authOptions = AuthenticationTestHost.CreateOptions();
        configureAuth?.Invoke(authOptions);
        var domainOptions = new DomainOptions();
        var protector = new FakeCredentialProtector();
        var sink = new CapturingSecurityLogSink();
        RecordingBusinessAuditWriter? audit = withBusinessAudit ? new RecordingBusinessAuditWriter() : null;
        if (audit is not null) configureAudit?.Invoke(audit);

        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        AccountCredentialService? service = null;

        var stub = AuthenticationTestHost.CreateStub(fsql, register: (services, u) =>
        {
            services.AddSingleton<ISecurityLogSink>(sink);
            services.AddSingleton<IAuthFactorService>(new AuthFactorService(
                u, Options.Create(new SecurityLoggingOptions()), NullLogger<AuthFactorService>.Instance));
            services.AddSingleton<IFreezeService>(new FreezeService(
                u, Options.Create(new SecurityLoggingOptions()), NullLogger<FreezeService>.Instance));
            services.AddSingleton<IFreezeStateProvider>(new FreezeStateProvider(u));
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(u));
            services.AddSingleton<IAuthAccountService>(new AuthAccountService(
                u, Options.Create(domainOptions), Options.Create(authOptions), protector));
            services.AddSingleton<IAccountCredentialService>(_ => service!);
            services.AddSingleton<ICredentialWriteCore>(_ => service!);
            if (audit is not null)
            {
                services.AddSingleton<IBusinessAuditWriter>(audit);
                // v0.11.0：IBusinessAuditWriter : IDomainService 守卫工厂——可用性经非守卫投影 marker 判定
                services.AddSingleton<IBusinessAuditWriterAvailability, TestBusinessAuditWriterAvailability>();
            }
        });

        service = new AccountCredentialService(
            stub, Options.Create(domainOptions), Options.Create(authOptions), protector,
            NullLogger<AccountCredentialService>.Instance);

        return new Host
        {
            Stub = stub,
            Service = service,
            AuthOptions = authOptions,
            DomainOptions = domainOptions,
            Protector = protector,
            Sink = sink,
            Audit = audit,
        };
    }

    private static Task SeedAccountAsync(StubDomainUser stub, string uid)
        => stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = uid });

    private static Task<AuthFactorEntity?> FindPasswordFactorAsync(StubDomainUser stub, string uid)
        => stub.Use<AuthFactorEntityDataService>().EntityGetAsync(
            f => f.UId == uid && f.FactorType == (int)AuthFactorTypes.Password);

    private static string Unprotect(ICredentialProtector protector, string blob)
        => Encoding.UTF8.GetString(protector.Unprotect(blob));

    private static string Assemble(int iterations, int saltBytes, int hashBytes = 32)
        => $"{iterations}.{Convert.ToBase64String(RandomNumberGenerator.GetBytes(saltBytes))}.{Convert.ToBase64String(RandomNumberGenerator.GetBytes(hashBytes))}";

    private static string AssembleForPassword(string password, int iterations, int saltBytes)
    {
        var salt = RandomNumberGenerator.GetBytes(saltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
        return $"{iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    // ── SetPasswordAsync（服务端哈希 / 策略 / 历史 / 审计） ─────────

    [Fact]
    public async Task SetPassword_ServerHashes_Protects_AndAudits()
    {
        var host = CreateHost(withBusinessAudit: true);
        var ct = TestContext.Current.CancellationToken;
        await SeedAccountAsync(host.Stub, "u-cs-1");

        var result = await host.Service.SetPasswordAsync(new SetPasswordRequest("u-cs-1", "Secret123!", MustChangePassword: true));

        Assert.True(result.Succeeded);
        Assert.Null(result.FailureCode);

        var factor = await FindPasswordFactorAsync(host.Stub, "u-cs-1");
        Assert.NotNull(factor);
        Assert.False(string.IsNullOrEmpty(factor!.SecretHash));
        Assert.NotEqual("Secret123!", factor.SecretHash);
        var assembled = Unprotect(host.Protector, factor.SecretHash!);
        Assert.DoesNotContain("Secret123!", assembled);
        Assert.True(PasswordHasher.VerifyPassword("Secret123!", assembled));
        Assert.True(factor.MustChange);

        var account = await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-cs-1", ct);
        Assert.Equal(1, account!.TokenVersion);

        var history = await host.Stub.Use<PasswordHistoryEntityDataService>().GetRecentAsync("u-cs-1", 10, ct);
        Assert.Single(history);
        Assert.Equal(assembled, history[0].ClientHash);

        Assert.Contains(host.Sink.Entries, e => e.EventType == SecurityLogEventTypes.PasswordChange);
        Assert.NotNull(host.Audit);
        var audit = Assert.Single(host.Audit!.Entries);
        Assert.Equal("PasswordChange", audit.ActionType);
        Assert.Equal("u-cs-1", audit.Target.TargetId);
        Assert.DoesNotContain(assembled, audit.Attributes!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetPassword_Blank_ReturnsPasswordRequired()
    {
        var host = CreateHost();
        var result = await host.Service.SetPasswordAsync(new SetPasswordRequest("u-cs-blank", "   "));
        Assert.False(result.Succeeded);
        Assert.Equal(CredentialWriteFailureCodes.PasswordRequired, result.FailureCode);
    }

    [Fact]
    public async Task SetPassword_AccountMissing_ReturnsAccountNotFound()
    {
        var host = CreateHost();
        var result = await host.Service.SetPasswordAsync(new SetPasswordRequest("u-cs-missing", "Secret123!"));
        Assert.False(result.Succeeded);
        Assert.Equal(CredentialWriteFailureCodes.AccountNotFound, result.FailureCode);
    }

    [Fact]
    public async Task SetPassword_PolicyViolation_Rejected_NoWrites()
    {
        var host = CreateHost(o => { o.PasswordPolicy.MinLength = 12; o.PasswordPolicy.MinCategories = 1; });
        var ct = TestContext.Current.CancellationToken;
        await SeedAccountAsync(host.Stub, "u-cs-pol");

        var result = await host.Service.SetPasswordAsync(new SetPasswordRequest("u-cs-pol", "Short1!"));

        Assert.False(result.Succeeded);
        Assert.Equal(CredentialWriteFailureCodes.PasswordPolicyViolation, result.FailureCode);
        Assert.Null(await FindPasswordFactorAsync(host.Stub, "u-cs-pol"));
        Assert.Empty(await host.Stub.Use<PasswordHistoryEntityDataService>().GetRecentAsync("u-cs-pol", 10, ct));
    }

    [Fact]
    public async Task SetPassword_ReuseHistory_Rejected()
    {
        var host = CreateHost();
        await SeedAccountAsync(host.Stub, "u-cs-reuse");

        Assert.True((await host.Service.SetPasswordAsync(new SetPasswordRequest("u-cs-reuse", "FirstPass1!"))).Succeeded);
        Assert.True((await host.Service.SetPasswordAsync(new SetPasswordRequest("u-cs-reuse", "SecondPass2!"))).Succeeded);

        var result = await host.Service.SetPasswordAsync(new SetPasswordRequest("u-cs-reuse", "FirstPass1!"));
        Assert.False(result.Succeeded);
        Assert.Equal(CredentialWriteFailureCodes.PasswordReuseRejected, result.FailureCode);
    }

    [Fact]
    public async Task SetPassword_EnforcePolicyDisabled_SkipsComplexityAndHistory_ButRecordsHistory()
    {
        var host = CreateHost(o => o.PasswordPolicy.EnforcePolicy = false);
        var ct = TestContext.Current.CancellationToken;
        await SeedAccountAsync(host.Stub, "u-cs-nopol");

        Assert.True((await host.Service.SetPasswordAsync(new SetPasswordRequest("u-cs-nopol", "x"))).Succeeded);
        Assert.True((await host.Service.SetPasswordAsync(new SetPasswordRequest("u-cs-nopol", "x"))).Succeeded);

        var history = await host.Stub.Use<PasswordHistoryEntityDataService>().GetRecentAsync("u-cs-nopol", 10, ct);
        Assert.Equal(2, history.Count);
    }

    // ── ChangePasswordAsync ──────────────────────────────────────────

    [Fact]
    public async Task ChangePassword_WrongCurrent_ReturnsPasswordMismatch_AndDoesNotWrite()
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;
        await SeedAccountAsync(host.Stub, "u-cs-chg");
        await host.Service.SetPasswordAsync(new SetPasswordRequest("u-cs-chg", "OldSecret1!", MustChangePassword: true));

        var result = await host.Service.ChangePasswordAsync(new ChangePasswordRequest("u-cs-chg", "WrongOld1!", "NewSecret2!"));

        Assert.False(result.Succeeded);
        Assert.Equal(CredentialWriteFailureCodes.PasswordMismatch, result.FailureCode);
        var account = await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-cs-chg", ct);
        Assert.Equal(1, account!.TokenVersion);
    }

    [Fact]
    public async Task ChangePassword_Success_ClearsMustChange_AndIncrementsTokenVersionOnce()
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;
        await SeedAccountAsync(host.Stub, "u-cs-chg-ok");
        await host.Service.SetPasswordAsync(new SetPasswordRequest("u-cs-chg-ok", "OldSecret1!", MustChangePassword: true));

        var result = await host.Service.ChangePasswordAsync(new ChangePasswordRequest("u-cs-chg-ok", "OldSecret1!", "NewSecret2!"));

        Assert.True(result.Succeeded);
        var factor = await FindPasswordFactorAsync(host.Stub, "u-cs-chg-ok");
        Assert.False(factor!.MustChange);
        Assert.Null(PasswordCredentialVerifier.VerifyPlaintext(host.Protector, factor.SecretHash!, "NewSecret2!"));
        var account = await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-cs-chg-ok", ct);
        Assert.Equal(2, account!.TokenVersion);
    }

    [Fact]
    public async Task ChangePassword_MissingAccount_NotFound_AndNoFactor_NotSet()
    {
        var host = CreateHost();
        var missing = await host.Service.ChangePasswordAsync(new ChangePasswordRequest("u-cs-chg-missing", "A1!", "NewSecret2!"));
        Assert.Equal(CredentialWriteFailureCodes.AccountNotFound, missing.FailureCode);

        await SeedAccountAsync(host.Stub, "u-cs-chg-nopwd");
        var notSet = await host.Service.ChangePasswordAsync(new ChangePasswordRequest("u-cs-chg-nopwd", "A1!", "NewSecret2!"));
        Assert.Equal(CredentialWriteFailureCodes.PasswordNotSet, notSet.FailureCode);

        var blankNew = await host.Service.ChangePasswordAsync(new ChangePasswordRequest("u-cs-chg-nopwd", "A1!", "  "));
        Assert.Equal(CredentialWriteFailureCodes.PasswordRequired, blankNew.FailureCode);
    }

    // ── RestorePasswordHashAsync（预哈希恢复） ───────────────────────

    [Theory]
    [InlineData(100_000, 16)]
    [InlineData(100_000, 32)]
    [InlineData(600_000, 16)]
    [InlineData(600_000, 32)]
    public async Task Restore_ValidFormat_StoresVerifiably_AddsHistory_NoTokenBumpByDefault(int iterations, int saltBytes)
    {
        var host = CreateHost(withBusinessAudit: true);
        var ct = TestContext.Current.CancellationToken;
        await SeedAccountAsync(host.Stub, "u-cs-rest");
        var assembled = AssembleForPassword("Imported1!", iterations, saltBytes);

        var result = await host.Service.RestorePasswordHashAsync(new RestorePasswordHashRequest(
            "u-cs-rest", assembled, MustChangePassword: false, Source: AuthFactorSources.Migration));

        Assert.True(result.Succeeded);
        var factor = await FindPasswordFactorAsync(host.Stub, "u-cs-rest");
        Assert.NotNull(factor);
        Assert.Equal(assembled, Unprotect(host.Protector, factor!.SecretHash!));   // 保留组装格式不变
        Assert.Null(PasswordCredentialVerifier.VerifyPlaintext(host.Protector, factor.SecretHash!, "Imported1!"));

        var account = await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-cs-rest", ct);
        Assert.Equal(0, account!.TokenVersion);   // 默认不变

        var history = await host.Stub.Use<PasswordHistoryEntityDataService>().GetRecentAsync("u-cs-rest", 10, ct);
        Assert.Single(history);
        Assert.Equal(assembled, history[0].ClientHash);

        Assert.Contains(host.Sink.Entries, e => e.EventType == SecurityLogEventTypes.PasswordRestored);
        var audit = Assert.Single(host.Audit!.Entries);
        Assert.Equal("PasswordRestored", audit.ActionType);
        Assert.Equal("u-cs-rest", audit.Target.TargetId);
        var attributes = string.Join(";", audit.Attributes!.Select(kv => $"{kv.Key}={kv.Value}"));
        Assert.Contains("Migration", attributes, StringComparison.Ordinal);
        Assert.DoesNotContain(assembled, attributes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_AcceptsMaxIterations_AndSkipsComplexityPolicy()
    {
        var host = CreateHost(o => { o.PasswordPolicy.MinLength = 20; o.PasswordPolicy.MinCategories = 4; });
        await SeedAccountAsync(host.Stub, "u-cs-rest-max");
        var assembled = Assemble(5_000_000, 16);

        var result = await host.Service.RestorePasswordHashAsync(new RestorePasswordHashRequest(
            "u-cs-rest-max", assembled, Source: AuthFactorSources.Provisioning));

        Assert.True(result.Succeeded);
        Assert.NotNull(await FindPasswordFactorAsync(host.Stub, "u-cs-rest-max"));
    }

    [Fact]
    public async Task Restore_MustChangeTrue_IncrementsTokenVersionExactlyOnce()
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;
        await SeedAccountAsync(host.Stub, "u-cs-rest-tv");

        Assert.True((await host.Service.RestorePasswordHashAsync(new RestorePasswordHashRequest(
            "u-cs-rest-tv", AssembleForPassword("One1!", 100_000, 16), Source: AuthFactorSources.Migration))).Succeeded);
        Assert.Equal(0, (await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-cs-rest-tv", ct))!.TokenVersion);

        // 既有 Password 因素（Reset 分支）默认不递增
        Assert.True((await host.Service.RestorePasswordHashAsync(new RestorePasswordHashRequest(
            "u-cs-rest-tv", AssembleForPassword("Two2!", 100_000, 16), Source: AuthFactorSources.Migration))).Succeeded);
        Assert.Equal(0, (await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-cs-rest-tv", ct))!.TokenVersion);

        // MustChange=true → TokenVersion++ 恰一次
        Assert.True((await host.Service.RestorePasswordHashAsync(new RestorePasswordHashRequest(
            "u-cs-rest-tv", AssembleForPassword("Three3!", 100_000, 16), MustChangePassword: true, Source: AuthFactorSources.Migration))).Succeeded);
        Assert.Equal(1, (await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-cs-rest-tv", ct))!.TokenVersion);
        var factor = await FindPasswordFactorAsync(host.Stub, "u-cs-rest-tv");
        Assert.True(factor!.MustChange);
    }

    public static IEnumerable<object[]> InvalidAssembledHashes()
    {
        var salt16 = Convert.ToBase64String(new byte[16]);
        var hash32 = Convert.ToBase64String(new byte[32]);
        yield return new object[] { $"99999.{salt16}.{hash32}" };
        yield return new object[] { $"5000001.{salt16}.{hash32}" };
        yield return new object[] { $"100000..{hash32}" };
        yield return new object[] { $"100000.{Convert.ToBase64String(new byte[8])}.{hash32}" };
        yield return new object[] { $"100000.{Convert.ToBase64String(new byte[24])}.{hash32}" };
        yield return new object[] { $"100000.{Convert.ToBase64String(new byte[33])}.{hash32}" };
        yield return new object[] { $"100000.{salt16}.{Convert.ToBase64String(new byte[31])}" };
        yield return new object[] { $"100000.{salt16}.{Convert.ToBase64String(new byte[33])}" };
        yield return new object[] { $"100000.{salt16}" };
        yield return new object[] { $"100000.!!!.???" };
        yield return new object[] { $"abc.{salt16}.{hash32}" };
    }

    [Theory]
    [MemberData(nameof(InvalidAssembledHashes))]
    public async Task Restore_InvalidFormat_ReturnsFormatInvalid_AndZeroWrites(string assembled)
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;
        await SeedAccountAsync(host.Stub, "u-cs-rest-bad");

        var result = await host.Service.RestorePasswordHashAsync(new RestorePasswordHashRequest(
            "u-cs-rest-bad", assembled, Source: AuthFactorSources.Migration));

        Assert.False(result.Succeeded);
        Assert.Equal(CredentialWriteFailureCodes.PasswordHashFormatInvalid, result.FailureCode);
        Assert.Null(await FindPasswordFactorAsync(host.Stub, "u-cs-rest-bad"));
        Assert.Empty(await host.Stub.Use<PasswordHistoryEntityDataService>().GetRecentAsync("u-cs-rest-bad", 10, ct));
        Assert.Equal(0, (await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-cs-rest-bad", ct))!.TokenVersion);
    }

    [Theory]
    [InlineData(AuthFactorSources.Manual)]
    [InlineData(AuthFactorSources.Business)]
    [InlineData(AuthFactorSources.Policy)]
    public async Task Restore_InvalidSource_ReturnsInvalidSource_AndZeroWrites(AuthFactorSources source)
    {
        var host = CreateHost();
        await SeedAccountAsync(host.Stub, "u-cs-rest-src");

        var result = await host.Service.RestorePasswordHashAsync(new RestorePasswordHashRequest(
            "u-cs-rest-src", AssembleForPassword("Imported1!", 100_000, 16), Source: source));

        Assert.False(result.Succeeded);
        Assert.Equal(CredentialWriteFailureCodes.InvalidSource, result.FailureCode);
        Assert.Null(await FindPasswordFactorAsync(host.Stub, "u-cs-rest-src"));
    }

    [Fact]
    public async Task Restore_WithoutBusinessAudit_StillSucceeds_AndWritesSecurityLog()
    {
        var host = CreateHost(withBusinessAudit: false);
        await SeedAccountAsync(host.Stub, "u-cs-rest-noaudit");

        var result = await host.Service.RestorePasswordHashAsync(new RestorePasswordHashRequest(
            "u-cs-rest-noaudit", AssembleForPassword("Imported1!", 100_000, 16), Source: AuthFactorSources.Migration));

        Assert.True(result.Succeeded);
        Assert.Contains(host.Sink.Entries, e => e.EventType == SecurityLogEventTypes.PasswordRestored);
    }

    [Fact]
    public async Task Restore_BusinessAuditFailure_Propagates()
    {
        var host = CreateHost(withBusinessAudit: true, configureAudit: a => a.ThrowOnWrite = true);
        await SeedAccountAsync(host.Stub, "u-cs-rest-auditfail");

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Service.RestorePasswordHashAsync(
            new RestorePasswordHashRequest("u-cs-rest-auditfail", AssembleForPassword("Imported1!", 100_000, 16), Source: AuthFactorSources.Migration)));
    }

    // ── UpgradeHashAsync（rehash-on-login 写回） ─────────────────────

    [Fact]
    public async Task UpgradeHash_UpdatesSecretOnly_PreservesTokenVersionHistoryMustChange()
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;
        await SeedAccountAsync(host.Stub, "u-cs-upgrade");
        await host.Service.SetPasswordAsync(new SetPasswordRequest("u-cs-upgrade", "OldSecret1!", MustChangePassword: true));

        var historyBefore = (await host.Stub.Use<PasswordHistoryEntityDataService>().GetRecentAsync("u-cs-upgrade", 10, ct)).Count;
        var upgradedAssembled = PasswordHasher.HashPassword("OldSecret1!", 600_000);

        await host.Service.UpgradeHashAsync("u-cs-upgrade", upgradedAssembled, ct);

        var factor = await FindPasswordFactorAsync(host.Stub, "u-cs-upgrade");
        Assert.Equal(upgradedAssembled, Unprotect(host.Protector, factor!.SecretHash!));
        Assert.NotNull(factor.SecretUpdatedAt);
        Assert.True(factor.MustChange);
        Assert.Equal(historyBefore, (await host.Stub.Use<PasswordHistoryEntityDataService>().GetRecentAsync("u-cs-upgrade", 10, ct)).Count);
        Assert.Equal(1, (await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-cs-upgrade", ct))!.TokenVersion);
    }

    // ── Legacy 过渡面（IAuthAccountService 委托写核） ─────────────────

    [Fact]
    public async Task LegacySetPassword_DelegatesToWriteCore_ReturnsOneOrZero()
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;
        var missing = await host.Accounts.SetPasswordAsync("u-cs-legacy-missing", HexClientHash("X1!"), HexSalt(), ct);
        Assert.Equal(0, missing);

        await SeedAccountAsync(host.Stub, "u-cs-legacy");
        var saltHex = HexSalt();
        var clientHash = HexClientHashWithSalt("Legacy123!", saltHex);
        var affected = await host.Accounts.SetPasswordAsync("u-cs-legacy", clientHash, saltHex, mustChange: true, AuthFactorSources.Provisioning, ct);

        Assert.Equal(1, affected);
        var factor = await FindPasswordFactorAsync(host.Stub, "u-cs-legacy");
        Assert.True(factor!.MustChange);
        Assert.Null(PasswordCredentialVerifier.VerifyClientHash(host.Protector, factor.SecretHash!, clientHash));
        Assert.Equal(1, (await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-cs-legacy", ct))!.TokenVersion);
    }

    [Fact]
    public async Task LegacyChangePassword_WrongOld_ThrowsMismatch_AndCorrectOldSucceeds()
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;
        await SeedAccountAsync(host.Stub, "u-cs-legacy-chg");
        var salt1 = HexSalt();
        var hash1 = HexClientHashWithSalt("Legacy123!", salt1);
        await host.Accounts.SetPasswordAsync("u-cs-legacy-chg", hash1, salt1, ct);

        var wrongSalt = HexSalt();
        var ex = await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() =>
            host.Accounts.ChangePasswordAsync("u-cs-legacy-chg", HexClientHashWithSalt("Wrong1!", wrongSalt), wrongSalt, HexClientHash("New1!"), HexSalt(), ct));
        Assert.Equal("PASSWORD_MISMATCH", ex.Message);

        var salt2 = HexSalt();
        await host.Accounts.ChangePasswordAsync("u-cs-legacy-chg", hash1, salt1, HexClientHashWithSalt("NewSecret2!", salt2), salt2, ct);
        Assert.Equal(2, (await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-cs-legacy-chg", ct))!.TokenVersion);
    }

    private static string HexSalt() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static string HexClientHash(string password)
        => HexClientHashWithSalt(password, HexSalt());

    private static string HexClientHashWithSalt(string password, string saltHex)
        => Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromHexString(saltHex), 600_000, HashAlgorithmName.SHA256, 32));

    // ── PasswordCredentialVerifier 只读扩展 / rehash 判定 ─────────────

    [Fact]
    public void VerifyPlaintextWithUpgrade_LowerIterations_NeedsRehash()
    {
        var protector = new FakeCredentialProtector();
        var assembled = AssembleForPassword("Secret123!", 100_000, 16);
        var secretHash = protector.Protect(Encoding.UTF8.GetBytes(assembled));

        var failure = PasswordCredentialVerifier.VerifyPlaintextWithUpgrade(protector, secretHash, "Secret123!", 600_000, out var upgraded);

        Assert.Null(failure);
        Assert.NotNull(upgraded);
        Assert.StartsWith("600000.", upgraded, StringComparison.Ordinal);
        Assert.True(PasswordHasher.VerifyPassword("Secret123!", upgraded!));
    }

    [Fact]
    public void VerifyPlaintextWithUpgrade_Legacy32Salt_NeedsRehash()
    {
        var protector = new FakeCredentialProtector();
        var assembled = AssembleForPassword("Secret123!", 600_000, 32);
        var secretHash = protector.Protect(Encoding.UTF8.GetBytes(assembled));

        var failure = PasswordCredentialVerifier.VerifyPlaintextWithUpgrade(protector, secretHash, "Secret123!", 600_000, out var upgraded);

        Assert.Null(failure);
        Assert.NotNull(upgraded);
        Assert.True(PasswordHasher.VerifyPassword("Secret123!", upgraded!));
    }

    [Fact]
    public void VerifyPlaintextWithUpgrade_UpToDate_DoesNotUpgrade()
    {
        var protector = new FakeCredentialProtector();
        var assembled = AssembleForPassword("Secret123!", 600_000, 16);
        var secretHash = protector.Protect(Encoding.UTF8.GetBytes(assembled));

        var failure = PasswordCredentialVerifier.VerifyPlaintextWithUpgrade(protector, secretHash, "Secret123!", 600_000, out var upgraded);

        Assert.Null(failure);
        Assert.Null(upgraded);
    }

    [Fact]
    public void VerifyPlaintextWithUpgrade_WrongPassword_ReturnsMismatch_NoUpgrade()
    {
        var protector = new FakeCredentialProtector();
        var assembled = AssembleForPassword("Secret123!", 100_000, 16);
        var secretHash = protector.Protect(Encoding.UTF8.GetBytes(assembled));

        var failure = PasswordCredentialVerifier.VerifyPlaintextWithUpgrade(protector, secretHash, "WrongPass1!", 600_000, out var upgraded);

        Assert.Equal(PasswordVerificationFailureCodes.PasswordMismatch, failure);
        Assert.Null(upgraded);
    }

    [Fact]
    public void PasswordCredentialVerifier_Source_IsReadOnly_NoSecretHashWrites()
    {
        var source = File.ReadAllText(FindRepoFile("_Framework/AuthCenter/PasswordCredentialVerifier.cs"));

        Assert.DoesNotContain("SecretHash =", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SecretHash=", source, StringComparison.Ordinal);
        Assert.DoesNotContain("EntityUpdateAsync", source, StringComparison.Ordinal);
        Assert.DoesNotContain("EntityCreateAsync", source, StringComparison.Ordinal);
        Assert.DoesNotContain("BindAsync(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ResetAsync(", source, StringComparison.Ordinal);
    }

    [Fact]
    public void AccountCredentialService_Contract_HasNoHttpExposureAttributes()
    {
        var methods = typeof(IAccountCredentialService).GetMethods();
        Assert.NotEmpty(methods);
        foreach (var method in methods)
        {
            Assert.DoesNotContain(method.GetCustomAttributes(inherit: false), a => a.GetType().Name.Contains("ApiExpose", StringComparison.Ordinal));
        }
        Assert.True(typeof(IAccountCredentialService).IsPublic);
        Assert.True(typeof(IAccountCredentialService).IsInterface);
    }

    [Fact]
    public async Task FactorService_GetByEmailAsync_NormalizesAndFinds()
    {
        var host = CreateHost();
        var ct = TestContext.Current.CancellationToken;
        await SeedAccountAsync(host.Stub, "u-cs-email");
        var factors = host.Stub.Use<IAuthFactorService>();
        await factors.BindAsync("u-cs-email", AuthFactorTypes.Email, "  User@Example.COM ", ct: ct);

        var hit = await factors.GetByEmailAsync(" user@example.com ", ct);
        Assert.NotNull(hit);
        Assert.Equal("u-cs-email", hit!.UId);
        Assert.Null(await factors.GetByEmailAsync("nobody@example.com", ct));
    }

    // ── 辅助类 ────────────────────────────────────────────────────────

    /// <summary>测试用 Availability 标记（非守卫投影，随 fake writer 同步注册）。</summary>
    private sealed class TestBusinessAuditWriterAvailability : IBusinessAuditWriterAvailability
    {
    }

    private sealed class RecordingBusinessAuditWriter : IBusinessAuditWriter
    {
        public List<BusinessAuditEntry> Entries { get; } = [];
        public bool ThrowOnWrite { get; set; }

        public Task SaveAsync(BusinessAuditEntry entry, CancellationToken ct = default)
            => SaveStrictAsync(entry, ct);

        public Task SaveBatchAsync(IReadOnlyList<BusinessAuditEntry> entries, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task SaveStrictAsync(BusinessAuditEntry entry, CancellationToken ct = default)
        {
            if (ThrowOnWrite) throw new InvalidOperationException("audit boom");
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;

    private static string FindRepoFile(string relativePath)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(ThisFile())!);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException($"未找到仓库文件：{relativePath}");
    }
}

/// <summary>测试用安全日志捕获桩（AuthCenter.Tests 内另有同名私有桩，避免命名冲突使用独立名）。</summary>
internal sealed class CapturingSecurityLogSink : ISecurityLogSink
{
    public List<SecurityLogEntry> Entries { get; } = [];

    public Task SaveAsync(SecurityLogEntry entry, CancellationToken ct = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}
