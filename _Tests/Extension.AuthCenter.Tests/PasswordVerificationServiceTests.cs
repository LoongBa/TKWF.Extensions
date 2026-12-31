using System;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.AuthController;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.25.0 WP-E：<see cref="IPasswordVerificationService"/>（服务端明文校验门面）与共享校验核
/// <see cref="PasswordCredentialVerifier"/> 用例。
/// <para>宿主对齐 PasswordCapabilityTests：<see cref="StubDomainUser"/> 直构门面（生产 NoAop 路径等价——
/// DataService 经 <c>User.Use&lt;具体类&gt;()</c> 直建，接口门面经桩内 DI 解析）；SQLite 内存库真实 FreeSqlEntityDAC。</para>
/// </summary>
public class PasswordVerificationServiceTests
{
    private static readonly ICredentialProtector Protector = new FakeCredentialProtector();

    // ── 辅助 ──────────────────────────────────────────────────────────

    /// <summary>模拟客户端 PBKDF2（600000 迭代）→ clientHash hex（SecurePassword 客户端契约）。</summary>
    private static string ClientHash(string password, string saltHex)
        => Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromHexString(saltHex), 600_000, HashAlgorithmName.SHA256, 32));

    private static string NewSalt() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static string ProtectAssembled(string assembled) => Protector.Protect(Encoding.UTF8.GetBytes(assembled));

    private static string BuildAssembled(string iterations, int saltBytes, int hashBytes)
        => $"{iterations}.{Convert.ToBase64String(RandomNumberGenerator.GetBytes(saltBytes))}.{Convert.ToBase64String(RandomNumberGenerator.GetBytes(hashBytes))}";

    private static StubDomainUser CreateStub()
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        return AuthenticationTestHost.CreateStub(fsql, register: (services, user) =>
        {
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(user));
            services.AddSingleton<IAuthAccountService>(new AuthAccountService(
                user, Options.Create(new DomainOptions()), Options.Create(new AuthCenterOptions()), Protector));
            services.AddSingleton<IAuthFactorService>(new AuthFactorService(
                user, Options.Create(new SecurityLoggingOptions()), NullLogger<AuthFactorService>.Instance));
            services.AddSingleton<IFreezeService>(new FreezeService(
                user, Options.Create(new SecurityLoggingOptions()), NullLogger<FreezeService>.Instance));
            services.AddSingleton<IFreezeStateProvider>(new FreezeStateProvider(user));
            services.AddSingleton<IAuthAccountService>(new AuthAccountService(
                user, Options.Create(new DomainOptions()), Options.Create(new AuthCenterOptions()), Protector));
            // v0.26.0 WP-C：B-014 过渡写路径委托 ICredentialWriteCore（单实现双注册）
            services.AddSingleton<IAccountCredentialService>(sp => new AccountCredentialService(
                user, Options.Create(new DomainOptions()), Options.Create(new AuthCenterOptions()), Protector, sp,
                NullLogger<AccountCredentialService>.Instance));
            services.AddSingleton<ICredentialWriteCore>(sp => (ICredentialWriteCore)sp.GetRequiredService<IAccountCredentialService>());
        });
    }

    private static PasswordVerificationService CreateService(StubDomainUser stub)
        => new(stub, Protector, NullLogger<PasswordVerificationService>.Instance);

    private static Task SeedAccountAsync(StubDomainUser stub, string uid, bool isEnabled = true)
        => stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = uid, IsEnabled = isEnabled });

    /// <summary>经生产路径 <see cref="IAuthAccountService.SetPasswordAsync(string, string, string, CancellationToken)"/> 落 SecurePassword 记录（客户端派生 hash）。</summary>
    private static async Task SeedPasswordAsync(StubDomainUser stub, string uid, string password)
    {
        var salt = NewSalt();
        var write = new AuthAccountService(stub, Options.Create(new DomainOptions()), Options.Create(new AuthCenterOptions()), Protector);
        await write.SetPasswordAsync(uid, ClientHash(password, salt), salt, ct: TestContext.Current.CancellationToken);
    }

    /// <summary>直种 Password 因素行（SecretHash 由调用方构造——覆盖损坏密文/畸形格式用例）。</summary>
    private static Task SeedRawSecretHashAsync(StubDomainUser stub, string uid, string protectedBlob)
        => stub.Use<AuthFactorEntityDataService>().EntityCreateAsync(new AuthFactorEntity
        {
            UId = uid,
            FactorType = (int)AuthFactorTypes.Password,
            Identifier = uid,
            SecretHash = protectedBlob,
        });

    private static Task<AuthFactorEntity?> GetPasswordFactorAsync(StubDomainUser stub, string uid)
        => stub.Use<AuthFactorEntityDataService>().EntityGetAsync(
            f => f.UId == uid && f.FactorType == (int)AuthFactorTypes.Password);

    // ── 主路径 / 失败语义 ────────────────────────────────────────────

    /// <summary>D1 兼容性：既有 SecurePassword 记录（客户端派生 hash）无需迁移即可经本门面服务端校验。</summary>
    [Fact]
    public async Task VerifyAsync_CorrectPassword_VerifiesLegacySecurePasswordRecord()
    {
        var stub = CreateStub();
        await SeedAccountAsync(stub, "u-pv-ok");
        await SeedPasswordAsync(stub, "u-pv-ok", "Secret123!");

        var result = await CreateService(stub).VerifyAsync("u-pv-ok", "Secret123!", TestContext.Current.CancellationToken);

        Assert.True(result.Verified);
        Assert.Null(result.FailureCode);
    }

    [Fact]
    public async Task VerifyAsync_WrongPassword_ReturnsMismatch()
    {
        var stub = CreateStub();
        await SeedAccountAsync(stub, "u-pv-bad");
        await SeedPasswordAsync(stub, "u-pv-bad", "Secret123!");

        var result = await CreateService(stub).VerifyAsync("u-pv-bad", "WrongPass1!", TestContext.Current.CancellationToken);

        Assert.False(result.Verified);
        Assert.Equal(PasswordVerificationFailureCodes.PasswordMismatch, result.FailureCode);
    }

    [Theory]
    [InlineData("", "Secret123!")]
    [InlineData("   ", "Secret123!")]
    [InlineData("u-pv-blank", "")]
    [InlineData("u-pv-blank", "   ")]
    public async Task VerifyAsync_BlankInput_ReturnsPasswordRequired(string uid, string password)
    {
        var stub = CreateStub();

        var result = await CreateService(stub).VerifyAsync(uid, password, TestContext.Current.CancellationToken);

        Assert.False(result.Verified);
        Assert.Equal(PasswordVerificationFailureCodes.PasswordRequired, result.FailureCode);
    }

    [Fact]
    public async Task VerifyAsync_AccountMissing_ReturnsAccountNotFound()
    {
        var stub = CreateStub();

        var result = await CreateService(stub).VerifyAsync("u-pv-missing", "Secret123!", TestContext.Current.CancellationToken);

        Assert.False(result.Verified);
        Assert.Equal(PasswordVerificationFailureCodes.AccountNotFound, result.FailureCode);
    }

    [Fact]
    public async Task VerifyAsync_AccountDisabled_ReturnsAccountDisabled()
    {
        var stub = CreateStub();
        await SeedAccountAsync(stub, "u-pv-disabled", isEnabled: false);

        var result = await CreateService(stub).VerifyAsync("u-pv-disabled", "Secret123!", TestContext.Current.CancellationToken);

        Assert.False(result.Verified);
        Assert.Equal(PasswordVerificationFailureCodes.AccountDisabled, result.FailureCode);
    }

    [Fact]
    public async Task VerifyAsync_AccountFrozen_ReturnsAccountFrozen()
    {
        var stub = CreateStub();
        await SeedAccountAsync(stub, "u-pv-frozen");
        await SeedPasswordAsync(stub, "u-pv-frozen", "Secret123!");
        await stub.Use<IFreezeService>().FreezeAsync("u-pv-frozen", "manual", null, null, ct: TestContext.Current.CancellationToken);

        var result = await CreateService(stub).VerifyAsync("u-pv-frozen", "Secret123!", TestContext.Current.CancellationToken);

        Assert.False(result.Verified);
        Assert.Equal(PasswordVerificationFailureCodes.AccountFrozen, result.FailureCode);
    }

    [Fact]
    public async Task VerifyAsync_NoPasswordFactor_ReturnsPasswordNotSet()
    {
        var stub = CreateStub();
        await SeedAccountAsync(stub, "u-pv-nopwd");

        var result = await CreateService(stub).VerifyAsync("u-pv-nopwd", "Secret123!", TestContext.Current.CancellationToken);

        Assert.False(result.Verified);
        Assert.Equal(PasswordVerificationFailureCodes.PasswordNotSet, result.FailureCode);
    }

    [Fact]
    public async Task VerifyAsync_CorruptSecretHash_ReturnsDecryptFailed()
    {
        var stub = CreateStub();
        await SeedAccountAsync(stub, "u-pv-corrupt");
        await SeedRawSecretHashAsync(stub, "u-pv-corrupt", "!!!not-base64!!!");

        var result = await CreateService(stub).VerifyAsync("u-pv-corrupt", "Secret123!", TestContext.Current.CancellationToken);

        Assert.False(result.Verified);
        Assert.Equal(PasswordVerificationFailureCodes.PasswordDecryptFailed, result.FailureCode);
    }

    [Fact]
    public async Task VerifyAsync_ProtectorThrowsFormatException_ReturnsFormatInvalid_NoThrow()
    {
        // 生产 AesGcmCredentialProtector 对非 base64 blob 抛 FormatException → 必须映射 PASSWORD_FORMAT_INVALID，不抛异常（审核 P1-1）
        var stub = CreateStub();
        await SeedAccountAsync(stub, "u-pv-fmt-ex");
        await SeedRawSecretHashAsync(stub, "u-pv-fmt-ex", "not-base64-protected-blob");
        var service = new PasswordVerificationService(stub, new FormatExceptionProtector(), NullLogger<PasswordVerificationService>.Instance);

        var result = await service.VerifyAsync("u-pv-fmt-ex", "Secret123!", TestContext.Current.CancellationToken);

        Assert.False(result.Verified);
        Assert.Equal(PasswordVerificationFailureCodes.PasswordFormatInvalid, result.FailureCode);
    }

    /// <summary>protector 不可用（NullCredentialProtector 的 Unprotect 抛 InvalidOperationException）→ fail-closed PASSWORD_DECRYPT_FAILED，不冒泡异常（DMP-Lite 反馈，BR-50）。</summary>
    [Fact]
    public async Task VerifyAsync_NullCredentialProtector_ReturnsDecryptFailed_NoThrow()
    {
        var stub = CreateStub();
        await SeedAccountAsync(stub, "u-pv-null-protector");
        await SeedRawSecretHashAsync(stub, "u-pv-null-protector", ProtectAssembled(BuildAssembled("600000", 32, 32)));
        var service = new PasswordVerificationService(stub, new NullCredentialProtector(), NullLogger<PasswordVerificationService>.Instance);

        var result = await service.VerifyAsync("u-pv-null-protector", "Secret123!", TestContext.Current.CancellationToken);

        Assert.False(result.Verified);
        Assert.Equal(PasswordVerificationFailureCodes.PasswordDecryptFailed, result.FailureCode);
    }

    [Fact]
    public void SharedCore_NullCredentialProtector_ReturnsDecryptFailed_NoThrow()
    {
        var blob = ProtectAssembled(BuildAssembled("600000", 32, 32));
        var protector = new NullCredentialProtector();

        Assert.Equal(PasswordVerificationFailureCodes.PasswordDecryptFailed, PasswordCredentialVerifier.VerifyPlaintext(protector, blob, "Secret123!"));
        Assert.Equal(PasswordVerificationFailureCodes.PasswordDecryptFailed, PasswordCredentialVerifier.VerifyPlaintextWithUpgrade(protector, blob, "Secret123!", 600_000, out var upgraded));
        Assert.Null(upgraded);
        Assert.Equal(PasswordVerificationFailureCodes.PasswordDecryptFailed, PasswordCredentialVerifier.VerifyClientHash(protector, blob, Convert.ToHexString(RandomNumberGenerator.GetBytes(32))));
    }

    private sealed class FormatExceptionProtector : ICredentialProtector
    {
        public string Protect(byte[] plainText) => throw new FormatException("invalid base64 blob");
        public byte[] Unprotect(string protectedText) => Convert.FromBase64String(protectedText);
    }

    // ── 组装格式全量预检（Oracle P2-1——畸形一律 PASSWORD_FORMAT_INVALID，不误报 MISMATCH） ──

    [Fact]
    public async Task VerifyAsync_TwoSegmentAssembled_ReturnsFormatInvalid()
        => await AssertMalformedAsync("u-pv-fmt-1", "600000.onlytwosegments");

    [Theory]
    [InlineData("99999")]     // 低于下限 100000
    [InlineData("5000001")]   // 超过上限 5000000
    [InlineData("abc")]       // 非数字
    public async Task VerifyAsync_IllegalIterations_ReturnsFormatInvalid(string iterations)
        => await AssertMalformedAsync("u-pv-fmt-iter-" + iterations, BuildAssembled(iterations, 32, 32));

    [Fact]
    public async Task VerifyAsync_IllegalSaltLength_ReturnsFormatInvalid()
        => await AssertMalformedAsync("u-pv-fmt-salt", BuildAssembled("600000", 8, 32));

    [Fact]
    public async Task VerifyAsync_IllegalHashLength_ReturnsFormatInvalid()
        => await AssertMalformedAsync("u-pv-fmt-hash", BuildAssembled("600000", 32, 16));

    [Fact]
    public async Task VerifyAsync_BadBase64Segment_ReturnsFormatInvalid()
        => await AssertMalformedAsync("u-pv-fmt-b64", $"600000.@@@.{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}");

    private static async Task AssertMalformedAsync(string uid, string assembled)
    {
        var stub = CreateStub();
        await SeedAccountAsync(stub, uid);
        await SeedRawSecretHashAsync(stub, uid, ProtectAssembled(assembled));

        var result = await CreateService(stub).VerifyAsync(uid, "Secret123!", TestContext.Current.CancellationToken);

        Assert.False(result.Verified);
        Assert.Equal(PasswordVerificationFailureCodes.PasswordFormatInvalid, result.FailureCode);
    }

    // ── 只读语义（不改存储、不递增 TokenVersion） ─────────────────────

    [Fact]
    public async Task VerifyAsync_DoesNotMutateStoredCredentialOrTokenVersion()
    {
        var stub = CreateStub();
        await SeedAccountAsync(stub, "u-pv-ro");
        await SeedPasswordAsync(stub, "u-pv-ro", "Secret123!");

        var accountBefore = await stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-pv-ro", TestContext.Current.CancellationToken);
        var factorBefore = await GetPasswordFactorAsync(stub, "u-pv-ro");
        var service = CreateService(stub);

        Assert.True((await service.VerifyAsync("u-pv-ro", "Secret123!", TestContext.Current.CancellationToken)).Verified);
        Assert.False((await service.VerifyAsync("u-pv-ro", "WrongPass1!", TestContext.Current.CancellationToken)).Verified);

        var accountAfter = await stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-pv-ro", TestContext.Current.CancellationToken);
        var factorAfter = await GetPasswordFactorAsync(stub, "u-pv-ro");
        Assert.NotNull(accountBefore);
        Assert.NotNull(factorBefore);
        Assert.Equal(accountBefore!.TokenVersion, accountAfter!.TokenVersion);
        Assert.Equal(factorBefore!.SecretHash, factorAfter!.SecretHash);
        Assert.Equal(factorBefore.MustChange, factorAfter.MustChange);
        Assert.Equal(factorBefore.SecretUpdatedAt, factorAfter.SecretUpdatedAt);
    }

    // ── 共享核：明文复杂度策略（Oracle P2-2——Provisioning 与未来 WP-C 复用） ──

    [Fact]
    public void ValidatePasswordPolicyComplexity_EnforceDisabled_PassesWithoutCheck()
    {
        var policy = new PasswordPolicyOptions { EnforcePolicy = false, MinLength = 32, MinCategories = 4 };

        PasswordCredentialVerifier.ValidatePasswordPolicyComplexity(policy, "x");   // 不抛即通过
    }

    [Fact]
    public void ValidatePasswordPolicyComplexity_TooShort_ThrowsPolicyViolation()
    {
        var policy = new PasswordPolicyOptions { EnforcePolicy = true, MinLength = 12, MinCategories = 1 };

        var ex = Assert.Throws<AuthenticationException>(() =>
            PasswordCredentialVerifier.ValidatePasswordPolicyComplexity(policy, "Abcdef1!"));

        Assert.Equal("PASSWORD_POLICY_VIOLATION", ex.Message);
    }

    [Fact]
    public void ValidatePasswordPolicyComplexity_TooFewCategories_ThrowsPolicyViolation()
    {
        var policy = new PasswordPolicyOptions { EnforcePolicy = true, MinLength = 8, MinCategories = 4 };

        // 小写 + 数字 = 2 类 < 4 → 拒绝
        var ex = Assert.Throws<AuthenticationException>(() =>
            PasswordCredentialVerifier.ValidatePasswordPolicyComplexity(policy, "abcdefg1"));
        Assert.Equal("PASSWORD_POLICY_VIOLATION", ex.Message);

        // 大写 + 小写 + 数字 + 符号 = 4 类 → 通过
        PasswordCredentialVerifier.ValidatePasswordPolicyComplexity(policy, "Abcdef1!");
    }

    [Fact]
    public void ValidatePasswordPolicyComplexity_MeetsLengthAndCategories_Passes()
    {
        var policy = new PasswordPolicyOptions { EnforcePolicy = true, MinLength = 8, MinCategories = 2 };

        PasswordCredentialVerifier.ValidatePasswordPolicyComplexity(policy, "abcdefg1");
    }

    // ── 共享核：客户端 hash 比对（Provider 路径——全量预检后比对） ──────

    [Fact]
    public async Task VerifyClientHash_MalformedAssembled_ReturnsFormatInvalid()
    {
        var stub = CreateStub();
        await SeedAccountAsync(stub, "u-pv-cli-1");
        await SeedRawSecretHashAsync(stub, "u-pv-cli-1", ProtectAssembled(BuildAssembled("600000", 8, 32)));
        var factor = await GetPasswordFactorAsync(stub, "u-pv-cli-1");
        var submitted = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        var failure = PasswordCredentialVerifier.VerifyClientHash(Protector, factor!.SecretHash!, submitted);

        Assert.Equal(PasswordVerificationFailureCodes.PasswordFormatInvalid, failure);
    }

    [Fact]
    public void VerifyClientHash_InvalidHex_ReturnsFormatInvalid()
    {
        var salt = NewSalt();
        var assembled = $"600000.{Convert.ToBase64String(Convert.FromHexString(salt))}.{Convert.ToBase64String(Convert.FromHexString(ClientHash("Secret123!", salt)))}";
        var blob = ProtectAssembled(assembled);

        var failure = PasswordCredentialVerifier.VerifyClientHash(Protector, blob, "not-hex");

        Assert.Equal(PasswordVerificationFailureCodes.PasswordFormatInvalid, failure);
    }
}
