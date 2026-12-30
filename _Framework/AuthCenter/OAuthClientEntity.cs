using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuthCenter
{
    /// <summary>
    /// OAuth 客户端注册实体（表 <c>TKWF_OAuthClient</c>，v0.28.0 §3.1）——标准协议面客户端权威单源（DB 为准，配置 seed 只补缺不覆盖）。
    /// <para>SG1 化：声明式实体——<c>partial</c> + <c>[DomainGenerateCode]</c>（不指定 UserType——ADR42 D4，供任意装配实例）。</para>
    /// <para>ClientType 固定 int 枚举：<c>1=Confidential</c> / <c>2=Public</c>（不存字符串；非法值由注册表适配器 fail-loud）。</para>
    /// <para>JSON 数组列（AuthMethods 等）均为无界内容列（<c>[MaxLength]</c> 长度 -1，Pg/SQLite=text）；
    /// 序列化固定 DTO 数组，空数组存 <c>[]</c>，反序列化失败 fail-loud。SecretHash 格式 <c>sha256:&lt;hex&gt;</c>（仅存散列，不存明文）。</para>
    /// </summary>
    [Table("TKWF_OAuthClient")]
    [FreeSql.DataAnnotations.Index("TKWFIX_OAuthClient_ClientId", nameof(ClientId), IsUnique = true)]
    [DomainGenerateCode(DefaultPageSize = 50)]
    public partial class OAuthClientEntity
    {
        /// <summary>主键（自增）。</summary>
        [FreeSql.DataAnnotations.Column(IsPrimary = true, IsIdentity = true, Position = 1)]
        public long Id { get; set; }

        /// <summary>客户端标识（OAuth client_id）；唯一索引。</summary>
        [FreeSql.DataAnnotations.Column(Position = 2)]
        [MaxLength(64)]
        public string ClientId { get; set; } = "";

        /// <summary>客户端类型（固定 int 枚举：1=Confidential / 2=Public；不存字符串）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 3)]
        public int ClientType { get; set; } = 1;

        /// <summary>客户端密钥散列（<c>sha256:&lt;hex&gt;</c>；Public 客户端为 null；仅存散列不存明文）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 4)]
        [MaxLength(128)]
        public string? SecretHash { get; set; }

        /// <summary>令牌端点客户端认证方法 JSON 字符串数组（如 <c>client_secret_post</c>/<c>client_secret_basic</c>/<c>none</c>）；
        /// 无界内容列（<c>[MaxLength]</c> 长度 -1），空数组存 <c>[]</c>。</summary>
        [FreeSql.DataAnnotations.Column(Position = 5)]
        [MaxLength(-1)]
        public string AuthMethods { get; set; } = "[]";

        /// <summary>授权回调 URI 白名单 JSON 字符串数组（精确匹配）；
        /// 无界内容列（<c>[MaxLength]</c> 长度 -1），空数组存 <c>[]</c>。</summary>
        [FreeSql.DataAnnotations.Column(Position = 6)]
        [MaxLength(-1)]
        public string RedirectUris { get; set; } = "[]";

        /// <summary>登出后回跳 URI 白名单 JSON 字符串数组（<c>post_logout_redirect_uri</c>）；
        /// 无界内容列（<c>[MaxLength]</c> 长度 -1），空数组存 <c>[]</c>。</summary>
        [FreeSql.DataAnnotations.Column(Position = 7)]
        [MaxLength(-1)]
        public string PostLogoutRedirectUris { get; set; } = "[]";

        /// <summary>允许的授权类型 JSON 字符串数组（如 <c>authorization_code</c>/<c>refresh_token</c>/<c>client_credentials</c>）；
        /// 无界内容列（<c>[MaxLength]</c> 长度 -1），空数组存 <c>[]</c>。</summary>
        [FreeSql.DataAnnotations.Column(Position = 8)]
        [MaxLength(-1)]
        public string GrantTypes { get; set; } = "[]";

        /// <summary>允许的 scope 集合 JSON 字符串数组；
        /// 无界内容列（<c>[MaxLength]</c> 长度 -1），空数组存 <c>[]</c>。</summary>
        [FreeSql.DataAnnotations.Column(Position = 9)]
        [MaxLength(-1)]
        public string Scopes { get; set; } = "[]";

        /// <summary>允许的受众（aud）集合 JSON 字符串数组（<c>client_credentials</c> 必填）；
        /// 无界内容列（<c>[MaxLength]</c> 长度 -1），空数组存 <c>[]</c>。</summary>
        [FreeSql.DataAnnotations.Column(Position = 10)]
        [MaxLength(-1)]
        public string Audiences { get; set; } = "[]";

        /// <summary>是否强制 PKCE（默认 true）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 11)]
        public bool RequirePkce { get; set; } = true;

        /// <summary>是否受信任客户端（true = 2a/2b v1 免同意；默认 false）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 12)]
        public bool Trusted { get; set; }

        /// <summary>是否启用（默认 true；停用行由注册表视为不存在 → <c>invalid_client</c>）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 13)]
        public bool IsEnabled { get; set; } = true;

        /// <summary>创建时间（UTC）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 14)]
        public DateTime CreateTime { get; set; } = DateTime.UtcNow;

        /// <summary>更新时间（UTC）。</summary>
        [FreeSql.DataAnnotations.Column(Position = 15)]
        public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    }
}
