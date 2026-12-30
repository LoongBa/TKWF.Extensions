using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using TKW.Framework;
using TKW.Framework.CodeGeneration;
namespace TKWF.Ext.AuthCenter.DTOs;

/// <summary>OAuth 客户端注册实体（表 <c>TKWF_OAuthClient</c>，v0.28.0 §3.1）——标准协议面客户端权威单源（DB 为准，配置 seed 只补缺不覆盖）。      <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>      <para>ClientType 固定 int 枚举：<c>1=Confidential</c> / <c>2=Public</c>（不存字符串；非法值由注册表适配器 fail-loud）。</para>      <para>JSON 数组列（AuthMethods 等）均为无界内容列（<c>[MaxLength]</c> 长度 -1，Pg/SQLite=text）；      序列化固定 DTO 数组，空数组存 <c>[]</c>，反序列化失败 fail-loud。SecretHash 格式 <c>sha256:&lt;hex&gt;</c>（仅存散列，不存明文）。</para> 的手写 DTO 扩展</summary>
public partial record OAuthClientEntityDto
{
    /// <summary>根据需要添加自定义验证逻辑</summary>
    partial void OnCustomValidate(EnumSceneFlags scene, List<ValidationResult> results)
    {
        // 示例：非数据库依赖的字段交叉验证
        // if (this.StartTime > this.EndTime) 
        //    results.Add(new ValidationResult("开始时间不能晚于结束时间", new[] { nameof(StartTime) }));
    }
}