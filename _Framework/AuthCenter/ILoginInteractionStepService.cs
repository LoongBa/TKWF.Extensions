using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 登录交互步骤 API 领域结果（v0.26.0 WP-C §5.1——internal，供 Web 薄层
/// <see cref="AuthCenterLoginInteractionHttpBinding"/> 统一写出）。
/// <para>成功：<see cref="Body"/> 为 JSON 字符串（<see cref="ContentType"/> 缺省 <c>application/json; charset=utf-8</c>）；
/// 失败：<see cref="ErrorCode"/> 非空（Web 薄层据此渲染 RFC 9457 ProblemDetails
/// <c>application/problem+json; charset=utf-8</c>，不携带内部原因）；<see cref="SetCookieHeaders"/> 支持多条
/// <c>Set-Cookie</c>（<c>__Secure-ac-lr</c> 轮换/清除 + <c>__Secure-ac-sess</c> SSO 会话）。</para>
/// </summary>
internal sealed record LoginInteractionEndpointResult(
    int StatusCode,
    string? Body = null,
    string? ContentType = null,
    int? RetryAfterSeconds = null,
    string? Location = null,
    IReadOnlyList<string>? SetCookieHeaders = null,
    string? ErrorCode = null);

/// <summary>登录交互步骤 API 对外错误码（v0.26.0 WP-C §5.1 错误码全集——ProblemDetails <c>errorCode</c> 取值单一源）。</summary>
internal static class LoginInteractionErrorCodes
{
    /// <summary>400：句柄无效/已消费/已过期/cookie 不匹配/绑定参数不一致/未知或未启用方法/畸形请求。</summary>
    public const string InvalidRequest = "INVALID_REQUEST";

    /// <summary>401：统一认证失败（账号不存在/未设密/禁用/冻结/凭据错/OTP 错或过期/第二因素任何失败）——不区分原因。</summary>
    public const string InvalidCredentials = "INVALID_CREDENTIALS";

    /// <summary>400：<c>acr_values</c> 未满足（<c>complete</c>）。</summary>
    public const string UnmetAuthenticationRequirements = "UNMET_AUTHENTICATION_REQUIREMENTS";

    /// <summary>400：2b <c>IAuthorizationCodeIssuer</c> 返回 <c>unauthorized_client</c>（<c>client.Trusted=false</c>；§1.4.2 精确映射，原样小写）。</summary>
    public const string UnauthorizedClient = "unauthorized_client";

    /// <summary>400：CAPTCHA 校验失败（challenge）。</summary>
    public const string CaptchaFailed = "CAPTCHA_FAILED";

    /// <summary>429：限流（附 <c>Retry-After</c>）。</summary>
    public const string RateLimited = "RATE_LIMITED";

    /// <summary>503：Email 发送器未配置（challenge）。</summary>
    public const string EmailSenderNotConfigured = "EMAIL_SENDER_NOT_CONFIGURED";

    /// <summary>503：短信验证码引擎未启用（challenge）。</summary>
    public const string SmsCodeEngineNotEnabled = "SMS_CODE_ENGINE_NOT_ENABLED";

    /// <summary>503：短信发送器不可用（challenge）。</summary>
    public const string SmsSenderUnavailable = "SMS_SENDER_UNAVAILABLE";

    /// <summary>503：2b 授权码签发端口不可解析（<c>complete</c> 运行时 fail-closed）。</summary>
    public const string AuthorizationServiceUnavailable = "AUTHORIZATION_SERVICE_UNAVAILABLE";

    /// <summary>500：内部错误（不泄细节）。</summary>
    public const string ServerError = "SERVER_ERROR";
}

/// <summary>
/// 登录交互内部失败码（仅进 <c>AuthLoginAttempt.FailReason</c> / 审计日志 / 日志，<b>不出响应体</b>；
/// 对外一律折叠为 <see cref="LoginInteractionErrorCodes.InvalidCredentials"/> 等统一码）。
/// </summary>
internal static class LoginInteractionInternalFailureCodes
{
    /// <summary>第二因素校验器未注册（fail-closed）。</summary>
    public const string SecondFactorVerifierUnavailable = "SECOND_FACTOR_VERIFIER_UNAVAILABLE";

    /// <summary>第二因素证明无效（含 verifier 返回未通过且未给原因）。</summary>
    public const string SecondFactorProofInvalid = "SECOND_FACTOR_PROOF_INVALID";

    /// <summary>第二因素证明过期（verifier 回报）。</summary>
    public const string SecondFactorProofExpired = "SECOND_FACTOR_PROOF_EXPIRED";

    /// <summary>第二因素证明重放（AuthCenter 唯一索引去重命中）。</summary>
    public const string SecondFactorProofReplayed = "SECOND_FACTOR_PROOF_REPLAYED";

    /// <summary>第二因素证明绑定失配（auth_request/UId/acr/amr）。</summary>
    public const string SecondFactorProofBindingMismatch = "SECOND_FACTOR_PROOF_BINDING_MISMATCH";

    /// <summary>首因素校验失败且因子未给原因。</summary>
    public const string InvalidCredentials = "INVALID_CREDENTIALS";

    /// <summary>首因素成功但会话未建立（防御）。</summary>
    public const string SecondFactorMissingFirstFactor = "SECOND_FACTOR_MISSING_FIRST_FACTOR";
}

/// <summary><c>POST /auth/login-interaction/{authRequest}/challenge</c> 请求体 DTO（领域层内部入参，Web 薄层已解析 JSON）。</summary>
/// <param name="Method">因子方法名（<c>password</c> | <c>sms</c> | <c>email_otp</c> | <c>federated</c> | 扩展值）。</param>
/// <param name="Identifier">账号标识（可空）。</param>
/// <param name="CaptchaToken">CAPTCHA 令牌（可空，透传因子）。</param>
/// <param name="Parameters">因子自定义参数（可空）。</param>
internal sealed record LoginInteractionChallengeInput(
    string? Method,
    string? Identifier = null,
    string? CaptchaToken = null,
    IReadOnlyDictionary<string, string?>? Parameters = null);

/// <summary><c>POST /auth/login-interaction/{authRequest}/verify</c> 请求体 DTO（领域层内部入参，Web 薄层已解析 JSON）。</summary>
/// <param name="Method">因子方法名。</param>
/// <param name="Identifier">账号标识（可空）。</param>
/// <param name="Credential">凭据（口令/验证码等，可空）。</param>
/// <param name="ChallengeId">挑战标识（email_otp 等，可空）。</param>
/// <param name="SecondFactorProof">第二因素证明（不透明串，可空；非空即走第二因素分支）。</param>
/// <param name="Parameters">因子自定义参数（可空）。</param>
internal sealed record LoginInteractionVerifyInput(
    string? Method,
    string? Identifier = null,
    string? Credential = null,
    string? ChallengeId = null,
    string? SecondFactorProof = null,
    IReadOnlyDictionary<string, string?>? Parameters = null);

/// <summary>
/// 登录交互步骤 API 领域门面（v0.26.0 WP-C §5.1——<b>internal 内部面，非可替换契约</b>；由
/// <see cref="LoginInteractionService"/> 实现，注册于 <c>LoginInteraction</c> 能力组）。
/// <para>4 个步骤操作：元数据 / challenge / verify / complete。Web 薄层
/// <see cref="AuthCenterLoginInteractionHttpBinding"/> 只做 HTTP 提取（JSON 体/Origin/cookie）并调用本接口；
/// 所有安全判定（句柄有效性/绑定 cookie/请求指纹/限流/统一失败/审计/会话/cookie 轮换）归本接口实现。</para>
/// <para>请求指纹/句柄明文不落库；<c>verify</c> 成功写 <c>ISessionStore</c> 与 <c>__Secure-ac-sess</c>；
/// <c>complete</c> 内 CAS 消费并调 <c>IAuthorizationCodeIssuer</c>（未注册 fail-closed 503）。</para>
/// </summary>
internal interface ILoginInteractionStepService : IDomainService
{
    /// <summary><c>GET /auth/login-interaction/{authRequest}</c>：元数据（启用且可用的因子列表 / prompt / maxAge / acrValues / stepUpRequired / loginHint / expiresInSeconds）。</summary>
    Task<LoginInteractionEndpointResult> GetMetadataAsync(
        string? authRequest, string? bindingCookie, string? remoteIp, string? userAgent, CancellationToken ct = default);

    /// <summary><c>POST /auth/login-interaction/{authRequest}/challenge</c>：发起挑战（发码/预检；委托对应 <see cref="IAuthenticationMethod"/>）。</summary>
    Task<LoginInteractionEndpointResult> ChallengeAsync(
        string? authRequest, string? bindingCookie, LoginInteractionChallengeInput input,
        string? remoteIp, string? userAgent, CancellationToken ct = default);

    /// <summary><c>POST /auth/login-interaction/{authRequest}/verify</c>：因子校验（首因素）或第二因素证明校验；
    /// 成功建/刷会话并写 <c>__Secure-ac-lr</c>（轮换）+ <c>__Secure-ac-sess</c>。</summary>
    Task<LoginInteractionEndpointResult> VerifyAsync(
        string? authRequest, string? bindingCookie, LoginInteractionVerifyInput input,
        string? remoteIp, string? userAgent, CancellationToken ct = default);

    /// <summary><c>POST /auth/login-interaction/{authRequest}/complete</c>：一次性 CAS 消费 + 复核 + 调 2b
    /// <see cref="IAuthorizationCodeIssuer"/> → 302 Location + 清 <c>__Secure-ac-lr</c>（ProblemDetails 失败）。</summary>
    Task<LoginInteractionEndpointResult> CompleteAsync(
        string? authRequest, string? bindingCookie, string? remoteIp, string? userAgent, CancellationToken ct = default);
}
