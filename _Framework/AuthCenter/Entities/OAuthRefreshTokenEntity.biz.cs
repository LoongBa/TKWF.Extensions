using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using TKW.Framework;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthCenter;

/// <summary>OAuth 刷新令牌实体（表 <c>TKWF_OAuthRefreshToken</c>，v0.28.0 §3.1）——标准协议面 refresh 记录（仅存 SHA-256 hex，<b>不存明文</b>）。      <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>      <para>独立于私有面 <see cref="AuthRefreshTokenEntity"/>（不复用、不破坏旧 <c>/refresh</c>）：record 语义——同族      <c>FamilyId</c> 轮换（CAS 消费旧记录 + 写新记录同 UoW）、<c>FamilyExpiresAt</c> 族绝对上限、复用检测整族吊销      （<c>RevokedReason</c> 落 <c>RefreshTokenRevokedReason</c> 名称，如 <c>ReuseDetected</c>/<c>RevokedByClient</c>/<c>SubjectDisabled</c>/<c>SessionTerminated</c>）。</para>      <para>时间列全部 UTC 存储；<c>Subject</c> 为标准面 <c>sub = UId</c>（无前缀，长度上限 128）。</para></summary>
public partial class OAuthRefreshTokenEntity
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