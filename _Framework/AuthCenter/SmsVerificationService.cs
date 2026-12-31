using System;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.SmsCode;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 短信验证码服务实现——v0.19.0 Phase 2c（Oracle 方向 A）：**委托 SmsCode 唯一引擎**（<see cref="ISmsCodeService"/>）。
/// <para>AuthCenter 不再持有 <c>ISmsSender</c>/<c>SmsRecordEntity</c>/内建 Provider/短信频控配置；全部发送/校验/频控/
/// 场景/存储/发送渠道由 SmsCode 扩展拥有（单源）。本服务只做：引擎解析（<c>User.Use&lt;ISmsCodeService&gt;()</c> 帧内懒加载）、
/// SmsCode 类型化结果 → AuthCenter 公开异常契约映射（见下表）。</para>
/// <para>错误映射：必填参数缺失/空白（request 空 / phone / scene / code）→<c>INVALID_ARGUMENT</c>(400，不进入 SmsCode 引擎——防 null 键 Dictionary 抛 500)；
/// CaptchaFailed→<c>CAPTCHA_FAILED</c>(400)；UnknownScene→<c>INVALID_SCENE</c>(400)；
/// ScopeMissing→<c>SCOPE_MISSING</c>(400)；RateLimited→429（<c>RATE_LIMITED</c>，透传真实 RetryAfterSeconds）；
/// SenderUnavailable→<c>SMS_SENDER_NOT_CONFIGURED</c>(503)；
/// NotFound/Expired/Mismatch→<c>SMS_CODE_NOT_FOUND</c>/<c>SMS_CODE_EXPIRED</c>/<c>SMS_CODE_MISMATCH</c>(400)；
/// SmsCode 未启用（守卫异常）→<c>SMS_CODE_ENGINE_NOT_ENABLED</c>(503)。</para>
/// <para>V4.10.53（领域自治，ADR90）：继承 <see cref="DomainServiceBase"/>；<c>[DiContractIgnore]</c> 豁免 SG1a DI001。</para>
/// </summary>
[DiContractIgnore]
public sealed class SmsVerificationService : DomainServiceBase, ISmsVerificationService
{
    private ISmsCodeService? _smsCode;

    public SmsVerificationService(IDomainUser user) : base(user)
    {
    }

    private ISmsCodeService SmsCode
    {
        get
        {
            if (_smsCode is not null) return _smsCode;
            try
            {
                _smsCode = User.Use<ISmsCodeService>();
                return _smsCode;
            }
            catch (InvalidOperationException ex)
            {
                // DomainGuardException : InvalidOperationException——AOP 守卫拒绝或 SmsCode 未启用（DI 无 ISmsCodeService）
                // 统一 fail-closed 503 类型化错误（不静默/不 500 泄漏）
                throw NotEnabled(ex);
            }
        }
    }

    /// <summary>必填参数缺失/空白 → 400 INVALID_ARGUMENT（与 /login/ticket 等既有参数错误口径一致；防 null 键 Dictionary 异常冒泡 500）。</summary>
    private static DomainException InvalidArgument()
        => new("请求参数缺失或非法（phone/scene/code 必填）") { ErrorCode = "INVALID_ARGUMENT" };

    private static ServiceNotConfiguredException NotEnabled(Exception inner)
        => new("SmsCode:ISmsCodeService", "SMS_CODE_ENGINE_NOT_ENABLED", inner)
            { ErrorCode = "SMS_CODE_ENGINE_NOT_ENABLED" };

    /// <inheritdoc />
    public async Task SendCodeAsync(SendSmsCodeRequest request, CancellationToken ct = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Phone) || string.IsNullOrWhiteSpace(request.Scene))
            throw InvalidArgument();

        var result = await SmsCode.SendCodeAsync(request.Scene, request.Phone, request.Phone, request.CaptchaToken, ct);
        if (result.Sent) return;

        switch (result.Failure)
        {
            case SmsCodeSendFailure.CaptchaFailed:
                throw new DomainException("CAPTCHA_FAILED") { ErrorCode = "CAPTCHA_FAILED" };
            case SmsCodeSendFailure.RateLimited:
                throw new RateLimitedException(
                    RetryAfterSeconds.From(TimeSpan.FromSeconds(result.RetryAfterSeconds ?? 0)),
                    $"sms:{request.Phone}:{request.Scene}");
            case SmsCodeSendFailure.SenderUnavailable:
                throw new ServiceNotConfiguredException("sms-sender", "SMS_SENDER_NOT_CONFIGURED")
                    { ErrorCode = "SMS_SENDER_NOT_CONFIGURED" };
            case SmsCodeSendFailure.UnknownScene:
                throw new DomainException("INVALID_SCENE") { ErrorCode = "INVALID_SCENE" };
            case SmsCodeSendFailure.ScopeMissing:
                throw new DomainException("SCOPE_MISSING") { ErrorCode = "SCOPE_MISSING" };
            default:
                throw new DomainException("SMS_SEND_FAILED") { ErrorCode = "SMS_SEND_FAILED" };
        }
    }

    /// <inheritdoc />
    public async Task<SmsVerifyResponse> VerifyCodeAsync(SmsVerifyRequest request, CancellationToken ct = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Phone)
            || string.IsNullOrWhiteSpace(request.Scene) || string.IsNullOrWhiteSpace(request.Code))
            throw InvalidArgument();

        var result = await SmsCode.VerifyCodeAsync(request.Scene, request.Phone, request.Code, ct);
        if (result.Verified) return new SmsVerifyResponse(true);

        switch (result.Failure)
        {
            case SmsCodeFailure.NotFound:
                throw new DomainException("SMS_CODE_NOT_FOUND") { ErrorCode = "SMS_CODE_NOT_FOUND" };
            case SmsCodeFailure.Expired:
                throw new DomainException("SMS_CODE_EXPIRED") { ErrorCode = "SMS_CODE_EXPIRED" };
            case SmsCodeFailure.Mismatch:
                throw new DomainException("SMS_CODE_MISMATCH") { ErrorCode = "SMS_CODE_MISMATCH" };
            case SmsCodeFailure.RateLimited:
                throw new RateLimitedException(
                    RetryAfterSeconds.From(TimeSpan.FromSeconds(result.RetryAfterSeconds ?? 0)),
                    $"sms:{request.Phone}:{request.Scene}");
            case SmsCodeFailure.UnknownScene:
                throw new DomainException("INVALID_SCENE") { ErrorCode = "INVALID_SCENE" };
            case SmsCodeFailure.ScopeMissing:
                throw new DomainException("SCOPE_MISSING") { ErrorCode = "SCOPE_MISSING" };
            default:
                throw new DomainException("SMS_VERIFY_FAILED") { ErrorCode = "SMS_VERIFY_FAILED" };
        }
    }
}
