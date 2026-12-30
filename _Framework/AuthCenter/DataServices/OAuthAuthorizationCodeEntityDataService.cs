using System;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.AuthCenter;
using TKWF.Ext.AuthCenter.DTOs;

namespace TKWF.Ext.AuthCenter;

/// <summary>数据服务：OAuth &#x6388;&#x6743;&#x7801;&#x5B9E;&#x4F53;&#xFF08;&#x8868; &lt;c&gt;TKWF_OAuthAuthorizationCode&lt;/c&gt;&#xFF0C;v0.28.0 &#xA7;3.1&#xFF09;&#x2014;&#x2014;&#x6807;&#x51C6;&#x534F;&#x8BAE;&#x9762;&#x6388;&#x6743;&#x7801;&#x8BB0;&#x5F55;&#xFF08;&#x4EC5;&#x5B58; SHA-256 hex&#xFF0C;&lt;b&gt;&#x4E0D;&#x5B58;&#x660E;&#x6587;&lt;/b&gt;&#xFF09;&#x3002;      &lt;para&gt;SG1 &#x5316;&#xFF1A;&#x58F0;&#x660E;&#x5F0F;&#x5B9E;&#x4F53;&#x2014;&#x2014;&lt;c&gt;partial&lt;/c&gt; &#x2B; &lt;c&gt;[DomainGenerateCode]&lt;/c&gt;&#xFF08;&#x4E0D;&#x6307;&#x5B9A; UserType&#x2014;&#x2014;ADR42 D4&#xFF0C;&#x4F9B;&#x4EFB;&#x610F;&#x88C5;&#x914D;&#x5B9E;&#x4F8B;&#xFF09;&#x3002;&lt;/para&gt;      &lt;para&gt;&#x4E00;&#x6B21;&#x6027;&#x6D88;&#x8D39;&#x8BED;&#x4E49;&#xFF1A;&lt;c&gt;ConsumedAt&lt;/c&gt; &#x4E3A;&#x7A7A; = &#x672A;&#x6D88;&#x8D39;&#xFF08;CAS &lt;c&gt;WHERE ConsumedAt IS NULL&lt;/c&gt; &#x539F;&#x5B50;&#x7F6E;&#x4F4D;&#xFF09;&#xFF1B;      &#x8FC7;&#x671F;&#x7801;&#x6C38;&#x4E0D;&#x6210;&#x529F;&#x6D88;&#x8D39;&#xFF08;&#x5148;&#x5224; &lt;c&gt;ExpiresAt&lt;/c&gt; &#x518D; CAS&#xFF0C;&#x8FC7;&#x671F;&#x4E0D;&#x70E7;&#x7801;&#xFF09;&#x3002;&lt;c&gt;Subject&lt;/c&gt; &#x4E3A;&#x6807;&#x51C6;&#x9762; &lt;c&gt;sub = UId&lt;/c&gt;&#xFF08;&#x65E0;&#x524D;&#x7F00;&#xFF0C;&#x957F;&#x5EA6;&#x4E0A;&#x9650; 128&#xFF09;&#x3002;&lt;/para&gt;      &lt;para&gt;Amr &#x4E3A; JSON &#x5B57;&#x7B26;&#x4E32;&#x6570;&#x7EC4;&#x7684;&#x65E0;&#x754C;&#x5185;&#x5BB9;&#x5217;&#xFF08;&lt;c&gt;[MaxLength]&lt;/c&gt; &#x957F;&#x5EA6; -1&#xFF0C;&#x53EF;&#x7A7A;&#xFF09;&#xFF1B;&#x65F6;&#x95F4;&#x5217;&#x5168;&#x90E8; UTC &#x5B58;&#x50A8;&#x3002;&lt;/para&gt;</summary>
// 提示：标准 CRUD 逻辑和构造函数已由 OAuthAuthorizationCodeEntityDataService.g.cs 承载。
// 这里的分部类仅用于编写特定的业务查询方法。
//
// 【V4.9.40 架构说明】
// - DataService 为 sealed 分部类，.g.cs 承载所有 CRUD 和搜索能力
// - 自定义业务逻辑 → 在 `Services/` 下创建 Service 类，标注 `[GenerateController]`
// - 数据过滤干预 → 实现 IGlobalQueryFilter（初始化器基类 DomainHostInitializerBase 已实现，override Apply<T> 即可）
// - 不要手动创建 Controller 类（V3.7 起由 SG 自动生成）
 partial class OAuthAuthorizationCodeEntityDataService(IDomainUser user, IEntityDAC<OAuthAuthorizationCodeEntity> dac)
        : DomainDataServiceBase<OAuthAuthorizationCodeEntity, OAuthAuthorizationCodeEntityDto>(user, dac, hasSoftDelete:false) 
{
     // 场景：业务驱动的删除（自动按 HasSoftDelete 分派：有软删→软删，无软删→物理删）
     public async Task<bool> AdminDeleteAsync(long id, CancellationToken ct)
     {
         // 公共 DeleteAsync 自动分派——不调用 [Obsolete] 的 InternalHardDeleteAsync（ADR15）
         return await DeleteAsync(id, ct);
     }

     // ── v0.28.0 标准协议面存储 SPI 业务方法（OAuthAuthorizationCodeStoreAdapter 委托；手写分部仅业务查询/CAS，无完整 CRUD/构造器）──

     /// <summary>按授权码哈希查询（纯读——不消费；唯一索引 <c>TKWFIX_OAuthAuthorizationCode_CodeHash</c>）。</summary>
     public async Task<OAuthAuthorizationCodeEntity?> GetByCodeHashAsync(string codeHash, CancellationToken ct = default)
         => await EntityGetAsync(r => r.CodeHash == codeHash, ct);

     /// <summary>授权码落库（唯一索引冲突原样抛出——适配器判定 fail-loud <see cref="InvalidOperationException"/>）。</summary>
     public async Task<OAuthAuthorizationCodeEntity> CreateAsync(OAuthAuthorizationCodeEntity entity, CancellationToken ct = default)
         => await EntityCreateAsync(entity, ct);

     /// <summary>一次性原子 CAS 消费（ADR89 单语句条件更新）：仅 <c>ConsumedAt == null</c> 时置 <c>ConsumedAt</c>；
     /// 返回受影响行数（1 = 本次 CAS 胜出；0 = 已被消费/失效）。过期判定由适配器先判（过期不烧码）。</summary>
     public async Task<int> TryConsumeAsync(string codeHash, DateTime consumedAtUtc, CancellationToken ct = default)
         => await EntityUpdateWhereAsync(
             r => r.CodeHash == codeHash && r.ConsumedAt == null,
             r => new OAuthAuthorizationCodeEntity { ConsumedAt = consumedAtUtc },
             ct);

     /// <summary>按（Subject, ClientId）条件作废未消费授权码（置 <c>ConsumedAt</c>，不物理删——保留审计痕迹；幂等）。</summary>
     public async Task<int> RevokeBySubjectAsync(string subject, string clientId, DateTime consumedAtUtc, CancellationToken ct = default)
         => await EntityUpdateWhereAsync(
             r => r.Subject == subject && r.ClientId == clientId && r.ConsumedAt == null,
             r => new OAuthAuthorizationCodeEntity { ConsumedAt = consumedAtUtc },
             ct);
}