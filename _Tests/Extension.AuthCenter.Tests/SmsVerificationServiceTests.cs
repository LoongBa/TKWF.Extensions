using System;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Exceptions;
using TKWF.Ext.SmsCode;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.19.0 Phase 2c（Oracle 方向 A）：AuthCenter <see cref="SmsVerificationService"/> 委托 SmsCode 唯一引擎
/// ——契约测试：参数透传（scene/subject/deliveryTarget/captchaToken）、SmsCode 类型化结果 → AuthCenter 公开异常契约映射、
/// 缺引擎 fail-closed 503（SMS_CODE_ENGINE_NOT_ENABLED）。真实 SmsCode 引擎路径由 AuthenticationProductionPathTests 覆盖。
/// </summary>
public class SmsVerificationServiceTests
{
    private sealed class FakeSmsCodeService : ISmsCodeService
    {
        public string? LastScene { get; private set; }
        public string? LastSubject { get; private set; }
        public string? LastDeliveryTarget { get; private set; }
        public string? LastCaptchaToken { get; private set; }
        public SmsCodeSendResult SendResult { get; set; } = new(true, null, null);
        public SmsCodeVerifyResult VerifyResult { get; set; } = new(true, null);

        public Task<SmsCodeSendResult> SendCodeAsync(string scene, string subject, string deliveryTarget,
            string? captchaToken, CancellationToken ct = default)
        {
            LastScene = scene;
            LastSubject = subject;
            LastDeliveryTarget = deliveryTarget;
            LastCaptchaToken = captchaToken;
            return Task.FromResult(SendResult);
        }

        public Task<SmsCodeVerifyResult> VerifyCodeAsync(string scene, string subject, string code,
            CancellationToken ct = default)
        {
            LastScene = scene;
            LastSubject = subject;
            return Task.FromResult(VerifyResult);
        }
    }

    private static (SmsVerificationService Service, FakeSmsCodeService Engine) CreateService()
    {
        var fake = new FakeSmsCodeService();
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var stub = AuthenticationTestHost.CreateStub(fsql, register: (services, _) =>
            services.AddSingleton<ISmsCodeService>(fake));
        return (new SmsVerificationService(stub), fake);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "login")]
    [InlineData("   ", "login")]
    [InlineData("13800138000", null)]
    [InlineData("13800138000", "  ")]
    public async Task SendCode_MissingPhoneOrScene_ThrowsInvalidArgument400(string? phone, string? scene)
    {
        var (service, engine) = CreateService();

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.SendCodeAsync(new SendSmsCodeRequest(phone!, scene!), TestContext.Current.CancellationToken));

        Assert.Equal("INVALID_ARGUMENT", ex.ErrorCode);
        Assert.Null(engine.LastScene);   // 不进入 SmsCode 引擎（防 Dictionary null 键 500）
    }

    [Fact]
    public async Task SendCode_NullRequest_ThrowsInvalidArgument400()
    {
        var (service, _) = CreateService();
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.SendCodeAsync(null!, TestContext.Current.CancellationToken));
        Assert.Equal("INVALID_ARGUMENT", ex.ErrorCode);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("", "123456", "login")]
    [InlineData("13800138000", "", "login")]
    [InlineData("13800138000", "123456", null)]
    [InlineData("13800138000", "   ", "login")]
    public async Task VerifyCode_MissingPhoneCodeOrScene_ThrowsInvalidArgument400(string? phone, string? code, string? scene)
    {
        var (service, engine) = CreateService();

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.VerifyCodeAsync(new SmsVerifyRequest(phone!, code!, scene!), TestContext.Current.CancellationToken));

        Assert.Equal("INVALID_ARGUMENT", ex.ErrorCode);
        Assert.Null(engine.LastScene);
    }

    [Fact]
    public async Task VerifyCode_NullRequest_ThrowsInvalidArgument400()
    {
        var (service, _) = CreateService();
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.VerifyCodeAsync(null!, TestContext.Current.CancellationToken));
        Assert.Equal("INVALID_ARGUMENT", ex.ErrorCode);
    }

    [Fact]
    public async Task SendCode_DelegatesToSmsCode_WithSceneSubjectDeliveryAndCaptchaToken()
    {
        var (service, engine) = CreateService();

        await service.SendCodeAsync(new SendSmsCodeRequest("13800138000", SmsScenes.Reset, "challenge:answer"),
            TestContext.Current.CancellationToken);

        Assert.Equal(SmsScenes.Reset, engine.LastScene);
        Assert.Equal("13800138000", engine.LastSubject);
        Assert.Equal("13800138000", engine.LastDeliveryTarget);
        Assert.Equal("challenge:answer", engine.LastCaptchaToken);
    }

    [Theory]
    [InlineData(SmsCodeSendFailure.CaptchaFailed, "CAPTCHA_FAILED", 400)]
    [InlineData(SmsCodeSendFailure.UnknownScene, "INVALID_SCENE", 400)]
    [InlineData(SmsCodeSendFailure.ScopeMissing, "SCOPE_MISSING", 400)]
    public async Task SendCode_Failures_MapToDomainException(SmsCodeSendFailure failure, string code, int _)
    {
        var (service, engine) = CreateService();
        engine.SendResult = new SmsCodeSendResult(false, failure, null);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.SendCodeAsync(new SendSmsCodeRequest("13800138000", SmsScenes.Login),
                TestContext.Current.CancellationToken));

        Assert.Equal(code, ex.ErrorCode);
    }

    [Fact]
    public async Task SendCode_RateLimited_MapsTo429_WithRetryAfter()
    {
        var (service, engine) = CreateService();
        engine.SendResult = new SmsCodeSendResult(false, SmsCodeSendFailure.RateLimited, 42);

        var ex = await Assert.ThrowsAsync<RateLimitedException>(() =>
            service.SendCodeAsync(new SendSmsCodeRequest("13800138000", SmsScenes.Login),
                TestContext.Current.CancellationToken));

        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.Equal(42, ex.RetryAfterSeconds);
        Assert.Equal("sms:13800138000:login", ex.Scope);
    }

    [Fact]
    public async Task SendCode_RateLimited_MissingRetryAfter_NormalizesTo1()
    {
        var (service, engine) = CreateService();
        engine.SendResult = new SmsCodeSendResult(false, SmsCodeSendFailure.RateLimited, null);

        var ex = await Assert.ThrowsAsync<RateLimitedException>(() =>
            service.SendCodeAsync(new SendSmsCodeRequest("13800138000", SmsScenes.Login),
                TestContext.Current.CancellationToken));

        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.Equal(1, ex.RetryAfterSeconds);
    }

    [Fact]
    public async Task SendCode_SenderUnavailable_MapsTo503()
    {
        var (service, engine) = CreateService();
        engine.SendResult = new SmsCodeSendResult(false, SmsCodeSendFailure.SenderUnavailable, null);

        var ex = await Assert.ThrowsAsync<ServiceNotConfiguredException>(() =>
            service.SendCodeAsync(new SendSmsCodeRequest("13800138000", SmsScenes.Login),
                TestContext.Current.CancellationToken));

        Assert.Equal("SMS_SENDER_NOT_CONFIGURED", ex.ErrorCode);
    }

    [Fact]
    public async Task VerifyCode_Verified_DelegatesAndReturnsTrue()
    {
        var (service, engine) = CreateService();
        engine.VerifyResult = new SmsCodeVerifyResult(true, null);

        var response = await service.VerifyCodeAsync(
            new SmsVerifyRequest("13800138000", "123456", SmsScenes.Login), TestContext.Current.CancellationToken);

        Assert.True(response.Verified);
        Assert.Equal(SmsScenes.Login, engine.LastScene);
        Assert.Equal("13800138000", engine.LastSubject);
    }

    [Theory]
    [InlineData(SmsCodeFailure.NotFound, "SMS_CODE_NOT_FOUND")]
    [InlineData(SmsCodeFailure.Expired, "SMS_CODE_EXPIRED")]
    [InlineData(SmsCodeFailure.Mismatch, "SMS_CODE_MISMATCH")]
    [InlineData(SmsCodeFailure.UnknownScene, "INVALID_SCENE")]
    [InlineData(SmsCodeFailure.ScopeMissing, "SCOPE_MISSING")]
    public async Task VerifyCode_BusinessFailures_MapToDomainException(SmsCodeFailure failure, string code)
    {
        var (service, engine) = CreateService();
        engine.VerifyResult = new SmsCodeVerifyResult(false, failure);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.VerifyCodeAsync(new SmsVerifyRequest("13800138000", "000000", SmsScenes.Login),
                TestContext.Current.CancellationToken));

        Assert.Equal(code, ex.ErrorCode);
    }

    [Fact]
    public async Task VerifyCode_RateLimited_MapsTo429()
    {
        var (service, engine) = CreateService();
        engine.VerifyResult = new SmsCodeVerifyResult(false, SmsCodeFailure.RateLimited, 15);

        var ex = await Assert.ThrowsAsync<RateLimitedException>(() =>
            service.VerifyCodeAsync(new SmsVerifyRequest("13800138000", "000000", SmsScenes.Login),
                TestContext.Current.CancellationToken));

        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.Equal(15, ex.RetryAfterSeconds);
        Assert.Equal("sms:13800138000:login", ex.Scope);
    }

    [Fact]
    public async Task VerifyCode_RateLimited_MissingRetryAfter_NormalizesTo1()
    {
        var (service, engine) = CreateService();
        engine.VerifyResult = new SmsCodeVerifyResult(false, SmsCodeFailure.RateLimited);

        var ex = await Assert.ThrowsAsync<RateLimitedException>(() =>
            service.VerifyCodeAsync(new SmsVerifyRequest("13800138000", "000000", SmsScenes.Login),
                TestContext.Current.CancellationToken));

        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.Equal(1, ex.RetryAfterSeconds);
    }

    [Fact]
    public async Task SendCode_WithoutSmsCodeEngine_FailsClosed503()
    {
        // SmsCode 扩展未启用（DI 无 ISmsCodeService）→ 类型化 503（不静默/不 500 泄漏）
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var stub = AuthenticationTestHost.CreateStub(fsql);
        var service = new SmsVerificationService(stub);

        var ex = await Assert.ThrowsAsync<ServiceNotConfiguredException>(() =>
            service.SendCodeAsync(new SendSmsCodeRequest("13800138000", SmsScenes.Login),
                TestContext.Current.CancellationToken));

        Assert.Equal("SMS_CODE_ENGINE_NOT_ENABLED", ex.ErrorCode);
    }
}
