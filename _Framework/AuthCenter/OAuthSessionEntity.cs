using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthCenter
{
    /// <summary>
    /// OAuth 会话实体（表 <c>TKWF_OAuthSession</c>，v0.28.0 §3.1）——标准协议面会话状态（空闲 TTL 滑动过期）。
    /// <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>
    /// <para>空闲判定单源 = <c>ExpiresAt</c>（滑动过期点列）：写入时 <c>now + SessionIdleTimeoutMinutes</c>，
    /// 触达时按 <c>LastSeenUtc + timeout</c> 顺延（不复活已过期会话）；过期清理 Job 按 <c>ExpiresAt &lt;= now</c> 分批物理删除。
    /// <c>LastSeenUtc</c> 为审计/观测字段。</para>
    /// <para>Amr 为 JSON 字符串数组的无界内容列（<c>[MaxLength]</c> 长度 -1，可空）；时间列全部 UTC 存储。</para>
    /// </summary>
    [Table("TKWF_OAuthSession")]
    [FreeSql.DataAnnotations.Index("TKWFIX_OAuthSession_SessionId", nameof(SessionId), IsUnique = true)]
    [FreeSql.DataAnnotations.Index("TKWFIX_OAuthSession_Subject", nameof(Subject))]
    [FreeSql.DataAnnotations.Index("TKWFIX_OAuthSession_ExpiresAt", nameof(ExpiresAt))]
    [DomainGenerateCode(DefaultPageSize = 50)]
    public partial class OAuthSessionEntity
    {
        /// <summary>主键（自增）。</summary>
        [FreeSql.DataAnnotations.Column(IsPrimary = true, IsIdentity = true, Position = 1)]
        public long Id { get; set; }

        /// <summary>会话标识（标准面 <c>sid</c>）；唯一索引。</summary>
        [FreeSql.DataAnnotations.Column(Position = 2)]
        [MaxLength(64)]
        public string SessionId { get; set; } = "";

        /// <summary>主体标识（标准面 <c>sub = UId</c>，无前缀）；索引。</summary>
        [FreeSql.DataAnnotations.Column(Position = 3)]
        [MaxLength(128)]
        public string Subject { get; set; } = "";

        /// <summary>认证发生时间（UTC；ID Token <c>auth_time</c> 来源）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 4)]
        public DateTime AuthTime { get; set; }

        /// <summary>认证方法引用（AMR）JSON 字符串数组，可空；无界内容列（<c>[MaxLength]</c> 长度 -1）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 5)]
        [MaxLength(-1)]
        public string? Amr { get; set; }

        /// <summary>认证上下文类引用（ACR；可空）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 6)]
        [MaxLength(128)]
        public string? Acr { get; set; }

        /// <summary>最近触达时间（UTC；审计/观测字段）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 7)]
        public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;

        /// <summary>空闲过期点（UTC；滑动过期——清理 Job 按本列 &lt;= now 分批物理删除；索引支持清理查询）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 8)]
        public DateTime ExpiresAt { get; set; }

        /// <summary>创建时间（UTC）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 9)]
        public DateTime CreateTime { get; set; } = DateTime.UtcNow;

        /// <summary>更新时间（UTC）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 10)]
        public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    }
}
