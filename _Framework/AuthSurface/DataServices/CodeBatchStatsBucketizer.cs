namespace TKWF.Ext.AuthSurface;

/// <summary>
/// 批次码统计分桶单源（v0.7.0 BD-008）：既有逐批统计（<see cref="RedemptionCodeEntityDataService"/>）与
/// 全量聚合读模型（<see cref="CodeBatchCodeStatsViewDataService"/>）共用同一分类规则，防口径漂移。
/// <para>规则（与 <see cref="CodeBatchStatsDto"/> 文档一致）：CodeStatus==3 → revoked；CodeStatus==2 或（CodeStatus==0 且 IsExpired）
/// → expired；CodeStatus==1 → redeemed；其余（CodeStatus==0 且未过期）→ pending。</para>
/// </summary>
internal static class CodeBatchStatsBucketizer
{
    /// <summary>把一组分组计数（同状态/过期布尔）累计入四桶（long 累计防跨批次 int 溢出）。</summary>
    public static void Apply(long codeStatus, bool isExpired, long count,
        ref long redeemed, ref long expired, ref long revoked, ref long pending)
    {
        if (codeStatus == 3) revoked += count;
        else if (codeStatus == 2 || isExpired) expired += count;
        else if (codeStatus == 1) redeemed += count;
        else pending += count;
    }

    /// <summary>四桶（long）→ 单批 <see cref="CodeBatchStatsDto"/>（int，单批上限 5000 安全收窄）。</summary>
    public static CodeBatchStatsDto ToBatchStats(long redeemed, long expired, long revoked, long pending)
        => new((int)redeemed, (int)expired, (int)revoked, (int)pending);
}
