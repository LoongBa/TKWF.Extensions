using System;
using System.Collections.Generic;
using System.Linq;

namespace TKWF.Ext.MFA;

/// <summary>
/// MFA 日期 UTC 归一（对齐主框架 <c>SqliteTypeHandlerRegistrar.UtcKindNormalizer</c> 契约）：
/// <list type="bullet">
/// <item><see cref="DateTimeKind.Utc"/> 原样返回；</item>
/// <item><see cref="DateTimeKind.Local"/> 转 UTC（保时刻）；</item>
/// <item><see cref="DateTimeKind.Unspecified"/> 视为 UTC（生产 PG / SQL Server 读回无偏移钟面即 UTC；
/// SQLite 经框架 G7 TypeHandler 与测试宿主 <c>DateTimeKind=Utc</c> 读回 Kind=Utc）。</item>
/// </list>
/// <para>供 <c>TotpMfaMethod</c> / <c>SmsMfaMethod</c> / <c>WechatCodeMfaMethod</c> 统一比较
/// <c>EnrollExpireAt</c> 与计算重发剩余秒，避免业务层按具体 Provider 猜测 Kind 语义。</para>
/// </summary>
internal static class MfaUtcNormalizer
{
    public static DateTime NormalizeToUtc(DateTime value)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };

    /// <summary>先逐项归一 UTC 再取最早时刻（避免混合 <see cref="DateTimeKind"/> 下按原始 Ticks 误选）。</summary>
    public static DateTime MinToUtc(IEnumerable<DateTime> values)
        => values.Min(NormalizeToUtc);
}
