using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthCenter
{
    /// <summary>
    /// OAuth 授权码实体（表 <c>TKWF_OAuthAuthorizationCode</c>，v0.28.0 §3.1）——标准协议面授权码记录（仅存 SHA-256 hex，<b>不存明文</b>）。
    /// <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>
    /// <para>一次性消费语义：<c>ConsumedAt</c> 为空 = 未消费（CAS <c>WHERE ConsumedAt IS NULL</c> 原子置位）；
    /// 过期码永不成功消费（先判 <c>ExpiresAt</c> 再 CAS，过期不烧码）。<c>Subject</c> 为标准面 <c>sub = UId</c>（无前缀，长度上限 128）。</para>
    /// <para>Amr 为 JSON 字符串数组的无界内容列（<c>[MaxLength]</c> 长度 -1，可空）；时间列全部 UTC 存储。</para>
    /// </summary>
    [Table("TKWF_OAuthAuthorizationCode")]
    [FreeSql.DataAnnotations.Index("TKWFIX_OAuthAuthorizationCode_CodeHash", nameof(CodeHash), IsUnique = true)]
    [FreeSql.DataAnnotations.Index("TKWFIX_OAuthAuthorizationCode_Subject", nameof(Subject) + "," + nameof(ClientId))]
    [DomainGenerateCode(DefaultPageSize = 50)]
    public partial class OAuthAuthorizationCodeEntity
    {
        /// <summary>主键（自增）。</summary>
        [FreeSql.DataAnnotations.Column(IsPrimary = true, IsIdentity = true, Position = 1)]
        public long Id { get; set; }

        /// <summary>授权码 SHA-256 hex（不存明文）；唯一索引。</summary>
        [FreeSql.DataAnnotations.Column(Position = 2)]
        [MaxLength(64)]
        public string CodeHash { get; set; } = "";

        /// <summary>客户端标识（OAuth client_id）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 3)]
        [MaxLength(64)]
        public string ClientId { get; set; } = "";

        /// <summary>主体标识（标准面 <c>sub = UId</c>，无前缀）；与 ClientId 联合索引。</summary>
        [FreeSql.DataAnnotations.Column(Position = 4)]
        [MaxLength(128)]
        public string Subject { get; set; } = "";

        /// <summary>授权请求的回调 URI（兑换时精确比对）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 5)]
        [MaxLength(512)]
        public string RedirectUri { get; set; } = "";

        /// <summary>授予的 scope 串（空格分隔，可空）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 6)]
        [MaxLength(1024)]
        public string? Scope { get; set; }

        /// <summary>OIDC nonce（可空，回写 ID Token）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 7)]
        [MaxLength(256)]
        public string? Nonce { get; set; }

        /// <summary>PKCE code_challenge（可空）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 8)]
        [MaxLength(128)]
        public string? CodeChallenge { get; set; }

        /// <summary>PKCE code_challenge_method（如 <c>S256</c>；可空）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 9)]
        [MaxLength(16)]
        public string? CodeChallengeMethod { get; set; }

        /// <summary>绑定的会话标识（标准面 SessionId；可空）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 10)]
        [MaxLength(64)]
        public string? SessionId { get; set; }

        /// <summary>认证发生时间（UTC；ID Token <c>auth_time</c> 来源）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 11)]
        public DateTime AuthTime { get; set; }

        /// <summary>认证方法引用（AMR）JSON 字符串数组，可空；无界内容列（<c>[MaxLength]</c> 长度 -1）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 12)]
        [MaxLength(-1)]
        public string? Amr { get; set; }

        /// <summary>认证上下文类引用（ACR；可空）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 13)]
        [MaxLength(128)]
        public string? Acr { get; set; }

        /// <summary>签发时间（UTC）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 14)]
        public DateTime IssuedAt { get; set; } = DateTime.UtcNow;

        /// <summary>过期时间（UTC；默认 120s 授权码生命周期）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 15)]
        public DateTime ExpiresAt { get; set; }

        /// <summary>消费时间（UTC；null = 未消费，非空 = 已兑换）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 16)]
        public DateTime? ConsumedAt { get; set; }
    }
}
