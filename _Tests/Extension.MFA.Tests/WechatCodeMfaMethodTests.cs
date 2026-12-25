using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.MFA;

namespace TKWF.Ext.MFA.Tests;

/// <summary>
/// 微信口令 MFA 方法（<c>wechat_code</c>）行为测试（public IMfaService 门面驱动——sender 经记录型 Fake 断言）。
/// <para>覆盖方案 §四 19 项：全流程/CodeHash 落库/TTL 重发文案与不覆盖/小时频控/未装配 503 + 孤儿清理/
/// AddConstructibleService sender 生产路径/失败与取消原样传播 + 孤儿清理/门控默认禁用与启用列表/
/// 绑定独立性/验证频控/并发单次消费/Disable 级联。</para>
/// </summary>
public class WechatCodeMfaMethodTests
{
    // ── 私有助手 ──

    private static string NewUserId() => Guid.NewGuid().ToString("N");

    private static MfaOptions EnabledOptions(int maxPerHour = 5) => new()
    {
        WeChatCode = new MfaWeChatCodeOptions { Enabled = true, MaxPerHour = maxPerHour },
    };

    private static string Sha256Hex(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static string WrongCode(string code)
        => code[..^1] + (code[^1] == '9' ? '8' : '9');

    /// <summary>快捷：微信口令绑定 + 确认激活（返回 userId 与确认码）。</summary>
    private static async Task<(string UserId, string Code)> EnableWeChatCodeAsync(MfaTestHost host, string? userId = null)
    {
        userId ??= NewUserId();
        var enroll = await host.Mfa.EnrollAsync(userId, "wechat_code", new MfaEnrollContext(), ct: TestContext.Current.CancellationToken);
        var code = host.WeChatCodeSender.Messages[^1].Code;
        await host.Mfa.ConfirmEnrollAsync(userId, "wechat_code", enroll.EnrollToken, code, ct: TestContext.Current.CancellationToken);
        return (userId, code);
    }

    // ── 1. 全流程 ──

    [Fact]
    public async Task WechatCode_Enroll_Confirm_Challenge_Verify_Disable_FullFlow()
    {
        using var host = MfaTestHost.Create(EnabledOptions());
        var userId = NewUserId();
        var ct = TestContext.Current.CancellationToken;

        // Enroll——sender 收到 6 位口令 + ExpiresInMinutes==5（ChallengeTtlSeconds 300 / 60）
        var enroll = await host.Mfa.EnrollAsync(userId, "wechat_code", new MfaEnrollContext(), ct: ct);
        Assert.Equal(1, host.WeChatCodeSender.SendCount);
        var enrollCode = host.WeChatCodeSender.Messages[0].Code;
        Assert.Matches(@"^\d{6}$", enrollCode);
        Assert.Equal(userId, host.WeChatCodeSender.Messages[0].UserId);
        Assert.Equal(5, host.WeChatCodeSender.Messages[0].ExpiresInMinutes);

        // ConfirmEnroll——激活成功并返回恢复码（确认挑战已消费）
        var recoveryCodes = await host.Mfa.ConfirmEnrollAsync(userId, "wechat_code", enroll.EnrollToken, enrollCode, ct: ct);
        Assert.NotEmpty(recoveryCodes);
        Assert.Empty(await host.Challenges.GetActiveByUserMethodAsync(userId, "wechat_code", ct));

        // RequestChallenge——sender 收到新 6 位口令，challengeId 为真实 long
        var challenge = await host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct);
        Assert.Equal(2, host.WeChatCodeSender.SendCount);
        var challengeCode = host.WeChatCodeSender.Messages[1].Code;
        Assert.Matches(@"^\d{6}$", challengeCode);
        Assert.True(long.TryParse(challenge.ChallengeId, out _));

        // VerifyChallenge 成功 → 同 challengeId 再验 false（单次消费）
        Assert.True(await host.Mfa.VerifyChallengeAsync(userId, "wechat_code", challenge.ChallengeId, challengeCode, ct: ct));
        Assert.False(await host.Mfa.VerifyChallengeAsync(userId, "wechat_code", challenge.ChallengeId, challengeCode, ct: ct));

        // 列表含 wechat_code（IsEnabled=true, DisplayName=微信口令）；IsMfaEnabledAsync=true
        var methods = await host.Mfa.GetEnabledMethodsAsync(userId, ct);
        var wechat = methods.Single(m => m.Method == "wechat_code");
        Assert.True(wechat.IsEnabled);
        Assert.Equal("微信口令", wechat.DisplayName);
        Assert.True(await host.Mfa.IsMfaEnabledAsync(userId, ct));

        // Disable——解绑成功
        await host.Mfa.DisableAsync(userId, "wechat_code", ct);
        Assert.False(await host.Mfa.IsMfaEnabledAsync(userId, ct));
    }

    // ── 2. CodeHash 落库（明文不落库） ──

    [Fact]
    public async Task WechatCode_Challenge_StoresSha256_NotPlaintext()
    {
        using var host = MfaTestHost.Create(EnabledOptions());
        var ct = TestContext.Current.CancellationToken;
        var (userId, _) = await EnableWeChatCodeAsync(host);

        var challenge = await host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct);
        var code = host.WeChatCodeSender.Messages[^1].Code;

        var rows = await host.Challenges.GetActiveByUserMethodAsync(userId, "wechat_code", ct);
        var row = Assert.Single(rows);
        Assert.Equal("wechat_code", row.Method);
        Assert.Equal(Sha256Hex(code), row.CodeHash);
        Assert.NotEqual(code, row.CodeHash);
        Assert.Equal(challenge.ChallengeId, row.Id.ToString());

        // 绑定行 Phone / SecretEncrypted 均为 null（微信口令不落手机号/密钥）
        var secrets = await host.Secrets.GetByUserAsync(userId, ct);
        var secret = Assert.Single(secrets, s => s.Method == "wechat_code");
        Assert.Null(secret.Phone);
        Assert.Null(secret.SecretEncrypted);
    }

    // ── 3. TTL 内重发拒绝（含剩余秒数，不覆盖旧码） ──

    [Fact]
    public async Task WechatCode_RequestChallenge_WithinTtl_ThrowsWithRemainingSeconds()
    {
        using var host = MfaTestHost.Create(EnabledOptions());
        var ct = TestContext.Current.CancellationToken;
        var (userId, _) = await EnableWeChatCodeAsync(host);

        var challenge = await host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct);
        var code = host.WeChatCodeSender.Messages[^1].Code;
        var sendCount = host.WeChatCodeSender.SendCount;

        var ex = await Assert.ThrowsAsync<RateLimitedException>(
            () => host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct));
        var match = Regex.Match(ex.Message, @"^微信口令已发送——请 (\d+) 秒后重试$");
        Assert.True(match.Success, $"文案不符：{ex.Message}");
        var seconds = int.Parse(match.Groups[1].Value);
        // 生产路径 DateTimeUtcHandler ISO8601 UTC 往返：剩余秒应为真实 TTL 剩余（~300s）——锁定 Unspecified/Local 偏移两种方向不致放大/归零
        Assert.InRange(seconds, 250, 300);
        Assert.Equal(seconds, ex.RetryAfterSeconds);
        Assert.Equal($"mfa:wechat_code:user:{userId}", ex.Scope);
        Assert.Equal(sendCount, host.WeChatCodeSender.SendCount);   // 未重发

        // 旧 challengeId + 旧码仍可验证成功（不覆盖、不作废）
        Assert.True(await host.Mfa.VerifyChallengeAsync(userId, "wechat_code", challenge.ChallengeId, code, ct: ct));
    }

    // ── 4. Enroll 确认码路径同样受 TTL 重发守卫 ──

    [Fact]
    public async Task WechatCode_Enroll_WithinTtl_Resend_ThrowsWithRemainingSeconds()
    {
        using var host = MfaTestHost.Create(EnabledOptions());
        var ct = TestContext.Current.CancellationToken;
        var userId = NewUserId();

        await host.Mfa.EnrollAsync(userId, "wechat_code", new MfaEnrollContext(), ct: ct);
        Assert.Equal(1, host.WeChatCodeSender.SendCount);

        var ex = await Assert.ThrowsAsync<RateLimitedException>(
            () => host.Mfa.EnrollAsync(userId, "wechat_code", new MfaEnrollContext(), ct: ct));
        var match = Regex.Match(ex.Message, @"^微信口令已发送——请 (\d+) 秒后重试$");
        Assert.True(match.Success, $"文案不符：{ex.Message}");
        Assert.InRange(ex.RetryAfterSeconds, 250, 300);
        Assert.Equal(int.Parse(match.Groups[1].Value), ex.RetryAfterSeconds);
        Assert.Equal($"mfa:wechat_code:user:{userId}", ex.Scope);
        Assert.Equal(1, host.WeChatCodeSender.SendCount);
    }

    // ── 5. 小时频控（per-user key 独立于 sms） ──

    [Fact]
    public async Task WechatCode_HourLimit_Blocks_WithThrottleMessage()
    {
        using var host = MfaTestHost.Create(EnabledOptions(maxPerHour: 2));
        var ct = TestContext.Current.CancellationToken;
        var userId = NewUserId();

        // 发送 #1（绑定确认码）→ 确认消费挑战
        var enroll = await host.Mfa.EnrollAsync(userId, "wechat_code", new MfaEnrollContext(), ct: ct);
        var enrollCode = host.WeChatCodeSender.Messages[0].Code;
        await host.Mfa.ConfirmEnrollAsync(userId, "wechat_code", enroll.EnrollToken, enrollCode, ct: ct);

        // 发送 #2（挑战）→ 验证消费挑战
        var challenge = await host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct);
        var code = host.WeChatCodeSender.Messages[1].Code;
        Assert.True(await host.Mfa.VerifyChallengeAsync(userId, "wechat_code", challenge.ChallengeId, code, ct: ct));

        // 第三次发送 → 小时窗口已满（MaxPerHour=2）→ RateLimitedException（文案含「微信口令发送过于频繁」+「秒后重试」）
        var ex = await Assert.ThrowsAsync<RateLimitedException>(
            () => host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct));
        Assert.Contains("微信口令发送过于频繁", ex.Message);
        Assert.Contains("秒后重试", ex.Message);
        Assert.InRange(ex.RetryAfterSeconds, 1, 3600);
        Assert.Equal($"mfa:wechat_code:user:{userId}", ex.Scope);
        Assert.Equal(2, host.WeChatCodeSender.SendCount);

        // 频控 key 独立于 sms——sms 窗口不受影响（未消耗）
        var rateLimit = host.GetRequiredService<IRateLimitCheck>();
        Assert.Equal(5, rateLimit.GetRemaining($"mfa:sms:user:{userId}", 5, TimeSpan.FromHours(1)));
    }

    // ── 6. sender 未注册 → 503（MfaMockForbiddenException）+ 孤儿清理 ──

    [Fact]
    public async Task WechatCode_SenderNotRegistered_Throws503_AndCleansOrphanChallenge()
    {
        var ct = TestContext.Current.CancellationToken;
        var sender = new RecordingMfaWeChatCodeSender();
        var enabled = false;
        using var host = MfaTestHost.Create(EnabledOptions(), s =>
        {
            s.RemoveAll<IMfaWeChatCodeSender>();
            // 可切换装配：enabled=false → 工厂返回 null（等价未注册）→ User.Use<T>() 抛 DomainGuardException
            s.AddScoped<IMfaWeChatCodeSender>(_ => enabled ? sender : null!);
        });
        var userId = NewUserId();

        // 未装配 → MfaMockForbiddenException（消息含「IMfaWeChatCodeSender 未装配或构造失败」，InnerException=DomainGuardException）
        var ex = await Assert.ThrowsAsync<MfaMockForbiddenException>(
            () => host.Mfa.EnrollAsync(userId, "wechat_code", new MfaEnrollContext(), ct: ct));
        Assert.Contains("IMfaWeChatCodeSender 未装配或构造失败", ex.Message);
        Assert.IsType<DomainGuardException>(ex.InnerException);

        // 孤儿挑战行已清理（发码失败不阻塞重发）
        Assert.Empty(await host.Challenges.GetActiveByUserMethodAsync(userId, "wechat_code", ct));

        // 装配后立即再次发起成功（未被孤儿挑战 TTL 阻塞）
        enabled = true;
        var enroll = await host.Mfa.EnrollAsync(userId, "wechat_code", new MfaEnrollContext(), ct: ct);
        Assert.False(string.IsNullOrEmpty(enroll.EnrollToken));
        Assert.Equal(1, sender.SendCount);
    }

    // ── 7. AddConstructibleService 生产装配形态（DMP sender 形态） ──

    [Fact]
    public async Task WechatCode_ConstructibleSender_ResolvedViaUse()
    {
        var ct = TestContext.Current.CancellationToken;
        var probe = new SenderProbe();
        using var host = MfaTestHost.Create(EnabledOptions(), s =>
        {
            s.AddSingleton(probe);
            s.AddConstructibleService<IMfaWeChatCodeSender, ConstructibleMfaWeChatCodeSender>();
        });
        var userId = NewUserId();

        var enroll = await host.Mfa.EnrollAsync(userId, "wechat_code", new MfaEnrollContext(), ct: ct);
        var code = probe.Messages[^1].Code;
        Assert.Matches(@"^\d{6}$", code);
        Assert.NotEmpty(await host.Mfa.ConfirmEnrollAsync(userId, "wechat_code", enroll.EnrollToken, code, ct: ct));
        Assert.Single(probe.Messages);
    }

    // ── 7b. sender 构造/依赖解析失败 → 503（MfaMockForbiddenException）+ 孤儿清理 ──

    [Fact]
    public async Task WechatCode_SenderConstructionFails_Throws503_AndCleansOrphanChallenge()
    {
        var ct = TestContext.Current.CancellationToken;
        var probe = new SenderProbe();
        var ready = false;
        using var host = MfaTestHost.Create(EnabledOptions(), s =>
        {
            // v4.10.193 起 AOP 路径与 CreateNoAop 同口径：AddConstructibleService 守卫工厂
            // ActivatorUtilities.CreateInstance 依赖解析失败统一转 DomainGuardException（InnerException 保留原始 IOE）
            s.AddSingleton(_ => ready ? probe : throw new InvalidOperationException("Unable to resolve service for type 'SenderProbe'"));
            s.AddConstructibleService<IMfaWeChatCodeSender, ConstructibleMfaWeChatCodeSender>();
        });
        var userId = NewUserId();

        var ex = await Assert.ThrowsAsync<MfaMockForbiddenException>(
            () => host.Mfa.EnrollAsync(userId, "wechat_code", new MfaEnrollContext(), ct: ct));
        Assert.Contains("IMfaWeChatCodeSender 未装配或构造失败", ex.Message);
        Assert.IsType<DomainGuardException>(ex.InnerException);
        Assert.Contains("Unable to resolve service", ex.InnerException!.InnerException!.Message);

        // 孤儿挑战行已清理（发码失败不阻塞重发）
        Assert.Empty(await host.Challenges.GetActiveByUserMethodAsync(userId, "wechat_code", ct));

        // 依赖就位后可立即重试成功（未被孤儿挑战 TTL 阻塞）
        ready = true;
        var enroll = await host.Mfa.EnrollAsync(userId, "wechat_code", new MfaEnrollContext(), ct: ct);
        var code = probe.Messages[^1].Code;
        Assert.NotEmpty(await host.Mfa.ConfirmEnrollAsync(userId, "wechat_code", enroll.EnrollToken, code, ct: ct));
    }

    // ── 7c. 待激活绑定 EnrollExpireAt 过期 → ConfirmEnroll 拒绝（生产路径 UTC 往返下 TTL 判定） ──

    [Fact]
    public async Task WechatCode_ConfirmEnroll_PendingExpired_Rejects()
    {
        using var host = MfaTestHost.Create(EnabledOptions());
        var ct = TestContext.Current.CancellationToken;
        var userId = NewUserId();
        const string code = "123456";
        const string enrollToken = "expired-enroll-token";

        await host.Secrets.CreateAsync(new MfaSecretEntity
        {
            UserId = userId,
            Method = "wechat_code",
            IsConfirmed = false,
            EnrollTokenHash = Sha256Hex(enrollToken),
            EnrollExpireAt = DateTime.UtcNow.AddSeconds(-1),
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, ct: ct);
        await host.Challenges.CreateAsync(new MfaChallengeEntity
        {
            UserId = userId,
            Method = "wechat_code",
            CodeHash = Sha256Hex(code),
            ExpireAt = DateTime.UtcNow.AddMinutes(5),
            CreateTime = DateTime.UtcNow,
        }, ct: ct);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.Mfa.ConfirmEnrollAsync(userId, "wechat_code", enrollToken, code, ct: ct));
        Assert.Contains("MFA 绑定确认失败", ex.Message);
        Assert.False(await host.Mfa.IsMfaEnabledAsync(userId, ct));
    }

    // ── 8. sender 抛 MfaWeChatNotBoundException → 原样传播 + 孤儿清理 ──

    [Fact]
    public async Task WechatCode_SenderThrowsNotBound_Propagates_AndCleansOrphanChallenge()
    {
        var ct = TestContext.Current.CancellationToken;
        var sender = new RecordingMfaWeChatCodeSender();
        using var host = MfaTestHost.CreateWithWeChatCodeSender(sender, EnabledOptions());
        var (userId, _) = await EnableWeChatCodeAsync(host);

        sender.Failure = new MfaWeChatNotBoundException("用户未绑定公众号");
        var ex = await Assert.ThrowsAsync<MfaWeChatNotBoundException>(
            () => host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct));
        Assert.Contains("用户未绑定公众号", ex.Message);
        Assert.Empty(await host.Challenges.GetActiveByUserMethodAsync(userId, "wechat_code", ct));

        // 可立即重试
        sender.Failure = null;
        var challenge = await host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct);
        Assert.True(long.TryParse(challenge.ChallengeId, out _));
        Assert.Equal(2, sender.SendCount);
    }

    // ── 9. sender 抛 UpstreamServiceException → 原样传播 + 孤儿清理 ──

    [Fact]
    public async Task WechatCode_SenderThrowsUpstream_Propagates_AndCleansOrphanChallenge()
    {
        var ct = TestContext.Current.CancellationToken;
        var sender = new RecordingMfaWeChatCodeSender();
        using var host = MfaTestHost.CreateWithWeChatCodeSender(sender, EnabledOptions());
        var (userId, _) = await EnableWeChatCodeAsync(host);

        sender.Failure = new UpstreamServiceException("wechat:template", "上游故障", upstreamStatusCode: 40003);
        var ex = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct));
        Assert.Equal("wechat:template", ex.UpstreamName);
        Assert.Empty(await host.Challenges.GetActiveByUserMethodAsync(userId, "wechat_code", ct));

        sender.Failure = null;
        var challenge = await host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct);
        Assert.True(long.TryParse(challenge.ChallengeId, out _));
    }

    // ── 10. 门控默认关闭（隐藏 + 拒绝直调 + Disable 允许） ──

    [Fact]
    public async Task WechatCode_GateDisabled_Default_HidesMethod_AndRejectsDirectCalls()
    {
        using var host = MfaTestHost.Create();   // 默认 new MfaOptions()：WeChatCode.Enabled=false
        var ct = TestContext.Current.CancellationToken;
        var userId = NewUserId();

        var methods = await host.Mfa.GetEnabledMethodsAsync(userId, ct);
        Assert.Equal(new[] { "totp", "sms" }, methods.Select(m => m.Method).ToArray());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.Mfa.EnrollAsync(userId, "wechat_code", new MfaEnrollContext(), ct: ct));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.Mfa.ConfirmEnrollAsync(userId, "wechat_code", "token", "123456", ct: ct));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.Mfa.VerifyChallengeAsync(userId, "wechat_code", "1", "123456", ct: ct));
        Assert.Contains("未启用", ex.Message);
        Assert.Equal(0, host.WeChatCodeSender.SendCount);

        // Verify 拒绝不消耗验证频控窗口（key 未创建 → 剩余额度仍为满）
        var rateLimit = host.GetRequiredService<IRateLimitCheck>();
        Assert.Equal(5, rateLimit.GetRemaining($"mfa:verify:user:{userId}:wechat_code", 5, TimeSpan.FromMinutes(5)));

        // DisableAsync 允许（门控例外——降低安全面）；IsMfaEnabledAsync 口径不变
        await host.Mfa.DisableAsync(userId, "wechat_code", ct);
        Assert.False(await host.Mfa.IsMfaEnabledAsync(userId, ct));
    }

    // ── 11. 门控开启：3 项列表 + DisplayName；totp/sms 不受影响 ──

    [Fact]
    public async Task WechatCode_GateEnabled_ListedWithDisplayName_AndTotpSmsUnaffected()
    {
        using var host = MfaTestHost.Create(EnabledOptions());
        var ct = TestContext.Current.CancellationToken;
        var userId = NewUserId();

        var methods = await host.Mfa.GetEnabledMethodsAsync(userId, ct);
        Assert.Equal(new[] { "totp", "sms", "wechat_code" }, methods.Select(m => m.Method).ToArray());
        var wechat = methods.Single(m => m.Method == "wechat_code");
        Assert.False(wechat.IsEnabled);
        Assert.Equal("微信口令", wechat.DisplayName);
        Assert.Equal("TOTP 验证器", methods.Single(m => m.Method == "totp").DisplayName);
        Assert.Equal("短信验证码", methods.Single(m => m.Method == "sms").DisplayName);
        Assert.False(await host.Mfa.IsMfaEnabledAsync(userId, ct));
    }

    // ── 12. 绑定后关闭门控：不可用但可解绑 ──

    [Fact]
    public async Task WechatCode_DisabledAfterEnroll_CannotVerify_ButCanDisable()
    {
        var options = EnabledOptions();
        using var host = MfaTestHost.Create(options);
        var ct = TestContext.Current.CancellationToken;
        var (userId, _) = await EnableWeChatCodeAsync(host);

        // 同宿主切换选项实例（IOptions 包装同一实例）——模拟通道事后关闭
        options.WeChatCode.Enabled = false;

        var methods = await host.Mfa.GetEnabledMethodsAsync(userId, ct);
        Assert.DoesNotContain(methods, m => m.Method == "wechat_code");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.Mfa.VerifyChallengeAsync(userId, "wechat_code", "1", "123456", ct: ct));

        // DisableAsync 仍允许（关闭后解绑例外）
        await host.Mfa.DisableAsync(userId, "wechat_code", ct);
        Assert.Empty(await host.Secrets.GetByUserAsync(userId, ct));
        Assert.Empty(await host.Challenges.GetActiveByUserMethodAsync(userId, "wechat_code", ct));
    }

    // ── 13. 错码 false + 验证频控共享（per-user×method，sms 互不影响） ──

    [Fact]
    public async Task WechatCode_WrongCode_ReturnsFalse_AndSharesVerifyRateLimit()
    {
        using var host = MfaTestHost.Create(EnabledOptions());
        var ct = TestContext.Current.CancellationToken;
        var (userId, _) = await EnableWeChatCodeAsync(host);
        var challenge = await host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct);
        var code = host.WeChatCodeSender.Messages[^1].Code;

        // 5 次错码 → 统一 false
        for (var i = 0; i < 5; i++)
            Assert.False(await host.Mfa.VerifyChallengeAsync(userId, "wechat_code", challenge.ChallengeId, WrongCode(code), ct: ct));

        // 第 6 次 → 验证频控拒绝（RateLimitedException）
        var ex = await Assert.ThrowsAsync<RateLimitedException>(
            () => host.Mfa.VerifyChallengeAsync(userId, "wechat_code", challenge.ChallengeId, code, ct: ct));
        Assert.Contains("MFA 验证尝试过于频繁", ex.Message);
        Assert.Contains("秒后重试", ex.Message);
        Assert.InRange(ex.RetryAfterSeconds, 1, 300);
        Assert.Equal($"mfa:verify:user:{userId}:wechat_code", ex.Scope);

        // sms 验证频控互不影响（独立 key——未消耗：剩余额度仍为满）
        var rateLimit = host.GetRequiredService<IRateLimitCheck>();
        Assert.Equal(5, rateLimit.GetRemaining($"mfa:verify:user:{userId}:sms", 5, TimeSpan.FromMinutes(5)));
        Assert.False(await host.Mfa.VerifyChallengeAsync(userId, "sms", "123", "000000", ct: ct));
        Assert.Equal(4, rateLimit.GetRemaining($"mfa:verify:user:{userId}:sms", 5, TimeSpan.FromMinutes(5)));
    }

    // ── 14. 并发验证同一挑战 → 恰一成功（文件模式 SQLite + 独立实例） ──

    [Fact]
    public async Task WechatCode_ConcurrentVerify_SameChallenge_ExactlyOneSucceeds()
    {
        var options = EnabledOptions();
        using var host = MfaTestHost.CreateFile(out _, options);
        var ct = TestContext.Current.CancellationToken;
        var (userId, _) = await EnableWeChatCodeAsync(host);

        var challenge = await host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct);
        var code = host.WeChatCodeSender.Messages[^1].Code;

        var mfa1 = MfaTestHost.BuildIsolatedMfaService(host.Fsql, options);
        var mfa2 = MfaTestHost.BuildIsolatedMfaService(host.Fsql, options);

        var results = await Task.WhenAll(
            mfa1.VerifyChallengeAsync(userId, "wechat_code", challenge.ChallengeId, code, CancellationToken.None),
            mfa2.VerifyChallengeAsync(userId, "wechat_code", challenge.ChallengeId, code, CancellationToken.None));

        Assert.Equal(1, results.Count(r => r));
    }

    // ── 15. 过期 / 他人 / 跨方法挑战 → false ──

    [Fact]
    public async Task WechatCode_ExpiredOrForeignChallenge_VerifyReturnsFalse()
    {
        using var host = MfaTestHost.Create(EnabledOptions());
        var ct = TestContext.Current.CancellationToken;
        var (userId, _) = await EnableWeChatCodeAsync(host);
        const string code = "654321";

        // 过期挑战
        var expired = await host.Challenges.CreateAsync(new MfaChallengeEntity
        {
            UserId = userId,
            Method = "wechat_code",
            CodeHash = Sha256Hex(code),
            ExpireAt = DateTime.UtcNow.AddHours(-24),
            CreateTime = DateTime.UtcNow,
        }, ct: ct);
        Assert.False(await host.Mfa.VerifyChallengeAsync(userId, "wechat_code", expired.Id.ToString(), code, ct: ct));

        // 他人挑战
        var foreign = await host.Challenges.CreateAsync(new MfaChallengeEntity
        {
            UserId = NewUserId(),
            Method = "wechat_code",
            CodeHash = Sha256Hex(code),
            ExpireAt = DateTime.UtcNow.AddMinutes(5),
            CreateTime = DateTime.UtcNow,
        }, ct: ct);
        Assert.False(await host.Mfa.VerifyChallengeAsync(userId, "wechat_code", foreign.Id.ToString(), code, ct: ct));

        // 跨方法挑战（sms 票据用 wechat_code 验证）
        var smsChallenge = await host.Challenges.CreateAsync(new MfaChallengeEntity
        {
            UserId = userId,
            Method = "sms",
            CodeHash = Sha256Hex(code),
            ExpireAt = DateTime.UtcNow.AddMinutes(5),
            CreateTime = DateTime.UtcNow,
        }, ct: ct);
        Assert.False(await host.Mfa.VerifyChallengeAsync(userId, "wechat_code", smsChallenge.Id.ToString(), code, ct: ct));
    }

    // ── 16. 无 SMS 渠道时 wechat_code 独立可用；sms 仍 503 ──

    [Fact]
    public async Task WechatCode_SmsChannelAbsent_WechatCodeWorksIndependently()
    {
        using var host = MfaTestHost.Create(EnabledOptions(), s => s.RemoveAll<IMfaSmsSender>());
        var ct = TestContext.Current.CancellationToken;

        var (userId, _) = await EnableWeChatCodeAsync(host);
        var challenge = await host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct);
        var code = host.WeChatCodeSender.Messages[^1].Code;
        Assert.True(await host.Mfa.VerifyChallengeAsync(userId, "wechat_code", challenge.ChallengeId, code, ct: ct));

        // sms 请求仍按既有语义 503（MfaMockForbiddenException）
        var smsUser = NewUserId();
        await host.Secrets.CreateAsync(new MfaSecretEntity
        {
            UserId = smsUser,
            Method = "sms",
            Phone = "13900000011",
            IsConfirmed = true,
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, ct: ct);
        await Assert.ThrowsAsync<MfaMockForbiddenException>(
            () => host.Mfa.RequestChallengeAsync(smsUser, "sms", ct: ct));
    }

    // ── 17. Disable 级联（绑定 + 活动挑战 + 恢复码） ──

    [Fact]
    public async Task WechatCode_Disable_CascadesSecretChallengesAndRecoveryCodes()
    {
        using var host = MfaTestHost.Create(EnabledOptions());
        var ct = TestContext.Current.CancellationToken;
        var (userId, _) = await EnableWeChatCodeAsync(host);

        // 激活后发起活动挑战 + 恢复码已生成
        await host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct);
        Assert.NotEmpty(await host.Challenges.GetActiveByUserMethodAsync(userId, "wechat_code", ct));
        Assert.NotEmpty(await host.RecoveryCodes.GetByUserAsync(userId, ct));

        await host.Mfa.DisableAsync(userId, "wechat_code", ct);

        Assert.Empty(await host.Secrets.GetByUserAsync(userId, ct));
        Assert.Empty(await host.Challenges.GetActiveByUserMethodAsync(userId, "wechat_code", ct));
        Assert.Empty(await host.RecoveryCodes.GetByUserAsync(userId, ct));
    }

    // ── 18. MfaMockForbiddenException 构造（单参兼容 + 双参 inner） ──

    [Fact]
    public void WechatCode_MfaMockForbiddenException_CarriesInner()
    {
        var single = new MfaMockForbiddenException("msg");
        Assert.Equal("msg", single.Message);
        Assert.Null(single.InnerException);

        var inner = new InvalidOperationException("inner");
        var withInner = new MfaMockForbiddenException("msg", inner);
        Assert.Equal("msg", withInner.Message);
        Assert.Same(inner, withInner.InnerException);
    }

    // ── 19. 发送取消传播 + 孤儿清理（清理用 CancellationToken.None） ──

    [Fact]
    public async Task WechatCode_SenderCancellation_Propagates_AndCleansOrphanChallenge()
    {
        var sender = new CancellingMfaWeChatCodeSender();
        using var host = MfaTestHost.CreateWithWeChatCodeSender(sender, EnabledOptions());
        var ct = TestContext.Current.CancellationToken;
        var userId = NewUserId();
        var enroll = await host.Mfa.EnrollAsync(userId, "wechat_code", new MfaEnrollContext(), ct: ct);
        var enrollCode = sender.Messages[^1].Code;
        await host.Mfa.ConfirmEnrollAsync(userId, "wechat_code", enroll.EnrollToken, enrollCode, ct: ct);
        Assert.Single(sender.Messages);

        using var cts = new CancellationTokenSource();
        sender.CancelTarget = cts;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: cts.Token));

        // 清理用 CancellationToken.None 可靠执行 → 无孤儿挑战行阻塞重发
        Assert.Empty(await host.Challenges.GetActiveByUserMethodAsync(userId, "wechat_code", ct));

        // 可立即再次发起
        var challenge = await host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct);
        Assert.True(long.TryParse(challenge.ChallengeId, out _));
        Assert.Equal(2, sender.SendCount);
    }

    // ── 20. 验证频控 key 用规范方法名（大小写变体共享同一窗口） ──

    [Fact]
    public async Task WechatCode_VerifyRateLimit_CaseVariantMethodSharesWindow()
    {
        using var host = MfaTestHost.Create(EnabledOptions());
        var ct = TestContext.Current.CancellationToken;
        var (userId, _) = await EnableWeChatCodeAsync(host);
        var challenge = await host.Mfa.RequestChallengeAsync(userId, "wechat_code", ct: ct);
        var code = host.WeChatCodeSender.Messages[^1].Code;

        for (var i = 0; i < 5; i++)
            Assert.False(await host.Mfa.VerifyChallengeAsync(userId, "wechat_code", challenge.ChallengeId, WrongCode(code), ct: ct));

        // 大小写变体经 GetMethod OrdinalIgnoreCase 命中同一方法 → 频控 key 用 m.Method，共享同一窗口
        var ex = await Assert.ThrowsAsync<RateLimitedException>(
            () => host.Mfa.VerifyChallengeAsync(userId, "WeChat_Code", challenge.ChallengeId, code, ct: ct));
        Assert.Contains("MFA 验证尝试过于频繁", ex.Message);
        Assert.Equal($"mfa:verify:user:{userId}:wechat_code", ex.Scope);
    }

    // ── 21. NormalizeUtc：Utc 原样 / Local 转 UTC / Unspecified 视为 UTC（对齐框架 UtcKindNormalizer） ──

    [Theory]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    public void WechatCode_NormalizeUtc_AllKindsNormalizeToSameInstant(DateTimeKind kind)
    {
        var utcPivot = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
        var input = kind switch
        {
            DateTimeKind.Utc => utcPivot,
            DateTimeKind.Local => utcPivot.ToLocalTime(),
            _ => DateTime.SpecifyKind(utcPivot, DateTimeKind.Unspecified),
        };

        var normalized = MfaUtcNormalizer.NormalizeToUtc(input);

        Assert.Equal(DateTimeKind.Utc, normalized.Kind);
        Assert.Equal(utcPivot, normalized);
    }

    // ── 22. MfaWeChatCodeMessage.ToString 遮蔽口令（防日志/诊断泄露明文） ──

    [Fact]
    public void MfaWeChatCodeMessage_ToString_MasksCode()
    {
        var message = new MfaWeChatCodeMessage("u1", "123456", 5);

        var text = message.ToString();

        Assert.DoesNotContain("123456", text);
        Assert.Contains("***", text);
        Assert.Contains("u1", text);
    }
}

/// <summary>构造型 sender 的探针（单例 DI 依赖——捕获发送消息）。</summary>
internal sealed class SenderProbe
{
    public List<MfaWeChatCodeMessage> Messages { get; } = new();
}

/// <summary>
/// 生产装配形态 sender（AddConstructibleService&lt;IMfaWeChatCodeSender, 实现&gt;）——
/// 继承 <see cref="DomainServiceBase"/>，经基类 User 在域帧内 <c>User.Use&lt;DataService&gt;()</c>（证明 DMP 生产形态协同有效）。
/// </summary>
internal sealed class ConstructibleMfaWeChatCodeSender : DomainServiceBase, IMfaWeChatCodeSender
{
    private readonly SenderProbe _probe;

    public ConstructibleMfaWeChatCodeSender(IDomainUser user, SenderProbe probe)
        : base(user)
    {
        _probe = probe;
    }

    public Task SendAsync(MfaWeChatCodeMessage message, CancellationToken ct = default)
    {
        // 证明域帧内 User.Use<DataService>() 协同可用（DMP sender 内 User.Use<IExternalIdentityService>() 同型）
        _ = User.Use<MfaChallengeEntityDataService>();
        _probe.Messages.Add(message);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 可切换取消的微信口令 sender——<see cref="CancelTarget"/> 非 null 时取消该 CTS 并抛
/// <see cref="OperationCanceledException"/>（验证清理用 CancellationToken.None 可靠执行）。
/// </summary>
internal sealed class CancellingMfaWeChatCodeSender : IMfaWeChatCodeSender
{
    private readonly List<MfaWeChatCodeMessage> _messages = new();

    public CancellationTokenSource? CancelTarget { get; set; }

    public IReadOnlyList<MfaWeChatCodeMessage> Messages => _messages;

    public int SendCount => _messages.Count;

    public Task SendAsync(MfaWeChatCodeMessage message, CancellationToken ct = default)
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
