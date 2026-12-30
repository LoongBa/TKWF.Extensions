using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using TKW.Framework;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthCenter;

/// <summary>OAuth 会话实体（表 <c>TKWF_OAuthSession</c>，v0.28.0 §3.1）——标准协议面会话状态（空闲 TTL 滑动过期）。      <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>      <para>空闲判定单源 = <c>ExpiresAt</c>（滑动过期点列）：写入时 <c>now + SessionIdleTimeoutMinutes</c>，      触达时按 <c>LastSeenUtc + timeout</c> 顺延（不复活已过期会话）；过期清理 Job 按 <c>ExpiresAt &lt;= now</c> 分批物理删除。      <c>LastSeenUtc</c> 为审计/观测字段。</para>      <para>Amr 为 JSON 字符串数组的无界内容列（<c>[MaxLength]</c> 长度 -1，可空）；时间列全部 UTC 存储。</para></summary>
public partial class OAuthSessionEntity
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