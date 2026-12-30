using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthCenter
{
    /// <summary>
    /// 一次性登录交互句柄实体（表 <c>TKWF_AuthRequest</c>，v0.26.0 WP-C §2.1）。
    /// <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>
    /// <para>句柄明文不落库：仅存 <c>SHA-256 hex</c>（<c>RequestHash</c>，唯一索引）；绑定字段来自已校验的
    /// <c>AuthorizationRequest</c>，发起时计算 <c>RequestFingerprint</c> 落库，<c>verify</c>/<c>complete</c> 逐次重算比对。
    /// 一次性消费经 <c>ConsumedAt</c> 条件更新 CAS（成功写入）；<c>ExpiresAt</c> 为过期点（清理作业按 <c>ExpiresAt &lt;= now</c> 分批删除）。</para>
    /// <para>时间列全部 UTC 存储；<c>Amr</c> 为 JSON 字符串数组的无界内容列（<c>[MaxLength]</c> 长度 -1）。</para>
    /// </summary>
    [Table("TKWF_AuthRequest")]
    [FreeSql.DataAnnotations.Index("TKWFIX_AuthRequest_RequestHash", nameof(RequestHash), IsUnique = true)]
    [FreeSql.DataAnnotations.Index("TKWFIX_AuthRequest_ExpiresAt", nameof(ExpiresAt))]
    [DomainGenerateCode(DefaultPageSize = 50)]
    public partial class AuthRequestEntity
    {
        /// <summary>主键（自增）。</summary>
        [FreeSql.DataAnnotations.Column(IsPrimary = true, IsIdentity = true, Position = 1)]
        public long Id { get; set; }

        /// <summary>句柄散列（<c>SHA-256 hex(auth_request 明文)</c>；明文不落库）；唯一索引。</summary>
        [FreeSql.DataAnnotations.Column(Position = 2)]
        [MaxLength(64)]
        public string RequestHash { get; set; } = "";

        /// <summary>绑定字段：客户端标识（来自已校验的 <c>AuthorizationRequest</c>）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 3)]
        [MaxLength(64)]
        public string ClientId { get; set; } = "";

        /// <summary>绑定字段：授权回调 URI。</summary>
        [FreeSql.DataAnnotations.Column(Position = 4)]
        [MaxLength(512)]
        public string RedirectUri { get; set; } = "";

        /// <summary>绑定字段：state（回显，完成时交 2b）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 5)]
        [MaxLength(512)]
        public string? State { get; set; }

        /// <summary>绑定字段：nonce。</summary>
        [FreeSql.DataAnnotations.Column(Position = 6)]
        [MaxLength(256)]
        public string? Nonce { get; set; }

        /// <summary>绑定字段：PKCE code_challenge。</summary>
        [FreeSql.DataAnnotations.Column(Position = 7)]
        [MaxLength(128)]
        public string? CodeChallenge { get; set; }

        /// <summary>绑定字段：PKCE code_challenge_method（恒 <c>S256</c> 或 null）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 8)]
        [MaxLength(16)]
        public string? CodeChallengeMethod { get; set; }

        /// <summary>绑定字段：scope。</summary>
        [FreeSql.DataAnnotations.Column(Position = 9)]
        [MaxLength(1024)]
        public string? Scope { get; set; }

        /// <summary>绑定字段：prompt（原样；语义由 2b 消费，WP-C 仅识 <c>none</c> 做 fail-closed 守卫）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 10)]
        [MaxLength(64)]
        public string? Prompt { get; set; }

        /// <summary>绑定字段：max_age（秒）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 11)]
        public int? MaxAge { get; set; }

        /// <summary>绑定字段：acr_values（空格分隔 ACR 值集合）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 12)]
        [MaxLength(256)]
        public string? AcrValues { get; set; }

        /// <summary>绑定字段：login_hint（透传给登录 UI，非认证凭据）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 13)]
        [MaxLength(256)]
        public string? LoginHint { get; set; }

        /// <summary>请求指纹（<c>SHA-256 hex</c>；对绑定字段按固定顺序 <c>\n</c> 连接的规范化串——发起时计算并落库，
        /// <c>verify</c>/<c>complete</c> 逐次重算比对；同时也是请求指纹审计锚点）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 14)]
        [MaxLength(64)]
        public string RequestFingerprint { get; set; } = "";

        /// <summary>绑定 cookie 秘密的散列（<c>SHA-256 hex</c>；轮换即替换）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 15)]
        [MaxLength(64)]
        public string BindingSecretHash { get; set; } = "";

        /// <summary>首因素成功后的 <c>sid</c>（与 <c>ISessionStore</c> 一致；<c>complete</c> 前复核）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 16)]
        [MaxLength(64)]
        public string? SessionId { get; set; }

        /// <summary>认证主体（<c>sub = UId</c>）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 17)]
        [MaxLength(128)]
        public string? Subject { get; set; }

        /// <summary>认证发生时间（UTC；首因素成功时刻，第二因素成功刷新）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 18)]
        public DateTime? AuthTime { get; set; }

        /// <summary>会话 ACR（可空）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 19)]
        [MaxLength(128)]
        public string? Acr { get; set; }

        /// <summary>认证方法引用（AMR）JSON 字符串数组（空存 <c>[]</c>）；无界内容列（<c>[MaxLength]</c> 长度 -1）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 20)]
        [MaxLength(-1)]
        public string? Amr { get; set; }

        /// <summary>首因素成功时刻（UTC）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 21)]
        public DateTime? VerifiedAt { get; set; }

        /// <summary>过期时间（UTC；创建 + <c>AuthRequestTtlSeconds</c>；索引支持清理查询）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 22)]
        public DateTime ExpiresAt { get; set; }

        /// <summary>一次性 CAS 消费时间（UTC；<c>complete</c> 成功写入）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 23)]
        public DateTime? ConsumedAt { get; set; }

        /// <summary>创建时间（UTC）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 24)]
        public DateTime CreateTime { get; set; } = DateTime.UtcNow;

        /// <summary>更新时间（UTC）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 25)]
        public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    }
}
