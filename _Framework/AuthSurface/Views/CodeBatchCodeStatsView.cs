using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthSurface;

/// <summary>
/// 批次码统计只读读模型（v0.7.0 / BD-008 聚合统计门面专用——视图 <c>TKWFV_CodeBatchCodeStats</c>）。
/// <para>RedemptionCode N:1 INNER JOIN CodeBatch（每码行映射唯一批次头，行数不膨胀；手工造码 BatchId null 天然排除——与批次统计口径一致）。
/// 用于 <c>CodeBatchCodeStatsViewDataService.GetAggregateStatsAsync</c> 的 SQL GROUP BY 聚合（CodeStatus × 时间派生 IsExpired），
/// <c>ExposeGraphqlQuery=false</c> 敏感视图默认 fail-closed、经 <c>ICodeBatchService.GetBatchSummaryAsync</c> 门面消费。</para>
/// <para>⚠️ 视图不过滤任何批次/码状态——过滤全部在 DataService 表达式谓词（批次过滤列 Status/Channel/CreateTime/Name/Test/TargetAppId
/// 镜像 CodeBatchFilter 全部轴）；过期按运行期参数 now 派生（禁内联 DateTime.UtcNow——SQLite 时间格式坑，D-008）。
/// ViewSql 仅引用基表（VIEW002 合规）；生产部署：先 DBA 执行 ViewSql 建视图，再换装 DLL。</para>
/// </summary>
[Table("TKWFV_CodeBatchCodeStats")]
[DomainGenerateCode(IsView = true,
    ViewSql = @"CREATE OR REPLACE VIEW ""TKWFV_CodeBatchCodeStats"" AS
SELECT rc.""Id"" AS ""Id"", rc.""BatchId"" AS ""BatchId"", b.""Status"" AS ""Status"", rc.""Status"" AS ""CodeStatus"",
       rc.""ExpireAtUtc"" AS ""ExpireAtUtc"", b.""Channel"" AS ""Channel"", b.""CreateTime"" AS ""CreateTime"",
       b.""Name"" AS ""Name"", b.""Test"" AS ""Test"", b.""TargetAppId"" AS ""TargetAppId""
FROM ""TKWF_RedemptionCode"" rc
INNER JOIN ""TKWF_CodeBatch"" b ON rc.""BatchId"" = b.""Id""",
    ViewSqlSQLite = @"CREATE VIEW IF NOT EXISTS ""TKWFV_CodeBatchCodeStats"" AS
SELECT rc.""Id"" AS ""Id"", rc.""BatchId"" AS ""BatchId"", b.""Status"" AS ""Status"", rc.""Status"" AS ""CodeStatus"",
       rc.""ExpireAtUtc"" AS ""ExpireAtUtc"", b.""Channel"" AS ""Channel"", b.""CreateTime"" AS ""CreateTime"",
       b.""Name"" AS ""Name"", b.""Test"" AS ""Test"", b.""TargetAppId"" AS ""TargetAppId""
FROM ""TKWF_RedemptionCode"" rc
INNER JOIN ""TKWF_CodeBatch"" b ON rc.""BatchId"" = b.""Id""",
    ExposeGraphqlQuery = false,
    DefaultPageSize = 50)]
public partial class CodeBatchCodeStatsView
{
    /// <summary>透传 <c>RedemptionCode.Id</c>（主键，只读映射）。</summary>
    [FreeSql.DataAnnotations.Column(IsPrimary = true, Position = 1)]
    public long Id { get; set; }

    /// <summary>批次 Id（<c>RedemptionCode.BatchId</c>——INNER JOIN 后非空）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 2)]
    public long BatchId { get; set; }

    /// <summary>批次状态（<c>CodeBatch.Status</c>：0 DRAFT / 1 GENERATING / 2 GENERATED / 3 REVOKED）——filter 下推列。</summary>
    [FreeSql.DataAnnotations.Column(Position = 3)]
    public int Status { get; set; }

    /// <summary>码状态（<c>RedemptionCode.Status</c>：0 Available / 1 Redeemed / 2 Expired / 3 Revoked）——统计分桶键。</summary>
    [FreeSql.DataAnnotations.Column(Position = 4)]
    public int CodeStatus { get; set; }

    /// <summary>码有效期（UTC，null=不过期；<c>RedemptionCode.ExpireAtUtc</c>）——时间派生过期判定，now 由表达式外参数传入。</summary>
    [FreeSql.DataAnnotations.Column(Position = 5, IsNullable = true)]
    public DateTime? ExpireAtUtc { get; set; }

    /// <summary>发行渠道（<c>CodeBatch.Channel</c>，可空）——filter 下推列。</summary>
    [FreeSql.DataAnnotations.Column(Position = 6, IsNullable = true)]
    public string? Channel { get; set; }

    /// <summary>批次创建时间（UTC，<c>CodeBatch.CreateTime</c>）——filter 下推列。</summary>
    [FreeSql.DataAnnotations.Column(Position = 7)]
    public DateTime CreateTime { get; set; }

    /// <summary>批次名称（<c>CodeBatch.Name</c>）——filter 下推列（NameKeyword Contains）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 8)]
    public string Name { get; set; } = "";

    /// <summary>测试批次标记（<c>CodeBatch.Test</c>）——filter 下推列。</summary>
    [FreeSql.DataAnnotations.Column(Position = 9)]
    public bool Test { get; set; }

    /// <summary>目标应用（<c>CodeBatch.TargetAppId</c>）——filter 下推列（v0.7.0 BD-007）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 10)]
    public string TargetAppId { get; set; } = "";
}
