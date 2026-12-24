using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.RateLimitChecks;

namespace TKWF.Ext.MFA;

/// <summary>
/// 微信口令 MFA 方法（<c>wechat_code</c>）——经公众号模板消息下发 6 位一次性口令（独立实现，零扩展间依赖）。
/// <para>语义：6 位码（加密安全随机）+ SHA256 落挑战行（明文不落库）+ TTL 复用 <see cref="MfaOptions.ChallengeTtlSeconds"/> +
/// <c>MarkConsumedIfActiveAsync</c> 原子单次消费 + 恒定时间比对；绑定不要求手机号（<c>Phone</c>/<c>SecretEncrypted</c> 为 null）。</para>
/// <para>口令投递：消费方端口 <see cref="IMfaWeChatCodeSender"/>（<c>: IDomainService</c>）经 <c>User.Use&lt;IMfaWeChatCodeSender&gt;()</c>
/// 领域帧内解析——未装配/构造失败（未注册 → <c>DomainGuardException</c>；守卫工厂构造缺依赖/ctor 抛异常 → 原始异常）→
/// <see cref="MfaMockForbiddenException"/>（503 fail-closed，InnerException 保留原始诊断）；
/// 发送失败（未绑定/上游异常/取消）清理孤儿挑战行后原样传播（清理用 <see cref="CancellationToken.None"/> 保证取消场景可靠执行）。</para>
/// <para>发送侧频控（本方法内）：①TTL 内重发拒绝（活动挑战未过期；文案含剩余秒数「微信口令已发送——请 N 秒后重试」）
/// ②per-user 小时窗口（<see cref="MfaWeChatCodeOptions.MaxPerHour"/>，key <c>mfa:wechat_code:user:{userId}</c>）；
/// 验证尝试频控归 <see cref="MfaService"/>（per-user×method 窗口）；通道总门控（<c>TKWF:Mfa:WeChatCode:Enabled</c>）
/// 归 <see cref="MfaService"/>（单一权威——方法实现不重复判断）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class WechatCodeMfaMethod : DomainServiceBase, IMfaMethod
{
    /// <summary>方法标识（"wechat_code"）。</summary>
    public const string MethodName = "wechat_code";

    private MfaSecretEntityDataService? _secrets;
    private MfaChallengeEntityDataService? _challenges;
    private readonly IOptions<MfaOptions> _options;
    private readonly IRateLimitCheck _rateLimit;
    private readonly ILogger<WechatCodeMfaMethod> _logger;

    private MfaSecretEntityDataService Secrets => _secrets ??= User.Use<MfaSecretEntityDataService>();
    private MfaChallengeEntityDataService Challenges => _challenges ??= User.Use<MfaChallengeEntityDataService>();

    public WechatCodeMfaMethod(
        IDomainUser user,
        IOptions<MfaOptions> options,
        IRateLimitCheck rateLimit,
        ILogger<WechatCodeMfaMethod>? logger = null)
        : base(user)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _rateLimit = rateLimit ?? throw new ArgumentNullException(nameof(rateLimit));
        _logger = logger ?? NullLogger<WechatCodeMfaMethod>.Instance;
    }

    /// <inheritdoc />
    public string Method => MethodName;

    /// <inheritdoc />
    public async Task<MfaEnrollRequest?> EnrollAsync(MfaUser user, MfaEnrollContext context, CancellationToken ct)
    {
        // 绑定不要求手机号（忽略 context.Phone——openid 归消费方 sender 按 UserId 解析）
        var opt = _options.Value;
        var now = DateTime.UtcNow;
        var enrollToken = RandomToken(32);

        // 待激活绑定——Phone/SecretEncrypted 为 null + IsConfirmed=false + EnrollTokenHash + EnrollExpireAt
        var entity = new MfaSecretEntity
        {
            UserId = user.UserId,
            Method = MethodName,
            IsConfirmed = false,
            EnrollTokenHash = Sha256Hex(enrollToken),
            EnrollExpireAt = now.AddSeconds(opt.ChallengeTtlSeconds),
            CreateTime = now,
            UpdateTime = now,
        };
        await Secrets.CreateAsync(entity, ct);

        // 确认绑定码：生成 6 位码 → 落挑战行 → 经 IMfaWeChatCodeSender 发送（发送失败清理挑战行 + 异常自然传播）
        await SendCodeAsync(user.UserId, ct);

        return new MfaEnrollRequest(enrollToken);
    }

    /// <inheritdoc />
    public async Task<MfaVerifyResult> ConfirmEnrollAsync(MfaUser user, string enrollToken, string code, CancellationToken ct)
    {
        var pending = await Secrets.GetPendingSecretAsync(user.UserId, MethodName, ct);
        if (pending is null)
            return new MfaVerifyResult(false, 0, "待激活绑定不存在（已激活/未发起绑定）");

        // EnrollToken 校验——SHA256 恒定时间 + 未过期（激活后清空 EnrollTokenHash）
        var now = DateTime.UtcNow;
        var tokenHash = Sha256Hex(enrollToken);
        if (pending.EnrollTokenHash is null
            || pending.EnrollExpireAt is null
            || NormalizeUtc(pending.EnrollExpireAt.Value) < now
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(tokenHash), Encoding.UTF8.GetBytes(pending.EnrollTokenHash)))
            return new MfaVerifyResult(false, 0, "EnrollToken 无效或已过期");

        // 取最新活动挑战码比对（SHA256 恒定时间——统一失败不区分原因）
        var challenges = await Challenges.GetActiveByUserMethodAsync(user.UserId, MethodName, ct);
        var challenge = challenges.FirstOrDefault();
        if (challenge?.CodeHash is null
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Sha256Hex(code)), Encoding.UTF8.GetBytes(challenge.CodeHash)))
            return new MfaVerifyResult(false, 0, "微信口令不匹配（错误/过期/未发送）");

        // 激活——翻转 IsConfirmed + 清空 EnrollTokenHash/ExpireAt + UpdateTime；挑战单次消费（防确认码重放）
        pending.IsConfirmed = true;
        pending.EnrollTokenHash = null;
        pending.EnrollExpireAt = null;
        pending.UpdateTime = now;
        await Secrets.UpdateAsync(pending, ct);

        // 确认码原子单次消费（WHERE IsConsumed=false 守卫——并发 ConfirmEnroll 恰一成功）
        var affected = await Challenges.MarkConsumedIfActiveAsync(challenge.Id, DateTime.UtcNow, ct);
        if (affected != 1)
            return new MfaVerifyResult(false, 0, "ChallengeAlreadyConsumed");

        return new MfaVerifyResult(true, 0);
    }

    /// <inheritdoc />
    public async Task<MfaChallengeRequest?> RequestChallengeAsync(MfaUser user, MfaChallengeContext? context, CancellationToken ct)
    {
        var active = await Secrets.GetActiveSecretAsync(user.UserId, MethodName, ct);
        if (active is null)
            return null; // 未启用——服务层统一"已发起"防枚举

        var challenge = await SendCodeAsync(user.UserId, ct);
        return new MfaChallengeRequest(challenge.Id.ToString());
    }

    /// <inheritdoc />
    public async Task<MfaVerifyResult> VerifyChallengeAsync(MfaUser user, string? challengeId, string code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(challengeId) || !long.TryParse(challengeId, out var id))
            return new MfaVerifyResult(false, 0, "挑战句柄非法（服务层统一假句柄验证必败）");

        var challenge = await Challenges.GetActiveByIdAsync(id, ct);
        if (challenge is null || challenge.UserId != user.UserId || challenge.Method != MethodName)
            return new MfaVerifyResult(false, 0, "挑战不存在/已消费/已过期");

        // 比对落库码（SHA256 恒定时间——统一失败不区分原因）
        if (challenge.CodeHash is null
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Sha256Hex(code)), Encoding.UTF8.GetBytes(challenge.CodeHash)))
            return new MfaVerifyResult(false, 0, "微信口令不匹配");

        // 成功——原子单次消费（WHERE IsConsumed=false 守卫——并发验证恰一成功，败者 0 行 → 统一失败）
        var affected = await Challenges.MarkConsumedIfActiveAsync(challenge.Id, DateTime.UtcNow, ct);
        if (affected != 1)
            return new MfaVerifyResult(false, 0, "ChallengeAlreadyConsumed");
        return new MfaVerifyResult(true, 0);
    }

    // ── 发送私有路径 ──

    /// <summary>生成 6 位口令 → 落挑战行（SHA256 明文不落库）→ 经 <see cref="IMfaWeChatCodeSender"/> 发送；返回创建的挑战。
    /// <para>发送侧双守卫：①TTL 内重发拒绝（活动挑战未过期——不覆盖旧码、不作废旧码；文案含剩余秒数）
    /// ②per-user 小时窗口（key <c>mfa:wechat_code:user:{userId}</c>）；sender 未装配/构造失败 →
    /// <see cref="MfaMockForbiddenException"/>（503 fail-closed）；发送失败 → 清理孤儿挑战行（<see cref="CancellationToken.None"/>）
    /// 并原样传播。</para></summary>
    private async Task<MfaChallengeEntity> SendCodeAsync(string userId, CancellationToken ct)
    {
        var opt = _options.Value;
        var now = DateTime.UtcNow;

        // ① TTL 内重发拒绝——不覆盖旧码、不作废旧码；文案含剩余秒数（便于消费方 429 识别桥复用）
        var activeChallenges = await Challenges.GetActiveByUserMethodAsync(userId, MethodName, ct);
        if (activeChallenges.Count > 0)
        {
            // 归一为 UTC 再算剩余秒（Unspecified 视为 UTC——对齐框架 UtcKindNormalizer；生产 SQLite G7 handler /
            // PG / SQL Server / 测试宿主 DateTimeKind=Utc 读回语义一致）
            var expireAt = NormalizeUtc(activeChallenges.Min(c => c.ExpireAt));
            var waitSeconds = Math.Max(1, (int)Math.Ceiling((expireAt - now).TotalSeconds));
            throw new InvalidOperationException($"微信口令已发送——请 {waitSeconds} 秒后重试");
        }

        // ② per-user 小时窗口（key 独立于 sms：mfa:wechat_code:user:{userId}；MaxPerHour 默认 5，<=0 按 1 处理）
        var limiterKey = $"mfa:wechat_code:user:{userId}";
        var hourWindow = TimeSpan.FromHours(1);
        var maxPerHour = Math.Max(1, opt.WeChatCode.MaxPerHour);
        if (!_rateLimit.TryAcquire(limiterKey, maxPerHour, hourWindow, out _))
        {
            var retryAfter = _rateLimit.GetRetryAfter(limiterKey, hourWindow);
            throw new InvalidOperationException($"微信口令发送过于频繁——请 {Math.Max(1, (int)retryAfter.TotalSeconds)} 秒后重试");
        }

        // 落挑战行（码 SHA256——明文不落库；TTL 复用 ChallengeTtlSeconds）
        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");
        var challenge = new MfaChallengeEntity
        {
            UserId = userId,
            Method = MethodName,
            CodeHash = Sha256Hex(code),
            ExpireAt = now.AddSeconds(opt.ChallengeTtlSeconds),
            CreateTime = now,
        };
        var created = await Challenges.CreateAsync(challenge, ct);

        // ④ 解析消费方 sender：User.Use<IMfaWeChatCodeSender>()（AOP 路径——守卫工厂由 CurrentAopUser 供给 DomainUser）
        //    解析/构造失败（未注册 → DomainGuardException；AddConstructibleService 守卫工厂构造缺依赖/ctor 抛异常 →
        //    原始异常）→ 清理孤儿挑战行 + 转 MfaMockForbiddenException(503)，InnerException 保留原始诊断
        //    ⚠️ try 只包住 Use 解析调用：sender 自身 SendAsync 抛出的异常（未绑定/上游失败等）不被误转
        IMfaWeChatCodeSender sender;
        try
        {
            sender = User.Use<IMfaWeChatCodeSender>();
        }
        catch (Exception ex)
        {
            // 清理孤儿挑战行（发码失败不阻塞重发）——清理用 CancellationToken.None（取消/超时场景下仍可靠执行）
            await CleanupOrphanChallengeAsync(created.Id);
            throw new MfaMockForbiddenException(
                "IMfaWeChatCodeSender 未装配或构造失败——MFA 微信口令通道必须由消费方实现公众号模板消息发送（生产 503 语义 fail-fast）", ex);
        }

        // ⑤ 发送：失败（未绑定/上游异常/取消）→ 清理孤儿挑战行并原样传播
        try
        {
            var expiresInMinutes = Math.Max(1, opt.ChallengeTtlSeconds / 60);
            await sender.SendAsync(new MfaWeChatCodeMessage(userId, code, expiresInMinutes), ct);
        }
        catch
        {
            // 清理用 CancellationToken.None：取消/超时场景下清理仍可靠执行；清理自身异常被吞，原始异常优先
            await CleanupOrphanChallengeAsync(created.Id);
            throw;
        }
        return created;
    }

    /// <summary>清理孤儿挑战行（发码失败不阻塞重发）——固定 <see cref="CancellationToken.None"/>（取消/超时场景仍可靠执行）；
    /// 清理自身抛出的异常被吞掉，避免覆盖原始发送/装配异常（残留行由 TTL 过期自然解锁）。</summary>
    private async Task CleanupOrphanChallengeAsync(long challengeId)
    {
        try
        {
            await Challenges.DeleteAsync(challengeId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // 清理失败不覆盖原异常（挑战行残留至 TTL 过期自然失效，不阻塞长期）；LogWarning 不含口令/手机号
            _logger.LogWarning(ex, "MFA 微信口令孤儿挑战行清理失败（challengeId={ChallengeId}）——残留行将由 TTL 过期自然失效", challengeId);
        }
    }

    /// <summary>SHA256 hex（小写）——码/令牌落库单向散列。</summary>
    private static string Sha256Hex(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    /// <summary>归一为 UTC（对齐框架 UtcKindNormalizer 契约）：Utc 原样 / Local 转 UTC（保时刻）/ Unspecified 视为 UTC
    /// （生产 PG / SQL Server 读回无偏移钟面即 UTC；SQLite 经框架 G7 TypeHandler 与测试宿主 <c>DateTimeKind=Utc</c> 读回 Kind=Utc）。</summary>
    internal static DateTime NormalizeUtc(DateTime value)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };

    /// <summary>加密安全随机 hex（小写）——EnrollToken 明文（SHA256 落库）。</summary>
    private static string RandomToken(int bytes)
        => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();
}
