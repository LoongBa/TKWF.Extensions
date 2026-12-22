using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain.Interception.Filters;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.SmsCode;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 短信验证码服务契约（AuthCenter 内建短信入口——v0.19.0 Phase 2c 起**委托 SmsCode 唯一引擎**）。
/// <para>发送（生成/频控/落库/门禁/发送）与校验（单次消费/失败作废/频控）全部委托
/// <see cref="ISmsCodeService"/>（SmsCode.Abstractions）；本扩展不再自带 <c>ISmsSender</c>/<c>SmsRecordEntity</c>
/// /短信频控配置；场景使用 <see cref="SmsScenes"/>（login/register/bind/reset）。</para>
/// <para>错误映射（fail-closed）：缺少 SmsCode 扩展 → <c>SMS_CODE_ENGINE_NOT_ENABLED</c>（503）；频控 → 429
/// （<c>SMS_RATE_LIMITED</c>/<c>SMS_VERIFY_ATTEMPT_LIMIT</c>，带 RetryAfterSeconds）；场景非法/作用域缺失/门禁失败 → 400；
/// 验证码不匹配/过期/未找到 → 400（<c>SMS_CODE_MISMATCH</c>/<c>SMS_CODE_EXPIRED</c>/<c>SMS_CODE_NOT_FOUND</c>）。</para>
/// </summary>
public interface ISmsVerificationService : IDomainService
{
    /// <summary>发送验证码（委托 SmsCode；频控命中抛 RateLimitedException；缺引擎/发送器抛 ServiceNotConfiguredException）。
    /// <paramref name="request"/>：<c>{phone, scene, captchaToken?}</c>（body 绑定；login 场景按 SmsCode 场景策略可能需要 captchaToken）。</summary>
    [AllowAnonymousFlag]
    [ApiExpose(RestRoute = "/sms/send-code", RestMethod = "POST", AllowAnonymous = true)]
    Task SendCodeAsync(SendSmsCodeRequest request, CancellationToken ct = default);

    /// <summary>校验验证码（委托 SmsCode；成功单次消费；失败抛类型化异常）。
    /// <paramref name="request"/>：<c>{phone, code, scene}</c>（body 绑定）。</summary>
    [AllowAnonymousFlag]
    [ApiExpose(RestRoute = "/sms/verify", RestMethod = "POST", AllowAnonymous = true)]
    Task<SmsVerifyResponse> VerifyCodeAsync(SmsVerifyRequest request, CancellationToken ct = default);
}
