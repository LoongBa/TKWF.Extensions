using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using TKW.Framework;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthSurface;

/// <summary>批次码统计只读读模型（v0.7.0 / BD-008 聚合统计门面专用——视图 <c>TKWFV_CodeBatchCodeStats</c>）。  <para>RedemptionCode N:1 INNER JOIN CodeBatch（每码行映射唯一批次头，行数不膨胀；手工造码 BatchId null 天然排除——与批次统计口径一致）。  用于 <c>CodeBatchCodeStatsViewDataService.GetAggregateStatsAsync</c> 的 SQL GROUP BY 聚合（CodeStatus × 时间派生 IsExpired），  <c>ExposeGraphqlQuery=false</c> 敏感视图默认 fail-closed、经 <c>ICodeBatchService.GetBatchSummaryAsync</c> 门面消费。</para>  <para>⚠️ 视图不过滤任何批次/码状态——过滤全部在 DataService 表达式谓词（批次过滤列 Status/Channel/CreateTime/Name/Test/TargetAppId  镜像 CodeBatchFilter 全部轴）；过期按运行期参数 now 派生（禁内联 DateTime.UtcNow——SQLite 时间格式坑，D-008）。  ViewSql 仅引用基表（VIEW002 合规）；生产部署：先 DBA 执行 ViewSql 建视图，再换装 DLL。</para></summary>
public partial class CodeBatchCodeStatsView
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