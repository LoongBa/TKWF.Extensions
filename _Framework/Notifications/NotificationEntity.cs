using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.Notifications;

/// <summary>
/// 通知实体——发布态（一份通知一次写入，收件箱行经 <see cref="UserNotificationEntity"/> 关联）。
/// <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>。</para>
/// <para>保留 BCL <c>[Table("TKWF_Notification")]</c>（<c>FreeSqlTableStructureSynchronizer</c> 靠它发现实体建表）；
/// 列映射用 FreeSql <c>[Column]</c>（IsPrimary/IsIdentity/Position，全限定避免与 BCL Schema 特性名冲突）。</para>
/// </summary>
[Table("TKWF_Notification")]
[FreeSql.DataAnnotations.Index("TKWFIX_Notification_Name", nameof(Name), IsUnique = false)]
[DomainGenerateCode(DefaultPageSize = 50)]
public partial class NotificationEntity
{
    /// <summary>主键（自增）。</summary>
    [FreeSql.DataAnnotations.Column(IsPrimary = true, IsIdentity = true, Position = 1)]
    public long Id { get; set; }

    /// <summary>通知名（稳定唯一，如 "OrderShipped"——与 RegistrationDefinition.Name 对应）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 2)]
    [MaxLength(128)]
    public string Name { get; set; } = "";

    /// <summary>显示名快照（发布时按发布上下文 culture 解析的扣底文本；读侧解析失败/无 key 时回退本列。
    /// <para>V0.8.0：由 ≤256 加宽为无界（`[MaxLength(-1)]`）——`DisplayNameKey` + args 解析结果可超 256（Pg 22001 红线）；
    /// 存量库需 `ALTER COLUMN`（见使用指南/适配通知 DDL）。</para></summary>
    [FreeSql.DataAnnotations.Column(Position = 3, IsNullable = true)]
    [MaxLength(-1)]
    public string? DisplayName { get; set; }

    /// <summary>本地化显示名 key（V0.8.0——发布时自 <see cref="NotificationDefinition.DisplayNameKey"/> 快照落库；
    /// 读侧按读者 culture 经 <c>IFrameworkLocalizer</c> 解析，未命中/未启用回退 <see cref="DisplayName"/>）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 9, IsNullable = true)]
    [MaxLength(256)]
    public string? DisplayNameKey { get; set; }

    /// <summary>本地化显示名参数 JSON（V0.8.0——字符串数组，如 `["A1"]`；null = 无参数；损坏按回退快照处理）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 10, IsNullable = true)]
    [MaxLength(-1)]
    public string? DisplayNameArgsJson { get; set; }

    /// <summary>通知数据（键值对 JSON，<see cref="NotificationData.ToJson"/> 产出）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 4, IsNullable = true)]
    [MaxLength(-1)]
    public string? DataJson { get; set; }

    /// <summary>严重级别（<see cref="NotificationSeverity"/> 枚举值）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 5)]
    public int Severity { get; set; }

    /// <summary>关联实体类型（可选，实体级通知——匹配订阅）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 6, IsNullable = true)]
    [MaxLength(256)]
    public string? EntityTypeName { get; set; }

    /// <summary>关联实体 ID（可选，实体级通知——匹配订阅）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 7, IsNullable = true)]
    [MaxLength(128)]
    public string? EntityId { get; set; }

    /// <summary>创建时间（UTC）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 8, CanUpdate = false)]
    public DateTime CreateTime { get; set; }
}