using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.AuthCenter;
using TKWF.Ext.AuthCenter.DTOs;

namespace TKWF.Ext.AuthCenter;

/// <summary>数据服务：&#x4E00;&#x6B21;&#x6027;&#x6311;&#x6218;/&#x8BC1;&#x660E;&#x72B6;&#x6001;&#x5B9E;&#x4F53;&#xFF08;&#x8868; &lt;c&gt;TKWF_AuthLoginChallenge&lt;/c&gt;&#xFF0C;v0.26.0 WP-C &#xA7;2.2&#xFF09;&#x2014;&#x2014;Email OTP &#x6311;&#x6218; &#x2B; &#x7B2C;&#x4E8C;&#x56E0;&#x7D20; proof &#x53BB;&#x91CD;&#x3002;      &lt;para&gt;SG1 &#x5316;&#xFF1A;&#x58F0;&#x660E;&#x5F0F;&#x5B9E;&#x4F53;&#x2014;&#x2014;&lt;c&gt;partial&lt;/c&gt; &#x2B; &lt;c&gt;[DomainGenerateCode]&lt;/c&gt;&#xFF08;&#x4E0D;&#x6307;&#x5B9A; UserType&#x2014;&#x2014;ADR42 D4&#xFF0C;&#x4F9B;&#x4EFB;&#x610F;&#x88C5;&#x914D;&#x5B9E;&#x4F8B;&#xFF09;&#x3002;&lt;/para&gt;      &lt;para&gt;Email OTP&#xFF1A;&lt;c&gt;ChallengeHash = SHA-256 hex(challengeId)&lt;/c&gt;&#x3001;&lt;c&gt;CodeHash = SHA-256 hex(6 &#x4F4D;&#x7801;)&lt;/c&gt;&#xFF1B;      &#x7B2C;&#x4E8C;&#x56E0;&#x7D20; proof &#x53BB;&#x91CD;&#xFF1A;&lt;c&gt;ChallengeHash = SHA-256 hex(secondFactorProof)&lt;/c&gt;&#x3001;&lt;c&gt;Method = &quot;second_factor_proof&quot;&lt;/c&gt;&#x3001;      &lt;c&gt;CodeHash = null&lt;/c&gt;&#xFF08;&#x552F;&#x4E00;&#x7D22;&#x5F15;&#x51B2;&#x7A81; = &#x5E76;&#x53D1;&#x91CD;&#x653E;&#xFF09;&#x3002;&#x4E24;&#x8005;&#x5747;&#x7ED1;&#x5B9A; &lt;c&gt;AuthRequest.RequestHash&lt;/c&gt;&#xFF0C;&#x4E00;&#x6B21;&#x6027;&#x6D88;&#x8D39;&#x7ECF;      &lt;c&gt;ConsumedAt&lt;/c&gt; &#x6761;&#x4EF6;&#x66F4;&#x65B0; CAS&#xFF1B;&#x8FC7;&#x671F;&#x6E05;&#x7406;&#x590D;&#x7528; 2a &#x5468;&#x671F;&#x4F5C;&#x4E1A;&#xFF08;&#x6309; &lt;c&gt;ExpiresAt &amp;lt;= now&lt;/c&gt; &#x5206;&#x6279;&#x5220;&#x9664;&#xFF09;&#x3002;&lt;/para&gt;      &lt;para&gt;&#x65F6;&#x95F4;&#x5217;&#x5168;&#x90E8; UTC &#x5B58;&#x50A8;&#x3002;&lt;/para&gt;</summary>
// 提示：标准 CRUD 逻辑和构造函数已由 AuthLoginChallengeEntityDataService.g.cs 承载。
// 这里的分部类仅用于编写特定的业务查询方法。
//
// 【V4.9.40 架构说明】
// - DataService 为 sealed 分部类，.g.cs 承载所有 CRUD 和搜索能力
// - 自定义业务逻辑 → 在 `Services/` 下创建 Service 类，标注 `[GenerateController]`
// - 数据过滤干预 → 实现 IGlobalQueryFilter（初始化器基类 DomainHostInitializerBase 已实现，override Apply<T> 即可）
// - 不要手动创建 Controller 类（V3.7 起由 SG 自动生成）
 partial class AuthLoginChallengeEntityDataService(IDomainUser user, IEntityDAC<AuthLoginChallengeEntity> dac)
        : DomainDataServiceBase<AuthLoginChallengeEntity, AuthLoginChallengeEntityDto>(user, dac, hasSoftDelete:false) 
{
     // 场景：业务驱动的删除（自动按 HasSoftDelete 分派：有软删→软删，无软删→物理删）
     public async Task<bool> AdminDeleteAsync(long id, CancellationToken ct)
     {
         // 公共 DeleteAsync 自动分派——不调用 [Obsolete] 的 InternalHardDeleteAsync（ADR15）
         return await DeleteAsync(id, ct);
     }
}