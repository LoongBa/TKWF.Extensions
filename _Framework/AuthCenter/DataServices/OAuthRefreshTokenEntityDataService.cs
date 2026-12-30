using System;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.AuthCenter;
using TKWF.Ext.AuthCenter.DTOs;

namespace TKWF.Ext.AuthCenter;

/// <summary>数据服务：OAuth &#x5237;&#x65B0;&#x4EE4;&#x724C;&#x5B9E;&#x4F53;&#xFF08;&#x8868; &lt;c&gt;TKWF_OAuthRefreshToken&lt;/c&gt;&#xFF0C;v0.28.0 &#xA7;3.1&#xFF09;&#x2014;&#x2014;&#x6807;&#x51C6;&#x534F;&#x8BAE;&#x9762; refresh &#x8BB0;&#x5F55;&#xFF08;&#x4EC5;&#x5B58; SHA-256 hex&#xFF0C;&lt;b&gt;&#x4E0D;&#x5B58;&#x660E;&#x6587;&lt;/b&gt;&#xFF09;&#x3002;      &lt;para&gt;SG1 &#x5316;&#xFF1A;&#x58F0;&#x660E;&#x5F0F;&#x5B9E;&#x4F53;&#x2014;&#x2014;&lt;c&gt;partial&lt;/c&gt; &#x2B; &lt;c&gt;[DomainGenerateCode]&lt;/c&gt;&#xFF08;&#x4E0D;&#x6307;&#x5B9A; UserType&#x2014;&#x2014;ADR42 D4&#xFF0C;&#x4F9B;&#x4EFB;&#x610F;&#x88C5;&#x914D;&#x5B9E;&#x4F8B;&#xFF09;&#x3002;&lt;/para&gt;      &lt;para&gt;&#x72EC;&#x7ACB;&#x4E8E;&#x79C1;&#x6709;&#x9762; &lt;see cref=&quot;AuthRefreshTokenEntity&quot;/&gt;&#xFF08;&#x4E0D;&#x590D;&#x7528;&#x3001;&#x4E0D;&#x7834;&#x574F;&#x65E7; &lt;c&gt;/refresh&lt;/c&gt;&#xFF09;&#xFF1A;record &#x8BED;&#x4E49;&#x2014;&#x2014;&#x540C;&#x65CF;      &lt;c&gt;FamilyId&lt;/c&gt; &#x8F6E;&#x6362;&#xFF08;CAS &#x6D88;&#x8D39;&#x65E7;&#x8BB0;&#x5F55; &#x2B; &#x5199;&#x65B0;&#x8BB0;&#x5F55;&#x540C; UoW&#xFF09;&#x3001;&lt;c&gt;FamilyExpiresAt&lt;/c&gt; &#x65CF;&#x7EDD;&#x5BF9;&#x4E0A;&#x9650;&#x3001;&#x590D;&#x7528;&#x68C0;&#x6D4B;&#x6574;&#x65CF;&#x540A;&#x9500;      &#xFF08;&lt;c&gt;RevokedReason&lt;/c&gt; &#x843D; &lt;c&gt;RefreshTokenRevokedReason&lt;/c&gt; &#x540D;&#x79F0;&#xFF0C;&#x5982; &lt;c&gt;ReuseDetected&lt;/c&gt;/&lt;c&gt;RevokedByClient&lt;/c&gt;/&lt;c&gt;SubjectDisabled&lt;/c&gt;/&lt;c&gt;SessionTerminated&lt;/c&gt;&#xFF09;&#x3002;&lt;/para&gt;      &lt;para&gt;&#x65F6;&#x95F4;&#x5217;&#x5168;&#x90E8; UTC &#x5B58;&#x50A8;&#xFF1B;&lt;c&gt;Subject&lt;/c&gt; &#x4E3A;&#x6807;&#x51C6;&#x9762; &lt;c&gt;sub = UId&lt;/c&gt;&#xFF08;&#x65E0;&#x524D;&#x7F00;&#xFF0C;&#x957F;&#x5EA6;&#x4E0A;&#x9650; 128&#xFF09;&#x3002;&lt;/para&gt;</summary>
// 提示：标准 CRUD 逻辑和构造函数已由 OAuthRefreshTokenEntityDataService.g.cs 承载。
// 这里的分部类仅用于编写特定的业务查询方法。
//
// 【V4.9.40 架构说明】
// - DataService 为 sealed 分部类，.g.cs 承载所有 CRUD 和搜索能力
// - 自定义业务逻辑 → 在 `Services/` 下创建 Service 类，标注 `[GenerateController]`
// - 数据过滤干预 → 实现 IGlobalQueryFilter（初始化器基类 DomainHostInitializerBase 已实现，override Apply<T> 即可）
// - 不要手动创建 Controller 类（V3.7 起由 SG 自动生成）
 partial class OAuthRefreshTokenEntityDataService(IDomainUser user, IEntityDAC<OAuthRefreshTokenEntity> dac)
        : DomainDataServiceBase<OAuthRefreshTokenEntity, OAuthRefreshTokenEntityDto>(user, dac, hasSoftDelete:false) 
{
     // 场景：业务驱动的删除（自动按 HasSoftDelete 分派：有软删→软删，无软删→物理删）
     public async Task<bool> AdminDeleteAsync(long id, CancellationToken ct)
     {
         // 公共 DeleteAsync 自动分派——不调用 [Obsolete] 的 InternalHardDeleteAsync（ADR15）
         return await DeleteAsync(id, ct);
     }

     // ── v0.28.0 标准协议面存储 SPI 业务方法（OAuthRefreshTokenStoreAdapter 委托；手写分部仅业务查询/CAS，无完整 CRUD/构造器）──

     /// <summary>按 TokenHash 查询（唯一索引 <c>TKWFIX_OAuthRefreshToken_TokenHash</c>）。</summary>
     public async Task<OAuthRefreshTokenEntity?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default)
         => await EntityGetAsync(r => r.TokenHash == tokenHash, ct);

     /// <summary>refresh 记录落库（签发 / 轮换 replacement；TokenHash 唯一索引兜底冲突）。</summary>
     public async Task<OAuthRefreshTokenEntity> CreateAsync(OAuthRefreshTokenEntity entity, CancellationToken ct = default)
         => await EntityCreateAsync(entity, ct);

     /// <summary>轮换 CAS 消费旧记录（ADR89 单语句条件更新，两列一次表达式完成）：
     /// <c>ConsumedAt == null &amp;&amp; RevokedAt == null &amp;&amp; ExpiresAt &gt; consumedNowUtc</c> → 置 <c>ConsumedAt</c> + <c>ReplacedByHash</c>；
     /// 返回受影响行数（1 = 本次轮换胜出；0 = 冲突，由适配器回读分类）。</summary>
     public async Task<int> TryConsumeForRotationAsync(string tokenHash, DateTime consumedNowUtc, string? replacedByHash, CancellationToken ct = default)
         => await EntityUpdateWhereAsync(
             r => r.TokenHash == tokenHash && r.ConsumedAt == null && r.RevokedAt == null && r.ExpiresAt > consumedNowUtc,
             r => new OAuthRefreshTokenEntity { ConsumedAt = consumedNowUtc, ReplacedByHash = replacedByHash },
             ct);

     /// <summary>整族吊销（幂等）：仅 <c>RevokedAt == null</c> 的行置 <c>RevokedAt</c> + <c>RevokedReason</c>（枚举名落库）。</summary>
     public async Task<int> RevokeFamilyAsync(string familyId, DateTime revokedAtUtc, string reasonName, CancellationToken ct = default)
         => await EntityUpdateWhereAsync(
             r => r.FamilyId == familyId && r.RevokedAt == null,
             r => new OAuthRefreshTokenEntity { RevokedAt = revokedAtUtc, RevokedReason = reasonName },
             ct);

     /// <summary>按 subject（<paramref name="clientId"/> 非空时限定该客户端）吊销全部未吊销行（幂等；枚举名落库）。
     /// <para>条件分流（clientId null → 不限定 ClientId）在代码侧分支，避免 SQL 生成 <c>@p IS NULL OR ...</c> 的翻译歧义。</para></summary>
     public async Task<int> RevokeBySubjectAsync(string subject, string? clientId, DateTime revokedAtUtc, string reasonName, CancellationToken ct = default)
     {
         if (clientId is null)
         {
             return await EntityUpdateWhereAsync(
                 r => r.Subject == subject && r.RevokedAt == null,
                 r => new OAuthRefreshTokenEntity { RevokedAt = revokedAtUtc, RevokedReason = reasonName },
                 ct);
         }

         return await EntityUpdateWhereAsync(
             r => r.Subject == subject && r.ClientId == clientId && r.RevokedAt == null,
             r => new OAuthRefreshTokenEntity { RevokedAt = revokedAtUtc, RevokedReason = reasonName },
             ct);
     }

     /// <summary>按会话标识吊销（幂等）：仅 <c>SessionId == sessionId &amp;&amp; RevokedAt == null</c> 的行置 <c>RevokedAt</c> +
     /// <c>RevokedReason</c>（枚举名落库）——供 <c>/end_session</c> 会话终止显式吊销（v0.29.0 2b §3.5）。</summary>
     public async Task<int> RevokeBySessionAsync(string sessionId, DateTime revokedAtUtc, string reasonName, CancellationToken ct = default)
         => await EntityUpdateWhereAsync(
             r => r.SessionId == sessionId && r.RevokedAt == null,
             r => new OAuthRefreshTokenEntity { RevokedAt = revokedAtUtc, RevokedReason = reasonName },
             ct);
}