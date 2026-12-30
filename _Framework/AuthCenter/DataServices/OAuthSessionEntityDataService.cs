using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.AuthCenter;
using TKWF.Ext.AuthCenter.DTOs;

namespace TKWF.Ext.AuthCenter;

/// <summary>数据服务：OAuth &#x4F1A;&#x8BDD;&#x5B9E;&#x4F53;&#xFF08;&#x8868; &lt;c&gt;TKWF_OAuthSession&lt;/c&gt;&#xFF0C;v0.28.0 &#xA7;3.1&#xFF09;&#x2014;&#x2014;&#x6807;&#x51C6;&#x534F;&#x8BAE;&#x9762;&#x4F1A;&#x8BDD;&#x72B6;&#x6001;&#xFF08;&#x7A7A;&#x95F2; TTL &#x6ED1;&#x52A8;&#x8FC7;&#x671F;&#xFF09;&#x3002;      &lt;para&gt;SG1 &#x5316;&#xFF1A;&#x58F0;&#x660E;&#x5F0F;&#x5B9E;&#x4F53;&#x2014;&#x2014;&lt;c&gt;partial&lt;/c&gt; &#x2B; &lt;c&gt;[DomainGenerateCode]&lt;/c&gt;&#xFF08;&#x4E0D;&#x6307;&#x5B9A; UserType&#x2014;&#x2014;ADR42 D4&#xFF0C;&#x4F9B;&#x4EFB;&#x610F;&#x88C5;&#x914D;&#x5B9E;&#x4F8B;&#xFF09;&#x3002;&lt;/para&gt;      &lt;para&gt;&#x7A7A;&#x95F2;&#x5224;&#x5B9A;&#x5355;&#x6E90; = &lt;c&gt;ExpiresAt&lt;/c&gt;&#xFF08;&#x6ED1;&#x52A8;&#x8FC7;&#x671F;&#x70B9;&#x5217;&#xFF09;&#xFF1A;&#x5199;&#x5165;&#x65F6; &lt;c&gt;now &#x2B; SessionIdleTimeoutMinutes&lt;/c&gt;&#xFF0C;      &#x89E6;&#x8FBE;&#x65F6;&#x6309; &lt;c&gt;LastSeenUtc &#x2B; timeout&lt;/c&gt; &#x987A;&#x5EF6;&#xFF08;&#x4E0D;&#x590D;&#x6D3B;&#x5DF2;&#x8FC7;&#x671F;&#x4F1A;&#x8BDD;&#xFF09;&#xFF1B;&#x8FC7;&#x671F;&#x6E05;&#x7406; Job &#x6309; &lt;c&gt;ExpiresAt &amp;lt;= now&lt;/c&gt; &#x5206;&#x6279;&#x7269;&#x7406;&#x5220;&#x9664;&#x3002;      &lt;c&gt;LastSeenUtc&lt;/c&gt; &#x4E3A;&#x5BA1;&#x8BA1;/&#x89C2;&#x6D4B;&#x5B57;&#x6BB5;&#x3002;&lt;/para&gt;      &lt;para&gt;Amr &#x4E3A; JSON &#x5B57;&#x7B26;&#x4E32;&#x6570;&#x7EC4;&#x7684;&#x65E0;&#x754C;&#x5185;&#x5BB9;&#x5217;&#xFF08;&lt;c&gt;[MaxLength]&lt;/c&gt; &#x957F;&#x5EA6; -1&#xFF0C;&#x53EF;&#x7A7A;&#xFF09;&#xFF1B;&#x65F6;&#x95F4;&#x5217;&#x5168;&#x90E8; UTC &#x5B58;&#x50A8;&#x3002;&lt;/para&gt;</summary>
// 提示：标准 CRUD 逻辑和构造函数已由 OAuthSessionEntityDataService.g.cs 承载。
// 这里的分部类仅用于编写特定的业务查询方法。
//
// 【V4.9.40 架构说明】
// - DataService 为 sealed 分部类，.g.cs 承载所有 CRUD 和搜索能力
// - 自定义业务逻辑 → 在 `Services/` 下创建 Service 类，标注 `[GenerateController]`
// - 数据过滤干预 → 实现 IGlobalQueryFilter（初始化器基类 DomainHostInitializerBase 已实现，override Apply<T> 即可）
// - 不要手动创建 Controller 类（V3.7 起由 SG 自动生成）
 partial class OAuthSessionEntityDataService(IDomainUser user, IEntityDAC<OAuthSessionEntity> dac)
        : DomainDataServiceBase<OAuthSessionEntity, OAuthSessionEntityDto>(user, dac, hasSoftDelete:false) 
{
     // 场景：业务驱动的删除（自动按 HasSoftDelete 分派：有软删→软删，无软删→物理删）
     public async Task<bool> AdminDeleteAsync(long id, CancellationToken ct)
     {
         // 公共 DeleteAsync 自动分派——不调用 [Obsolete] 的 InternalHardDeleteAsync（ADR15）
         return await DeleteAsync(id, ct);
     }

     // ── v0.28.0 标准协议面存储 SPI 业务方法（OAuthSessionStoreAdapter / OAuthSessionCleanupService 委托；手写分部仅业务查询/CAS，无完整 CRUD/构造器）──

     /// <summary>按 SessionId 查询（唯一索引 <c>TKWFIX_OAuthSession_SessionId</c>）。</summary>
     public async Task<OAuthSessionEntity?> GetBySessionIdAsync(string sessionId, CancellationToken ct = default)
         => await EntityGetAsync(r => r.SessionId == sessionId, ct);

     /// <summary>会话落库（SessionId 唯一索引兜底并发——冲突原样抛出，由适配器重读更新一次）。</summary>
     public async Task<OAuthSessionEntity> CreateAsync(OAuthSessionEntity entity, CancellationToken ct = default)
         => await EntityCreateAsync(entity, ct);

     /// <summary>按主键全字段更新（已存在会话的 SaveAsync 路径）。</summary>
     public async Task<OAuthSessionEntity> UpdateAsync(OAuthSessionEntity entity, CancellationToken ct = default)
         => await EntityUpdateAsync(entity, ct);

     /// <summary>触达顺延（ADR89 单语句条件更新，三列一次表达式完成）：仅未过期（<c>ExpiresAt &gt; lastSeenUtc</c>）会话顺延
     /// <c>LastSeenUtc</c> + <c>ExpiresAt</c> + <c>UpdateTime</c>；已过期会话受影响 0（<b>不复活</b>）。</summary>
     public async Task<int> TouchAsync(string sessionId, DateTime lastSeenUtc, DateTime expiresAtUtc, DateTime updateTimeUtc, CancellationToken ct = default)
         => await EntityUpdateWhereAsync(
             r => r.SessionId == sessionId && r.ExpiresAt > lastSeenUtc,
             r => new OAuthSessionEntity { LastSeenUtc = lastSeenUtc, ExpiresAt = expiresAtUtc, UpdateTime = updateTimeUtc },
             ct);

     /// <summary>按 SessionId 物理删除（先查主键再批量删）；返回是否删除。</summary>
     public async Task<bool> DeleteBySessionIdAsync(string sessionId, CancellationToken ct = default)
     {
         var row = await EntityGetAsync(r => r.SessionId == sessionId, ct);
         if (row is null) return false;
         return await EntityDeleteBatchAsync(new[] { row.Id }, ct) > 0;
     }

     /// <summary>按 subject 物理删除全部会话（全端登出 / 停用 / 撤销联动；先查后批量删）；返回删除行数。</summary>
     public async Task<int> DeleteBySubjectAsync(string subject, CancellationToken ct = default)
     {
         var rows = await EntitySelectAsync(r => r.Subject == subject, 0, int.MaxValue, null, ct);
         if (rows.Count == 0) return 0;
         return await EntityDeleteBatchAsync(rows.Select(r => r.Id), ct);
     }

     /// <summary>取过期会话主键批（<c>ExpiresAt &lt;= utcNow</c>，Id 升序，最多 <paramref name="limit"/> 条；供清理服务分批物理删）。</summary>
     public async Task<List<long>> GetExpiredIdsAsync(DateTime utcNow, int limit, CancellationToken ct = default)
     {
         var rows = await EntitySelectAsync(
             r => r.ExpiresAt <= utcNow,
             0, limit,
             q => q.OrderBy(r => r.Id), ct);
         return rows.Select(r => r.Id).ToList();
     }
}