using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using TKW.Framework;
using TKW.Framework.CodeGeneration;
namespace TKWF.Ext.AuthCenter.DTOs;

/// <summary>一次性登录交互句柄实体（表 <c>TKWF_AuthRequest</c>，v0.26.0 WP-C §2.1）。      <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>      <para>句柄明文不落库：仅存 <c>SHA-256 hex</c>（<c>RequestHash</c>，唯一索引）；绑定字段来自已校验的      <c>AuthorizationRequest</c>，发起时计算 <c>RequestFingerprint</c> 落库，<c>verify</c>/<c>complete</c> 逐次重算比对。      一次性消费经 <c>ConsumedAt</c> 条件更新 CAS（成功写入）；<c>ExpiresAt</c> 为过期点（清理作业按 <c>ExpiresAt &lt;= now</c> 分批删除）。</para>      <para>时间列全部 UTC 存储；<c>Amr</c> 为 JSON 字符串数组的无界内容列（<c>[MaxLength]</c> 长度 -1）。</para> 的手写 DTO 扩展</summary>
public partial record AuthRequestEntityDto
{
    /// <summary>根据需要添加自定义验证逻辑</summary>
    partial void OnCustomValidate(EnumSceneFlags scene, List<ValidationResult> results)
    {
        // 示例：非数据库依赖的字段交叉验证
        // if (this.StartTime > this.EndTime) 
        //    results.Add(new ValidationResult("开始时间不能晚于结束时间", new[] { nameof(StartTime) }));
    }
}