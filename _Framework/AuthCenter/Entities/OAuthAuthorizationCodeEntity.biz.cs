using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using TKW.Framework;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthCenter;

/// <summary>OAuth 授权码实体（表 <c>TKWF_OAuthAuthorizationCode</c>，v0.28.0 §3.1）——标准协议面授权码记录（仅存 SHA-256 hex，<b>不存明文</b>）。      <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>      <para>一次性消费语义：<c>ConsumedAt</c> 为空 = 未消费（CAS <c>WHERE ConsumedAt IS NULL</c> 原子置位）；      过期码永不成功消费（先判 <c>ExpiresAt</c> 再 CAS，过期不烧码）。<c>Subject</c> 为标准面 <c>sub = UId</c>（无前缀，长度上限 128）。</para>      <para>Amr 为 JSON 字符串数组的无界内容列（<c>[MaxLength]</c> 长度 -1，可空）；时间列全部 UTC 存储。</para></summary>
public partial class OAuthAuthorizationCodeEntity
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