using System.Collections.Generic;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// OAuth 标准协议面领域配置（v0.28.0 §6.1——<c>TKWF:AuthCenter:OAuth</c> 领域节，挂
/// <see cref="AuthCenterOptions.OAuth"/>）。
/// <para>P13 领域决策：签发/验签策略、TTL、CORS 白名单、限流阈值、会话空闲 TTL 等安全决策全部由领域持有，
/// Web 层不存在对应开关（Web 只应用，不可关闭）。</para>
/// <para>与既有字段分属两类 token：<c>AccessTokenLifetimeSeconds</c>/<c>RefreshTokenLifetimeDays</c> 仅作用于
/// 标准协议面（框架 OAuth 处理器），旧私有 <c>AccessTokenExpirationMinutes</c>/<c>RefreshTokenExpirationDays</c> 不变、不双源混用。</para>
/// </summary>
public class OAuthProtocolOptions
{
    /// <summary>KeyRing 文件 manifest 路径（可选；非空即 manifest 为唯一密钥源——<c>TokenService</c> 与标准面同读，
    /// 此时 <see cref="AuthCenterOptions.SigningKeys"/> 不再作为密钥源；加载失败或 Active kid 与 <c>CurrentKid</c>
    /// 不一致 → 启动诊断 AC-DIAG-012 Error）。</summary>
    public string? SigningKeyManifestPath { get; set; }

    /// <summary>时钟偏移容忍（秒，默认 30）——框架 <c>OAuthServerOptions.ClockSkew</c>。</summary>
    public int ClockSkewSeconds { get; set; } = 30;

    /// <summary>授权码有效期（秒，默认 120）。</summary>
    public int AuthorizationCodeLifetimeSeconds { get; set; } = 120;

    /// <summary>标准 Access Token 有效期（秒，默认 900 = 15 分钟；短 TTL 为撤销生效主要保障）。</summary>
    public int AccessTokenLifetimeSeconds { get; set; } = 900;

    /// <summary>ID Token 有效期（秒，默认 900）。</summary>
    public int IdTokenLifetimeSeconds { get; set; } = 900;

    /// <summary>Refresh Token 单枚有效期（天，默认 14；框架默认上限）。</summary>
    public int RefreshTokenLifetimeDays { get; set; } = 14;

    /// <summary>Refresh Token 族绝对有效期（天，默认 30；落库 <c>FamilyExpiresAt</c>）。</summary>
    public int RefreshTokenFamilyLifetimeDays { get; set; } = 30;

    /// <summary>Discovery <c>scopes_supported</c>（默认 <c>["openid","profile","email"]</c>）。</summary>
    public string[] ScopesSupported { get; set; } = ["openid", "profile", "email"];

    /// <summary>scope → claim 名映射的追加/覆盖项（默认空——内置 profile/email 默认映射见方案 §4.2；
    /// 同名 scope 覆盖内置，只允许固定白名单 claim 名，敏感字段绝不映射）。</summary>
    public Dictionary<string, string[]> ScopeClaims { get; set; } = new();

    /// <summary>CORS 精确 Origin 白名单（领域安全策略，默认空；<b>禁 <c>*</c></b>，生产禁非 https 源 →
    /// 启动诊断 AC-DIAG-013 Error；仅 <c>/userinfo</c> 与 <c>/token</c>（v0.29.0 2b）应用，Web 层只负责应用）。</summary>
    public string[] CorsAllowedOrigins { get; set; } = [];

    /// <summary>标准协议面端点限流阈值（领域单一源；默认见 <see cref="OAuthRateLimitOptions"/>）。</summary>
    public OAuthRateLimitOptions RateLimits { get; set; } = new();

    /// <summary>客户端只读种子（可选，默认空）——启动期仅对 DB 不存在的 <c>ClientId</c> 插入，
    /// 不覆盖/不更新既有行；<b>不接受明文 secret</b>，仅接受 <see cref="OAuthSeedClientOptions.SecretHash"/> 或省略（Public）。</summary>
    public List<OAuthSeedClientOptions> SeedClients { get; set; } = new();

    /// <summary>会话空闲 TTL（分钟，默认 1440 = 24h）——滑动过期点 <c>ExpiresAt = LastSeenUtc + timeout</c>；
    /// <c>&lt;= 0</c> 配置非法（启动诊断 fail-fast）。</summary>
    public int SessionIdleTimeoutMinutes { get; set; } = 1440;

    /// <summary>过期/空闲会话清理作业配置（默认见 <see cref="OAuthSessionCleanupOptions"/>）。</summary>
    public OAuthSessionCleanupOptions Cleanup { get; set; } = new();
}

/// <summary>
/// OAuth 标准协议面端点限流阈值（v0.28.0 §5.3 默认值——领域单一源，key 形如
/// <c>oauth:{endpoint}:{partition}</c>，1 分钟窗口；超限 → 429 + <c>Retry-After</c>）。
/// </summary>
public class OAuthRateLimitOptions
{
    /// <summary><c>/introspect</c> 每客户端每分钟上限（默认 600；client 维在客户端认证之后取 <c>ClientId</c>）。</summary>
    public int IntrospectPerMinutePerClient { get; set; } = 600;

    /// <summary><c>/revoke</c> 每客户端每分钟上限（默认 120）。</summary>
    public int RevokePerMinutePerClient { get; set; } = 120;

    /// <summary><c>/userinfo</c> 每 IP 每分钟上限（默认 300）。</summary>
    public int UserInfoPerMinutePerIp { get; set; } = 300;

    /// <summary><c>/end_session</c> 每 IP 每分钟上限（默认 60）。</summary>
    public int EndSessionPerMinutePerIp { get; set; } = 60;

    /// <summary>Discovery 端点每 IP 每分钟上限（默认 600）。</summary>
    public int DiscoveryPerMinutePerIp { get; set; } = 600;

    /// <summary><c>/jwks</c> 每 IP 每分钟上限（默认 600）。</summary>
    public int JwksPerMinutePerIp { get; set; } = 600;

    /// <summary>客户端认证失败兜底每 IP 每分钟上限（默认 600；认证失败路径按 IP 维度 <c>oauth:auth:{ip}</c>，防枚举/爆破）。</summary>
    public int AuthFailurePerMinutePerIp { get; set; } = 600;

    /// <summary><c>/authorize</c> 每 IP 每分钟上限（默认 120；v0.29.0 2b §4.2——键 <c>oauth:authorize:{ip}</c>）。</summary>
    public int AuthorizePerMinutePerIp { get; set; } = 120;

    /// <summary><c>/token</c> 每客户端每分钟上限（默认 600；v0.29.0 2b §4.2——键 <c>oauth:token:{clientId}</c>，客户端认证之后取 <c>ClientId</c>）。</summary>
    public int TokenPerMinutePerClient { get; set; } = 600;
}

/// <summary>
/// 过期/空闲 OAuth 会话清理作业配置（v0.28.0 §4.5——领域节 <c>TKWF:AuthCenter:OAuth:Cleanup</c>，P13 领域决策）。
/// <para>启用后：Initializer 系统作用域启动期经 <c>IRecurringBackgroundJobManager</c> 注册周期作业
/// <c>OAuthSessionCleanupJob</c>（Provider 未装配 → Warning 提示可手工调用清理服务，不抛）。清理幂等（只删 <c>ExpiresAt &lt;= now</c> 行）。</para>
/// </summary>
public class OAuthSessionCleanupOptions
{
    /// <summary>是否启用周期清理（默认 true）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>周期 cron（Unix 5-field，默认 "0 4 * * *" = 每日 04:00；空白/非法 cron fail-fast）。</summary>
    public string Cron { get; set; } = "0 4 * * *";

    /// <summary>单批删除条数（默认 500；&lt; 1 非法 fail-fast）。</summary>
    public int BatchSize { get; set; } = 500;

    /// <summary>单次清理最多轮数（默认 100；&lt; 1 非法 fail-fast）。</summary>
    public int MaxRounds { get; set; } = 100;
}

/// <summary>
/// 客户端只读种子配置（v0.28.0 §4.1/§6.1——<c>SeedClients</c> 项；DB 为权威单源，仅在启动期对不存在的
/// <c>ClientId</c> 插入，不覆盖/不更新既有行）。
/// <para>安全约束：<b>不接受明文 secret</b>——仅接受 <see cref="SecretHash"/>（<c>sha256:&lt;hex&gt;</c>）或省略（Public）；
/// Public 客户端必须 <c>AuthMethods=["none"]</c> 且 <c>SecretHash=null</c>（写库前置校验）。</para>
/// </summary>
public class OAuthSeedClientOptions
{
    /// <summary>客户端标识（OAuth client_id）。</summary>
    public string ClientId { get; set; } = "";

    /// <summary>客户端类型（固定 int 枚举：1=Confidential / 2=Public，默认 1）。</summary>
    public int ClientType { get; set; } = 1;

    /// <summary>客户端密钥散列（<c>sha256:&lt;hex&gt;</c>；可空——Public 必须为空；<b>不填明文</b>）。</summary>
    public string? SecretHash { get; set; }

    /// <summary>令牌端点客户端认证方法（如 <c>client_secret_post</c>/<c>client_secret_basic</c>/<c>none</c>；
    /// 默认 <c>["client_secret_post"]</c>；Public 应为 <c>["none"]</c>）。</summary>
    public string[] AuthMethods { get; set; } = ["client_secret_post"];

    /// <summary>授权回调 URI 白名单。</summary>
    public string[] RedirectUris { get; set; } = [];

    /// <summary>登出后回跳 URI 白名单。</summary>
    public string[] PostLogoutRedirectUris { get; set; } = [];

    /// <summary>允许的授权类型（如 <c>authorization_code</c>/<c>refresh_token</c>/<c>client_credentials</c>）。</summary>
    public string[] GrantTypes { get; set; } = [];

    /// <summary>允许的 scope 集合。</summary>
    public string[] Scopes { get; set; } = [];

    /// <summary>允许的受众（aud）集合（<c>client_credentials</c> 必填）。</summary>
    public string[] Audiences { get; set; } = [];

    /// <summary>是否强制 PKCE（默认 true）。</summary>
    public bool RequirePkce { get; set; } = true;

    /// <summary>是否受信任客户端（默认 false）。</summary>
    public bool Trusted { get; set; }

    /// <summary>是否启用（默认 true）。</summary>
    public bool IsEnabled { get; set; } = true;
}
