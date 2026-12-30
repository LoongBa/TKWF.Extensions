using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using TKW.Framework;
using TKW.Framework.CodeGeneration;
namespace TKWF.Ext.AuthCenter.DTOs;

/// <summary>一次性挑战/证明状态实体（表 <c>TKWF_AuthLoginChallenge</c>，v0.26.0 WP-C §2.2）——Email OTP 挑战 + 第二因素 proof 去重。      <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>      <para>Email OTP：<c>ChallengeHash = SHA-256 hex(challengeId)</c>、<c>CodeHash = SHA-256 hex(6 位码)</c>；      第二因素 proof 去重：<c>ChallengeHash = SHA-256 hex(secondFactorProof)</c>、<c>Method = "second_factor_proof"</c>、      <c>CodeHash = null</c>（唯一索引冲突 = 并发重放）。两者均绑定 <c>AuthRequest.RequestHash</c>，一次性消费经      <c>ConsumedAt</c> 条件更新 CAS；过期清理复用 2a 周期作业（按 <c>ExpiresAt &lt;= now</c> 分批删除）。</para>      <para>时间列全部 UTC 存储。</para> 的手写 DTO 扩展</summary>
public partial record AuthLoginChallengeEntityDto
{
    /// <summary>根据需要添加自定义验证逻辑</summary>
    partial void OnCustomValidate(EnumSceneFlags scene, List<ValidationResult> results)
    {
        // 示例：非数据库依赖的字段交叉验证
        // if (this.StartTime > this.EndTime) 
        //    results.Add(new ValidationResult("开始时间不能晚于结束时间", new[] { nameof(StartTime) }));
    }
}