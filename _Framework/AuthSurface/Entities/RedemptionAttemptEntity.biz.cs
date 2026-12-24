using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using TKW.Framework;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthSurface;

/// <summary>兑换尝试日志实体（表 <c>TKWF_RedemptionAttempt</c>，v0.5.0）——只追加不可变审计表（审计回溯/风控样本）。  <para>安全：不存明文码、不存完整哈希——<see cref="CodeHashPrefix"/> 为 SHA256 前 16 位小写 hex（与码表 <c>CodeHash</c> 同派生，  不可反推原码）；命中既有码行时记录 <see cref="CodeId"/>。频控拒绝不落行（防拒绝路径无界写入放大）。</para>  <para>保留策略：<c>TKWF:AuthSurface:RedemptionAttemptRetentionDays</c>（默认 90，≤0 禁用）+ 门面  <c>IRedemptionAttemptLogService.PurgeExpiredAttemptsAsync</c>（消费方周期调度，扩展不内建调度器）。</para></summary>
public partial class RedemptionAttemptEntity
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