using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>标准登录认证因子 SPI（AuthCenter 内置四因子 + 扩展自定义因子；v0.26.0 WP-C §3.1 冻结签名）。
/// <para>注册：<c>TryAddEnumerableConstructible&lt;IAuthenticationMethod, TImpl&gt;()</c>（AuthCenter <c>LoginInteraction</c> 能力组）；
/// 消费方启用 AuthCenter 即可发现。</para>
/// <para>注意：因子可用性 fail-closed 双重门 —— <c>EnabledAuthTypes</c>（领域，默认 <c>["sms","password","federated"]</c>）+
/// <see cref="IsAvailableAsync"/>（依赖装配）。</para></summary>
public interface IAuthenticationMethod : IDomainService
{
    /// <summary>因子方法名：<c>"password"</c> | <c>"sms"</c> | <c>"email_otp"</c> | <c>"federated"</c> | 扩展值。</summary>
    string Method { get; }

    /// <summary>本因子单因素达成的 ACR（<see cref="AuthCenterAcrValues"/> 常量）。</summary>
    string Acr { get; }

    /// <summary>本因子 AMR（RFC 8176）：<c>["pwd"]</c> / <c>["sms"]</c> / <c>["otp"]</c> / <c>["swk"]</c>。</summary>
    IReadOnlyList<string> Amr { get; }

    /// <summary>依赖是否可用（<c>IEmailSender</c> / <c>ISmsCodeService</c> / <c>IExternalIdpAuthenticator</c> 未装配 → false：不列出、不受理）。</summary>
    Task<bool> IsAvailableAsync(CancellationToken ct = default);

    /// <summary>发起挑战（发码/预检）。<c>password</c>/<c>federated</c> 可无状态返回 <c>NextAction=verify</c>；
    /// <c>email_otp</c> 必须落 <c>AuthLoginChallengeEntity</c>。</summary>
    Task<AuthMethodChallenge> ChallengeAsync(AuthMethodChallengeContext context, CancellationToken ct = default);

    /// <summary>校验凭据（不写会话、不写审计、不签发——会话/审计/频控归登录交互服务）。</summary>
    Task<AuthMethodVerifyResult> VerifyAsync(AuthMethodVerifyContext context, CancellationToken ct = default);
}

/// <summary>挑战上下文。</summary>
/// <param name="AuthRequestHash">本次交互的 <c>AuthRequest.RequestHash</c>（不暴露句柄明文）。</param>
/// <param name="Identifier">规范化账号标识（可空）。</param>
/// <param name="CaptchaToken">CAPTCHA 令牌（可空，透传给 SmsCode 等）。</param>
/// <param name="Parameters">因子自定义参数（可空）。</param>
/// <param name="RemoteIp">对端 IP（可空）。</param>
public sealed record AuthMethodChallengeContext(
    string AuthRequestHash, string? Identifier, string? CaptchaToken,
    IReadOnlyDictionary<string, string?>? Parameters, string? RemoteIp);

/// <summary>挑战结果。</summary>
/// <param name="ChallengeId">挑战标识（无状态因子为 null）。</param>
/// <param name="NextAction"><c>"verify"</c> | <c>"redirect"</c>（v1 四因子均返回 <c>"verify"</c>；redirect 预留给未来通道型因子）。</param>
/// <param name="RedirectUrl">重定向地址（预留，可空）。</param>
/// <param name="RetryAfterSeconds">频控剩余秒数（可空）。</param>
/// <param name="ExpiresInSeconds">挑战有效期秒数（可空）。</param>
/// <param name="FailureCode">内部码（不直接对外）：<c>CAPTCHA_FAILED</c>｜<c>RATE_LIMITED</c>｜<c>EMAIL_SENDER_NOT_CONFIGURED</c>｜<c>SMS_CODE_ENGINE_NOT_ENABLED</c>｜<c>ACCOUNT_NOT_ELIGIBLE</c>。</param>
public sealed record AuthMethodChallenge(
    string? ChallengeId, string NextAction, string? RedirectUrl = null,
    int? RetryAfterSeconds = null, int? ExpiresInSeconds = null, string? FailureCode = null);

/// <summary>因子校验上下文。</summary>
public sealed record AuthMethodVerifyContext(
    string AuthRequestHash, string? ChallengeId, string? Identifier, string? Credential,
    IReadOnlyDictionary<string, string?>? Parameters, string? RemoteIp);

/// <summary>因子校验结果。</summary>
/// <param name="Success">是否校验通过。</param>
/// <param name="UserId">认证主体（成功时为 UId）。</param>
/// <param name="Acr">成功时本因子达成 ACR（= 因子 <see cref="IAuthenticationMethod.Acr"/>）。</param>
/// <param name="Amr">成功时本因子 AMR（= 因子 <see cref="IAuthenticationMethod.Amr"/>）。</param>
/// <param name="FailReason">内部码（仅审计/日志；对外统一 <c>INVALID_CREDENTIALS</c>）。</param>
/// <param name="MustChangePassword"><c>password</c> 因子的初始口令强制改密信号。</param>
public sealed record AuthMethodVerifyResult(
    bool Success, string? UserId, string? Acr = null, IReadOnlyList<string>? Amr = null,
    string? FailReason = null, bool MustChangePassword = false);

/// <summary>ACR 取值（领域常量单一源；<c>acr_values</c> 匹配用）。</summary>
public static class AuthCenterAcrValues
{
    /// <summary>密码单因素。</summary>
    public const string PasswordAcr = "urn:tk:acr:password";

    /// <summary>短信验证码单因素。</summary>
    public const string Sms = "urn:tk:acr:sms";

    /// <summary>邮箱验证码单因素。</summary>
    public const string EmailOtp = "urn:tk:acr:email_otp";

    /// <summary>联邦单因素。</summary>
    public const string Federated = "urn:tk:acr:federated";

    /// <summary>第二因素达成（step-up 目标）。</summary>
    public const string Mfa = "urn:tk:acr:mfa";

    /// <summary>全部 ACR 值（声明顺序）。</summary>
    public static IReadOnlyList<string> All { get; } = [PasswordAcr, Sms, EmailOtp, Federated, Mfa];
}
