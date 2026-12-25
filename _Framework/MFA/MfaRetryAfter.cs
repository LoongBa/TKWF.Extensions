using System;

namespace TKWF.Ext.MFA;

/// <summary>
/// MFA 频控剩余等待秒数换算——单一权威（对齐主框架 <c>PartitionedRateLimiterExtensions</c> 的
/// <c>Ceiling + int 上界裁剪</c> 惯例）：向上取整避免客户端提前重试再吃 429；下限 1 保证
/// <c>Retry-After</c> 头有效（0 秒不写头）；上限裁剪防异常输入溢出退化为 1 秒误导。
/// </summary>
internal static class MfaRetryAfter
{
    public static int ToSeconds(TimeSpan retryAfter)
        => Math.Max(1, (int)Math.Min(Math.Ceiling(retryAfter.TotalSeconds), int.MaxValue));
}
