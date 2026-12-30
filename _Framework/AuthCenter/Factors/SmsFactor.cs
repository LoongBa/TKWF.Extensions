using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.SmsCode;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 内置短信验证码因子（v0.26.0 WP-C §3.2——<see cref="IAuthenticationMethod"/> 实现，Method = <c>sms</c>）。
/// <para>委托 <see cref="ISmsCodeService"/>（<see cref="SmsScenes.Login"/>；CAPTCHA 门禁由 SmsCode scene 内联，AuthCenter 只透传
/// <c>captchaToken</c>）；Challenge 直接委托 <c>SendCodeAsync</c> 并映射 <see cref="SmsCodeSendFailure"/>；
/// Verify 经 <c>VerifyCodeAsync</c> 通过后按手机因素反查账号——账号必须存在且启用未冻结（<b>不建号</b>，§1.2）；
/// <see cref="ISmsCodeService"/> 未装配或 Method 不在 EnabledAuthTypes → <see cref="IsAvailableAsync"/> = false。</para>
/// </summary>
[DiContractIgnore]
internal sealed class SmsFactor : DomainServiceBase, IAuthenticationMethod
{
    private static readonly IReadOnlyList<string> AmrValues = ["sms"];

    private readonly IOptions<AuthCenterOptions> _options;
    private readonly ILogger<SmsFactor> _logger;

    private ISmsCodeService? _smsCode;
    private IAuthFactorService? _factors;
    private IAuthFactorService Factors => _factors ??= User.Use<IAuthFactorService>();
    private AuthAccountEntityDataService? _accountDataService;
    private AuthAccountEntityDataService AccountDataService => _accountDataService ??= User.Use<AuthAccountEntityDataService>();
    private IFreezeStateProvider? _freezeState;
    private IFreezeStateProvider FreezeState => _freezeState ??= User.Use<IFreezeStateProvider>();

    public SmsFactor(IDomainUser user, IOptions<AuthCenterOptions> options, ILogger<SmsFactor> logger) : base(user)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string Method => AuthTypes.Sms;

    /// <inheritdoc />
    public string Acr => AuthCenterAcrValues.Sms;

    /// <inheritdoc />
    public IReadOnlyList<string> Amr => AmrValues;

    /// <inheritdoc />
    public Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        if (!_options.Value.EnabledAuthTypes.Contains(Method, StringComparer.Ordinal))
            return Task.FromResult(false);
        try
        {
            _ = SmsCode;
            return Task.FromResult(true);
        }
        catch (InvalidOperationException)
        {
            // 领域守卫异常 / SmsCode 扩展未启用（ISmsCodeService 未注册）——不列出、不受理（fail-closed）
            return Task.FromResult(false);
        }
    }

    private ISmsCodeService SmsCode => _smsCode ??= User.Use<ISmsCodeService>();

    /// <inheritdoc />
    public async Task<AuthMethodChallenge> ChallengeAsync(AuthMethodChallengeContext context, CancellationToken ct = default)
    {
        var phone = context.Identifier;
        if (string.IsNullOrWhiteSpace(phone))
            return new AuthMethodChallenge(null, "verify", FailureCode: "ACCOUNT_NOT_ELIGIBLE");

        ISmsCodeService sms;
        try
        {
            sms = SmsCode;
        }
        catch (InvalidOperationException)
        {
            return new AuthMethodChallenge(null, "verify", FailureCode: "SMS_CODE_ENGINE_NOT_ENABLED");
        }

        var sent = await sms.SendCodeAsync(SmsScenes.Login, phone, phone, context.CaptchaToken, ct);
        if (sent.Sent)
            return new AuthMethodChallenge(null, "verify");

        return sent.Failure switch
        {
            SmsCodeSendFailure.CaptchaFailed => new AuthMethodChallenge(null, "verify", FailureCode: "CAPTCHA_FAILED"),
            SmsCodeSendFailure.RateLimited => new AuthMethodChallenge(null, "verify",
                RetryAfterSeconds: sent.RetryAfterSeconds, FailureCode: "RATE_LIMITED"),
            SmsCodeSendFailure.SenderUnavailable => new AuthMethodChallenge(null, "verify", FailureCode: "SMS_SENDER_UNAVAILABLE"),
            _ => new AuthMethodChallenge(null, "verify", FailureCode: "ACCOUNT_NOT_ELIGIBLE"),
        };
    }

    /// <inheritdoc />
    public async Task<AuthMethodVerifyResult> VerifyAsync(AuthMethodVerifyContext context, CancellationToken ct = default)
    {
        var phone = context.Identifier;
        var code = context.Credential;
        if (string.IsNullOrWhiteSpace(phone) || string.IsNullOrEmpty(code))
            return Fail("SMS_REQUIRED");

        ISmsCodeService sms;
        try
        {
            sms = SmsCode;
        }
        catch (InvalidOperationException)
        {
            return Fail("SMS_CODE_ENGINE_NOT_ENABLED");
        }

        SmsCodeVerifyResult result;
        try
        {
            result = await sms.VerifyCodeAsync(SmsScenes.Login, phone, code, ct);
        }
        catch (InvalidOperationException)
        {
            return Fail("SMS_CODE_ENGINE_NOT_ENABLED");
        }

        if (!result.Verified)
        {
            var reason = result.Failure switch
            {
                SmsCodeFailure.RateLimited => "RATE_LIMITED",
                SmsCodeFailure.Expired => "SMS_CODE_EXPIRED",
                SmsCodeFailure.Mismatch => "SMS_CODE_MISMATCH",
                SmsCodeFailure.NotFound => "SMS_CODE_NOT_FOUND",
                _ => "SMS_VERIFY_FAILED",
            };
            return Fail(reason);
        }

        // 验证通过 → 手机因素反查账号（存在 + 启用 + 未冻结；不建号）
        var factor = await Factors.GetByPhoneAsync(phone, ct);
        if (factor is null) return Fail("ACCOUNT_NOT_FOUND");
        var account = await AccountDataService.GetByUIdAsync(factor.UId, ct);
        if (account is null) return Fail("ACCOUNT_NOT_FOUND");
        if (!account.IsEnabled) return Fail("ACCOUNT_DISABLED");
        if (await FreezeState.IsFrozenAsync(account.UId, ct: ct)) return Fail("ACCOUNT_FROZEN");

        _logger.LogDebug("短信因子校验通过——UId={UId}", account.UId);
        return new AuthMethodVerifyResult(true, account.UId, Acr, AmrValues);
    }

    private static AuthMethodVerifyResult Fail(string failReason)
        => new(false, null, FailReason: failReason);
}
