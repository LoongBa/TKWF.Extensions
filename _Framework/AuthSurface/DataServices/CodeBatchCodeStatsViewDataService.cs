using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Query;
using TKWF.Ext.AuthSurface.DTOs;

namespace TKWF.Ext.AuthSurface;

/// <summary>码行聚合四桶（long——跨批次全量聚合防 int 溢出；v0.7.0 BD-008）。</summary>
internal sealed record CodeBatchCodeStatsTotals(long RedeemedCount, long ExpiredCount, long RevokedCount, long PendingCount);

/// <summary>
/// 只读数据服务：批次码统计读模型（VEntity 视图 <c>TKWFV_CodeBatchCodeStats</c>——v0.7.0 BD-008 聚合统计门面专用）。
/// <para>经 <c>IEntityReadOnlyDAC</c>（框架只读路径，数据访问红线合规）；ADR61 自动注册（零手动注册）。
/// 单条 SQL <c>AggregateGroupByAsync</c>（<see cref="RedemptionCodeEntityDataService.GetStatsByBatchIdsAsync"/> 同型）：
/// 视图按批次过滤谓词 WHERE 下推 + GROUP BY (CodeStatus, IsExpired 时间派生) → ≤8 组 → <see cref="CodeBatchStatsBucketizer"/>
/// 单源分桶为四桶（long）。<paramref name="now"/> 由调用方单次捕获传入（禁内联 DateTime.UtcNow——SQLite 时间格式坑，D-008）。</para>
/// </summary>
partial class CodeBatchCodeStatsViewDataService(IDomainUser user, IEntityReadOnlyDAC<CodeBatchCodeStatsView> dac)
        : DomainReadOnlyDataServiceBase<CodeBatchCodeStatsView, CodeBatchCodeStatsViewDto>(user, dac, hasSoftDelete: false)
{
    /// <summary>全量匹配批次的码行分桶统计（SQL GROUP BY 下推；空集返回全 0）。</summary>
    public async Task<CodeBatchCodeStatsTotals> GetAggregateStatsAsync(CodeBatchFilter? filter, DateTime now, CancellationToken ct = default)
    {
        var query = QueryForUser();
        var predicate = CodeBatchFilterAxes.BuildViewPredicate(filter);
        if (predicate is not null) query = query.Where(predicate);

        var rows = await query.AggregateGroupByAsync(
            e => new
            {
                e.CodeStatus,
                IsExpired = e.CodeStatus == 0 && e.ExpireAtUtc != null && e.ExpireAtUtc <= now,
            },
            g => g.Key.CodeStatus,           // 排序须选键标量成员（匿名整键不可翻译——帧内既有先例）
            descending: false,
            topN: null,
            g => new
            {
                g.Key.CodeStatus,
                g.Key.IsExpired,
                Count = g.Count(),
            },
            ct);

        long redeemed = 0, expired = 0, revoked = 0, pending = 0;
        foreach (var row in rows)
        {
            CodeBatchStatsBucketizer.Apply(row.CodeStatus, row.IsExpired, row.Count,
                ref redeemed, ref expired, ref revoked, ref pending);
        }
        return new CodeBatchCodeStatsTotals(redeemed, expired, revoked, pending);
    }
}
