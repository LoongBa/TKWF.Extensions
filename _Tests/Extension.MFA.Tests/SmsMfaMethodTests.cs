using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Exceptions;
using TKWF.Ext.MFA;

namespace TKWF.Ext.MFA.Tests;

/// <summary>
/// SMS MFA 方法行为测试（public IMfaService 门面驱动——SMS 渠道经记录型 Fake 断言）。
/// <para>覆盖方案 §五 SmsMfaMethod 行：发码/验证/单次消费、TTL 内重发拒绝、过期挑战失败、
/// 并发单次消费竞态（Oracle C1——文件模式 SQLite）。</para>
/// </summary>
public class SmsMfaMethodTests
{
    // ── 私有助手 ──

    private static string NewUserId() => Guid.NewGuid().ToString("N");

    /// <summary>从短信内容提取 6 位验证码（"您的 MFA 验证码是 {code}，..."）。</summary>
    private static string ExtractSmsCode(string content)
    {
        var match = Regex.Match(content, @"验证码是 (\d{6})");
        Assert.True(match.Success, $"无法从短信内容提取 6 位码：{content}");
        return match.Groups[1].Value;
    }

    private static string Sha256Hex(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    /// <summary>快捷：SMS 绑定 + 确认激活（返回确认码——即绑定时发送的 6 位码）。</summary>
    private static async Task<string> EnableSmsAsync(MfaTestHost host, string userId, string phone)
    {
        var enroll = await host.Mfa.EnrollAsync(userId, "sms", new MfaEnrollContext(Phone: phone));
        var code = ExtractSmsCode(host.SmsSender.Messages[^1].Content);
        await host.Mfa.ConfirmEnrollAsync(userId, "sms", enroll.EnrollToken, code);
        return code;
    }

    // ── 发码/验证/单次消费 ──

    [Fact]
    public async Task Send_Verify_SingleUse_FullFlow()
    {
        using var host = MfaTestHost.Create();
        var userId = NewUserId();
        const string phone = "13900000000";

        // 绑定时发码（SendCount=1）→ 确认激活（确认码单次消费）
        var enroll = await host.Mfa.EnrollAsync(userId, "sms", new MfaEnrollContext(Phone: phone), ct: TestContext.Current.CancellationToken);
        Assert.Equal(1, host.SmsSender.SendCount);
        var enrollCode = ExtractSmsCode(host.SmsSender.Messages[0].Content);
        await host.Mfa.ConfirmEnrollAsync(userId, "sms", enroll.EnrollToken, enrollCode, ct: TestContext.Current.CancellationToken);

        // 激活后挑战发码（SendCount=2）→ 正确码通过
        var challenge = await host.Mfa.RequestChallengeAsync(userId, "sms", ct: TestContext.Current.CancellationToken);
        Assert.Equal(2, host.SmsSender.SendCount);
        var challengeCode = ExtractSmsCode(host.SmsSender.Messages[1].Content);
        Assert.True(await host.Mfa.VerifyChallengeAsync(userId, "sms", challenge.ChallengeId, challengeCode, ct: TestContext.Current.CancellationToken));

        // 单次消费——同 challengeId 复用同码失败（统一 false 防枚举）
        Assert.False(await host.Mfa.VerifyChallengeAsync(userId, "sms", challenge.ChallengeId, challengeCode, ct: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Verify_WrongCode_ReturnsFalse()
    {
        using var host = MfaTestHost.Create();
        var userId = NewUserId();
        await EnableSmsAsync(host, userId, "13900000001");

        var challenge = await host.Mfa.RequestChallengeAsync(userId, "sms", ct: TestContext.Current.CancellationToken);
        var code = ExtractSmsCode(host.SmsSender.Messages[^1].Content);

        // 错码（不同于落库码）→ 统一 false（恒定时间比对）
        Assert.False(await host.Mfa.VerifyChallengeAsync(userId, "sms", challenge.ChallengeId, WrongCode(code), ct: TestContext.Current.CancellationToken));
    }

    /// <summary>构造与正确码不同的 6 位码（取反最后一位）。</summary>
    private static string WrongCode(string code)
        => code[..^1] + (code[^1] == '9' ? '8' : '9');

    // ── TTL 内重发拒绝 ──

    [Fact]
    public async Task Resend_WithinTtl_Rejected_NoSecondSend()
    {
        using var host = MfaTestHost.Create();
        var userId = NewUserId();
        await EnableSmsAsync(host, userId, "13900000002");

        // 挑战发码成功（SendCount=2——含绑定 1 次）
        var challenge = await host.Mfa.RequestChallengeAsync(userId, "sms", ct: TestContext.Current.CancellationToken);
        Assert.Equal(2, host.SmsSender.SendCount);

        // TTL 内活动挑战未消费 → 重发拒绝（RateLimitedException 含"短信验证码已发送" + 真实剩余 TTL 秒）
        var ex = await Assert.ThrowsAsync<RateLimitedException>(
            () => host.Mfa.RequestChallengeAsync(userId, "sms", ct: TestContext.Current.CancellationToken));
        Assert.Contains("短信验证码已发送", ex.Message);
        // 紧接发码后立即重发 → 真实剩余 TTL 应接近配置 300s（锁定真实剩余秒，而非固定上界）
        Assert.InRange(ex.RetryAfterSeconds, 250, 300);
        Assert.Equal($"mfa:sms:user:{userId}", ex.Scope);
        Assert.Equal(2, host.SmsSender.SendCount);   // 未重发

        // 消费后 → 可重发（SendCount=3）
        var code = ExtractSmsCode(host.SmsSender.Messages[^1].Content);
        Assert.True(await host.Mfa.VerifyChallengeAsync(userId, "sms", challenge.ChallengeId, code, ct: TestContext.Current.CancellationToken));
        var challenge2 = await host.Mfa.RequestChallengeAsync(userId, "sms", ct: TestContext.Current.CancellationToken);
        Assert.Equal(3, host.SmsSender.SendCount);
        Assert.False(string.IsNullOrEmpty(challenge2.ChallengeId));
    }

    // ── 过期挑战验证失败（测试侧创建过去 ExpireAt 票据） ──

    [Fact]
    public async Task ExpiredChallenge_Verify_Fails()
    {
        using var host = MfaTestHost.Create();
        var userId = NewUserId();
        await EnableSmsAsync(host, userId, "13900000003");

        // 直接创建过期挑战（测试侧操纵时间轴——ExpireAt 过去 → GetActiveById 视为失效）
        const string code = "654321";
        var expired = await host.Challenges.CreateAsync(new MfaChallengeEntity
        {
            UserId = userId,
            Method = "sms",
            CodeHash = Sha256Hex(code),
            ExpireAt = DateTime.UtcNow.AddHours(-24),
            CreateTime = DateTime.UtcNow,
        }, ct: TestContext.Current.CancellationToken);

        // 码正确但票据过期 → 统一 false
        Assert.False(await host.Mfa.VerifyChallengeAsync(userId, "sms", expired.Id.ToString(), code, ct: TestContext.Current.CancellationToken));
    }

    // ── 并发单次消费竞态（Oracle C1——文件模式 SQLite） ──

    [Fact]
    public async Task ConcurrentVerify_SameChallengeId_ExactlyOneSucceeds()
    {
        // Oracle C1：挑战单次消费并发竞态——两并发 VerifyChallengeAsync 同 challengeId → 恰一成功一失败
        //（IsConsumed 原子翻转；文件模式 SQLite 多连接共享——:memory: 单连接池并发争用 ObjectPool.Get() 超时先例）
        using var host = MfaTestHost.CreateFile(out _);
        var userId = NewUserId();
        await EnableSmsAsync(host, userId, "13900000004");

        var challenge = await host.Mfa.RequestChallengeAsync(userId, "sms", ct: TestContext.Current.CancellationToken);
        var code = ExtractSmsCode(host.SmsSender.Messages[^1].Content);

        // 双独立 MfaService 实例（分层直构——各自独立 stub 用户 + DataService/UnitOfWorkManager 链）
        //（消除根容器单一实例→串行化→假绿；生产 ASP.NET 每请求一 scope 的真实形态）
        var mfa1 = MfaTestHost.BuildIsolatedMfaService(host.Fsql);
        var mfa2 = MfaTestHost.BuildIsolatedMfaService(host.Fsql);

        var results = await Task.WhenAll(
            mfa1.VerifyChallengeAsync(userId, "sms", challenge.ChallengeId, code, CancellationToken.None),
            mfa2.VerifyChallengeAsync(userId, "sms", challenge.ChallengeId, code, CancellationToken.None));

        Assert.Equal(1, results.Count(r => r));   // 恰一成功一失败
    }

    // ── 发送失败清理孤儿挑战行（Oracle7 C1——防阻塞重发至 TTL） ──

    [Fact]
    public async Task SendSmsFailure_CleansOrphanChallenge_AllowsImmediateResend()
    {
        // Oracle7 C1：发送抛异常 → 孤儿挑战行清理（码未发出挑战无意义）→ 渠道恢复后立即重发成功
        //（修复前孤儿挑战阻塞重发至 TTL 5min——体验缺陷）
        var sender = new SwitchableMfaSmsSender();
        using var host = MfaTestHost.CreateWithSmsSender(sender);
        var userId = NewUserId();
        const string phone = "13900000009";

        // 绑定发送成功（渠道初始正常）→ 确认激活
        var enroll = await host.Mfa.EnrollAsync(userId, "sms", new MfaEnrollContext(Phone: phone), ct: TestContext.Current.CancellationToken);
        Assert.Equal(1, sender.SendCount);
        var enrollCode = ExtractSmsCode(sender.Messages[0].Content);
        await host.Mfa.ConfirmEnrollAsync(userId, "sms", enroll.EnrollToken, enrollCode, ct: TestContext.Current.CancellationToken);

        // 模拟渠道故障——挑战发码抛异常 → 孤儿挑战行被清理（无活动挑战阻塞重发）
        sender.SetThrowOnSend(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Mfa.RequestChallengeAsync(userId, "sms", ct: TestContext.Current.CancellationToken));
        Assert.Empty(await host.Challenges.GetActiveByUserMethodAsync(userId, "sms", ct: TestContext.Current.CancellationToken));

        // 渠道恢复 → 立即重发成功（未被孤儿挑战阻塞至 TTL）→ 正确码可验证
        sender.SetThrowOnSend(false);
        var challenge = await host.Mfa.RequestChallengeAsync(userId, "sms", ct: TestContext.Current.CancellationToken);
        Assert.Equal(2, sender.SendCount);
        var code = ExtractSmsCode(sender.Messages[^1].Content);
        Assert.True(await host.Mfa.VerifyChallengeAsync(userId, "sms", challenge.ChallengeId, code, ct: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SmsSendFailure_CleansChallenge_NoOrphanBlocksResend()
    {
        // Oracle7 C1 简化验收：恒抛异常渠道 + 直接建激活绑定 → 挑战发码失败 → 无活动挑战残留
        using var host = MfaTestHost.CreateWithSmsSender(new ThrowingMfaSmsSender());
        var userId = NewUserId();

        // 直接建已激活绑定（跳过绑定时发送——渠道恒抛异常无法走 Enroll 流程）
        await host.Secrets.CreateAsync(new MfaSecretEntity
        {
            UserId = userId,
            Method = "sms",
            Phone = "13900000008",
            IsConfirmed = true,
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, ct: TestContext.Current.CancellationToken);

        // 挑战发码 → 发送失败抛异常（异常自然传播不吞）→ 孤儿挑战行已清理
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Mfa.RequestChallengeAsync(userId, "sms", ct: TestContext.Current.CancellationToken));
        Assert.Empty(await host.Challenges.GetActiveByUserMethodAsync(userId, "sms", ct: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SendSmsFailure_CancellationPropagates_AndCleansOrphanChallenge()
    {
        // R2-P1 回归：发送取消/失败 → 异常原样传播 + 孤儿挑战行清理（清理用 CancellationToken.None 可靠执行）→ 可立即重试
        var sender = new CancellingMfaSmsSender();
        using var host = MfaTestHost.CreateWithSmsSender(sender);
        var ct = TestContext.Current.CancellationToken;
        var userId = NewUserId();

        var enroll = await host.Mfa.EnrollAsync(userId, "sms", new MfaEnrollContext(Phone: "13900000010"), ct: ct);
        var enrollCode = ExtractSmsCode(sender.Messages[0].Content);
        await host.Mfa.ConfirmEnrollAsync(userId, "sms", enroll.EnrollToken, enrollCode, ct: ct);

        using var cts = new CancellationTokenSource();
        sender.CancelTarget = cts;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => host.Mfa.RequestChallengeAsync(userId, "sms", ct: cts.Token));

        // 取消场景下清理仍可靠执行 → 无孤儿挑战阻塞重发
        Assert.Empty(await host.Challenges.GetActiveByUserMethodAsync(userId, "sms", ct));

        // 渠道恢复 → 立即重发成功
        var challenge = await host.Mfa.RequestChallengeAsync(userId, "sms", ct: ct);
        var code = ExtractSmsCode(sender.Messages[^1].Content);
        Assert.True(await host.Mfa.VerifyChallengeAsync(userId, "sms", challenge.ChallengeId, code, ct: ct));
    }

    // ── SmsMaxPerHour <= 0 按 1 处理（与 WechatCode 同口径） ──

    [Fact]
    public async Task SmsMaxPerHourZero_ClampedTo1_FirstSendAllowed()
    {
        // 未夹取时 TryAcquire(0) 首次即拒绝 → Enroll 抛「过于频繁」；夹取后首条放行
        using var host = MfaTestHost.Create(options: new MfaOptions { SmsMaxPerHour = 0 });
        var userId = NewUserId();

        var enroll = await host.Mfa.EnrollAsync(userId, "sms", new MfaEnrollContext(Phone: "13900000011"), ct: TestContext.Current.CancellationToken);

        Assert.False(string.IsNullOrWhiteSpace(enroll.EnrollToken));
        Assert.Equal(1, host.SmsSender.SendCount);
    }

    // ── 小时发送窗口超限（SmsMaxPerHour）→ 类型化 RateLimitedException ──

    [Fact]
    public async Task HourLimit_Blocks_WithRateLimitedException()
    {
        using var host = MfaTestHost.Create(options: new MfaOptions { SmsMaxPerHour = 1 });
        var ct = TestContext.Current.CancellationToken;
        var userId = NewUserId();

        // 绑定确认码占用唯一小时额度 → 确认消费活动挑战
        var enroll = await host.Mfa.EnrollAsync(userId, "sms", new MfaEnrollContext(Phone: "13900000012"), ct: ct);
        var enrollCode = ExtractSmsCode(host.SmsSender.Messages[0].Content);
        await host.Mfa.ConfirmEnrollAsync(userId, "sms", enroll.EnrollToken, enrollCode, ct: ct);
        Assert.Equal(1, host.SmsSender.SendCount);

        // 第二次发送（无活动挑战，进入小时窗口判定）→ 窗口已满 → 类型化 429 语义
        var ex = await Assert.ThrowsAsync<RateLimitedException>(
            () => host.Mfa.RequestChallengeAsync(userId, "sms", ct: ct));

        Assert.Contains("短信发送过于频繁", ex.Message);
        Assert.Contains("秒后重试", ex.Message);
        Assert.InRange(ex.RetryAfterSeconds, 1, 3600);
        Assert.Equal($"mfa:sms:user:{userId}", ex.Scope);
        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.Equal("Exception_RateLimited", ex.MessageKey);
        Assert.Equal(new object[] { ex.RetryAfterSeconds }, ex.MessageArgs);
        Assert.Equal(1, host.SmsSender.SendCount);   // 未发送
    }
}

/// <summary>
/// 可切换取消的 SMS Fake——<see cref="CancelTarget"/> 非 null 时取消该 CTS 并抛
/// <see cref="OperationCanceledException"/>（R2-P1 取消清理回归）。
/// </summary>
internal sealed class CancellingMfaSmsSender : IMfaSmsSender
{
    private readonly List<MfaSmsMessage> _messages = new();

    public CancellationTokenSource? CancelTarget { get; set; }

    public IReadOnlyList<MfaSmsMessage> Messages => _messages;

    public Task SendAsync(MfaSmsMessage message, CancellationToken ct = default)
    {
        if (CancelTarget is not null)
        {
            var cts = CancelTarget;
            CancelTarget = null;
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        }

        _messages.Add(message);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 发送恒抛异常的 SMS Fake——模拟渠道故障（Oracle7 C1 发送失败清理孤儿挑战行用例）。
/// </summary>
internal sealed class ThrowingMfaSmsSender : IMfaSmsSender
{
    public Task SendAsync(MfaSmsMessage message, CancellationToken ct = default)
        => throw new InvalidOperationException("SMS 渠道模拟故障——发送失败");
}

/// <summary>
/// 可切换行为的 SMS Fake——测试经 <see cref="SetThrowOnSend"/> 模拟渠道故障/恢复
/// （Oracle7 C1 验证失败清理孤儿挑战 + 渠道恢复后立即重发成功）。
/// <para>仅成功发送计入 <see cref="Messages"/>（对齐 RecordingMfaSmsSender 语义）；行为切换线程安全。</para>
/// </summary>
internal sealed class SwitchableMfaSmsSender : IMfaSmsSender
{
    private readonly object _gate = new();
    private readonly List<MfaSmsMessage> _messages = new();
    private bool _throwOnSend;

    /// <summary>切换发送行为（true = 发送抛 <see cref="InvalidOperationException"/> 模拟渠道故障）。</summary>
    public void SetThrowOnSend(bool throwOnSend)
    {
        lock (_gate) _throwOnSend = throwOnSend;
    }

    /// <summary>已发送消息（按发送顺序；仅成功发送捕获）。</summary>
    public IReadOnlyList<MfaSmsMessage> Messages
    {
        get { lock (_gate) return _messages.ToArray(); }
    }

    /// <summary>发送总次数（成功发送才计数）。</summary>
    public int SendCount
    {
        get { lock (_gate) return _messages.Count; }
    }

    public Task SendAsync(MfaSmsMessage message, CancellationToken ct = default)
    {
        bool shouldThrow;
        lock (_gate) shouldThrow = _throwOnSend;
        if (shouldThrow)
            throw new InvalidOperationException("SMS 渠道模拟故障——发送失败");
        lock (_gate) _messages.Add(message);
        return Task.CompletedTask;
    }
}
