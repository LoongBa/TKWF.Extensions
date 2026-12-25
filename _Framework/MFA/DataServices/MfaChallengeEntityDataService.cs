using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.MFA.DTOs;

namespace TKWF.Ext.MFA;

/// <summary>
/// MFA 挑战票据 DataService——<c>partial</c> 骨架（.g.cs 由 xCodeGen 生成承载 CRUD，不入库）。
/// <para>删除语义：<c>hasSoftDelete:false</c>——物理删除（Disable 级联清理未消费挑战）。</para>
/// <para>单次消费：<c>MarkConsumedAsync</c> 翻转 IsConsumed（防重放，Oracle C1——Disable 级联等非并发路径）；
/// <c>MarkConsumedIfActiveAsync</c> 原子条件消费（WHERE IsConsumed=false 守卫——并发验证恰一成功）——
/// <b>经 <see cref="IEntityDAC{TEntity}.UpdateWhereAsync{TColumns}"/>（ADR89，v4.10.52）</b>：单语句
/// 引擎级条件 UPDATE 原子消费（防重放语义不变）；IFreeSql 逃生口已移除（v4.10.52 迁移）。</para>
/// </summary>
partial class MfaChallengeEntityDataService(IDomainUser user, IEntityDAC<MfaChallengeEntity> dac)
    : DomainDataServiceBase<MfaChallengeEntity, MfaChallengeEntityDto>(user, dac, hasSoftDelete: false)
{
    // ── Service 委托路径的业务方法 ──

    /// <summary>按 Id 查挑战票据（challengeId = 主键；未消费 + 未过期——VerifyChallenge 入口）。</summary>
    public Task<MfaChallengeEntity?> GetActiveByIdAsync(long id, CancellationToken ct = default)
    {
        // 捕获 UTC 参数，避免内联 DateTime.UtcNow 被翻成 SQLite current_timestamp 与 ISO8601 TEXT 错配（D-008）。
        var nowUtc = DateTime.UtcNow;
        return EntityGetAsync(f => f.Id == id && !f.IsConsumed && f.ExpireAt > nowUtc, ct);
    }

    /// <summary>按用户 + 方法查最新活动挑战（重发拒绝判定 / Disable 级联清理）。</summary>
    public async Task<IReadOnlyList<MfaChallengeEntity>> GetActiveByUserMethodAsync(string userId, string method, CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        return await EntitySelectAsync(f => f.UserId == userId && f.Method == method && !f.IsConsumed && f.ExpireAt > nowUtc,
            0, MaxQuerySize, q => q.OrderByDescending(f => f.CreateTime), ct);
    }

    /// <summary>新增挑战票据（回写自增 Id——即 challengeId）。</summary>
    public Task<MfaChallengeEntity> CreateAsync(MfaChallengeEntity entity, CancellationToken ct = default)
        => EntityCreateAsync(entity, ct);

    /// <summary>单次消费：翻转 IsConsumed=true（成功验证后调用；原子性由 DB 更新保证——非并发路径保留）。</summary>
    public Task<MfaChallengeEntity> MarkConsumedAsync(long id, CancellationToken ct = default)
        => EntityUpdateAsync(new MfaChallengeEntity { Id = id, IsConsumed = true }, ct);

    /// <summary>
    /// 原子条件消费：WHERE IsConsumed=false 守卫（Oracle C1——并发验证恰一成功，防重放）。
    /// <para>返回 1 = 成功（本请求获得独占消费）；0 = 败（已被并发消费或已过期——调用方按失败处理）。</para>
    /// <para>经 <see cref="IEntityDAC{TEntity}.UpdateWhereAsync{TColumns}"/>（ADR89，v4.10.52）——
    /// 引擎级单语句条件 UPDATE 天然原子（行锁 + WHERE 重求值）；不再注入 IFreeSql（ADR89 择优路径替换逃生口）。</para>
    /// </summary>
    public async Task<int> MarkConsumedIfActiveAsync(long id, DateTime now, CancellationToken ct = default)
        => await EntityUpdateWhereAsync(
            x => x.Id == id && !x.IsConsumed && x.ExpireAt > now,
            x => new { IsConsumed = true },
            ct);

    /// <summary>查询批量上限（挑战低频，兜底）。</summary>
    private const int MaxQuerySize = 1000;
}
