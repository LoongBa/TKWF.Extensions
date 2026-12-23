using System;
using TKW.Framework.Domain;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心对内端点表现层配置（V0.6.0 归层迭代 T4——配置分层原则 AGENTS §8 落地）。
/// <para><b>仅承载 HTTP 暴露面</b>：路由前缀 + 端点映射开关——<b>不镜像领域配置</b>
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
    /// <summary>对内端点路由前缀（v0.20.0 Phase 3：12 个认证 REST 端点 + 2 个元数据协议端点（Discovery/JWKS）挂此前缀下）。
    /// ⚠️ B3a/B3b（MapGenerated 生成化）起<b>不再生效</b>——组路径 = <c>TKWF:Api:RestBasePath</c>（缺省 /api）+ <c>TKWF:Api:Modules:AuthCenter:Prefix</c>
    /// （缺省回退程序集 [assembly: ExtensionModule("AuthCenter","auth")] 默认前缀）。属性保留避免配置绑定断裂（文档化）。</summary>
    [Obsolete("MapGenerated 下由 TKWF:Api:Modules:AuthCenter:Prefix 控制，本属性不再生效")]
    public string RoutePrefix { get; set; } = "/api/auth";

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
    /// 事件取 OpenId 链路"票 → token1"匿名兑换面；验票失败 → 400 TICKET_INVALID / 频控 → 429 TICKET_RATE_LIMITED）。</summary>
    public bool TicketLoginEndpointEnabled { get; set; } = true;

    /// <summary>OIDC Discovery 最小元数据端点开关（GET {prefix}/.well-known/openid-configuration——v0.20.0 P3-4；默认 true）。</summary>
    public bool DiscoveryEndpointEnabled { get; set; } = true;

    /// <summary>JWKS 公钥元数据端点开关（GET {prefix}/jwks——v0.20.0 P3-4；仅导出验证公钥，默认 true）。</summary>
    public bool JwksEndpointEnabled { get; set; } = true;

    /// <summary>管理端 API 端点开关（V0.21.0——<c>GET/POST/DELETE /admin/accounts*</c> 6 端点；
    /// **默认 false（opt-in 暴露）**——特权运维面仅在消费方显式开启时挂载；开启后仍须领域权限
    /// <c>AuthCenter.Admin</c>（+ Permissions 启用）方可调用（领域门面 fail-closed 双保险）。
    /// P13：本键只控 HTTP 暴露面，领域安全（权限判定/级联语义）不受影响。</summary>
    public bool AdminAccountsEndpointsEnabled { get; set; } = false;

    /// <summary>业务兑票端点开关（POST {prefix}/login/ticket/redeem——V0.14.0；纯兑票返回 FederatedTicketPayload
    /// 明文 11 字段 + extensions，不建会话不发 token；消费方为 DMP Merchant 后端服务间调用；
    /// 验票失败 → 400 TICKET_INVALID / 冻结禁用 → 400 ACCOUNT_FROZEN|ACCOUNT_DISABLED / 频控 → 429 / 未装配 → 503）。</summary>
    public bool TicketRedeemEndpointEnabled { get; set; } = true;
}
