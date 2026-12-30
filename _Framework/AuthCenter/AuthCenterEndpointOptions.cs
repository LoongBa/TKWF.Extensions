using TKW.Framework.Domain;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心对内端点表现层配置（V0.6.0 归层迭代 T4——配置分层原则 AGENTS §8 落地）。
/// <para><b>仅承载 HTTP 暴露面</b>：端点映射开关（协议端点默认挂宿主根 <c>/auth/*</c>；业务 REST 组前缀由框架 <c>TKWF:Api:RestBasePath</c> + 模块前缀单源决定）——<b>不镜像领域配置</b>
/// （<c>EnabledAuthTypes</c>/<c>LoginProtection</c> 等领域安全行为在 <see cref="AuthCenterOptions"/>
/// <c>TKWF:AuthCenter</c> 节，Web 层不存在对应开关——防"Web 层关掉短信频控/口令校验"绕过）。</para>
/// <para>端点开关默认 true = 暴露面默认开放；若领域 <c>EnabledAuthTypes</c> 未启用对应 Provider →
/// 端点暴露但调用时领域层 fail-closed 拒绝（安全由领域控制，非不一致状态，指南标注）。</para>
/// <para>配置节：<c>TKWF:AuthCenter:Web</c>——<c>[Options]</c> 由 SG1 消费方自动绑定（对齐
/// <see cref="AuthCenterOptions"/> 先例）；命名对齐 HealthCheck <c>HealthCheckEndpointOptions</c> 先例
/// （<c>AuthCenterEndpointOptions</c>——避与 <c>AuthCenterOptions</c> 混淆）。</para>
/// </summary>
[Options("TKWF:AuthCenter:Web")]
public class AuthCenterEndpointOptions
{
    /// <summary>短信验证码发送端点开关（POST {prefix}/sms/send-code）。</summary>
    public bool SmsSendCodeEndpointEnabled { get; set; } = true;

    /// <summary>短信登录端点开关（POST {prefix}/login/sms）。</summary>
    public bool SmsLoginEndpointEnabled { get; set; } = true;

    /// <summary>外部 IdP 登录端点开关（POST {prefix}/login/external/{channelType}——T5 2026-10-09 替代微信登录端点；
    /// body = 参数字典含 code/channel_id 等；Federation 未装配 → 503 EXTERNAL_IDP_NOT_CONFIGURED）。</summary>
    public bool ExternalLoginEndpointEnabled { get; set; } = true;

    /// <summary>密码登录端点开关（POST {prefix}/login/password——V0.9.0 B.9，P1-NEW-2 对称补全）。</summary>
    public bool PasswordLoginEndpointEnabled { get; set; } = true;

    /// <summary>刷新端点开关（POST {prefix}/refresh）。</summary>
    public bool RefreshEndpointEnabled { get; set; } = true;

    /// <summary>登出端点开关（POST {prefix}/logout——需 Bearer 认证）。</summary>
    public bool LogoutEndpointEnabled { get; set; } = true;

    /// <summary>票据换令牌端点开关（POST {prefix}/ticket/exchange）。</summary>
    public bool TicketExchangeEndpointEnabled { get; set; } = true;

    /// <summary>令牌验签快照端点开关（GET {prefix}/verify——已认证内省，Bearer 必需；Oracle P2-3 前缀消歧义）。</summary>
    public bool TokenVerifyEndpointEnabled { get; set; } = true;

    /// <summary>应用授权状态端点开关（GET {prefix}/grants——已认证 Bearer，Bearer 必需）。</summary>
    public bool GrantsEndpointEnabled { get; set; } = true;

    /// <summary>验证码独立校验端点开关（POST {prefix}/sms/verify——匿名，scene 白名单 Login/Register/Bind/Reset）。</summary>
    public bool SmsVerifyEndpointEnabled { get; set; } = true;

    /// <summary>外部 IdP 票据 SPA 兑现端点开关（POST {prefix}/login/ticket——V0.10.0 独立路由，不挂 external 前缀；
    /// 事件取 OpenId 链路"票 → token1"匿名兑换面；验票失败 → 400 TICKET_INVALID / 频控 → 429 RATE_LIMITED + Retry-After）。</summary>
    public bool TicketLoginEndpointEnabled { get; set; } = true;

    /// <summary>OIDC Discovery 最小元数据端点开关（GET {protocolPrefix}/.well-known/openid-configuration——
    /// v0.20.0 P3-4；v4.10.211 / ADR174 起 {protocolPrefix} = OnHostRoot 宿主根 + 模块前缀，默认
    /// <c>/auth/.well-known/openid-configuration</c>，不受 TKWF:Api:RestBasePath 影响；默认 true）。</summary>
    public bool DiscoveryEndpointEnabled { get; set; } = true;

    /// <summary>JWKS 公钥元数据端点开关（GET {protocolPrefix}/jwks——v0.20.0 P3-4；v4.10.211 / ADR174 起
    /// 默认 <c>/auth/jwks</c>，仅导出验证公钥，默认 true）。</summary>
    public bool JwksEndpointEnabled { get; set; } = true;

    /// <summary>标准协议面 master 开关（v0.28.0 §6.2——**默认 false（fail-safe opt-in）**）：
    /// false = legacy Discovery/JWKS 原行为、新标准端点不映射；true = 标准 Discovery/JWKS + 按下列各端点开关映射。
    /// P13：本键仅控 HTTP 暴露面，领域安全判定/配置不受影响（开启前置条件见 AC-DIAG-010~013）。</summary>
    public bool OAuthProtocolEndpointsEnabled { get; set; } = false;

    /// <summary>标准协议面 UserInfo 端点开关（GET/POST {protocolPrefix}/userinfo——仅 master=true 时生效；**默认 false**）。
    /// P13：仅控 HTTP 暴露面，Bearer 验签/scope 裁剪等安全判定归领域。</summary>
    public bool UserInfoEndpointEnabled { get; set; } = false;

    /// <summary>标准协议面令牌内省端点开关（POST {protocolPrefix}/introspect——仅 master=true 时生效；**默认 false**）。
    /// P13：仅控 HTTP 暴露面，客户端认证/Public 客户端拒绝等安全判定归领域。</summary>
    public bool IntrospectEndpointEnabled { get; set; } = false;

    /// <summary>标准协议面令牌撤销端点开关（POST {protocolPrefix}/revoke——仅 master=true 时生效；**默认 false**）。
    /// P13：仅控 HTTP 暴露面，客户端认证/归属校验/黑名单写入等安全判定归领域。</summary>
    public bool RevokeEndpointEnabled { get; set; } = false;

    /// <summary>标准协议面登出端点开关（GET/POST {protocolPrefix}/end_session——仅 master=true 时生效；**默认 false**）。
    /// P13：仅控 HTTP 暴露面，<c>id_token_hint</c> 验签与回跳白名单等安全判定归领域。</summary>
    public bool EndSessionEndpointEnabled { get; set; } = false;

    /// <summary>标准协议面客户端管理端点开关（<c>/admin/clients</c> CRUD + secret 轮换——opt-in 特权运维面；**默认 false**）。
    /// 开启后仍须领域权限 <c>AuthCenter.Clients.Manage</c>（领域 fail-closed 双保险）；
    /// P13：本键只控 HTTP 暴露面，权限判定/secret 一次性返回等安全语义归领域。</summary>
    public bool ClientsAdminEndpointsEnabled { get; set; } = false;

    /// <summary>管理端 API 端点开关（V0.21.0——<c>GET/POST/DELETE /admin/accounts*</c> 6 端点；
    /// **默认 false（opt-in 暴露）**——特权运维面仅在消费方显式开启时挂载；开启后仍须领域权限
    /// <c>AuthCenter.Admin</c>（+ Permissions 启用）方可调用（领域门面 fail-closed 双保险）。
    /// P13：本键只控 HTTP 暴露面，领域安全（权限判定/级联语义）不受影响。</summary>
    public bool AdminAccountsEndpointsEnabled { get; set; } = false;

    /// <summary>业务兑票端点开关（POST {prefix}/login/ticket/redeem——V0.14.0；纯兑票返回 FederatedTicketPayload
    /// 明文 11 字段 + extensions，不建会话不发 token；消费方为 DMP Merchant 后端服务间调用；
    /// 验票失败 → 400 TICKET_INVALID / 冻结禁用 → 400 ACCOUNT_FROZEN|ACCOUNT_DISABLED / 频控 → 429 / 未装配 → 503）。</summary>
    public bool TicketRedeemEndpointEnabled { get; set; } = true;

    /// <summary>标准登录交互步骤 API 暴露面开关（<c>/auth/login-interaction/*</c> 4 端点——v0.26.0 WP-C §6.2；
    /// **默认 false**，仅 master <c>OAuthProtocolEndpointsEnabled=true</c> 时生效）。
    /// P13：仅控 HTTP 暴露面，不改变任何安全判定（同源/频控/统一失败/审计恒执行，领域决策归 <see cref="LoginInteractionOptions"/>）。</summary>
    public bool LoginInteractionEndpointsEnabled { get; set; } = false;

    /// <summary>OAuth 标准协议面授权端点开关（<c>GET {protocolPrefix}/authorize</c>——v0.29.0 2b §4.2；仅 master=true 时生效；**默认 false**）。
    /// P13：仅控 HTTP 暴露面，客户端校验/会话/acr/限流等安全判定归领域。</summary>
    public bool AuthorizeEndpointEnabled { get; set; } = false;

    /// <summary>OAuth 标准协议面令牌端点开关（<c>POST/OPTIONS {protocolPrefix}/token</c>——v0.29.0 2b §4.2；仅 master=true 时生效；**默认 false**）。
    /// P13：仅控 HTTP 暴露面，客户端认证/授权码兑换/refresh 轮换等安全判定归领域。</summary>
    public bool TokenEndpointEnabled { get; set; } = false;

    /// <summary>SCIM 2.0 协议面挂载开关（<c>{hostRoot}/scim/v2/*</c> 9 条路由——v0.27.0 WP-D §2.1/§5.1；**默认 false**）：
    /// false = 不映射 → 404；true 时仍须领域 <c>Scim.AllowedClientIds</c> 非空（AC-DIAG-007 Error）+ 静态 Secret Token 验证 + scope。
    /// P13：仅控 HTTP 暴露面，允许列表/scope/限流/请求体上限等安全判定归领域 <see cref="ScimOptions"/>。</summary>
    public bool ScimEndpointsEnabled { get; set; } = false;

    /// <summary>账号迁移管理端点挂载开关（<c>/api/auth/admin/migration/*</c> 3 条路由——v0.27.0 WP-D §3.3/§5.1；**默认 false**）：
    /// false = 不映射；true 时仍须已认证（<c>RequireAuthorization</c>）+ 领域权限键 + 领域 <c>Migration.Enabled</c>（AC-DIAG-009 Error 门审计装配）。
    /// P13：仅控 HTTP 暴露面，权限/审计/包加密/限流等安全判定归领域 <see cref="MigrationOptions"/>。</summary>
    public bool MigrationEndpointsEnabled { get; set; } = false;
}
