using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using TKW.Framework;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.Approval;

/// <summary>审批实例实体——审批流程的业务实例（业务实体弱关联 + 状态机 + 防重复唯一约束）。     <para>唯一约束 <c>TKWFIX_ApprovalInstance_Active</c>（BusinessType+BusinessId+IsActive）——活动实例（IsActive=true）同业务唯一防重复；     终态 IsActive=false 释放约束，允许重新提交新实例（评审 C2）。</para></summary>
public partial class ApprovalInstanceEntity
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