using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.Emailing;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 内置邮箱验证码因子（v0.26.0 WP-C §3.2——<see cref="IAuthenticationMethod"/> 实现，Method = <c>email_otp</c>）。
/// <para>挑战状态落 <see cref="AuthLoginChallengeEntity"/>（<c>ChallengeHash = SHA-256 hex(challengeId)</c>、
/// <c>CodeHash = SHA-256 hex(6 位码)</c>、<c>Method = "challenge:email_otp"</c>、绑定 <c>AuthRequestHash</c>）：
/// 挑战经 <see cref="IRateLimitCheck"/> 三重频控（重发间隔 / 小时 / 日）→ 生成 6 位加密随机码 → 落库 → <see cref="IEmailSender"/>
/// 投递（<c>IEmailSender</c> 未装配 → <see cref="IsAvailableAsync"/> = false）；Verify 经挑战查找（hash + RequestHash + Method +
/// 未消费 + 未过期 + FailedAttempts &lt; MaxAttempts）→ 常量时间比对 → 失败 <c>FailedAttempts++</c> → 成功单次 CAS 消费 →
/// 邮箱因素反查账号（存在/启用/未冻结）。<b>防枚举</b>：邮箱未绑定仍执行同形响应（不发信、返回同形 challengeId/nextAction=verify），
/// verify 统一失败。时间一律取注入的 <see cref="TimeProvider"/>（缺省 <see cref="TimeProvider.System"/>）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class EmailOtpFactor : DomainServiceBase, IAuthenticationMethod
{
    private const string ChallengeMethodPrefix = "challenge:";

    private static readonly IReadOnlyList<string> AmrValues = ["otp"];

    private readonly IServiceProvider _serviceProvider;
    private readonly IRateLimitCheck _rateLimit;
    private readonly IOptions<AuthCenterOptions> _authOptions;
    private readonly ILogger<EmailOtpFactor> _logger;
    private readonly TimeProvider _timeProvider;

    private AuthLoginChallengeEntityDataService? _challengeDataService;
    private AuthLoginChallengeEntityDataService ChallengeDataService => _challengeDataService ??= User.Use<AuthLoginChallengeEntityDataService>();
    private IAuthFactorService? _factors;
    private IAuthFactorService Factors => _factors ??= User.Use<IAuthFactorService>();
    private AuthAccountEntityDataService? _accountDataService;
    private AuthAccountEntityDataService AccountDataService => _accountDataService ??= User.Use<AuthAccountEntityDataService>();
    private IFreezeStateProvider? _freezeState;
    private IFreezeStateProvider FreezeState => _freezeState ??= User.Use<IFreezeStateProvider>();

    public EmailOtpFactor(
        IDomainUser user,
        IServiceProvider serviceProvider,
        IRateLimitCheck rateLimit,
        IOptions<AuthCenterOptions> authOptions,
        ILogger<EmailOtpFactor> logger,
        TimeProvider? timeProvider = null)
        : base(user)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _rateLimit = rateLimit ?? throw new ArgumentNullException(nameof(rateLimit));
        _authOptions = authOptions ?? throw new ArgumentNullException(nameof(authOptions));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public string Method => AuthTypes.EmailOtp;

    /// <inheritdoc />
    public string Acr => AuthCenterAcrValues.EmailOtp;

    /// <inheritdoc />
    public IReadOnlyList<string> Amr => AmrValues;

    /// <inheritdoc />
    public Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        if (!_authOptions.Value.EnabledAuthTypes.Contains(Method, StringComparer.Ordinal))
            return Task.FromResult(false);
        return Task.FromResult(_serviceProvider.GetService<IEmailSender>() is not null);
    }

    private string ChallengeMethod => ChallengeMethodPrefix + Method;

    /// <inheritdoc />
    public async Task<AuthMethodChallenge> ChallengeAsync(AuthMethodChallengeContext context, CancellationToken ct = default)
    {
        var email = NormalizeEmail(context.Identifier);
        if (email is null)
            return new AuthMethodChallenge(null, "verify", FailureCode: "ACCOUNT_NOT_ELIGIBLE");

        var emailSender = _serviceProvider.GetService<IEmailSender>();
        if (emailSender is null)
            return new AuthMethodChallenge(null, "verify", FailureCode: "EMAIL_SENDER_NOT_CONFIGURED");

        var interaction = _authOptions.Value.LoginInteraction;
        var otpOptions = interaction.EmailOtp;
        var limits = interaction.RateLimits;

        // 频控（§5.3）：重发间隔 / 小时 / 日 三桶（identifier 分区取 SHA-256 hex 前 32 位，避免邮箱明文进计数键）
        var idPart = Sha256Hex(email)[..32];
        var buckets = new (string Key, int Max, TimeSpan Window)[]
        {
            ($"oauth:li:email-otp:resend:{idPart}", limits.EmailOtpResendPerInterval, TimeSpan.FromSeconds(Math.Max(otpOptions.ResendIntervalSeconds, 1))),
            ($"oauth:li:email-otp:hour:{idPart}", limits.EmailOtpPerHourPerIdentifier, TimeSpan.FromHours(1)),
            ($"oauth:li:email-otp:day:{idPart}", limits.EmailOtpPerDayPerIdentifier, TimeSpan.FromHours(24)),
        };
        foreach (var (bucketKey, max, window) in buckets)
        {
            if (!_rateLimit.TryAcquire(bucketKey, max, window, out _))
            {
                var fullBuckets = buckets
                    .Where(b => _rateLimit.GetRemaining(b.Key, b.Max, b.Window) <= 0)
                    .ToList();
                var retryAfter = fullBuckets.Count > 0
                    ? fullBuckets.Select(b => _rateLimit.GetRetryAfter(b.Key, b.Window)).Max()
                    : _rateLimit.GetRetryAfter(bucketKey, window);
                var retrySeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
                return new AuthMethodChallenge(null, "verify", RetryAfterSeconds: retrySeconds, FailureCode: "RATE_LIMITED");
            }
        }

        var ttlSeconds = Math.Max(otpOptions.TtlSeconds, 1);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        var challengeId = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

        await ChallengeDataService.EntityCreateAsync(new AuthLoginChallengeEntity
        {
            ChallengeHash = Sha256Hex(challengeId),
            RequestHash = context.AuthRequestHash,
            Method = ChallengeMethod,
            Identifier = email,
            CodeHash = Sha256Hex(code),
            ExpiresAt = now.AddSeconds(ttlSeconds),
            ConsumedAt = null,
            FailedAttempts = 0,
            CreateTime = now,
            UpdateTime = now,
        }, ct);

        // 防枚举：邮箱未绑定 → 同形响应但**不发信**（verify 统一失败）
        var factor = await Factors.GetByEmailAsync(email, ct);
        if (factor is not null)
        {
            var expiresInMinutes = Math.Max(1, ttlSeconds / 60);
            var subject = otpOptions.SubjectTemplate.Replace("{code}", code, StringComparison.Ordinal);
            var body = otpOptions.BodyTemplate
                .Replace("{code}", code, StringComparison.Ordinal)
                .Replace("{expiresInMinutes}", expiresInMinutes.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            await emailSender.SendAsync(new EmailMessage
            {
                To = email,
                Subject = subject,
                Body = body,
            }, ct);
        }
        else
        {
            _logger.LogDebug("Email OTP 挑战：邮箱未绑定任何账号——同形响应且不投递（防枚举）");
        }

        return new AuthMethodChallenge(challengeId, "verify", ExpiresInSeconds: ttlSeconds);
    }

    /// <inheritdoc />
    public async Task<AuthMethodVerifyResult> VerifyAsync(AuthMethodVerifyContext context, CancellationToken ct = default)
    {
        var email = NormalizeEmail(context.Identifier);
        var challengeId = context.ChallengeId;
        var code = context.Credential;
        if (email is null || string.IsNullOrWhiteSpace(challengeId) || string.IsNullOrEmpty(code))
            return Fail("INVALID_REQUEST");

        var challengeHash = Sha256Hex(challengeId);
        var challengeMethod = ChallengeMethod;
        var entity = await ChallengeDataService.EntityGetAsync(
            c => c.ChallengeHash == challengeHash && c.RequestHash == context.AuthRequestHash && c.Method == challengeMethod, ct);
        if (entity is null)
            return Fail("CHALLENGE_NOT_FOUND");
        if (entity.ConsumedAt is not null)
            return Fail("CHALLENGE_CONSUMED");

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (entity.ExpiresAt <= now)
            return Fail("CHALLENGE_EXPIRED");

        var maxAttempts = Math.Max(_authOptions.Value.LoginInteraction.EmailOtp.MaxAttempts, 1);
        if (entity.FailedAttempts >= maxAttempts)
            return Fail("CHALLENGE_ATTEMPTS_EXCEEDED");

        var codeHash = Sha256Hex(code);
        if (!FixedTimeEqualsHex(codeHash, entity.CodeHash ?? string.Empty))
        {
            entity.FailedAttempts += 1;
            entity.UpdateTime = now;
            await ChallengeDataService.EntityUpdateAsync(entity, ct);
            return Fail("OTP_MISMATCH");
        }

        // 单次消费 CAS（并发重放败者）
        var affected = await ChallengeDataService.EntityUpdateWhereAsync(
            c => c.Id == entity.Id && c.ConsumedAt == null && c.ExpiresAt > now,
            c => new AuthLoginChallengeEntity { ConsumedAt = now, UpdateTime = now },
            ct);
        if (affected != 1)
            return Fail("CHALLENGE_CONSUMED");

        // 邮箱因素反查账号（存在 + 启用 + 未冻结）
        var factor = await Factors.GetByEmailAsync(email, ct);
        if (factor is null) return Fail("ACCOUNT_NOT_FOUND");
        var account = await AccountDataService.GetByUIdAsync(factor.UId, ct);
        if (account is null) return Fail("ACCOUNT_NOT_FOUND");
        if (!account.IsEnabled) return Fail("ACCOUNT_DISABLED");
        if (await FreezeState.IsFrozenAsync(account.UId, ct: ct)) return Fail("ACCOUNT_FROZEN");

        _logger.LogDebug("Email OTP 因子校验通过——UId={UId}", account.UId);
        return new AuthMethodVerifyResult(true, account.UId, Acr, AmrValues);
    }

    private static string? NormalizeEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        var normalized = email.Trim().ToLowerInvariant();
        return normalized.Length == 0 ? null : normalized;
    }

    private static string Sha256Hex(string input)
    {
        using var sha = SHA256.Create();
        var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes);
    }

    private static bool FixedTimeEqualsHex(string a, string b)
    {
        if (a.Length != b.Length) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
    }

    private static string Base64UrlEncode(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static AuthMethodVerifyResult Fail(string failReason)
        => new(false, null, FailReason: failReason);
}
