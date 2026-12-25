using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.Shared;
using RetryAfterSeconds = TKWF.Ext.Shared.RetryAfterSeconds;

namespace TKWF.Ext.MFA;

/// <summary>
/// MFA 服务门面实现（internal sealed）——绑定管理 + 挑战-验证编排 + 恢复码。
/// <para>数据访问红线（ADR-扩展数据访问红线）：只依赖 SG1 DataService（<see cref="MfaSecretEntityDataService"/>/
/// <see cref="MfaChallengeEntityDataService"/>/<see cref="MfaRecoveryCodeEntityDataService"/>），零 IFreeSql/IEntityDAC
/// 直注入；零 Store 中间层（方案 §四决策7 Oracle C7 具象）。</para>
/// <para>防枚举统一响应（Oracle Q6）：<see cref="VerifyChallengeAsync"/>/<see cref="VerifyRecoveryCodeAsync"/> 失败统一
/// false；未启用用户 <see cref="RequestChallengeAsync"/> 统一"已发起"（随机假 challengeId 验证必败）；
/// 已启用用户 <see cref="EnrollAsync"/> 统一响应（空 EnrollToken）。</para>
/// <para>尝试频控归本服务（per-user×method 窗口——Oracle C4：恢复码验证同窗口原语；V4.10.67 起经 DI 注入
/// <see cref="IRateLimitCheck"/> 点检查原语，key 规范 <c>{policy}:{partitionBy}:{subject}</c>——Initializer fallback
/// <c>MemoryRateLimitCheck</c>（未启用 RateLimiting 扩展时频控"始终在"）；发送侧频控（SmsMaxPerHour /
/// WeChatCode.MaxPerHour）归 <see cref="SmsMfaMethod"/> / <see cref="WechatCodeMfaMethod"/>。异常自然传播（唯一约束/业务异常）。</para>
/// <para>V4.10.53（领域自治根治，ADR90 正确路线）：继承 <see cref="DomainServiceBase"/>——经基类 <c>User</c>
/// 获取用户上下文（IDomainUser 永不注册 DI——D01 领域自治，构造注入 IDomainUser 生产解析必失败）；
/// DataService 经 <c>User.Use&lt;XxxDataService&gt;()</c> NoAop 懒加载（DI004 零豁免）。注册形态由
/// TryAddScoped 改 <c>AddConstructibleService&lt;IMfaService, MfaService&gt;</c>（接口可构造守卫工厂）——
/// 消费方统一经 <c>User.Use&lt;IMfaService&gt;()</c> 解析（AOP 路径：设 CurrentAopUser → 守卫工厂 → 直建实现）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class MfaService : DomainServiceBase, IMfaService
{
    /// <summary>恢复码字母表（Oracle P9：8 位字母数字去易混淆字符 0/O/1/I/l——32 字符幂等无模偏差）。</summary>
    private const string RecoveryCodeCharset = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    /// <summary>恢复码长度（Oracle P9——熵量级对齐 Google/ABP）。</summary>
    private const int RecoveryCodeLength = 8;

    private MfaSecretEntityDataService? _secrets;
    private MfaChallengeEntityDataService? _challenges;
    private MfaRecoveryCodeEntityDataService? _recoveryCodes;
    private readonly IEnumerable<IMfaMethod> _methods;
    private readonly IOptions<MfaOptions> _options;
    private readonly IRateLimitCheck _rateLimit;
    private readonly ILogger<MfaService> _logger;

    private MfaSecretEntityDataService Secrets => _secrets ??= User.Use<MfaSecretEntityDataService>();
    private MfaChallengeEntityDataService Challenges => _challenges ??= User.Use<MfaChallengeEntityDataService>();
    private MfaRecoveryCodeEntityDataService RecoveryCodes => _recoveryCodes ??= User.Use<MfaRecoveryCodeEntityDataService>();

    public MfaService(
        IDomainUser user,
        IEnumerable<IMfaMethod> methods,
        IOptions<MfaOptions> options,
        IRateLimitCheck rateLimit,
        ILogger<MfaService> logger)
        : base(user)
    {
        _methods = methods ?? throw new ArgumentNullException(nameof(methods));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _rateLimit = rateLimit ?? throw new ArgumentNullException(nameof(rateLimit));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // ── 绑定管理 ──

    /// <inheritdoc />
    public async Task<bool> IsMfaEnabledAsync(string userId, CancellationToken ct = default)
    {
        var secrets = await Secrets.GetByUserAsync(userId, ct);
        return secrets.Any(s => s.IsConfirmed); // 启用 = 任一方法有已激活绑定
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MfaMethodInfo>> GetEnabledMethodsAsync(string userId, CancellationToken ct = default)
    {
        var result = new List<MfaMethodInfo>();
        foreach (var method in _methods)
        {
            // 门控（单一权威——先判门控再查库，默认关闭时不做无意义查询）：wechat_code 未启用则不出现在列表
            if (string.Equals(method.Method, WechatCodeMfaMethod.MethodName, StringComparison.OrdinalIgnoreCase)
                && !_options.Value.WeChatCode.Enabled)
                continue;

            var secret = await Secrets.GetActiveSecretAsync(userId, method.Method, ct);
            result.Add(new MfaMethodInfo(method.Method, secret is not null, GetDisplayName(method.Method)));
        }
        return result;
    }

    /// <inheritdoc />
    public async Task<MfaEnrollResult> EnrollAsync(string userId, string method, MfaEnrollContext context, CancellationToken ct = default)
    {
        var m = GetMethod(method);

        // 已启用 → 统一响应（Oracle Q6 防绑定状态探测——不抛，消费方可据此跳绑定 UI）
        if (await Secrets.GetActiveSecretAsync(userId, m.Method, ct) is not null)
            return new MfaEnrollResult(m.Method, EnrollToken: "");

        // 替换语义（MF-02 闭环）：滞留 pending（未确认绑定）直接物理删除——重绑不再撞 UX 唯一约束 500；
        // 重复发起绑定 = 重新开始（pending 遗留自动收敛）；SMS 方法下 TTL 内重绑仍被发码守卫拦截（刻意防发码滥用）
        var pending = await Secrets.GetPendingSecretAsync(userId, m.Method, ct);
        if (pending is not null)
            await Secrets.DeleteAsync(pending.Id, ct);

        var request = await m.EnrollAsync(new MfaUser(userId), context ?? new MfaEnrollContext(), ct);
        if (request is null)
            throw new InvalidOperationException($"MFA 方法 {m.Method} 无法发起绑定（上下文不满足——SMS 需提供绑定手机号）");
        return new MfaEnrollResult(m.Method, request.EnrollToken, request.ProvisioningUri);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ConfirmEnrollAsync(string userId, string method, string enrollToken, string code, CancellationToken ct = default)
    {
        var m = GetMethod(method);
        var result = await m.ConfirmEnrollAsync(new MfaUser(userId), enrollToken, code, ct);
        if (!result.Success)
        {
            // 对外统一失败（不区分 EnrollToken 无效/过期/码错——防枚举）；内部日志承载 FailReason
            _logger.LogWarning("MFA 绑定确认失败——UserId={UserId} Method={Method} FailReason={FailReason}",
                userId, m.Method, result.FailReason);
            throw new InvalidOperationException("MFA 绑定确认失败——EnrollToken 无效/过期或验证码错误");
        }

        // 激活成功——首次生成恢复码并一次性明文返回（消费方提示保存；丢失后经 GenerateRecoveryCodesAsync 再生成）
        return await GenerateRecoveryCodesAsync(userId, ct);
    }

    /// <inheritdoc />
    public async Task DisableAsync(string userId, string method, CancellationToken ct = default)
    {
        // 门控例外：通道事后关闭仍允许解绑（降低安全面、不暴露第二因素——避免已有绑定无法经 API 解除）
        var m = GetMethod(method, allowWhenDisabled: true);

        // ① 删绑定（含 pending/active 统一物理删除）
        var secrets = await Secrets.GetByUserAsync(userId, ct);
        var secret = secrets.FirstOrDefault(s => s.Method == m.Method);
        if (secret is not null)
            await Secrets.DeleteAsync(secret.Id, ct);

        // ② 删该用户该方法未消费挑战（Oracle Q8-2 级联）
        var challenges = await Challenges.GetActiveByUserMethodAsync(userId, m.Method, ct);
        foreach (var challenge in challenges)
            await Challenges.DeleteAsync(challenge.Id, ct);

        // ③ 删该用户全部恢复码（Oracle Q8-2 级联——任意方法解绑即清空，防跨方法复用）
        await RecoveryCodes.DeleteByUserAsync(userId, ct);
    }

    // ── 挑战-验证 ──

    /// <inheritdoc />
    public async Task<MfaChallengeResult> RequestChallengeAsync(string userId, string method, MfaChallengeContext? context = null, CancellationToken ct = default)
    {
        var m = GetMethod(method);

        // 未启用 → 统一"已发起"（防用户存在性/绑定状态探测；随机假 challengeId 验证必败，Oracle Q6）
        // 假 challengeId 用随机 long（对齐真实句柄形态——真实 = 挑战表 long 主键字符串）——防形态区分可枚举出"伪"
        if (await Secrets.GetActiveSecretAsync(userId, m.Method, ct) is null)
            return new MfaChallengeResult(NextFakeChallengeId().ToString(), m.Method);

        var request = await m.RequestChallengeAsync(new MfaUser(userId), context, ct);
        if (request?.ChallengeId is null)
            throw new InvalidOperationException($"MFA 方法 {m.Method} 无法发起挑战（上下文不满足——SMS 需可发送手机号）");
        return new MfaChallengeResult(request.ChallengeId, m.Method, request.ProvisioningUri);
    }

    /// <inheritdoc />
    public async Task<bool> VerifyChallengeAsync(string userId, string method, string challengeId, string code, CancellationToken ct = default)
    {
        var opt = _options.Value;

        // 先定位方法（含门控）再频控——未启用/未注册方法被拒绝且不消耗验证频控窗口
        var m = GetMethod(method);

        // 再频控（per-user×method 滑动窗口——Oracle C4：成功/失败均计入，每次验证都计；超限抛异常含剩余等待）
        // key 规范（方案 §五决策点3：{policy}:{partitionBy}:{subject}——policy=mfa:verify, partitionBy=user, subject={userId}:{method}；
        // V4.10.67 IRateLimitCheck 迁移：DI 注入 IEntityDAC 之外的框架 Utility 契约，Initializer TryAddSingleton fallback MemoryRateLimitCheck——
        // 消费方显式注册 SqlCountRateLimitCheck 时静默替换（首注册胜出）；未启用 RateLimiting 扩展时频控"始终在"，安全不降级）
        // key 用 GetMethod 返回的规范方法名 m.Method（与 OrdinalIgnoreCase 定位一致）——防调用方传大小写变体
        // （如 "WeChat_Code"）命中不同频控窗口绕过尝试上限
        var verifyKey = $"mfa:verify:user:{userId}:{m.Method}";
        var verifyWindow = TimeSpan.FromMinutes(opt.VerifyAttemptWindowMinutes);
        if (!_rateLimit.TryAcquire(verifyKey, opt.MaxVerifyAttemptsPerWindow, verifyWindow, out _))
        {
            var retryAfterSeconds = RetryAfterSeconds.From(_rateLimit.GetRetryAfter(verifyKey, verifyWindow));
            throw new RateLimitedException(retryAfterSeconds, verifyKey,
                $"MFA 验证尝试过于频繁——请 {retryAfterSeconds} 秒后重试");
        }

        // 方法验证（失败统一 false 不抛——防枚举；FailReason 内部日志承载）
        var result = await m.VerifyChallengeAsync(new MfaUser(userId), challengeId, code, ct);
        if (!result.Success)
            _logger.LogWarning("MFA 挑战验证失败（统一 false 防枚举）——UserId={UserId} Method={Method} FailReason={FailReason}",
                userId, m.Method, result.FailReason);
        return result.Success;
    }

    // ── 恢复码 ──

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GenerateRecoveryCodesAsync(string userId, CancellationToken ct = default)
    {
        var count = _options.Value.RecoveryCodeCount > 0 ? _options.Value.RecoveryCodeCount : 8;
        var codes = new List<string>(count);
        for (var i = 0; i < count; i++)
            codes.Add(GenerateRecoveryCode());

        // 全量替换——删旧（含已消费）插新；明文不落库（仅 CodeHash=SHA256 hex 落库，Oracle C1）
        var now = DateTime.UtcNow;
        await RecoveryCodes.DeleteByUserAsync(userId, ct);
        foreach (var code in codes)
        {
            await RecoveryCodes.CreateAsync(new MfaRecoveryCodeEntity
            {
                UserId = userId,
                CodeHash = Sha256Hex(code),
                CreateTime = now,
            }, ct);
        }

        _logger.LogInformation("MFA 恢复码已生成（全量替换）——UserId={UserId} Count={Count}", userId, count);
        return codes;
    }

    /// <inheritdoc />
    public async Task<bool> VerifyRecoveryCodeAsync(string userId, string code, CancellationToken ct = default)
    {
        var opt = _options.Value;

        // 恢复码验证纳入同一频控原语（per-(UserId,"recovery")——Oracle C4：8 码 × 无限尝试可枚举，必须限流）
        // key 规范（方案 §五决策点3：{policy}:{partitionBy}:{subject}——policy=mfa:verify, partitionBy=user, subject={userId}:recovery）
        var verifyKey = $"mfa:verify:user:{userId}:recovery";
        var verifyWindow = TimeSpan.FromMinutes(opt.VerifyAttemptWindowMinutes);
        if (!_rateLimit.TryAcquire(verifyKey, opt.MaxVerifyAttemptsPerWindow, verifyWindow, out _))
        {
            var retryAfterSeconds = RetryAfterSeconds.From(_rateLimit.GetRetryAfter(verifyKey, verifyWindow));
            throw new RateLimitedException(retryAfterSeconds, verifyKey,
                $"恢复码验证尝试过于频繁——请 {retryAfterSeconds} 秒后重试");
        }

        var codeHash = Sha256Hex(code);
        var record = await RecoveryCodes.GetByCodeHashAsync(userId, codeHash, ct);
        if (record is null)
        {
            // 统一失败防枚举（码不存在/已消费/无效均 false）
            _logger.LogWarning("恢复码验证失败（统一 false 防枚举）——UserId={UserId}", userId);
            return false;
        }

        // 原子单次消费（WHERE IsConsumed=false 守卫——并发同码验证恰一成功，Oracle C1；败者 0 行 → 统一 false 防枚举 Q6）
        var affected = await RecoveryCodes.MarkConsumedIfActiveAsync(record.Id, ct);
        if (affected != 1)
        {
            _logger.LogWarning("恢复码并发消费竞态——已由其他请求消费 UserId={UserId}", userId);
            return false;
        }
        return true;
    }

    // ── 私有助手 ──

    /// <summary>按方法标识定位 IMfaMethod（TryAddEnumerable 多注册；未注册 → ArgumentException）。
    /// <para>微信口令通道门控：<c>TKWF:Mfa:WeChatCode:Enabled=false</c> 时拒绝（<paramref name="allowWhenDisabled"/>=true 供
    /// DisableAsync 事后解绑例外）。⚠️ 演进注释：当前为方法名特判（仅 1 个受门控方法）——若出现第二个受门控方法应提取通用门控机制。</para></summary>
    private IMfaMethod GetMethod(string method, bool allowWhenDisabled = false)
    {
        var m = _methods.FirstOrDefault(x => string.Equals(x.Method, method, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"未注册的 MFA 方法：{method}", nameof(method));

        if (!allowWhenDisabled
            && string.Equals(m.Method, WechatCodeMfaMethod.MethodName, StringComparison.OrdinalIgnoreCase)
            && !_options.Value.WeChatCode.Enabled)
            throw new InvalidOperationException("微信口令 MFA 通道未启用（TKWF:Mfa:WeChatCode:Enabled=false）");

        return m;
    }

    /// <summary>方法显示名（前端展示）。</summary>
    private static string GetDisplayName(string method)
        => method switch
        {
            TotpMfaMethod.MethodName => "TOTP 验证器",
            SmsMfaMethod.MethodName => "短信验证码",
            WechatCodeMfaMethod.MethodName => "微信口令",
            _ => method,
        };

    /// <summary>生成 8 位恢复码（加密安全随机逐位采 32 字符字母表——2^5 无模偏差）。</summary>
    private static string GenerateRecoveryCode()
    {
        var chars = new char[RecoveryCodeLength];
        for (var i = 0; i < RecoveryCodeLength; i++)
            chars[i] = RecoveryCodeCharset[RandomNumberGenerator.GetInt32(RecoveryCodeCharset.Length)];
        return new string(chars);
    }

    /// <summary>生成随机正 long 假挑战句柄（加密安全随机 8 字节 → 清符号位恒正——形态对齐真实 challengeId：挑战表 long 主键字符串）。</summary>
    private static long NextFakeChallengeId()
    {
        Span<byte> buf = stackalloc byte[sizeof(long)];
        RandomNumberGenerator.Fill(buf);
        return BitConverter.ToInt64(buf) & long.MaxValue;
    }

    /// <summary>SHA256 hex（小写）——恢复码/令牌落库单向散列。</summary>
    private static string Sha256Hex(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}