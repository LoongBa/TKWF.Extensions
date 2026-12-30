using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.AuthCenter;
using TKWF.Ext.AuthCenter.DTOs;

namespace TKWF.Ext.AuthCenter;

/// <summary>数据服务：OAuth &#x5BA2;&#x6237;&#x7AEF;&#x6CE8;&#x518C;&#x5B9E;&#x4F53;&#xFF08;&#x8868; &lt;c&gt;TKWF_OAuthClient&lt;/c&gt;&#xFF0C;v0.28.0 &#xA7;3.1&#xFF09;&#x2014;&#x2014;&#x6807;&#x51C6;&#x534F;&#x8BAE;&#x9762;&#x5BA2;&#x6237;&#x7AEF;&#x6743;&#x5A01;&#x5355;&#x6E90;&#xFF08;DB &#x4E3A;&#x51C6;&#xFF0C;&#x914D;&#x7F6E; seed &#x53EA;&#x8865;&#x7F3A;&#x4E0D;&#x8986;&#x76D6;&#xFF09;&#x3002;      &lt;para&gt;SG1 &#x5316;&#xFF1A;&#x58F0;&#x660E;&#x5F0F;&#x5B9E;&#x4F53;&#x2014;&#x2014;&lt;c&gt;partial&lt;/c&gt; &#x2B; &lt;c&gt;[DomainGenerateCode]&lt;/c&gt;&#xFF08;&#x4E0D;&#x6307;&#x5B9A; UserType&#x2014;&#x2014;ADR42 D4&#xFF0C;&#x4F9B;&#x4EFB;&#x610F;&#x88C5;&#x914D;&#x5B9E;&#x4F8B;&#xFF09;&#x3002;&lt;/para&gt;      &lt;para&gt;ClientType &#x56FA;&#x5B9A; int &#x679A;&#x4E3E;&#xFF1A;&lt;c&gt;1=Confidential&lt;/c&gt; / &lt;c&gt;2=Public&lt;/c&gt;&#xFF08;&#x4E0D;&#x5B58;&#x5B57;&#x7B26;&#x4E32;&#xFF1B;&#x975E;&#x6CD5;&#x503C;&#x7531;&#x6CE8;&#x518C;&#x8868;&#x9002;&#x914D;&#x5668; fail-loud&#xFF09;&#x3002;&lt;/para&gt;      &lt;para&gt;JSON &#x6570;&#x7EC4;&#x5217;&#xFF08;AuthMethods &#x7B49;&#xFF09;&#x5747;&#x4E3A;&#x65E0;&#x754C;&#x5185;&#x5BB9;&#x5217;&#xFF08;&lt;c&gt;[MaxLength]&lt;/c&gt; &#x957F;&#x5EA6; -1&#xFF0C;Pg/SQLite=text&#xFF09;&#xFF1B;      &#x5E8F;&#x5217;&#x5316;&#x56FA;&#x5B9A; DTO &#x6570;&#x7EC4;&#xFF0C;&#x7A7A;&#x6570;&#x7EC4;&#x5B58; &lt;c&gt;[]&lt;/c&gt;&#xFF0C;&#x53CD;&#x5E8F;&#x5217;&#x5316;&#x5931;&#x8D25; fail-loud&#x3002;SecretHash &#x683C;&#x5F0F; &lt;c&gt;sha256:&amp;lt;hex&amp;gt;&lt;/c&gt;&#xFF08;&#x4EC5;&#x5B58;&#x6563;&#x5217;&#xFF0C;&#x4E0D;&#x5B58;&#x660E;&#x6587;&#xFF09;&#x3002;&lt;/para&gt;</summary>
// 提示：标准 CRUD 逻辑和构造函数已由 OAuthClientEntityDataService.g.cs 承载。
// 这里的分部类仅用于编写特定的业务查询方法。
//
// 【V4.9.40 架构说明】
// - DataService 为 sealed 分部类，.g.cs 承载所有 CRUD 和搜索能力
// - 自定义业务逻辑 → 在 `Services/` 下创建 Service 类，标注 `[GenerateController]`
// - 数据过滤干预 → 实现 IGlobalQueryFilter（初始化器基类 DomainHostInitializerBase 已实现，override Apply<T> 即可）
// - 不要手动创建 Controller 类（V3.7 起由 SG 自动生成）
 partial class OAuthClientEntityDataService(IDomainUser user, IEntityDAC<OAuthClientEntity> dac)
        : DomainDataServiceBase<OAuthClientEntity, OAuthClientEntityDto>(user, dac, hasSoftDelete:false) 
{
     // 场景：业务驱动的删除（自动按 HasSoftDelete 分派：有软删→软删，无软删→物理删）
     public async Task<bool> AdminDeleteAsync(long id, CancellationToken ct)
     {
         // 公共 DeleteAsync 自动分派——不调用 [Obsolete] 的 InternalHardDeleteAsync（ADR15）
         return await DeleteAsync(id, ct);
     }
}