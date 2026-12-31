using System;
using System.Linq.Expressions;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 活跃冻结谓词表达式工厂（v0.31.0 谓词单源——FreezeService 与无帧只读端口 <see cref="IAccountStatusReadPort"/> 共用）。
/// <para>核心活跃判据：<c>ReleasedAt == null &amp;&amp; (FreezeEnd == null || FreezeEnd &gt; now)</c>（实体注释固化的唯一真值）。
/// 所有查询表达式经 <see cref="Core"/> 组合构建，禁止调用方手写第二份谓词。</para>
/// </summary>
internal static class AccountFreezePredicates
{
    /// <summary>核心活跃片段（不含 UId/Scope/Reason 限制）。</summary>
    internal static Expression<Func<AuthAccountFreezeEntity, bool>> Core(DateTime now)
        => f => f.ReleasedAt == null && (f.FreezeEnd == null || f.FreezeEnd > now);

    /// <summary>某账号的活跃冻结（任一原因/scope）。</summary>
    internal static Expression<Func<AuthAccountFreezeEntity, bool>> ForUid(string uid, DateTime now)
        => And(f => f.UId == uid, Core(now));

    /// <summary>某账号某 scope 的活跃冻结。</summary>
    internal static Expression<Func<AuthAccountFreezeEntity, bool>> ForUidScope(string uid, int scope, DateTime now)
        => And(f => f.UId == uid && f.Scope == scope, Core(now));

    /// <summary>某账号某原因的活跃冻结（不限 scope）。</summary>
    internal static Expression<Func<AuthAccountFreezeEntity, bool>> ForUidReason(string uid, string reason, DateTime now)
        => And(f => f.UId == uid && f.Reason == reason, Core(now));

    /// <summary>某账号某原因某 scope 的活跃冻结（冻结幂等查重）。</summary>
    internal static Expression<Func<AuthAccountFreezeEntity, bool>> ForUidReasonScope(
        string uid, string reason, int scope, DateTime now)
        => And(f => f.UId == uid && f.Reason == reason && f.Scope == scope, Core(now));

    /// <summary>并发冻结幂等复核：活跃行或自己刚插入行（严格等价原实现：仍须 UId/Reason/Scope 命中且 ReleasedAt == null）。</summary>
    internal static Expression<Func<AuthAccountFreezeEntity, bool>> ForUidReasonScopeOrId(
        string uid, string reason, int scope, DateTime now, long id)
        => And(
            f => f.UId == uid && f.Reason == reason && f.Scope == scope && f.ReleasedAt == null,
            Or(Core(now), f => f.Id == id));

    private static Expression<Func<AuthAccountFreezeEntity, bool>> And(
        Expression<Func<AuthAccountFreezeEntity, bool>> left,
        Expression<Func<AuthAccountFreezeEntity, bool>> right)
    {
        var param = Expression.Parameter(typeof(AuthAccountFreezeEntity), "f");
        var body = Expression.AndAlso(
            new ParameterReplacer(left.Parameters[0], param).Visit(left.Body)!,
            new ParameterReplacer(right.Parameters[0], param).Visit(right.Body)!);
        return Expression.Lambda<Func<AuthAccountFreezeEntity, bool>>(body, param);
    }

    private static Expression<Func<AuthAccountFreezeEntity, bool>> Or(
        Expression<Func<AuthAccountFreezeEntity, bool>> left,
        Expression<Func<AuthAccountFreezeEntity, bool>> right)
    {
        var param = Expression.Parameter(typeof(AuthAccountFreezeEntity), "f");
        var body = Expression.OrElse(
            new ParameterReplacer(left.Parameters[0], param).Visit(left.Body)!,
            new ParameterReplacer(right.Parameters[0], param).Visit(right.Body)!);
        return Expression.Lambda<Func<AuthAccountFreezeEntity, bool>>(body, param);
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == from ? to : base.VisitParameter(node);
    }
}
