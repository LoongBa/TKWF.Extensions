using System;

namespace TKWF.Ext.Shared;

/// <summary>频控剩余等待秒换算（与框架 PartitionedRateLimiterExtensions.EnforceAsync 同源：Ceiling + 下限 1 + int 上界裁剪）。</summary>
internal static class RetryAfterSeconds
{
    public static int From(TimeSpan retryAfter)
        => Math.Max(1, (int)Math.Min(Math.Ceiling(retryAfter.TotalSeconds), int.MaxValue));
}
