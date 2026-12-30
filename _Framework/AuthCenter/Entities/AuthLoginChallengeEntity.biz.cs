using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using TKW.Framework;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthCenter;

/// <summary>一次性挑战/证明状态实体（表 <c>TKWF_AuthLoginChallenge</c>，v0.26.0 WP-C §2.2）——Email OTP 挑战 + 第二因素 proof 去重。      <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>      <para>Email OTP：<c>ChallengeHash = SHA-256 hex(challengeId)</c>、<c>CodeHash = SHA-256 hex(6 位码)</c>；      第二因素 proof 去重：<c>ChallengeHash = SHA-256 hex(secondFactorProof)</c>、<c>Method = "second_factor_proof"</c>、      <c>CodeHash = null</c>（唯一索引冲突 = 并发重放）。两者均绑定 <c>AuthRequest.RequestHash</c>，一次性消费经      <c>ConsumedAt</c> 条件更新 CAS；过期清理复用 2a 周期作业（按 <c>ExpiresAt &lt;= now</c> 分批删除）。</para>      <para>时间列全部 UTC 存储。</para></summary>
public partial class AuthLoginChallengeEntity
{
    /// <summary>
    /// 根据需要添加业务验证逻辑 (例如跨表验证、状态机检查) 
    /// </summary>
    partial void OnBusinessValidate(EnumSceneFlags scene, List<ValidationResult> results)
    {
        // 示例：领域驱动设计的业务验证规则 
        // if (this.Status == Status.Disabled && this.Stock > 0)
        //     results.Add(new ValidationResult("禁用状态下不能有库存", new[] { nameof(Status) }));
    }
}