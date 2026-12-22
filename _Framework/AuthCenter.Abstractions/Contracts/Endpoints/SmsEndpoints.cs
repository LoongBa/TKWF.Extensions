using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Interception.Filters;

namespace TKWF.Ext.AuthCenter;

/// <summary>短信验证码发送端点契约切片（Phase 3 P3-1/P3-2：一端点一切片 + 独立门控）。</summary>
public interface ISmsSendCodeEndpoint : IDomainService
{
    /// <summary>发送验证码（委托 SmsCode；login 场景按策略可能需 captchaToken）。</summary>
    [AllowAnonymousFlag]
    [ApiExpose(RestRoute = "/sms/send-code", RestMethod = "POST", AllowAnonymous = true)]
    Task SendCodeAsync(SendSmsCodeRequest request, CancellationToken ct = default);
}

/// <summary>短信验证码独立校验端点契约切片。</summary>
public interface ISmsVerifyCodeEndpoint : IDomainService
{
    /// <summary>校验验证码（单次消费；不返回令牌）。</summary>
    [AllowAnonymousFlag]
    [ApiExpose(RestRoute = "/sms/verify", RestMethod = "POST", AllowAnonymous = true)]
    Task<SmsVerifyResponse> VerifyCodeAsync(SmsVerifyRequest request, CancellationToken ct = default);
}
