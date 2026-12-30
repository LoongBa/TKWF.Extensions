using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthCenter
{
    /// <summary>
    /// OAuth 刷新令牌实体（表 <c>TKWF_OAuthRefreshToken</c>，v0.28.0 §3.1）——标准协议面 refresh 记录（仅存 SHA-256 hex，<b>不存明文</b>）。
    /// <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>
    /// <para>独立于私有面 <see cref="AuthRefreshTokenEntity"/>（不复用、不破坏旧 <c>/refresh</c>）：record 语义——同族
    /// <c>FamilyId</c> 轮换（CAS 消费旧记录 + 写新记录同 UoW）、<c>FamilyExpiresAt</c> 族绝对上限、复用检测整族吊销
    /// （<c>RevokedReason</c> 落 <c>RefreshTokenRevokedReason</c> 名称，如 <c>ReuseDetected</c>/<c>RevokedByClient</c>/<c>SubjectDisabled</c>/<c>SessionTerminated</c>）。</para>
    /// <para>时间列全部 UTC 存储；<c>Subject</c> 为标准面 <c>sub = UId</c>（无前缀，长度上限 128）。</para>
    /// </summary>
    [Table("TKWF_OAuthRefreshToken")]
    [FreeSql.DataAnnotations.Index("TKWFIX_OAuthRefreshToken_TokenHash", nameof(TokenHash), IsUnique = true)]
    [FreeSql.DataAnnotations.Index("TKWFIX_OAuthRefreshToken_FamilyId", nameof(FamilyId))]
    [FreeSql.DataAnnotations.Index("TKWFIX_OAuthRefreshToken_Subject", nameof(Subject) + "," + nameof(ClientId))]
    [DomainGenerateCode(DefaultPageSize = 50)]
    public partial class OAuthRefreshTokenEntity
    {
        /// <summary>主键（自增）。</summary>
        [FreeSql.DataAnnotations.Column(IsPrimary = true, IsIdentity = true, Position = 1)]
        public long Id { get; set; }

        /// <summary>刷新令牌 SHA-256 hex（不存明文）；唯一索引。</summary>
        [FreeSql.DataAnnotations.Column(Position = 2)]
        [MaxLength(64)]
        public string TokenHash { get; set; } = "";

        /// <summary>令牌族标识（轮换链同族；整族吊销粒度）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 3)]
        [MaxLength(64)]
        public string FamilyId { get; set; } = "";

        /// <summary>客户端标识（OAuth client_id）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 4)]
        [MaxLength(64)]
        public string ClientId { get; set; } = "";

        /// <summary>主体标识（标准面 <c>sub = UId</c>，无前缀）；与 ClientId 联合索引。</summary>
        [FreeSql.DataAnnotations.Column(Position = 5)]
        [MaxLength(128)]
        public string Subject { get; set; } = "";

        /// <summary>授予的 scope 串（空格分隔，可空）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 6)]
        [MaxLength(1024)]
        public string? Scope { get; set; }

        /// <summary>绑定的会话标识（标准面 SessionId；可空）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 7)]
        [MaxLength(64)]
        public string? SessionId { get; set; }

        /// <summary>签发时间（UTC）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 8)]
        public DateTime IssuedAt { get; set; } = DateTime.UtcNow;

        /// <summary>过期时间（UTC；单枚上限，默认 14 天）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 9)]
        public DateTime ExpiresAt { get; set; }

        /// <summary>消费时间（UTC；null = 未轮换，非空 = 已轮换消费）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 10)]
        public DateTime? ConsumedAt { get; set; }

        /// <summary>轮换后继令牌的 TokenHash（可空；复用检测链）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 11)]
        [MaxLength(64)]
        public string? ReplacedByHash { get; set; }

        /// <summary>吊销时间（UTC；null = 未吊销）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 12)]
        public DateTime? RevokedAt { get; set; }

        /// <summary>吊销原因名称（<c>RefreshTokenRevokedReason</c> 枚举名落库；可空）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 13)]
        [MaxLength(32)]
        public string? RevokedReason { get; set; }

        /// <summary>令牌族绝对过期时间（UTC；族上限，默认 30 天；可空）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 14)]
        public DateTime? FamilyExpiresAt { get; set; }
    }
}
