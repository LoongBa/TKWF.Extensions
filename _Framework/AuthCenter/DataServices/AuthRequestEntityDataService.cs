using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.AuthCenter;
using TKWF.Ext.AuthCenter.DTOs;

namespace TKWF.Ext.AuthCenter;

/// <summary>数据服务：&#x4E00;&#x6B21;&#x6027;&#x767B;&#x5F55;&#x4EA4;&#x4E92;&#x53E5;&#x67C4;&#x5B9E;&#x4F53;&#xFF08;&#x8868; &lt;c&gt;TKWF_AuthRequest&lt;/c&gt;&#xFF0C;v0.26.0 WP-C &#xA7;2.1&#xFF09;&#x3002;      &lt;para&gt;SG1 &#x5316;&#xFF1A;&#x58F0;&#x660E;&#x5F0F;&#x5B9E;&#x4F53;&#x2014;&#x2014;&lt;c&gt;partial&lt;/c&gt; &#x2B; &lt;c&gt;[DomainGenerateCode]&lt;/c&gt;&#xFF08;&#x4E0D;&#x6307;&#x5B9A; UserType&#x2014;&#x2014;ADR42 D4&#xFF0C;&#x4F9B;&#x4EFB;&#x610F;&#x88C5;&#x914D;&#x5B9E;&#x4F8B;&#xFF09;&#x3002;&lt;/para&gt;      &lt;para&gt;&#x53E5;&#x67C4;&#x660E;&#x6587;&#x4E0D;&#x843D;&#x5E93;&#xFF1A;&#x4EC5;&#x5B58; &lt;c&gt;SHA-256 hex&lt;/c&gt;&#xFF08;&lt;c&gt;RequestHash&lt;/c&gt;&#xFF0C;&#x552F;&#x4E00;&#x7D22;&#x5F15;&#xFF09;&#xFF1B;&#x7ED1;&#x5B9A;&#x5B57;&#x6BB5;&#x6765;&#x81EA;&#x5DF2;&#x6821;&#x9A8C;&#x7684;      &lt;c&gt;AuthorizationRequest&lt;/c&gt;&#xFF0C;&#x53D1;&#x8D77;&#x65F6;&#x8BA1;&#x7B97; &lt;c&gt;RequestFingerprint&lt;/c&gt; &#x843D;&#x5E93;&#xFF0C;&lt;c&gt;verify&lt;/c&gt;/&lt;c&gt;complete&lt;/c&gt; &#x9010;&#x6B21;&#x91CD;&#x7B97;&#x6BD4;&#x5BF9;&#x3002;      &#x4E00;&#x6B21;&#x6027;&#x6D88;&#x8D39;&#x7ECF; &lt;c&gt;ConsumedAt&lt;/c&gt; &#x6761;&#x4EF6;&#x66F4;&#x65B0; CAS&#xFF08;&#x6210;&#x529F;&#x5199;&#x5165;&#xFF09;&#xFF1B;&lt;c&gt;ExpiresAt&lt;/c&gt; &#x4E3A;&#x8FC7;&#x671F;&#x70B9;&#xFF08;&#x6E05;&#x7406;&#x4F5C;&#x4E1A;&#x6309; &lt;c&gt;ExpiresAt &amp;lt;= now&lt;/c&gt; &#x5206;&#x6279;&#x5220;&#x9664;&#xFF09;&#x3002;&lt;/para&gt;      &lt;para&gt;&#x65F6;&#x95F4;&#x5217;&#x5168;&#x90E8; UTC &#x5B58;&#x50A8;&#xFF1B;&lt;c&gt;Amr&lt;/c&gt; &#x4E3A; JSON &#x5B57;&#x7B26;&#x4E32;&#x6570;&#x7EC4;&#x7684;&#x65E0;&#x754C;&#x5185;&#x5BB9;&#x5217;&#xFF08;&lt;c&gt;[MaxLength]&lt;/c&gt; &#x957F;&#x5EA6; -1&#xFF09;&#x3002;&lt;/para&gt;</summary>
// 提示：标准 CRUD 逻辑和构造函数已由 AuthRequestEntityDataService.g.cs 承载。
// 这里的分部类仅用于编写特定的业务查询方法。
//
// 【V4.9.40 架构说明】
// - DataService 为 sealed 分部类，.g.cs 承载所有 CRUD 和搜索能力
// - 自定义业务逻辑 → 在 `Services/` 下创建 Service 类，标注 `[GenerateController]`
// - 数据过滤干预 → 实现 IGlobalQueryFilter（初始化器基类 DomainHostInitializerBase 已实现，override Apply<T> 即可）
// - 不要手动创建 Controller 类（V3.7 起由 SG 自动生成）
 partial class AuthRequestEntityDataService(IDomainUser user, IEntityDAC<AuthRequestEntity> dac)
        : DomainDataServiceBase<AuthRequestEntity, AuthRequestEntityDto>(user, dac, hasSoftDelete:false) 
{
     // 场景：业务驱动的删除（自动按 HasSoftDelete 分派：有软删→软删，无软删→物理删）
     public async Task<bool> AdminDeleteAsync(long id, CancellationToken ct)
     {
         // 公共 DeleteAsync 自动分派——不调用 [Obsolete] 的 InternalHardDeleteAsync（ADR15）
         return await DeleteAsync(id, ct);
     }
}