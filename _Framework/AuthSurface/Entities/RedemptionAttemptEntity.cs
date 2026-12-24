using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthSurface;

/// <summary>
/// 兑换尝试日志实体（表 <c>TKWF_RedemptionAttempt</c>，v0.5.0）——只追加不可变审计表（审计回溯/风控样本）。
/// <para>安全：不存明文码、不存完整哈希——<see cref="CodeHashPrefix"/> 为 SHA256 前 16 位小写 hex（与码表 <c>CodeHash</c> 同派生，
/// 不可反推原码）；命中既有码行时记录 <see cref="CodeId"/>。频控拒绝不落行（防拒绝路径无界写入放大）。</para>
/// <para>保留策略：<c>TKWF:AuthSurface:RedemptionAttemptRetentionDays</c>（默认 90，≤0 禁用）+ 门面
/// <c>IRedemptionAttemptLogService.PurgeExpiredAttemptsAsync</c>（消费方周期调度，扩展不内建调度器）。</para>
/// </summary>
[Table("TKWF_RedemptionAttempt")]
[FreeSql.DataAnnotations.Index("TKWFIX_RedemptionAttempt_Time", nameof(AttemptedAtUtc))]
[FreeSql.DataAnnotations.Index("TKWFIX_RedemptionAttempt_User_Time", nameof(UserId) + "," + nameof(AttemptedAtUtc))]
[FreeSql.DataAnnotations.Index("TKWFIX_RedemptionAttempt_CodeId", nameof(CodeId))]
[DomainGenerateCode(DefaultPageSize = 50)]
public partial class RedemptionAttemptEntity
{
    [FreeSql.DataAnnotations.Column(IsPrimary = true, IsIdentity = true, Position = 1)]
    public long Id { get; set; }

    /// <summary>尝试人平台内部 id（行级 FK=<c>AuthAccount.UId</c>，宽度 32 对齐 <c>RedeemedByUId</c>；领域门面必填——未认证/匿名兑换不由本扩展支持）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 2, StringLength = 32)]
    public string UserId { get; set; } = "";

    /// <summary>输入明文 SHA256 前 16 位小写 hex（<c>RedemptionCodeGenerator.HashPrefix</c> 单派生——不存明文/完整哈希）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 3, StringLength = 16)]
    public string CodeHashPrefix { get; set; } = "";

    /// <summary>命中既有码行 Id（<c>TKWF_RedemptionCode.Id</c> 软引用）；无效码为 null。</summary>
    [FreeSql.DataAnnotations.Column(Position = 4, IsNullable = true)]
    public long? CodeId { get; set; }

    /// <summary>结果（<see cref="RedemptionAttemptResults"/> 常量：<c>REDEEMED</c> / <c>REDEMPTION_CODE_INVALID</c> / <c>_USED</c> / <c>_EXPIRED</c> / <c>_REVOKED</c>）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 5, StringLength = 32)]
    public string Result { get; set; } = "";

    /// <summary>尝试时刻（UTC，时间派生权威列；索引 <c>TKWFIX_RedemptionAttempt_Time</c> / 用户复合索引 <c>TKWFIX_RedemptionAttempt_User_Time</c>）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 6, CanUpdate = false)]
    public DateTime AttemptedAtUtc { get; set; } = DateTime.UtcNow;
}
