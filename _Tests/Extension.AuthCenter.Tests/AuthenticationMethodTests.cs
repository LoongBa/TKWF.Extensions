using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.Emailing;
using TKWF.Ext.SecurityLog;
using TKWF.Ext.SmsCode;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.26.0 WP-C §3.2/§7.1：内置四因子 <see cref="IAuthenticationMethod"/> 实现用例——
/// <see cref="PasswordFactor"/>（统一失败 / MustChange / rehash-on-login best-effort / dummy 路径）、
/// <see cref="SmsFactor"/>（委托 ISmsCodeService + 失败码映射）、
/// <see cref="EmailOtpFactor"/>（挑战落库 / 单次 CAS / 过期 / MaxAttempts / 频控 / 防枚举 / 未装配降级）、
/// <see cref="FederatedFactor"/>（复用 FederatedAccountLinker / AutoProvision / 失败统一）。
/// </summary>
public class AuthenticationMethodTests
{
    // ── 宿主 ──────────────────────────────────────────────────────────

    private sealed class FactorHost
    {
        public required StubDomainUser Stub { get; init; }
        public required AuthCenterOptions AuthOptions { get; init; }
        public required DomainOptions DomainOptions { get; init; }
        public required ICredentialProtector Protector { get; init; }
        public required CapturingSecurityLogSink Sink { get; init; }
        public required FakeEmailSender? EmailSender { get; init; }
        public required FakeSmsCodeService? SmsCode { get; init; }
        public required FakeExternalIdpAuthenticator? ExternalIdp { get; init; }
        public required MutableTimeProvider TimeProvider { get; init; }
        public required MemoryRateLimitCheck RateLimit { get; init; }
    }

    private static FactorHost CreateHost(
        Action<AuthCenterOptions>? configureAuth = null,
        bool withEmailSender = true,
        bool withSmsCode = true,
        bool withExternalIdp = true,
        ICredentialWriteCore? writeCoreOverride = null,
        MutableTimeProvider? timeProvider = null)
    {
        var authOptions = AuthenticationTestHost.CreateOptions();
        configureAuth?.Invoke(authOptions);
        var domainOptions = new DomainOptions();
        var protector = new FakeCredentialProtector();
        var sink = new CapturingSecurityLogSink();
        var emailSender = withEmailSender ? new FakeEmailSender() : null;
        var smsCode = withSmsCode ? new FakeSmsCodeService() : null;
        var externalIdp = withExternalIdp ? new FakeExternalIdpAuthenticator() : null;
        var clock = timeProvider ?? new MutableTimeProvider(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));
        var rateLimit = new MemoryRateLimitCheck();

        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<AuthLoginChallengeEntity>();

        AccountCredentialService? service = null;
        var stub = AuthenticationTestHost.CreateStub(fsql, register: (services, u) =>
        {
            services.AddSingleton(typeof(IEntityDAC<AuthLoginChallengeEntity>), typeof(FreeSqlEntityDAC<AuthLoginChallengeEntity>));
            services.AddSingleton<ISecurityLogSink>(sink);
            services.AddSingleton<IAuthFactorService>(new AuthFactorService(
                u, Options.Create(new SecurityLoggingOptions()), NullLogger<AuthFactorService>.Instance));
            services.AddSingleton<IFreezeService>(new FreezeService(
                u, Options.Create(new SecurityLoggingOptions()), NullLogger<FreezeService>.Instance));
            services.AddSingleton<IFreezeStateProvider>(new FreezeStateProvider(u));
            services.AddSingleton<IAuthAccountQueryService>(new AuthAccountQueryService(u));
            services.AddSingleton<IAuthAccountService>(new AuthAccountService(
                u, Options.Create(domainOptions), Options.Create(authOptions), protector));
            services.AddSingleton<IExternalIdentityService>(new PlatformAccountMapService(
                u, NullLogger<PlatformAccountMapService>.Instance));
            services.AddSingleton<IAccountCredentialService>(_ => service!);
            services.AddSingleton<ICredentialWriteCore>(_ => writeCoreOverride ?? (ICredentialWriteCore)service!);
            if (emailSender is not null) services.AddSingleton<IEmailSender>(emailSender);
            if (smsCode is not null) services.AddSingleton<ISmsCodeService>(smsCode);
            if (externalIdp is not null) services.AddSingleton<IExternalIdpAuthenticator>(externalIdp);
        });

        service = new AccountCredentialService(
            stub, Options.Create(domainOptions), Options.Create(authOptions), protector, stub.ServiceProvider!,
            NullLogger<AccountCredentialService>.Instance, clock);

        return new FactorHost
        {
            Stub = stub,
            AuthOptions = authOptions,
            DomainOptions = domainOptions,
            Protector = protector,
            Sink = sink,
            EmailSender = emailSender,
            SmsCode = smsCode,
            ExternalIdp = externalIdp,
            TimeProvider = clock,
            RateLimit = rateLimit,
        };
    }

    private static PasswordFactor CreatePasswordFactor(FactorHost host)
        => new(host.Stub, host.Protector, Options.Create(host.DomainOptions), Options.Create(host.AuthOptions),
            NullLogger<PasswordFactor>.Instance);

    private static SmsFactor CreateSmsFactor(FactorHost host)
        => new(host.Stub, Options.Create(host.AuthOptions), NullLogger<SmsFactor>.Instance);

    private static EmailOtpFactor CreateEmailOtpFactor(FactorHost host)
        => new(host.Stub, host.Stub.ServiceProvider!, host.RateLimit, Options.Create(host.AuthOptions),
            NullLogger<EmailOtpFactor>.Instance, host.TimeProvider);

    private static FederatedFactor CreateFederatedFactor(FactorHost host)
        => new(host.Stub, Options.Create(host.AuthOptions), NullLogger<FederatedFactor>.Instance);

    private static Task SeedAccountAsync(StubDomainUser stub, string uid, bool isEnabled = true)
        => stub.Use<AuthAccountEntityDataService>().CreateAsync(new AuthAccountEntity { UId = uid, IsEnabled = isEnabled });

    private static string AssembleLegacyHash(string password, int iterations, int saltBytes)
    {
        var salt = RandomNumberGenerator.GetBytes(saltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
        return $"{iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    // ── PasswordFactor ───────────────────────────────────────────────

    [Fact]
    public async Task PasswordFactor_IsAvailable_RespectsEnabledAuthTypes()
    {
        var host = CreateHost();
        var factor = CreatePasswordFactor(host);
        Assert.True(await factor.IsAvailableAsync(TestContext.Current.CancellationToken));
        Assert.Equal("password", factor.Method);
        Assert.Equal(AuthCenterAcrValues.PasswordAcr, factor.Acr);
        Assert.Contains("pwd", factor.Amr);

        var disabledHost = CreateHost(o => o.EnabledAuthTypes = ["sms", "federated"]);
        Assert.False(await CreatePasswordFactor(disabledHost).IsAvailableAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PasswordFactor_Challenge_IsStatelessVerify()
    {
        var host = CreateHost();
        var challenge = await CreatePasswordFactor(host).ChallengeAsync(
            new AuthMethodChallengeContext("req", "u-pw", null, null, null), TestContext.Current.CancellationToken);
        Assert.Null(challenge.ChallengeId);
        Assert.Equal("verify", challenge.NextAction);
        Assert.Null(challenge.FailureCode);
    }

    [Fact]
    public async Task PasswordFactor_Verify_Success_ByUidAndPhone_PropagatesMustChange()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost();
        await SeedAccountAsync(host.Stub, "u-pw-1");
        var write = await host.Stub.Use<IAccountCredentialService>().SetPasswordAsync(
            new SetPasswordRequest("u-pw-1", "Secret123!", MustChangePassword: true), ct);
        Assert.True(write.Succeeded);
        await host.Stub.Use<IAuthFactorService>().BindAsync("u-pw-1", AuthFactorTypes.Sms, "13800000001", ct: ct);

        var factor = CreatePasswordFactor(host);
        var byUid = await factor.VerifyAsync(
            new AuthMethodVerifyContext("req", null, "u-pw-1", "Secret123!", null, null), ct);
        Assert.True(byUid.Success);
        Assert.Equal("u-pw-1", byUid.UserId);
        Assert.Equal(AuthCenterAcrValues.PasswordAcr, byUid.Acr);
        Assert.Contains("pwd", byUid.Amr);
        Assert.True(byUid.MustChangePassword);

        var byPhone = await factor.VerifyAsync(
            new AuthMethodVerifyContext("req", null, "13800000001", "Secret123!", null, null), ct);
        Assert.True(byPhone.Success);
        Assert.Equal("u-pw-1", byPhone.UserId);
    }

    [Fact]
    public async Task PasswordFactor_Verify_Failures_UnifiedInternalReasons()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost();
        await SeedAccountAsync(host.Stub, "u-pw-fail");
        await host.Stub.Use<IAccountCredentialService>().SetPasswordAsync(new SetPasswordRequest("u-pw-fail", "Secret123!"), ct);
        await SeedAccountAsync(host.Stub, "u-pw-disabled", isEnabled: false);
        await host.Stub.Use<IAccountCredentialService>().SetPasswordAsync(new SetPasswordRequest("u-pw-disabled", "Secret123!"), ct);
        await SeedAccountAsync(host.Stub, "u-pw-frozen");
        await host.Stub.Use<IAccountCredentialService>().SetPasswordAsync(new SetPasswordRequest("u-pw-frozen", "Secret123!"), ct);
        await host.Stub.Use<IFreezeService>().FreezeAsync("u-pw-frozen", "manual", null, null, ct: ct);

        var factor = CreatePasswordFactor(host);

        var wrong = await factor.VerifyAsync(new AuthMethodVerifyContext("req", null, "u-pw-fail", "WrongPass1!", null, null), ct);
        Assert.False(wrong.Success);
        Assert.Equal("PASSWORD_MISMATCH", wrong.FailReason);

        var missing = await factor.VerifyAsync(new AuthMethodVerifyContext("req", null, "u-pw-missing", "Secret123!", null, null), ct);
        Assert.False(missing.Success);
        Assert.Equal("ACCOUNT_NOT_FOUND", missing.FailReason);

        var disabled = await factor.VerifyAsync(new AuthMethodVerifyContext("req", null, "u-pw-disabled", "Secret123!", null, null), ct);
        Assert.Equal("ACCOUNT_DISABLED", disabled.FailReason);

        var frozen = await factor.VerifyAsync(new AuthMethodVerifyContext("req", null, "u-pw-frozen", "Secret123!", null, null), ct);
        Assert.Equal("ACCOUNT_FROZEN", frozen.FailReason);

        var blank = await factor.VerifyAsync(new AuthMethodVerifyContext("req", null, "u-pw-fail", "", null, null), ct);
        Assert.Equal("PASSWORD_REQUIRED", blank.FailReason);
    }

    [Fact]
    public async Task PasswordFactor_Verify_RehashOnLogin_UpgradesLegacySalt32_NoTokenVersionOrHistoryChange()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost();
        await SeedAccountAsync(host.Stub, "u-pw-rehash");
        var legacyAssembled = AssembleLegacyHash("Secret123!", 600_000, 32);
        var legacyBlob = host.Protector.Protect(Encoding.UTF8.GetBytes(legacyAssembled));
        await host.Stub.Use<AuthFactorEntityDataService>().EntityCreateAsync(new AuthFactorEntity
        {
            UId = "u-pw-rehash",
            FactorType = (int)AuthFactorTypes.Password,
            Identifier = "u-pw-rehash",
            SecretHash = legacyBlob,
            MustChange = true,
        }, ct);

        var outcome = await CreatePasswordFactor(host).VerifyAsync(
            new AuthMethodVerifyContext("req", null, "u-pw-rehash", "Secret123!", null, null), ct);

        Assert.True(outcome.Success);
        Assert.True(outcome.MustChangePassword);
        var factor = await host.Stub.Use<AuthFactorEntityDataService>().EntityGetAsync(
            f => f.UId == "u-pw-rehash" && f.FactorType == (int)AuthFactorTypes.Password, ct);
        Assert.NotEqual(legacyBlob, factor!.SecretHash);
        var upgraded = Encoding.UTF8.GetString(host.Protector.Unprotect(factor.SecretHash!));
        var parts = upgraded.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.Equal("600000", parts[0]);
        Assert.Equal(16, Convert.FromBase64String(parts[1]).Length);
        Assert.Null(PasswordCredentialVerifier.VerifyPlaintext(host.Protector, factor.SecretHash!, "Secret123!"));
        Assert.True(factor.MustChange);

        // 升级不改 TokenVersion、不追加历史
        var account = await host.Stub.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-pw-rehash", ct);
        Assert.Equal(0, account!.TokenVersion);
        Assert.Empty(await host.Stub.Use<PasswordHistoryEntityDataService>().GetRecentAsync("u-pw-rehash", 10, ct));

        var log = host.Sink.Entries.Single(e => e.EventType == SecurityLogEventTypes.PasswordHashUpgraded);
        Assert.DoesNotContain(legacyAssembled, log.Detail ?? "", StringComparison.Ordinal);
        Assert.Contains("oldSaltBytes=32", log.Detail ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task PasswordFactor_Verify_RehashOnLoginDisabled_DoesNotUpgrade()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost(o => o.LoginInteraction.RehashOnLogin = false);
        await SeedAccountAsync(host.Stub, "u-pw-norehash");
        var legacyBlob = host.Protector.Protect(Encoding.UTF8.GetBytes(AssembleLegacyHash("Secret123!", 600_000, 32)));
        await host.Stub.Use<AuthFactorEntityDataService>().EntityCreateAsync(new AuthFactorEntity
        {
            UId = "u-pw-norehash",
            FactorType = (int)AuthFactorTypes.Password,
            Identifier = "u-pw-norehash",
            SecretHash = legacyBlob,
        }, ct);

        var outcome = await CreatePasswordFactor(host).VerifyAsync(
            new AuthMethodVerifyContext("req", null, "u-pw-norehash", "Secret123!", null, null), ct);

        Assert.True(outcome.Success);
        var factor = await host.Stub.Use<AuthFactorEntityDataService>().EntityGetAsync(
            f => f.UId == "u-pw-norehash" && f.FactorType == (int)AuthFactorTypes.Password, ct);
        Assert.Equal(legacyBlob, factor!.SecretHash);
        Assert.DoesNotContain(host.Sink.Entries, e => e.EventType == SecurityLogEventTypes.PasswordHashUpgraded);
    }

    [Fact]
    public async Task PasswordFactor_Verify_RehashWriteFailure_StillSucceeds()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost(writeCoreOverride: new ThrowingCredentialWriteCore());
        await SeedAccountAsync(host.Stub, "u-pw-upgfail");
        var legacyBlob = host.Protector.Protect(Encoding.UTF8.GetBytes(AssembleLegacyHash("Secret123!", 100_000, 16)));
        await host.Stub.Use<AuthFactorEntityDataService>().EntityCreateAsync(new AuthFactorEntity
        {
            UId = "u-pw-upgfail",
            FactorType = (int)AuthFactorTypes.Password,
            Identifier = "u-pw-upgfail",
            SecretHash = legacyBlob,
        }, ct);

        var outcome = await CreatePasswordFactor(host).VerifyAsync(
            new AuthMethodVerifyContext("req", null, "u-pw-upgfail", "Secret123!", null, null), ct);

        Assert.True(outcome.Success);
        Assert.Equal("u-pw-upgfail", outcome.UserId);
    }

    // ── SmsFactor ────────────────────────────────────────────────────

    [Fact]
    public async Task SmsFactor_IsAvailable_DependsOnEngineAndEnabledAuthTypes()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.True(await CreateSmsFactor(CreateHost()).IsAvailableAsync(ct));
        Assert.False(await CreateSmsFactor(CreateHost(withSmsCode: false)).IsAvailableAsync(ct));
        Assert.False(await CreateSmsFactor(CreateHost(o => o.EnabledAuthTypes = ["password"])).IsAvailableAsync(ct));
    }

    [Fact]
    public async Task SmsFactor_Challenge_DelegatesToSmsCode_AndMapsFailures()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost();
        var factor = CreateSmsFactor(host);

        var ok = await factor.ChallengeAsync(new AuthMethodChallengeContext("req", "13800000001", "cap-1", null, null), ct);
        Assert.Null(ok.FailureCode);
        Assert.Equal("verify", ok.NextAction);
        var sent = Assert.Single(host.SmsCode!.Sends);
        Assert.Equal(SmsScenes.Login, sent.Scene);
        Assert.Equal("13800000001", sent.Subject);
        Assert.Equal("13800000001", sent.Target);
        Assert.Equal("cap-1", sent.Captcha);

        host.SmsCode.SendResult = new SmsCodeSendResult(false, SmsCodeSendFailure.CaptchaFailed, null);
        var captcha = await factor.ChallengeAsync(new AuthMethodChallengeContext("req", "13800000001", null, null, null), ct);
        Assert.Equal("CAPTCHA_FAILED", captcha.FailureCode);

        host.SmsCode.SendResult = new SmsCodeSendResult(false, SmsCodeSendFailure.RateLimited, 42);
        var limited = await factor.ChallengeAsync(new AuthMethodChallengeContext("req", "13800000001", null, null, null), ct);
        Assert.Equal("RATE_LIMITED", limited.FailureCode);
        Assert.Equal(42, limited.RetryAfterSeconds);

        host.SmsCode.SendResult = new SmsCodeSendResult(false, SmsCodeSendFailure.SenderUnavailable, null);
        var unavailable = await factor.ChallengeAsync(new AuthMethodChallengeContext("req", "13800000001", null, null, null), ct);
        Assert.Equal("SMS_SENDER_UNAVAILABLE", unavailable.FailureCode);

        var blank = await factor.ChallengeAsync(new AuthMethodChallengeContext("req", " ", null, null, null), ct);
        Assert.Equal("ACCOUNT_NOT_ELIGIBLE", blank.FailureCode);
    }

    [Fact]
    public async Task SmsFactor_Verify_Success_AndFailureMappings()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost();
        await SeedAccountAsync(host.Stub, "u-sms-1");
        await host.Stub.Use<IAuthFactorService>().BindAsync("u-sms-1", AuthFactorTypes.Sms, "13800000001", ct: ct);
        var factor = CreateSmsFactor(host);

        host.SmsCode!.VerifyResult = new SmsCodeVerifyResult(true, null);
        var success = await factor.VerifyAsync(new AuthMethodVerifyContext("req", null, "13800000001", "123456", null, null), ct);
        Assert.True(success.Success);
        Assert.Equal("u-sms-1", success.UserId);
        Assert.Equal(AuthCenterAcrValues.Sms, success.Acr);
        Assert.Contains("sms", success.Amr);
        Assert.Equal("123456", host.SmsCode.LastVerifyCode);

        host.SmsCode.VerifyResult = new SmsCodeVerifyResult(false, SmsCodeFailure.Mismatch);
        var mismatch = await factor.VerifyAsync(new AuthMethodVerifyContext("req", null, "13800000001", "000000", null, null), ct);
        Assert.False(mismatch.Success);
        Assert.Equal("SMS_CODE_MISMATCH", mismatch.FailReason);

        host.SmsCode.VerifyResult = new SmsCodeVerifyResult(false, SmsCodeFailure.Expired);
        Assert.Equal("SMS_CODE_EXPIRED", (await factor.VerifyAsync(new AuthMethodVerifyContext("req", null, "13800000001", "000000", null, null), ct)).FailReason);

        host.SmsCode.VerifyResult = new SmsCodeVerifyResult(false, SmsCodeFailure.RateLimited, 30);
        Assert.Equal("RATE_LIMITED", (await factor.VerifyAsync(new AuthMethodVerifyContext("req", null, "13800000001", "000000", null, null), ct)).FailReason);

        host.SmsCode.VerifyResult = new SmsCodeVerifyResult(true, null);
        var unbound = await factor.VerifyAsync(new AuthMethodVerifyContext("req", null, "13900000009", "123456", null, null), ct);
        Assert.False(unbound.Success);
        Assert.Equal("ACCOUNT_NOT_FOUND", unbound.FailReason);
    }

    // ── EmailOtpFactor ───────────────────────────────────────────────

    private static Action<AuthCenterOptions> EmailOtpEnabled => o => o.EnabledAuthTypes = ["sms", "password", "federated", "email_otp"];

    [Fact]
    public async Task EmailOtpFactor_IsAvailable_DependsOnSenderAndEnabledAuthTypes()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.True(await CreateEmailOtpFactor(CreateHost(EmailOtpEnabled)).IsAvailableAsync(ct));
        Assert.False(await CreateEmailOtpFactor(CreateHost(EmailOtpEnabled, withEmailSender: false)).IsAvailableAsync(ct));
        Assert.False(await CreateEmailOtpFactor(CreateHost()).IsAvailableAsync(ct));   // 默认 EnabledAuthTypes 不含 email_otp
    }

    [Fact]
    public async Task EmailOtpFactor_ChallengeThenVerify_Success_SingleUseCas()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost(EmailOtpEnabled);
        await SeedAccountAsync(host.Stub, "u-email-1");
        await host.Stub.Use<IAuthFactorService>().BindAsync("u-email-1", AuthFactorTypes.Email, "user@example.com", ct: ct);
        var factor = CreateEmailOtpFactor(host);

        var challenge = await factor.ChallengeAsync(
            new AuthMethodChallengeContext("req-email-1", " User@Example.com ", null, null, null), ct);
        Assert.Null(challenge.FailureCode);
        Assert.Equal("verify", challenge.NextAction);
        Assert.False(string.IsNullOrEmpty(challenge.ChallengeId));
        Assert.Equal(300, challenge.ExpiresInSeconds);

        var message = Assert.Single(host.EmailSender!.Messages);
        Assert.Equal("user@example.com", message.To);
        var code = Regex.Match(message.Body ?? "", @"\d{6}").Value;
        Assert.Equal(6, code.Length);

        // 挑战行只存散列（无明文 challengeId/code）
        var stored = await host.Stub.Use<AuthLoginChallengeEntityDataService>().EntityGetAsync(
            c => c.RequestHash == "req-email-1", ct);
        Assert.NotNull(stored);
        Assert.Equal("challenge:email_otp", stored!.Method);
        Assert.NotEqual(code, stored.CodeHash);
        Assert.NotEqual(challenge.ChallengeId, stored.ChallengeHash);

        var verified = await factor.VerifyAsync(new AuthMethodVerifyContext(
            "req-email-1", challenge.ChallengeId, "user@example.com", code, null, null), ct);
        Assert.True(verified.Success);
        Assert.Equal("u-email-1", verified.UserId);
        Assert.Equal(AuthCenterAcrValues.EmailOtp, verified.Acr);
        Assert.Contains("otp", verified.Amr);

        var replay = await factor.VerifyAsync(new AuthMethodVerifyContext(
            "req-email-1", challenge.ChallengeId, "user@example.com", code, null, null), ct);
        Assert.False(replay.Success);
        Assert.Equal("CHALLENGE_CONSUMED", replay.FailReason);
    }

    [Fact]
    public async Task EmailOtpFactor_Verify_WrongCode_MaxAttemptsInvalidatesChallenge()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost(o =>
        {
            EmailOtpEnabled(o);
            o.LoginInteraction.EmailOtp.MaxAttempts = 2;
        });
        await SeedAccountAsync(host.Stub, "u-email-max");
        await host.Stub.Use<IAuthFactorService>().BindAsync("u-email-max", AuthFactorTypes.Email, "max@example.com", ct: ct);
        var factor = CreateEmailOtpFactor(host);

        var challenge = await factor.ChallengeAsync(new AuthMethodChallengeContext("req-max", "max@example.com", null, null, null), ct);
        var code = Regex.Match(host.EmailSender!.Messages[0].Body ?? "", @"\d{6}").Value;

        var wrong = code == "000000" ? "111111" : "000000";
        Assert.Equal("OTP_MISMATCH", (await factor.VerifyAsync(new AuthMethodVerifyContext("req-max", challenge.ChallengeId, "max@example.com", wrong, null, null), ct)).FailReason);
        Assert.Equal("OTP_MISMATCH", (await factor.VerifyAsync(new AuthMethodVerifyContext("req-max", challenge.ChallengeId, "max@example.com", wrong, null, null), ct)).FailReason);
        var exceeded = await factor.VerifyAsync(new AuthMethodVerifyContext("req-max", challenge.ChallengeId, "max@example.com", code, null, null), ct);
        Assert.False(exceeded.Success);
        Assert.Equal("CHALLENGE_ATTEMPTS_EXCEEDED", exceeded.FailReason);
    }

    [Fact]
    public async Task EmailOtpFactor_Verify_Expired_AndRequestHashMismatch()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));
        var host = CreateHost(EmailOtpEnabled, timeProvider: clock);
        await SeedAccountAsync(host.Stub, "u-email-exp");
        await host.Stub.Use<IAuthFactorService>().BindAsync("u-email-exp", AuthFactorTypes.Email, "exp@example.com", ct: ct);
        var factor = CreateEmailOtpFactor(host);

        var challenge = await factor.ChallengeAsync(new AuthMethodChallengeContext("req-exp", "exp@example.com", null, null, null), ct);
        var code = Regex.Match(host.EmailSender!.Messages[0].Body ?? "", @"\d{6}").Value;

        var wrongReq = await factor.VerifyAsync(new AuthMethodVerifyContext("req-other", challenge.ChallengeId, "exp@example.com", code, null, null), ct);
        Assert.Equal("CHALLENGE_NOT_FOUND", wrongReq.FailReason);

        clock.Advance(TimeSpan.FromSeconds(301));
        var expired = await factor.VerifyAsync(new AuthMethodVerifyContext("req-exp", challenge.ChallengeId, "exp@example.com", code, null, null), ct);
        Assert.False(expired.Success);
        Assert.Equal("CHALLENGE_EXPIRED", expired.FailReason);
    }

    [Fact]
    public async Task EmailOtpFactor_Challenge_ResendRateLimited()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost(EmailOtpEnabled);
        await SeedAccountAsync(host.Stub, "u-email-rl");
        await host.Stub.Use<IAuthFactorService>().BindAsync("u-email-rl", AuthFactorTypes.Email, "rl@example.com", ct: ct);
        var factor = CreateEmailOtpFactor(host);

        var first = await factor.ChallengeAsync(new AuthMethodChallengeContext("req-rl", "rl@example.com", null, null, null), ct);
        Assert.Null(first.FailureCode);

        var second = await factor.ChallengeAsync(new AuthMethodChallengeContext("req-rl", "rl@example.com", null, null, null), ct);
        Assert.Equal("RATE_LIMITED", second.FailureCode);
        Assert.True(second.RetryAfterSeconds is > 0);
        Assert.Single(host.EmailSender!.Messages);
    }

    [Fact]
    public async Task EmailOtpFactor_Challenge_UnboundEmail_SameShapeResponse_NoEmailSent()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost(EmailOtpEnabled);
        var factor = CreateEmailOtpFactor(host);

        var challenge = await factor.ChallengeAsync(new AuthMethodChallengeContext("req-ghost", "ghost@example.com", null, null, null), ct);

        Assert.Null(challenge.FailureCode);
        Assert.Equal("verify", challenge.NextAction);
        Assert.False(string.IsNullOrEmpty(challenge.ChallengeId));
        Assert.Empty(host.EmailSender!.Messages);
    }

    [Fact]
    public async Task EmailOtpFactor_Verify_UnboundEmail_FailsUnified()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost(EmailOtpEnabled);
        var factor = CreateEmailOtpFactor(host);

        var challenge = await factor.ChallengeAsync(new AuthMethodChallengeContext("req-ghost2", "ghost2@example.com", null, null, null), ct);
        // 未发信：任取 6 位码 → 失败（不泄露挑战是否存在）
        var result = await factor.VerifyAsync(new AuthMethodVerifyContext(
            "req-ghost2", challenge.ChallengeId, "ghost2@example.com", "111111", null, null), ct);

        Assert.False(result.Success);
        Assert.Equal("OTP_MISMATCH", result.FailReason);
    }

    // ── FederatedFactor ──────────────────────────────────────────────

    private static Dictionary<string, string?> FedParams(string channelType = "wechat_mp", string channelId = "ch-wechat")
        => new()
        {
            ["channelType"] = channelType,
            ["channel_id"] = channelId,
            ["code"] = "auth-code",
        };

    [Fact]
    public async Task FederatedFactor_IsAvailable_DependsOnAuthenticatorAndEnabledAuthTypes()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.True(await CreateFederatedFactor(CreateHost()).IsAvailableAsync(ct));
        Assert.False(await CreateFederatedFactor(CreateHost(withExternalIdp: false)).IsAvailableAsync(ct));
        Assert.False(await CreateFederatedFactor(CreateHost(o => o.EnabledAuthTypes = ["sms"])).IsAvailableAsync(ct));
    }

    [Fact]
    public async Task FederatedFactor_Verify_MapsBoundAccount()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost();
        await SeedAccountAsync(host.Stub, "u-fed-1");
        await host.Stub.Use<IAuthFactorService>().BindAsync("u-fed-1", AuthFactorTypes.Federated, "ch-wechat|openid-1", ct: ct);
        host.ExternalIdp!.Result = new ExternalIdpAuthResult(true, "openid-1", null, 2);
        var factor = CreateFederatedFactor(host);

        var result = await factor.VerifyAsync(new AuthMethodVerifyContext("req-fed", null, null, null, FedParams(), null), ct);

        Assert.True(result.Success);
        Assert.Equal("u-fed-1", result.UserId);
        Assert.Equal(AuthCenterAcrValues.Federated, result.Acr);
        Assert.Contains("swk", result.Amr);
        Assert.Equal("wechat_mp", host.ExternalIdp.LastChannelType);
        Assert.Equal("auth-code", host.ExternalIdp.LastParameters!["code"]);
    }

    [Fact]
    public async Task FederatedFactor_Verify_AutoProvisionFalse_Unbound_FailsNotProvisioned()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost(o => o.FederatedProvisioning.AutoProvision = false);
        host.ExternalIdp!.Result = new ExternalIdpAuthResult(true, "openid-new", null, 2);

        var result = await CreateFederatedFactor(host).VerifyAsync(
            new AuthMethodVerifyContext("req-fed", null, null, null, FedParams(), null), ct);

        Assert.False(result.Success);
        Assert.Equal("ACCOUNT_NOT_PROVISIONED", result.FailReason);
        Assert.Null(await host.Stub.Use<IAuthFactorService>().GetByExternalIdAsync("ch-wechat", "openid-new", ct));
    }

    [Fact]
    public async Task FederatedFactor_Verify_AutoProvisionTrue_CreatesOnce_ThenReuses()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost();
        host.ExternalIdp!.Result = new ExternalIdpAuthResult(true, "openid-auto", null, 2);
        var factor = CreateFederatedFactor(host);

        var first = await factor.VerifyAsync(new AuthMethodVerifyContext("req-fed", null, null, null, FedParams(), null), ct);
        Assert.True(first.Success);
        Assert.False(string.IsNullOrEmpty(first.UserId));
        Assert.NotNull(await host.Stub.Use<IAuthFactorService>().GetByExternalIdAsync("ch-wechat", "openid-auto", ct));

        var second = await factor.VerifyAsync(new AuthMethodVerifyContext("req-fed", null, null, null, FedParams(), null), ct);
        Assert.True(second.Success);
        Assert.Equal(first.UserId, second.UserId);
    }

    [Fact]
    public async Task FederatedFactor_Verify_MissingParameters_AndExternalFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = CreateHost();
        var factor = CreateFederatedFactor(host);

        var missingType = await factor.VerifyAsync(new AuthMethodVerifyContext(
            "req-fed", null, null, null, new Dictionary<string, string?> { ["channel_id"] = "ch-wechat" }, null), ct);
        Assert.Equal("INVALID_REQUEST", missingType.FailReason);

        var missingChannel = await factor.VerifyAsync(new AuthMethodVerifyContext(
            "req-fed", null, null, null, new Dictionary<string, string?> { ["channelType"] = "wechat_mp" }, null), ct);
        Assert.Equal("INVALID_REQUEST", missingChannel.FailReason);

        host.ExternalIdp!.Result = new ExternalIdpAuthResult(false, null, "INVALID_CODE", 0);
        var authFail = await factor.VerifyAsync(new AuthMethodVerifyContext("req-fed", null, null, null, FedParams(), null), ct);
        Assert.False(authFail.Success);
        Assert.Equal("INVALID_CODE", authFail.FailReason);
    }

    // ── 测试桩 ───────────────────────────────────────────────────────

    private sealed class FakeEmailSender : IEmailSender
    {
        public List<EmailMessage> Messages { get; } = [];

        public Task SendAsync(EmailMessage message, CancellationToken ct = default)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSmsCodeService : ISmsCodeService
    {
        public SmsCodeSendResult SendResult { get; set; } = new(true, null, null);
        public SmsCodeVerifyResult VerifyResult { get; set; } = new(true, null);
        public List<(string Scene, string Subject, string Target, string? Captcha)> Sends { get; } = [];
        public string? LastVerifyCode { get; private set; }

        public Task<SmsCodeSendResult> SendCodeAsync(string scene, string subject, string deliveryTarget, string? captchaToken, CancellationToken ct = default)
        {
            Sends.Add((scene, subject, deliveryTarget, captchaToken));
            return Task.FromResult(SendResult);
        }

        public Task<SmsCodeVerifyResult> VerifyCodeAsync(string scene, string subject, string code, CancellationToken ct = default)
        {
            LastVerifyCode = code;
            return Task.FromResult(VerifyResult);
        }
    }

    private sealed class FakeExternalIdpAuthenticator : IExternalIdpAuthenticator
    {
        public ExternalIdpAuthResult Result { get; set; } = new(true, "openid-1", null, 2);
        public string? LastChannelType { get; private set; }
        public IReadOnlyDictionary<string, string?>? LastParameters { get; private set; }

        public Task<ExternalIdpAuthResult> AuthenticateAsync(string channelType, IReadOnlyDictionary<string, string?> parameters, CancellationToken ct = default)
        {
            LastChannelType = channelType;
            LastParameters = parameters;
            return Task.FromResult(Result);
        }
    }

    private sealed class ThrowingCredentialWriteCore : ICredentialWriteCore
    {
        public Task<CredentialWriteResult> WritePlaintextAsync(string uid, string plaintext, bool mustChange, AuthFactorSources source, string? actorUid, CancellationToken ct)
            => throw new InvalidOperationException("write core boom");

        public Task<CredentialWriteResult> WritePreHashedAsync(string uid, string assembledHash, bool mustChange, AuthFactorSources source, string? actorUid, CancellationToken ct)
            => throw new InvalidOperationException("write core boom");

        public Task<int> WriteLegacyClientHashAsync(string uid, string newClientHashHex, string saltHex, bool mustChange, AuthFactorSources source, CancellationToken ct)
            => throw new InvalidOperationException("write core boom");

        public Task UpgradeHashAsync(string uid, string newAssembledHash, CancellationToken ct)
            => throw new InvalidOperationException("write core boom");
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public MutableTimeProvider(DateTimeOffset start) => _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }
}
