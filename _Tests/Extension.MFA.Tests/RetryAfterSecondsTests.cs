using System;
using TKWF.Ext.Shared;
using RetryAfterSeconds = TKWF.Ext.Shared.RetryAfterSeconds;
using Xunit;

namespace TKWF.Ext.MFA.Tests;

/// <summary>
/// 频控剩余秒换算（<see cref="RetryAfterSeconds"/>）回归：Ceiling 向上取整、下限 1、int 上界裁剪
/// （对齐框架 <c>PartitionedRateLimiterExtensions</c> 惯例；共享源码链接编译）。
/// </summary>
public class RetryAfterSecondsTests
{
    [Fact]
    public void From_UsesCeiling_AndClampsToValidRange()
    {
        Assert.Equal(5, RetryAfterSeconds.From(TimeSpan.FromSeconds(4.1)));
        Assert.Equal(300, RetryAfterSeconds.From(TimeSpan.FromSeconds(299.01)));
        Assert.Equal(1, RetryAfterSeconds.From(TimeSpan.FromSeconds(0.01)));
        Assert.Equal(1, RetryAfterSeconds.From(TimeSpan.Zero));
        Assert.Equal(1, RetryAfterSeconds.From(TimeSpan.FromSeconds(-3)));
        Assert.Equal(int.MaxValue, RetryAfterSeconds.From(TimeSpan.MaxValue));
    }
}
