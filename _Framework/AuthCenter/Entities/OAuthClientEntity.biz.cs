using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using TKW.Framework;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthCenter;

/// <summary>OAuth 客户端注册实体（表 <c>TKWF_OAuthClient</c>，v0.28.0 §3.1）——标准协议面客户端权威单源（DB 为准，配置 seed 只补缺不覆盖）。      <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>      <para>ClientType 固定 int 枚举：<c>1=Confidential</c> / <c>2=Public</c>（不存字符串；非法值由注册表适配器 fail-loud）。</para>      <para>JSON 数组列（AuthMethods 等）均为无界内容列（<c>[MaxLength]</c> 长度 -1，Pg/SQLite=text）；      序列化固定 DTO 数组，空数组存 <c>[]</c>，反序列化失败 fail-loud。SecretHash 格式 <c>sha256:&lt;hex&gt;</c>（仅存散列，不存明文）。</para></summary>
public partial class OAuthClientEntity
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