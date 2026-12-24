using System;
using System.Collections.Generic;

namespace TKWF.Ext.AuthSurface;

/// <summary>兑换尝试日志行（v0.5.0）——经 <c>IRedemptionAttemptLogService.GetAttemptsAsync</c> 返回（不含明文/完整哈希）。</summary>
/// <param name="Id">主键。</param>
/// <param name="UserId">尝试人平台内部 id（AuthAccount.UId）。</param>
/// <param name="CodeHashPrefix">输入码 SHA256 前 16 位小写 hex（审计关联）。</param>
/// <param name="CodeId">命中既有码行 Id（无效码 null）。</param>
/// <param name="Result">结果（<see cref="RedemptionAttemptResults"/> 常量）。</param>
/// <param name="AttemptedAtUtc">尝试时刻（UTC）。</param>
public sealed record RedemptionAttemptRowDto(
    long Id,
    string UserId,
    string CodeHashPrefix,
    long? CodeId,
    string Result,
    DateTime AttemptedAtUtc);

/// <summary>兑换尝试日志过滤（v0.5.0；所有条件可空=不过滤；时间范围闭区间 UTC）。</summary>
/// <param name="UserId">尝试人精确过滤。</param>
/// <param name="CodeId">码行 Id 精确过滤。</param>
/// <param name="Result">结果精确过滤（<see cref="RedemptionAttemptResults"/>）。</param>
/// <param name="CodeHashPrefix">码哈希前缀精确过滤（管理员贴码反查尝试史审计场景）。</param>
/// <param name="FromUtc">尝试时间下界（含）。</param>
/// <param name="ToUtc">尝试时间上界（含）。</param>
public sealed record RedemptionAttemptFilter(
    string? UserId = null,
    long? CodeId = null,
    string? Result = null,
    string? CodeHashPrefix = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null);

/// <summary>兑换尝试日志分页结果（v0.5.0）——Items + 总数（倒序 AttemptedAtUtc/Id）。</summary>
/// <param name="Items">当前页（pageSize 截断 ≤100）。</param>
/// <param name="Total">过滤后总数。</param>
public sealed record RedemptionAttemptPageDto(
    IReadOnlyList<RedemptionAttemptRowDto> Items,
    int Total);
