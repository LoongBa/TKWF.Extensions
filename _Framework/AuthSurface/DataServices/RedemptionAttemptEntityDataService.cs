using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.AuthSurface.DTOs;

namespace TKWF.Ext.AuthSurface;

/// <summary>
/// 数据服务：兑换尝试日志实体（表 <c>TKWF_RedemptionAttempt</c>，v0.5.0）——只追加写入 / 审计查询 / 保留期批删。
/// <para>提示：标准 CRUD 逻辑和构造函数已由 RedemptionAttemptEntityDataService.g.cs 承载，本分部仅编写业务原子方法。</para>
/// </summary>
partial class RedemptionAttemptEntityDataService(IDomainUser user, IEntityDAC<RedemptionAttemptEntity> dac)
    : DomainDataServiceBase<RedemptionAttemptEntity, RedemptionAttemptEntityDto>(user, dac, hasSoftDelete: false)
{
    /// <summary>追加一条尝试日志。</summary>
    public Task AppendAsync(RedemptionAttemptEntity entity, CancellationToken ct = default)
        => EntityCreateAsync(entity, ct);

    /// <summary>审计分页查询（SQL 分页 + COUNT 下推；倒序 AttemptedAtUtc/Id）。</summary>
    public async Task<(List<RedemptionAttemptEntity> Rows, int Total)> GetPageAsync(
        RedemptionAttemptFilter? filter, int skip, int take, CancellationToken ct = default)
    {
        var f = filter ?? new RedemptionAttemptFilter();
        var parts = new List<Expression<Func<RedemptionAttemptEntity, bool>>>();
        if (!string.IsNullOrWhiteSpace(f.UserId)) parts.Add(e => e.UserId == f.UserId);
        if (f.CodeId is { } cid) parts.Add(e => e.CodeId == cid);
        if (!string.IsNullOrWhiteSpace(f.Result)) parts.Add(e => e.Result == f.Result);
        if (!string.IsNullOrWhiteSpace(f.CodeHashPrefix)) parts.Add(e => e.CodeHashPrefix == f.CodeHashPrefix);
        if (f.FromUtc is { } from) parts.Add(e => e.AttemptedAtUtc >= from);
        if (f.ToUtc is { } to) parts.Add(e => e.AttemptedAtUtc <= to);

        Expression<Func<RedemptionAttemptEntity, bool>>? predicate = parts.Count == 0 ? null : CombineAnd(parts);
        var total = (int)await CountAsync(predicate, ct);
        var rows = await EntitySelectAsync(
            predicate,
            skip: skip,
            limit: take,
            orderBy: q => q.OrderByDescending(e => e.AttemptedAtUtc).ThenByDescending(e => e.Id),
            ct: ct);
        return (rows, total);
    }

    /// <summary>保留期清理——按 AttemptedAtUtc 升序分批物理删除（每批独立事务；删除 cutoff 之前记录；返回删除总数）。</summary>
    public async Task<int> DeleteOlderThanAsync(
        DateTime cutoffUtc, int batchSize = 500, CancellationToken ct = default)
    {
        var deleted = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var rows = await EntitySelectAsync(
                e => e.AttemptedAtUtc < cutoffUtc,
                skip: 0,
                limit: batchSize,
                orderBy: q => q.OrderBy(e => e.AttemptedAtUtc).ThenBy(e => e.Id),
                ct: ct);
            if (rows.Count == 0) break;
            deleted += await EntityDeleteBatchAsync(rows.Select(r => r.Id).ToArray(), ct);
            if (rows.Count < batchSize) break;
        }
        return deleted;
    }

    private static Expression<Func<RedemptionAttemptEntity, bool>> CombineAnd(
        IReadOnlyList<Expression<Func<RedemptionAttemptEntity, bool>>> parts)
    {
        var target = Expression.Parameter(typeof(RedemptionAttemptEntity), "e");
        var visitor = new ParameterReplaceVisitor(target);
        var body = visitor.Visit(parts[0].Body);
        for (var i = 1; i < parts.Count; i++)
            body = Expression.AndAlso(body, visitor.Visit(parts[i].Body));
        return Expression.Lambda<Func<RedemptionAttemptEntity, bool>>(body, target);
    }

    private sealed class ParameterReplaceVisitor(ParameterExpression target) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => target;
    }
}
