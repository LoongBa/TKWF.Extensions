using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.AuthSurface.DTOs;

namespace TKWF.Ext.AuthSurface;

/// <summary>
/// 只读数据服务：我的应用读模型（跨扩展 VEntity）——经 <c>IEntityReadOnlyDAC</c>（框架只读路径，红线合规）。
/// <para>ADR61 自动注册；有效过滤（Status=Active 且 ValidUntil 未过）在此——表达式外捕获 UTC 参数传入
/// （避免内联 <c>DateTime.UtcNow</c> 被翻成 SQLite <c>current_timestamp</c> 与 ISO8601 '...Z' TEXT 比较错配，D-008）；
/// 视图保留全量（Oracle4 P2-4：LINQ 翻译为 SQL WHERE 子句，测试断言）。</para>
/// </summary>
partial class UserAppsViewDataService(IDomainUser user, IEntityReadOnlyDAC<UserAppsView> dac)
        : DomainReadOnlyDataServiceBase<UserAppsView, UserAppsViewDto>(user, dac, hasSoftDelete: false)
{
    /// <summary>取用户当前有效授权（Status=Active 且 ValidUntil 未过，且应用未软禁用——IsEnabled=false 排除；
/// NULL=目录未录入视同启用，按授权时间倒序）——仅本人。</summary>
    public async Task<List<UserAppsView>> GetActiveByUserIdAsync(string userId, CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        return await SelectAsync(v => v,
            predicate: v => v.UserId == userId && v.Status == 0
                && (v.ValidUntil == null || v.ValidUntil > nowUtc)
                && (v.IsEnabled == null || v.IsEnabled == true),   // 显式 NULL 展开——== null 翻译 IS NULL（与 ValidUntil==null 同型，先例背书）
            orderBy: q => q.OrderByDescending(v => v.CreateTime),
            limit: 200, ct: ct);
    }
}
