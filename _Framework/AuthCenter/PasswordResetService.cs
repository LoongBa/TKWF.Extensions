using System;
using System.Linq;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.Emailing;
using TKWF.Ext.SmsCode;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 找回密码服务实现（V0.9.0 B.10/B.11——AuthCenter 自建多通道链路，UId-keyed，不实现 IAccountPasswordManager）。
/// <para>SMS 通道：复用 <see cref="SmsScenes.Reset"/>（两端点白名单已含——零消费流承接）+ <see cref="ISmsVerificationService"/>
/// 单次消费校验——**自带投递**（B.11 修复 Account DefaultPasswordResetFlow 生成码不投递缺口）。</para>
/// <para>Email 通道：查 <see cref="UserProfileEntity.Email"/>（联系方式角色）→ Emailing.Abstractions <see cref="IEmailSender"/>
/// 可空依赖降级（<c>GetService</c> null → EMAIL_SENDER_NOT_CONFIGURED；未接 Emailing 时仅 Email 通道禁用，SMS/扫码不受影响）。</para>
/// <para>扫码通道：**身份持有证明前置**（B.10/C.13 层级：改密前证明持有微信）——走 OAuthTicket 链路（一次性 TTL+state），
/// 编排归装配层；本服务提供 <see cref="CompleteResetVerifiedAsync"/>（已证明后直接设密）。</para>
/// <para>凭证标识解析：<c>identifier</c> 为 UId 或 Phone（凭据角色——与登录门面一致）；SMS 完成以服务端派生主手机
/// （<see cref="IAuthFactorService.GetPrimaryPhoneAsync"/>）校验验证码；Email 需 UId 定位 UserProfile（Phone → UId 反向经 AuthAccount 查询）。</para>
/// <para>v0.32.0（BD-014）：三个完成方法服务端明文设密，统一委托 <see cref="IAccountCredentialService.SetPasswordAsync"/>
/// （单一服务端写核：复杂度/历史防重用/服务端哈希/TokenVersion++/审计）；无 legacy clientHash 写路径。</para>
/// <para>铁律：继承 <see cref="DomainServiceBase"/>（IDomainUser 永不注册 DI）；依赖经 <c>User.Use&lt;T&gt;()</c> 懒加载
/// （DI004）；注册 <c>AddConstructibleService&lt;IPasswordResetService, PasswordResetService&gt;</c>。
/// 可选依赖（ISmsSender/IEmailSender）经 <c>GetService</c> 降级（对应 ServiceProvider 可空解析）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class PasswordResetService : DomainServiceBase, IPasswordResetService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IRateLimitCheck _rateLimit;
    private readonly IOptions<AuthCenterOptions> _authOptions;
    private readonly ILogger<PasswordResetService> _logger;

    // DI004 铁律：领域服务间调用经 User.Use<T>() 懒加载
    private IAuthAccountQueryService? _accountQuery;
    private IAuthAccountQueryService AccountQuery => _accountQuery ??= User.Use<IAuthAccountQueryService>();
    private IAccountCredentialService? _credentials;
    private IAccountCredentialService Credentials => _credentials ??= User.Use<IAccountCredentialService>();
    private ISmsVerificationService? _sms;
    private ISmsVerificationService Sms => _sms ??= User.Use<ISmsVerificationService>();
    private PasswordResetCodeEntityDataService? _codeDataService;
    private PasswordResetCodeEntityDataService CodeDataService => _codeDataService ??= User.Use<PasswordResetCodeEntityDataService>();

    // V0.11.0（方案 §6.4/T3）：冻结判定经 IFreezeStateProvider（多原因冻结行集合）。
    private IFreezeStateProvider? _freezeState;
    private IFreezeStateProvider FreezeState => _freezeState ??= User.Use<IFreezeStateProvider>();

    public PasswordResetService(
        IDomainUser user,
        IServiceProvider serviceProvider,
        IRateLimitCheck rateLimit,
        IOptions<AuthCenterOptions> authOptions,
        ILogger<PasswordResetService> logger)
        : base(user)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _rateLimit = rateLimit ?? throw new ArgumentNullException(nameof(rateLimit));
        _authOptions = authOptions ?? throw new ArgumentNullException(nameof(authOptions));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<string> InitiateSmsResetAsync(string identifier, CancellationToken ct = default)
    {
        // V0.9.0（ADR 决策 2——找回频控）：前置点检查（key 规范 pwd:reset:{identifier}）——TryAcquire 失败 = 锁定阻断。
        // 频控统一 429（D-001）：RateLimitedException（RATE_LIMITED + 真实剩余秒）；旧 AuthenticationException
        // PASSWORD_RESET_RATE_LIMITED（401）已断代，不保留别名。
        var resetKey = $"pwd:reset:{identifier}";
        if (!_rateLimit.TryAcquire(resetKey, 5, TimeSpan.FromMinutes(10), out _))
            throw new RateLimitedException(
                RetryAfterSeconds.From(_rateLimit.GetRetryAfter(resetKey, TimeSpan.FromMinutes(10))), resetKey);

        var account = await ResolveAccountAsync(identifier, ct);
        await EnsureNotFrozenAsync(account, ct);   // v0.9.1 裁定④：冻结与找回互斥——冻结中禁止自助找回（fail-closed）

        // V0.11.0（方案 §6.5/T7）：投递手机号取自 Sms 因素（账号不再落 Phone 列）。
        var phone = await User.Use<IAuthFactorService>().GetPrimaryPhoneAsync(account.UId, ct)
            ?? throw new AuthenticationException("PHONE_NOT_BOUND");
        await Sms.SendCodeAsync(new SendSmsCodeRequest(phone, SmsScenes.Reset), ct);   // 自带投递（B.11）——SmsScenes.Reset 现成通道
        _logger.LogDebug("找回密码发起（SMS）——identifier={Identifier}", MaskIdentifier(identifier));
        return "SMS_RESET_CODE_SENT";
    }

    /// <inheritdoc />
    public async Task<string> InitiateEmailResetAsync(string identifier, CancellationToken ct = default)
    {
        // 可空依赖降级（P2-3）：未接 Emailing → Email 通道禁用（SMS/扫码不受影响）——前置检查（通道不可用 = 整体降级，无需解析账号）
        var emailSender = _serviceProvider.GetService<IEmailSender>();
        if (emailSender is null)
        {
            _logger.LogWarning("Email 找回通道未配置——未接 Emailing.Abstractions IEmailSender（降级 EMAIL_SENDER_NOT_CONFIGURED）");
            return "EMAIL_SENDER_NOT_CONFIGURED";
        }

        // v0.9.1 裁定⑤：Email 发起路径独立频控（key 规范 pwd:reset-email:{uid}）——重发间隔窗口 Options 可配
        // （默认对齐 SMS 60s）+ 小时/日上限兜底（对齐 SmsHourly/Daily 语义）；触发任一窗口即阻断。
        var account = await ResolveAccountAsync(identifier, ct);
        await EnsureNotFrozenAsync(account, ct);   // v0.9.1 裁定④：冻结与找回互斥——冻结中禁止自助找回（fail-closed）

        var uid = account.UId;
        var resendSeconds = Math.Max(_authOptions.Value.PasswordPolicy.ResetEmailResendIntervalSeconds, 1);
        // 三桶逐个 TryAcquire（D-001 收口口径）：成功路径三桶各计入一次；任一失败抛 RateLimitedException
        // （429 RATE_LIMITED，Scope=触发失败的 bucketKey）。
        var emailBuckets = new (string Key, int Max, TimeSpan Window)[]
        {
            ($"pwd:reset-email:{uid}", 1, TimeSpan.FromSeconds(resendSeconds)),
            ($"pwd:reset-email-hour:{uid}", 5, TimeSpan.FromHours(1)),
            ($"pwd:reset-email-day:{uid}", 20, TimeSpan.FromHours(24)),
        };
        foreach (var (bucketKey, max, window) in emailBuckets)
        {
            if (!_rateLimit.TryAcquire(bucketKey, max, window, out _))
            {
                // 仅已满（阻断）桶计入：未满桶 GetRetryAfter 亦可能非零（桶内有历史计数即返回非零，
                // 与 maxAttempts 正交——框架实现现状，本处不依赖「未满→Zero」假设）。
                // 客户端须等所有已满桶腾出额度 → 取已满桶（GetRemaining <= 0）真实剩余秒的最大值；
                // 并发竞态下若此刻无已满桶（全部刚排空）→ 回退当前失败桶的 GetRetryAfter。
                var fullBuckets = emailBuckets
                    .Where(b => _rateLimit.GetRemaining(b.Key, b.Max, b.Window) <= 0)
                    .ToList();
                var retryAfterSeconds = fullBuckets.Count > 0
                    ? fullBuckets.Select(b => RetryAfterSeconds.From(_rateLimit.GetRetryAfter(b.Key, b.Window))).Max()
                    : RetryAfterSeconds.From(_rateLimit.GetRetryAfter(bucketKey, window));
                throw new RateLimitedException(retryAfterSeconds, bucketKey);
            }
        }

        var profile = await AccountQuery.GetProfileByUIdAsync(uid, ct);
        var email = profile?.Email;
        if (string.IsNullOrWhiteSpace(email))
        {
            _logger.LogDebug("Email 找回失败——账号未绑定邮箱（identifier={Identifier}）", MaskIdentifier(identifier));
            return "EMAIL_NOT_BOUND";
        }

        // 生成重置码 + 落库 + Emailing 投递（AuthCenter 自建链路自带投递——修复 B.11 Account 侧缺口）
        var code = GenerateResetCode();
        var validityMinutes = Math.Max(_authOptions.Value.PasswordPolicy.ResetCodeValidityMinutes, 1);   // v0.9.1 裁定③：TTL 配置化（默认 30）
        var entity = new PasswordResetCodeEntity
        {
            UId = uid,
            Channel = "email",
            CodeHash = Sha256Hex(code),
            ExpireAt = DateTime.UtcNow.AddMinutes(validityMinutes),
            IsConsumed = false,
        };
        await CodeDataService.CreateAsync(entity, ct);

        // v0.9.1 裁定①：自建占位符纯文本模板（不引 PrintTemplates）——Subject/Body 模板 Options 可配 + {code}/{expiresInMinutes} 替换
        var subject = _authOptions.Value.PasswordPolicy.ResetEmailSubjectTemplate.Replace("{code}", code);
        var body = _authOptions.Value.PasswordPolicy.ResetEmailBodyTemplate
            .Replace("{code}", code)
            .Replace("{expiresInMinutes}", validityMinutes.ToString());
        await emailSender.SendAsync(new EmailMessage
        {
            To = email,
            Subject = subject,
            Body = body,
        });
        _logger.LogDebug("Email 找回密码发起成功——uid={UId}", uid);
        return "EMAIL_RESET_CODE_SENT";
    }

    /// <inheritdoc />
    public async Task CompleteResetWithCodeAsync(string identifier, string resetCode, string newPassword, CancellationToken ct = default)
    {
        var account = await ResolveAccountAsync(identifier, ct);
        await EnsureNotFrozenAsync(account, ct);   // v0.9.1 裁定④：冻结与找回互斥——冻结中禁止自助找回（fail-closed，完成路径同拦）
        var uid = account.UId;
        // D-011（v0.32.1）：Email 重置码完成频控（IRateLimitCheck 点检查，镜像 SmsCode verify 语义——15min 窗按账号 UId 计数，防无限枚举；
        // 计数调用而非活跃记录：成功/失败均消耗额度；频控先于码读取/比对，不泄露码状态）
        var verifyKey = $"pwd:reset-email-verify:{uid}";
        var maxAttempts = Math.Max(_authOptions.Value.PasswordPolicy.ResetEmailVerifyAttemptsPerWindow, 1);
        if (!_rateLimit.TryAcquire(verifyKey, maxAttempts, TimeSpan.FromMinutes(15), out _))
            throw new RateLimitedException(
                RetryAfterSeconds.From(_rateLimit.GetRetryAfter(verifyKey, TimeSpan.FromMinutes(15))), verifyKey);
        var record = await CodeDataService.GetLastUnconsumedAsync(uid, "email", ct)
                     ?? throw new AuthenticationException("RESET_CODE_NOT_FOUND");
        if (record.ExpireAt < DateTime.UtcNow)
            throw new AuthenticationException("RESET_CODE_EXPIRED");

        // 单向散列比对（CodeHash——SMS 通道经 ISmsVerificationService 校验单次消费；Email 通道本表校验）
        var ok = FixedTimeEqualsHex(Sha256Hex(resetCode), record.CodeHash);
        if (!ok) throw new AuthenticationException("RESET_CODE_INVALID");

        if (!await CodeDataService.TryConsumeAsync(record.Id, ct))   // CAS 单次消费（ADR89）——并发重放败者走已消费
            throw new AuthenticationException("RESET_CODE_CONSUMED");

        await SetPlaintextPasswordAsync(uid, newPassword, ct);   // v0.32.0 BD-014：单一服务端写核（复杂度/历史/哈希/TokenVersion++/审计）
        _logger.LogDebug("找回密码完成（验证码通道）——uid={UId}", uid);
    }

    /// <inheritdoc />
    public async Task CompleteResetSmsAsync(string identifier, string code, string newPassword, CancellationToken ct = default)
    {
        // 门面内编排（P1-NEW-1 修订）：SMS 通道统一完成——服务端派生验码手机 → 校验验证码（单次消费）→ 设新密码，表现层零编排
        var account = await ResolveAccountAsync(identifier, ct);
        await EnsureNotFrozenAsync(account, ct);   // v0.9.1 裁定④：冻结与找回互斥——冻结中禁止自助找回（fail-closed，完成路径同拦）
        var uid = account.UId;
        // v0.32.0（BD-014 R1-1）：不接受客户端自报 phone——按解析账号派生主手机验码（与发起通道同源，防跨账号接管）
        var phone = await User.Use<IAuthFactorService>().GetPrimaryPhoneAsync(uid, ct)
            ?? throw new AuthenticationException("PHONE_NOT_BOUND");
        var verified = await Sms.VerifyCodeAsync(new SmsVerifyRequest(phone, code, SmsScenes.Reset), ct);
        if (!verified.Verified)
            throw new DomainException("SMS_CODE_MISMATCH") { ErrorCode = "SMS_CODE_MISMATCH" };

        await SetPlaintextPasswordAsync(uid, newPassword, ct);   // v0.32.0 BD-014：单一服务端写核
        _logger.LogDebug("找回密码完成（SMS 通道）——uid={UId}", uid);
    }

    /// <inheritdoc />
    public async Task CompleteResetVerifiedAsync(string uid, string newPassword, CancellationToken ct = default)
    {
        // v0.9.1 裁定④：冻结与找回互斥——完成路径同拦（扫码前置已证明，但冻结中禁止自助找回）
        var account = await AccountQuery.GetByUIdAsync(uid, ct)
                      ?? throw new AuthenticationException("ACCOUNT_NOT_FOUND");
        await EnsureNotFrozenAsync(account, ct);

        // 扫码前置已证明（装配层经 OAuthTicket 链路完成身份持有证明）——直接设密
        await SetPlaintextPasswordAsync(uid, newPassword, ct);   // v0.32.0 BD-014：单一服务端写核
        _logger.LogDebug("找回密码完成（扫码已验证通道）——uid={UId}", uid);
    }

    // ── 私有辅助 ──

    /// <summary>服务端明文设密（v0.32.0 BD-014）：统一委托单一服务端写核 <see cref="IAccountCredentialService.SetPasswordAsync"/>；
    /// 失败结果映射为 <see cref="AuthenticationException"/>（复用 <see cref="CredentialWriteFailureCodes"/>，不新造同义码）。
    /// 调用前已完成账号解析/冻结互斥/验证码或重置码单次消费；本门面无 <c>[Transactional]</c>，单次消费自动提交不回退。</summary>
    private async Task SetPlaintextPasswordAsync(string uid, string newPassword, CancellationToken ct)
    {
        var result = await Credentials.SetPasswordAsync(
            new SetPasswordRequest(uid, newPassword, MustChangePassword: false, Source: AuthFactorSources.Manual, ActorUid: null), ct);
        if (!result.Succeeded)
            throw new AuthenticationException(result.FailureCode
                ?? throw new InvalidOperationException("凭据写核失败但未返回失败码（IAccountCredentialService.SetPasswordAsync）"));
    }

    /// <summary>标识解析：UId 或 Phone → 账号实体（凭据角色——与登录门面一致；SMS 以服务端派生主手机校验，Email 以 UId 定位 UserProfile）。</summary>
    private async Task<AuthAccountEntity> ResolveAccountAsync(string identifier, CancellationToken ct)
    {
        var account = await AccountQuery.GetByUIdAsync(identifier, ct)
                      ?? await AccountQuery.GetByPhoneAsync(identifier, ct);
        if (account is null) throw new AuthenticationException("ACCOUNT_NOT_FOUND");
        return account;
    }

    /// <summary>v0.9.1 裁定④ 冻结与找回互斥（fail-closed）：冻结中账号禁止自助找回——两步流程：工作人员解冻后自助找回。
    /// V0.11.0（方案 §6.4/T3）：判定改经 <see cref="IFreezeStateProvider"/>（多原因冻结行集合）。</summary>
    private async Task EnsureNotFrozenAsync(AuthAccountEntity account, CancellationToken ct)
    {
        if (await FreezeState.IsFrozenAsync(account.UId, ct: ct))
            throw new AuthenticationException("ACCOUNT_FROZEN");
    }

    private static string GenerateResetCode()
        // 8 位数字（加密安全 RNG——RandomNumberGenerator.GetInt32；P0-NEW-1 修复：弃 new Random()（非加密、种子可预测→账户接管风险））
        => System.Security.Cryptography.RandomNumberGenerator.GetInt32(10000000, 100000000).ToString();

    private static string Sha256Hex(string input)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        var bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes);
    }

    private static bool FixedTimeEqualsHex(string a, string b)
        => a.Length == b.Length && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(a), System.Text.Encoding.ASCII.GetBytes(b));

    private static string MaskIdentifier(string identifier)
        => identifier.Length > 4 ? identifier[..4] + "***" : "***";
}