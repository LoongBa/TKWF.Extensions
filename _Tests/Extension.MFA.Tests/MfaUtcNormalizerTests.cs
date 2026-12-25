using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using TKWF.Ext.MFA;
using Xunit;

namespace TKWF.Ext.MFA.Tests;

/// <summary>
/// MFA <c>EnrollExpireAt</c> UTC 归一同源回归（Totp / Sms，与 WechatCode 共用 <see cref="MfaUtcNormalizer"/>）：
/// 模拟 Provider 读回 <c>Unspecified</c>（值即 UTC 钟面）/ <c>Local</c> 时的过期判定，
/// 防止业务层直接以 ticks 比较 UTC now 导致 TTL fail-open / 误杀。
/// </summary>
public class MfaUtcNormalizerTests
{
    private static string Sha256Hex(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    [Theory]
    [InlineData("totp", DateTimeKind.Unspecified)]
    [InlineData("totp", DateTimeKind.Local)]
    [InlineData("sms", DateTimeKind.Unspecified)]
    [InlineData("sms", DateTimeKind.Local)]
    public async Task ConfirmEnroll_PendingExpireNonUtcKind_NormalizedToUtc_Rejects(string method, DateTimeKind kind)
    {
        using var host = MfaTestHost.Create();
        var ct = TestContext.Current.CancellationToken;
        var userId = Guid.NewGuid().ToString("N");
        const string token = "pending-enroll-token";
        var expiredUtc = DateTime.UtcNow.AddSeconds(-1);
        var stored = kind switch
        {
            DateTimeKind.Local => expiredUtc.ToLocalTime(),
            _ => DateTime.SpecifyKind(expiredUtc, DateTimeKind.Unspecified),
        };

        await host.Secrets.CreateAsync(new MfaSecretEntity
        {
            UserId = userId,
            Method = method,
            Phone = method == "sms" ? "13900000000" : null,
            IsConfirmed = false,
            EnrollTokenHash = Sha256Hex(token),
            EnrollExpireAt = stored,
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, ct: ct);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.Mfa.ConfirmEnrollAsync(userId, method, token, "123456", ct: ct));
        Assert.Contains("MFA 绑定确认失败", ex.Message);
        Assert.False(await host.Mfa.IsMfaEnabledAsync(userId, ct));
    }

    [Fact]
    public void MinToUtc_NormalizesEachValueBeforeComparing_MixedKinds()
    {
        var earliestUtc = new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc);
        var localSameInstant = earliestUtc.ToLocalTime();
        var laterUtc = earliestUtc.AddMinutes(5);
        var laterUnspecified = DateTime.SpecifyKind(earliestUtc.AddMinutes(2), DateTimeKind.Unspecified);

        var result = MfaUtcNormalizer.MinToUtc([localSameInstant, laterUtc, laterUnspecified]);

        Assert.Equal(DateTimeKind.Utc, result.Kind);
        Assert.Equal(earliestUtc, result);
    }
}
