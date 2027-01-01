using System;
using System.Collections.Generic;
using System.Linq.Expressions;

namespace TKWF.Ext.AuthSurface;

/// <summary>
/// 批次过滤条件轴清单与双目标表达式构造（v0.7.0 BD-007/BD-008 谓词单源）。
/// <para>条件清单（<see cref="RegisteredPropertyNames"/>）是 <see cref="CodeBatchFilter"/> 公共属性的显式注册表——
/// 反射穷尽测试锁定「CodeBatchFilter 每个公共属性均已注册」（新增过滤字段未接入即红）；两个构造器
/// （批次表 <see cref="CodeBatchEntity"/> / 码统计读模型 <see cref="CodeBatchCodeStatsView"/>）使用同一条件顺序与值语义，
/// 分别构造强类型表达式（IQueryable 单实体作用域类型系统必然）；summary 路径 7 轴等价测试锁定两边不漂移。</para>
/// </summary>
internal static class CodeBatchFilterAxes
{
    /// <summary>已注册的过滤轴（= CodeBatchFilter 全部公共属性名；新增字段必须同步注册并由两个构造器消费）。</summary>
    public static readonly IReadOnlyList<string> RegisteredPropertyNames =
    [
        nameof(CodeBatchFilter.Status),
        nameof(CodeBatchFilter.Channel),
        nameof(CodeBatchFilter.StartTime),
        nameof(CodeBatchFilter.EndTime),
        nameof(CodeBatchFilter.NameKeyword),
        nameof(CodeBatchFilter.Test),
        nameof(CodeBatchFilter.TargetAppId),
    ];

    /// <summary>批次表过滤谓词（Status/Channel/CreateTime/Name/Test/TargetAppId）——GetBatchesAsync 与 GetBatchSummaryAsync 共用。</summary>
    public static Expression<Func<CodeBatchEntity, bool>>? BuildBatchPredicate(CodeBatchFilter? filter)
    {
        var f = filter ?? new CodeBatchFilter();
        var parts = new List<Expression<Func<CodeBatchEntity, bool>>>();
        if (f.Status is { } st) parts.Add(e => e.Status == st);
        if (f.Channel is { } ch) parts.Add(e => e.Channel == ch);
        if (f.StartTime is { } s) parts.Add(e => e.CreateTime >= s);
        if (f.EndTime is { } en) parts.Add(e => e.CreateTime <= en);
        if (f.NameKeyword is { Length: > 0 } kw) parts.Add(e => e.Name.Contains(kw));
        if (f.Test is { } t) parts.Add(e => e.Test == t);
        if (f.TargetAppId is { } app) parts.Add(e => e.TargetAppId == app);
        return CombineAnd(parts);
    }

    /// <summary>码统计读模型过滤谓词（视图列镜像批次表过滤列，条件与 <see cref="BuildBatchPredicate"/> 同序同语义）。</summary>
    public static Expression<Func<CodeBatchCodeStatsView, bool>>? BuildViewPredicate(CodeBatchFilter? filter)
    {
        var f = filter ?? new CodeBatchFilter();
        var parts = new List<Expression<Func<CodeBatchCodeStatsView, bool>>>();
        if (f.Status is { } st) parts.Add(e => e.Status == st);
        if (f.Channel is { } ch) parts.Add(e => e.Channel == ch);
        if (f.StartTime is { } s) parts.Add(e => e.CreateTime >= s);
        if (f.EndTime is { } en) parts.Add(e => e.CreateTime <= en);
        if (f.NameKeyword is { Length: > 0 } kw) parts.Add(e => e.Name.Contains(kw));
        if (f.Test is { } t) parts.Add(e => e.Test == t);
        if (f.TargetAppId is { } app) parts.Add(e => e.TargetAppId == app);
        return CombineAnd(parts);
    }

    /// <summary>组合多个谓词（AND）——共享单一参数、AndAlso 拼接（避免 Expression.Invoke——FreeSql 表达式翻译兼容性）。</summary>
    private static Expression<Func<T, bool>>? CombineAnd<T>(IReadOnlyList<Expression<Func<T, bool>>> parts)
    {
        if (parts.Count == 0) return null;
        var target = Expression.Parameter(typeof(T), "e");
        var visitor = new ParameterReplaceVisitor(target);
        var body = visitor.Visit(parts[0].Body);
        for (var i = 1; i < parts.Count; i++)
            body = Expression.AndAlso(body, visitor.Visit(parts[i].Body));
        return Expression.Lambda<Func<T, bool>>(body, target);
    }

    private sealed class ParameterReplaceVisitor(ParameterExpression target) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => target;
    }
}
