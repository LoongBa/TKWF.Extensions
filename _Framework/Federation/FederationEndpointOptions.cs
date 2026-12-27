using TKW.Framework.Domain;

namespace TKWF.Ext.Federation;

/// <summary>
/// 联邦互联对外端点表现层配置（三层架构重构 T3 装配面——FederationWebExtension 配置分层，AGENTS §8 落地）。
/// <para><b>仅承载 HTTP 暴露面</b>：端点映射开关（<c>RoutePrefix</c> 为历史残留属性〔D-009〕，不参与挂载）——<b>不镜像领域配置</b>
/// （<c>TrustCenterOptions</c>/<c>FederationChannelRegistryOptions</c> 等领域决策在对应领域节——如通道启用、
/// 密钥路径、令牌签发，Web 层不存在对应开关——防"Web 层关掉连接能力/密钥校验"绕过）。</para>
/// <para>端点开关默认 true = 暴露面默认开放；领域错误（如无默认通道 CHANNEL_NOT_FOUND / registry 故障
/// CHANNEL_REGISTRY_UNAVAILABLE / 事件验签失败）由领域门面经 SsoChannelAuthResult.FailReason 机器可读返回，
/// Web 层按映射表转 HTTP 状态码——安全由领域控制。</para>
/// <para>配置节：<c>TKWF:Federation:Web</c>——<c>[Options]</c> 由 SG1 消费方自动绑定（对齐
/// <c>AuthCenterEndpointOptions</c> 先例）。</para>
/// </summary>
[Options("TKWF:Federation:Web")]
public class FederationEndpointOptions
{
    /// <summary>历史残留属性（默认 <c>/feberation</c>；<b>不参与端点挂载，亦非链接组装权威源</b>）。
    /// <para>v4.10.211 / ADR174：协议端点实际挂载固定 = <c>IProtocolEndpointBuilder.OnHostRoot()</c> 宿主根
    /// + <c>[assembly: ExtensionModule("Federation","feberation")]</c> 模块前缀（可由
    /// <c>TKWF:Api:Modules:Federation:Prefix</c> 覆盖，默认 <c>/feberation/*</c>），与
    /// <c>TKWF:Api:RestBasePath</c> 解耦；链接组装单一真源为
    /// <see cref="FederationEventReplyOptions.RoutePrefix"/>（<c>TKWF:Federation:EventReply:RoutePrefix</c>）。</para>
    /// <para>本属性无生产消费点，已登记为存量技术债 D-009（下一迭代断代删除）；原命名空间与端点组语义见
    /// <c>docs/Federation/v0.7.0-对外路由命名空间-开发方案.md</c>。</para></summary>
    public string RoutePrefix { get; set; } = "/feberation";

    /// <summary>登录编排端点开关（POST {prefix}/{platformId}/login · POST {prefix}/{platformId}/login/{channelId}——匿名游客帧）。</summary>
    public bool LoginEndpointEnabled { get; set; } = true;

    /// <summary>JWKS 公钥分发端点开关（GET {prefix}/jwks——匿名公开，信任内核公共密钥分发；跨平台根级不挂平台段）。</summary>
    public bool JwksEndpointEnabled { get; set; } = true;

    /// <summary>平台事件推送接收端点开关（POST {prefix}/{platformId}/event[/{channelId}]——匿名，事件验签由平台库通道内部完成；
    /// channelType 按平台段推导 <c>{PlatformType}_event</c>——修复 HandleEvent null 推导缺陷）。</summary>
    public bool EventEndpointEnabled { get; set; } = true;

    /// <summary>子应用发起端点开关（POST {prefix}/authorize/start——匿名 + 建议消费方装配 RateLimitingWebExtension IP 限流，Oracle 条件 5）。</summary>
    public bool AuthorizeEndpointEnabled { get; set; } = true;

    /// <summary>OAuth 回调落地端点开关（GET {prefix}/{platformId}/oauth[/{channelId}]/callback——匿名，平台 IdP 302 回调落点；须 GET——IdP 重定向语义，Oracle 条件 1）。</summary>
    public bool OauthCallbackEndpointEnabled { get; set; } = true;

    /// <summary>Platform 登录态签发端点开关（POST {prefix}/trust/issue——已认证 Bearer token1；direct 模式；须 AuthCenterWebExtension 同装配）。</summary>
    public bool TrustIssueEndpointEnabled { get; set; } = true;

    /// <summary>子应用兑现端点开关（POST {prefix}/identity/claim——匿名 + 子应用 credential 鉴权；统一 401 防枚举，Oracle 条件 4）。</summary>
    public bool IdentityClaimEndpointEnabled { get; set; } = true;

    /// <summary>
    /// <b>测试端点开关（默认 false——生产禁用，联调/本地验证用）</b>：
    /// GET {prefix}/{platformId}/test/{channelId}/{ticket}——匿名兑现密封票据并返回载荷
    /// （FederatedIdentity：uid/channelId/openid，channel_id 取自签入载荷），
    /// 供微信图文消息落地页（UserH5 未就绪前）验证 ticket 签发→消费闭环。生产必须关闭
    /// （匿名兑现端点不应暴露于公网——ticket 虽 32 字节高熵不可枚举，但属调试面）。</summary>
    public bool TestTicketEndpointEnabled { get; set; } = false;

    /// <summary>
    /// <b>免登落地端点开关（默认 false——v0.12.0 排他单模型登录闭环）</b>：
    /// GET {prefix}/land/{ticket}——匿名兑现密封票据 → 经
    /// <c>TKWF.Ext.AuthCenter.IExternalTicketLoginService</c> 免登登录
    /// （openid 级票据实时回查 uid → 建会话）→ 302 到落地页；失败 → 4xx 机器可读错误码。
    /// 与 <see cref="TestTicketEndpointEnabled"/> 区别：本端点建立真实会话（生产可用），
    /// 测试端点仅显示载荷（调试面）。</summary>
    public bool LandEndpointEnabled { get; set; } = false;

    /// <summary>
    /// <b>免登落地页重定向地址（默认 null → 302 本服务根路径 /）</b>：<c>GET /land/{ticket}</c>
    /// 兑换票据成功后的 302 目标（消费方前端 SPA 首页，如 <c>https://admin.example.com</c>）。
    /// 绝对 URL 须为消费方自有域（防开放重定向——非本服务域须在消费方装配层校验白名单）。
    /// <b>两步登录闭环</b>：本端点只验证票据（RedeemAsync 原子取回，失败 404/400）→ 302 携带
    /// <c>?ticket=&amp;uid=</c> → 消费方落地页用 ticket 调自有免登兑现接口（如
    /// <c>POST /login/ticket</c>）完成建会话——依赖方向保持 Federation → Abstractions，
    /// 不引 AuthCenter 实现库门面。</summary>
    public string? LandRedirectUrl { get; set; }
}