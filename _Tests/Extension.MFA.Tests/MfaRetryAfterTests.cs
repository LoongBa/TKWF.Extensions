using System;
using TKWF.Ext.MFA;
using Xunit;

namespace TKWF.Ext.MFA.Tests;

/// <summary>
/// MFA 频控剩余秒换算（<see cref="MfaRetryAfter"/>）回归：Ceiling 向上取整、下限 1、int 上界裁剪
/// （对齐框架 <c>PartitionedRateLimiterExtensions</c> 惯例）。
/// </summary>
public class MfaRetryAfterTests
{
    [Fact]
    public void ToSeconds_UsesCeiling_AndClampsToValidRange()
    {
        Assert.Equal(5, MfaRetryAfter.ToSeconds(TimeSpan.FromSeconds(4.1)));
        Assert.Equal(300, MfaRetryAfter.ToSeconds(TimeSpan.FromSeconds(299.01)));
        Assert.Equal(1, MfaRetryAfter.ToSeconds(TimeSpan.FromSeconds(0.01)));
        Assert.Equal(1, MfaRetryAfter.ToSeconds(TimeSpan.Zero));
        Assert.Equal(1, MfaRetryAfter.ToSeconds(TimeSpan.FromSeconds(-3)));
        Assert.Equal(int.MaxValue, MfaRetryAfter.ToSeconds(TimeSpan.MaxValue));
    }
}
