using System;
using System.Threading.Tasks;
using TKWF.Ext.MFA;
using TKWF.Ext.Testing.Shared;
using Xunit;

namespace TKWF.Ext.MFA.Tests;

/// <summary>
/// D-008 生产路径 UTC 谓词回归锁（MFA）：同日已过期挑战（ExpireAt = UtcNow - 1min，日期前缀相同）
/// 必须被 <c>GetActiveByIdAsync</c> 与 <c>GetActiveByUserMethodAsync</c> 排除——
/// 内联 <c>DateTime.UtcNow</c> 翻成 SQLite <c>current_timestamp</c> 时同日恒判「未过期」（旧 -24h 用例抓不到）。
/// </summary>
public class ProductionPathUtcPredicateTests
{
    [Fact]
    public async Task GetActiveByIdAsync_ExcludesSameDayExpiredChallenge()
    {
        using var host = MfaTestHost.Create();
        var ct = TestContext.Current.CancellationToken;
        var now = DateTime.UtcNow;
        Assert.Equal(now.Date, now.AddMinutes(-1).Date);  // 同日前提：UTC 午夜窗口直接失败而非静默失效
        var expired = await host.Challenges.CreateAsync(new MfaChallengeEntity
        {
            UserId = "u-same-day-1",
            Method = "totp",
            CodeHash = null,
            ExpireAt = now.AddMinutes(-1),
            CreateTime = now.AddMinutes(-5),
        }, ct);

        Assert.Null(await host.Challenges.GetActiveByIdAsync(expired.Id, ct));
    }

    [Fact]
    public async Task GetActiveByUserMethodAsync_ExcludesSameDayExpiredChallenge()
    {
        using var host = MfaTestHost.Create();
        var ct = TestContext.Current.CancellationToken;
        var now = DateTime.UtcNow;
        Assert.Equal(now.Date, now.AddMinutes(-1).Date);  // 同日前提：UTC 午夜窗口直接失败而非静默失效
        const string userId = "u-same-day-2";
        await host.Challenges.CreateAsync(new MfaChallengeEntity
        {
            UserId = userId,
            Method = "totp",
            CodeHash = null,
            ExpireAt = now.AddMinutes(-1),
            CreateTime = now.AddMinutes(-5),
        }, ct);
        var active = await host.Challenges.CreateAsync(new MfaChallengeEntity
        {
            UserId = userId,
            Method = "totp",
            CodeHash = null,
            ExpireAt = now.AddMinutes(5),
            CreateTime = now.AddMinutes(-4),
        }, ct);

        var list = await host.Challenges.GetActiveByUserMethodAsync(userId, "totp", ct);
        var item = Assert.Single(list);
        Assert.Equal(active.Id, item.Id);
    }
}
