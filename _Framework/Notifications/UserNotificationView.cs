using System;
using System.ComponentModel.DataAnnotations;
using FreeSql.DataAnnotations;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.Notifications;

/// <summary>
/// 用户通知视图实体（VEntity）——跨表 JOIN <c>UserNotification</c> → <c>Notification</c>，按 UserId + 通知名单查询分页。
/// <para>V0.2.0：替代两步查询（先按 name 取 Notification.Id 集合，再按集合过滤收件箱）——JOIN 下推 DB，
/// 单查询完成跨表过滤 + 分页 + 排序，顺带返回通知名/严重级别/显示名。
/// VEntity 只读：<c>IDomainViewEntity</c> 由 SG1 自动生成，禁 IEntityDAC 写操作。</para>
/// <para>⚠️ 敏感视图（V0.8.0）：含收件箱私密列（UserId/State/ReadTime）——<c>ExposeGraphqlQuery = false</c>（显式关闭），
/// 数据访问统一经 <see cref="INotificationInboxService"/> 门面 + 仅本人 REST 端点（UserNotificationViewQueryService）。</para>
/// </summary>
[Table(Name = "TKWFV_UserNotificationView", DisableSyncStructure = true)]
[DomainGenerateCode(IsView = true,
    ViewSql = @"CREATE OR REPLACE VIEW ""TKWFV_UserNotificationView"" AS
SELECT un.""Id"", un.""UserId"", un.""NotificationId"", un.""State"", un.""ReadTime"", un.""CreateTime"",
       n.""Name"", n.""Severity"", n.""DisplayName"", n.""DisplayNameKey"", n.""DisplayNameArgsJson""
FROM ""TKWF_UserNotification"" un
INNER JOIN ""TKWF_Notification"" n ON un.""NotificationId"" = n.""Id""",
    ViewSqlSQLite = @"CREATE VIEW IF NOT EXISTS ""TKWFV_UserNotificationView"" AS
SELECT un.""Id"", un.""UserId"", un.""NotificationId"", un.""State"", un.""ReadTime"", un.""CreateTime"",
       n.""Name"", n.""Severity"", n.""DisplayName"", n.""DisplayNameKey"", n.""DisplayNameArgsJson""
FROM ""TKWF_UserNotification"" un
INNER JOIN ""TKWF_Notification"" n ON un.""NotificationId"" = n.""Id""",
    ExposeGraphqlQuery = false,   // ⚠️ V0.8.0 敏感视图显式关闭（收件箱私密面：UserId/State/ReadTime）——经 INotificationInboxService 门面 + 仅本人 REST 端点暴露
    DefaultPageSize = 50)]
public partial class UserNotificationView
{
    /// <summary>主键——透传 UserNotification.Id（每收件箱行一条，唯一稳定）。</summary>
    [FreeSql.DataAnnotations.Column(IsPrimary = true, Position = 1)]
    public long Id { get; set; }

    /// <summary>收件人用户 ID（外层过滤键，视图外参数化）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 2)]
    public long UserId { get; set; }

    /// <summary>关联 Notification.Id。</summary>
    [FreeSql.DataAnnotations.Column(Position = 3)]
    public long NotificationId { get; set; }

    /// <summary>已读状态（0=Unread，1=Read）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 4)]
    public int State { get; set; }

    /// <summary>已读时间（未读为 null）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 5, IsNullable = true)]
    public DateTime? ReadTime { get; set; }

    /// <summary>创建时间（UTC，透传 UserNotification.CreateTime）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 6, CanUpdate = false)]
    public DateTime CreateTime { get; set; }

    /// <summary>通知名（稳定唯一，外层过滤键——WHERE Name = @name）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 7)]
    public string Name { get; set; } = "";

    /// <summary>严重级别（NotificationSeverity 枚举值）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 8)]
    public int Severity { get; set; }

    /// <summary>通知显示名快照（发布上下文 culture 解析结果；读时解析失败回退文本）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 9, IsNullable = true)]
    [MaxLength(-1)]
    public string? DisplayName { get; set; }

    /// <summary>本地化显示名 key（V0.8.0——读侧按读者 culture 经 IFrameworkLocalizer 解析）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 10, IsNullable = true)]
    [MaxLength(256)]
    public string? DisplayNameKey { get; set; }

    /// <summary>本地化显示名参数 JSON（V0.8.0——字符串数组；损坏/缺失回退快照）。</summary>
    [FreeSql.DataAnnotations.Column(Position = 11, IsNullable = true)]
    [MaxLength(-1)]
    public string? DisplayNameArgsJson { get; set; }
}
