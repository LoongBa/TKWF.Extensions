using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Hosting;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Ticket;
using TKW.Framework.Domain.Web.Extensions;
using TKWF.Ext.TrustCenter;

namespace TKWF.Ext.Federation;

/// <summary>
/// 联邦互联 Web 装配扩展（三层架构重构 T3 装配面——Federation 对外连接层 <c>/{prefix}/*</c> 端点；v4.10.45
/// Web 装配钩子 ADR87/D22/G18）——自描述 Web 装配需求，消费方 <c>UseWebExtensions</c> 一次声明。
/// <para>锚点：默认 <see cref="MiddlewareAnchor.AfterRouting"/>（纯端点装配，无中间件——<see cref="ConfigureMiddleware"/>
/// 空实现）。端点均为匿名（<c>AllowAnonymous</c>）——对外连接面（平台回调/公共 JWKS），
/// 不经 HttpAuthentication 认证（<b>v4.10.76 起框架自动排除</b>：<c>HttpAuthenticationMiddleware&lt;TUserInfo&gt;</c>
/// 锚点后移 AfterRouting 读端点 <c>IAllowAnonymous</c> 元数据——本扩展所有端点
/// <c>AllowAnonymous</c>（除 trust/issue）自动免 HttpAuth 认证，<b>消费方零配置</b>，不再需要
/// <c>HttpAuth.ExcludedPathPrefixes.Add(...)</c>；详见 <c>docs/v4.10.76-HttpAuth匿名端点排除机制-开发方案.md</c>）。</para>
/// <para>领域自治（G18 §3）：<see cref="ISsoLogin"/>/<see cref="ISsoChannelFactory"/> 等领域门面留 Domain 钩子
/// <see cref="FederationExtensionInitializer{TUserInfo}"/> 注册（AddConstructibleService 守卫工厂）——本 Web
/// 钩子仅宿主注册（端点映射 + 端点 Options），handler 经游客帧 <c>guest.Use&lt;门面&gt;()</c> 帧内解析。</para>
/// <para>配置分层（AGENTS §8）：领域决策在 <see cref="FederationChannelRegistryOptions"/>（TKWF:Federation:ChannelRegistry——
/// 通道启用/加密密钥路径）/ TrustCenter（TKWF:TrustCenter——令牌签发/密钥路径）不动；暴露面（端点开关）在
/// <see cref="FederationEndpointOptions"/>（TKWF:Federation:Web——不镜像领域配置，无路由前缀属性；
/// 挂载固定 = <c>OnHostRoot()</c> 宿主根 + 模块前缀，出站链接组装唯一真源 = <see cref="FederationEventReplyOptions.RoutePrefix"/>）。</para>
/// <para><b>端点（平台集成面 6 + 信任/委托面 4，对外路由命名空间 2026-10-11——/sso → /feberation + 平台段）</b>：
/// <c>POST {prefix}/{platformId}/login[/{channelId}]</c>（平台段 Ordinal 校验 + B 守卫；无 channelId 单通道降级 → 精确选区）——
/// body/route 传参数（code 等）→ <c>SsoChannelAuthContext</c> → <see cref="SsoChannelAuthResult"/> JSON；
/// <c>GET {prefix}/jwks</c>——JWKS 公钥分发（信任内核职责，经 <see cref="IToken2Service.GetJwksJson"/>；跨平台根级）；
/// <c>POST {prefix}/{platformId}/event[/{channelId}]</c>——平台事件推送接收（端点只中转：原始 body 包参数字典
/// <c>{"__raw": ..., "channel_id": ...}</c> → <see cref="ISsoChannelFactory.CreateAsync"/> 构造（channelType 按平台段推导
/// <c>{PlatformType}_event</c>——缺陷修复）→ <c>channel.AuthenticateAsync</c>——事件验签由平台库通道实现内部完成，一票否决）；
/// <b>子应用消费方委托（<see cref="ISsoSubAppBridge"/> 编排）</b>：<c>POST {prefix}/authorize/start</c>（匿名——
/// 发起外部认证，redirect 白名单 + state 票据 + 通道授权 URL 构造）、<c>GET {prefix}/{platformId}/oauth[/{channelId}]/callback</c>
/// （匿名——平台 IdP 302 回调落点，验 state → 认证 → 签 accesscode → 302 跳回子应用；<b>须 GET</b>——IdP 重定向语义）、
/// <c>POST {prefix}/trust/issue</c>（<b>已认证</b> Bearer token1——direct 模式 Platform 登录态签发；须 AuthCenterWebExtension
/// 同装配）、<c>POST {prefix}/identity/claim</c>（匿名 + 子应用 credential——兑现 accesscode 原子取回，统一 401 防枚举）。</para>
/// <para>⚠️ 装配约束：须与 <c>UseWebSession</c> 同装配（ContextExtraction 阶段 2 写游客 DomainUser——
/// 匿名端点 handler 经游客帧 <c>guest.Use&lt;门面&gt;()</c> 调用守卫工厂门面；未装配 → 抛守卫 = 正确 fail
/// 非静默降级）。<c>trust/issue</c> 端点另须 <c>AuthCenterWebExtension</c> 同装配（已认证帧写入
/// <c>Items["DomainUser"]</c>——Platform 档位④自然满足）。</para>
/// <para><b>authorize 端点说明（ADR-Federation-子应用委托授权URL构造契约化，2026-10-11 反转）</b>：既有
/// "契约无 BuildAuthorizeUrl——不臆造契约，授权链接构造归平台库/消费方"（N3 P1-3）决策被有意推翻——
/// 多子应用统一协议的 authorize/start 端点须通道实现构造授权 URL（<see cref="ISsoChannel.BuildAuthorizeUrlAsync"/>
/// DIM 默认 null，非破坏）；state 归本层（签名票据，AES-GCM Federation 密钥——Oracle 条件 3）。</para>
/// </summary>
/// <typeparam name="TUserInfo">消费方用户类型。</typeparam>
public sealed class FederationWebExtension<TUserInfo> : IWebExtension
    where TUserInfo : class, IUserInfo, new()
{
    /// <summary>端点 Options 编程式配置（可选）——后于配置节 <c>TKWF:Federation:Web</c> 应用。</summary>
    public Action<FederationEndpointOptions>? ConfigureOptions { get; set; }

    /// <summary>宿主注册（Build 前立即执行；configure 委托先于本方法——实例属性已就绪，零延迟闭包）。</summary>
    public void ConfigureServices(IServiceCollection services)
    {
        // 仅宿主注册：端点 Options（领域门面注册归 FederationExtensionInitializer——零重复）
        services.AddOptions<FederationEndpointOptions>();
        if (ConfigureOptions is not null)
            services.Configure(ConfigureOptions);
    }

    /// <summary>中间件锚点——纯端点装配无中间件；声明 AfterRouting（UseRouting 之后端点映射前，
    /// 对齐 NotificationsHub/HealthCheck 纯端点 WebExtension 先例），仅文档语义（空桶零副作用）。</summary>
    public MiddlewareAnchor MiddlewareAnchor => MiddlewareAnchor.AfterRouting;

    /// <summary>中间件挂载——纯端点装配，无中间件。</summary>
    public void ConfigureMiddleware(IApplicationBuilder app, DomainWebOptions options) { }

    /// <summary>协议适配端点声明（Oracle C+E 2026-10-24——ConfigureEndpoints 删除，F13）——对外连接层
    /// 宿主根 + 模块前缀 <c>/feberation/*</c> 端点（平台集成面 6 端点 + 信任/委托面 4 端点，对外路由命名空间
    /// 2026-10-11——/sso → /feberation 语义化 + 二级平台段），开关经 <see cref="FederationEndpointOptions"/> 可配置；挂载根固定为宿主根 + 模块前缀，不由此 Options 的路径属性决定。
    /// <para>v4.10.211 / ADR174：全部声明为稳定外部协议契约（第三方平台回调/事件/SSO 回调），经
    /// <see cref="IProtocolEndpointBuilder.OnHostRoot"/> 挂宿主根 + <c>[ExtensionModule("Federation","feberation")]</c>
    /// 模块前缀，与 <c>TKWF:Api:RestBasePath</c> 解耦；普通 <c>MapGenerated</c> 端点不动。</para>
    /// 经窄接口 <see cref="IProtocolEndpointBuilder"/> 声明（路由模板为数据、可配动词/授权；前缀拼接归框架
    /// Module 前缀模型——R2-3 无 builder 门禁保持，扩展不见 IEndpointRouteBuilder/RouteGroupBuilder）；
    /// 端点开关读 <see cref="FederationEndpointOptions"/>（经 <see cref="IProtocolEndpointBuilder.ServiceProvider"/> 解析）。</summary>
    public void DeclareProtocolEndpoints(IProtocolEndpointBuilder builder)
    {
        var endpointOptions = ResolveOptions(builder.ServiceProvider);
        var hostRoot = builder.OnHostRoot();

        // ── 平台集成面（二级 = 平台族 PlatformType，三级 = 端点组，四级 = 通道实例；平台段 Ordinal 校验防跨平台错配） ──
        if (endpointOptions.LoginEndpointEnabled)
        {
            hostRoot.Map("/{platformId}/login", "POST").WithHandler(HandleSsoLogin);
            hostRoot.Map("/{platformId}/login/{channelId}", "POST").WithHandler(HandleSsoLogin);
        }
        if (endpointOptions.EventEndpointEnabled)
        {
            hostRoot.Map("/{platformId}/event", "POST").WithHandler(HandleEvent);
            hostRoot.Map("/{platformId}/event/{channelId}", "POST").WithHandler(HandleEvent);
            // 微信 URL 验证握手（GET——微信后台服务器配置验证契约：signature/msg_signature+timestamp+nonce+echostr）
            hostRoot.Map("/{platformId}/event", "GET").WithHandler(HandleEvent);
            hostRoot.Map("/{platformId}/event/{channelId}", "GET").WithHandler(HandleEvent);
        }
        if (endpointOptions.OauthCallbackEndpointEnabled)
        {
            hostRoot.Map("/{platformId}/oauth/callback", "GET").WithHandler(HandleOAuthCallback);
            hostRoot.Map("/{platformId}/oauth/{channelId}/callback", "GET").WithHandler(HandleOAuthCallback);
        }

        // ── 信任/委托面（跨平台，根级——不挂平台段） ──
        if (endpointOptions.JwksEndpointEnabled)
            hostRoot.Map("/jwks", "GET").WithHandler(HandleJwks);
        if (endpointOptions.AuthorizeEndpointEnabled)
            hostRoot.Map("/authorize/start", "POST").WithHandler(HandleAuthorizeStart);
        if (endpointOptions.TrustIssueEndpointEnabled)
            // 已认证端点（不经 AllowAnonymous）——RequireAuthorization 追加认证要求
            hostRoot.Map("/trust/issue", "POST", allowAnonymous: false).RequireAuthorization().WithHandler(HandleTrustIssue);
        if (endpointOptions.IdentityClaimEndpointEnabled)
            hostRoot.Map("/identity/claim", "POST").WithHandler(HandleIdentityClaim);

        // 测试端点（默认关——生产禁用；联调验证 ticket 闭环用）——对齐正常端点风格：平台段 + 通道段 + ticket 段
        if (endpointOptions.TestTicketEndpointEnabled)
            hostRoot.Map("/{platformId}/test/{channelId}/{ticket}", "GET").WithHandler(HandleTestTicket);

        // 免登落地端点（v0.12.0 排他单模型登录闭环——默认关，消费方按需启用）——匿名兑现票据 → 免登登录 → 302
        if (endpointOptions.LandEndpointEnabled)
            hostRoot.Map("/land/{ticket}", "GET").WithHandler(HandleLandTicket);
    }

    // ─────────────────────────── 端点处理器（匿名游客帧） ───────────────────────────

    /// <summary>登录编排（POST {prefix}/{platformId}/login[ /{channelId}]）——body/route 传 channelId + 参数（code 等）→
    /// <see cref="ISsoLogin"/> 门面 → <see cref="SsoChannelAuthResult"/> JSON；平台段 Ordinal 校验（防跨平台错配）+ B 守卫
    /// （多通道 + 省略 channelId → CHANNEL_REQUIRED，Oracle 评审条件 1）；FailReason 映射
    /// （CHANNEL_NOT_FOUND→404 / CHANNEL_REQUIRED→400 / CHANNEL_REGISTRY_UNAVAILABLE→503 / 其他业务码→400）；异常包裹（非取消）→ 503。</summary>
    private static async Task<IResult> HandleSsoLogin(HttpContext ctx, string platformId, string? channelId, [FromBody] SsoLoginWebRequest req, CancellationToken ct)
    {
        var registry = GetGuest(ctx).Use<IChannelRegistry>();
        var (cfg, failReason) = await ResolveChannelAsync(registry, platformId, channelId, ct);
        if (cfg is null)
            return MapFailReason(failReason);

        var context = new SsoChannelAuthContext(req.Parameters ?? new Dictionary<string, string?>());
        SsoChannelAuthResult result;
        try
        {
            // 已解析出具体通道实例（cfg.ChannelId）——精确选区（多通道守卫在 ResolveChannelAsync，单通道默认降级归一内部键）
            result = await GetGuest(ctx).Use<ISsoLogin>().LoginAsync(cfg.ChannelId, context, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 门面未拦截的异常（领域门面应收敛——兜底 registry 故障语义）
            return Results.Json(new ErrorResponse("CHANNEL_REGISTRY_UNAVAILABLE", null),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (result.Success)
            return Results.Ok(result);

        return MapFailReason(result.FailReason);
    }

    /// <summary>JWKS 公钥分发（GET {prefix}/jwks）——信任内核公共密钥分发（kid + x/y 坐标，RFC 7517），匿名公开。</summary>
    private static IResult HandleJwks(HttpContext ctx)
        => Results.Text(GetGuest(ctx).Use<IToken2Service>().GetJwksJson(), contentType: "application/json");

    /// <summary>平台事件推送接收（POST {prefix}/{platformId}/event[/{channelId}]）——端点只中转：原始 body 包参数字典
    /// （<c>{"__raw": rawBody, "channel_id": channelId}</c>）+ <b>透传 query 参数</b>（msg_signature/signature/
    /// timestamp/nonce/echostr——微信验签参数在 URL query，现有缺陷修复）→ 构造通道 → AuthenticateAsync 验签
    /// （平台库通道内部完成，一票否决）→ <b>事件编排</b>（uid 只读查询 + 平台化回复 + handler first-non-null-wins）
    /// → <b>微信 XML 被动回复</b>（text/xml——微信要求 XML 回复，JSON 致"服务暂不可用"）。
    /// <para><b>缺陷修复（2026-10-11 对外路由命名空间）</b>：channelType 按平台段推导 <c>{cfg.PlatformType}_event</c>
    /// 精确匹配 <c>*_event</c> 通道模板——原 <c>CreateAsync(channelId, null)</c> 走 null 分支（IsOAuthChannel
    /// 白名单仅 <c>*_oauth/*_oidc</c>）致 event 通道不可达（双注册错选 OAuth 通道 / 单注册 404）。</para>
    /// <para><b>URL 验证握手（echostr——微信回调 URL 验证契约，GET）</b>：query 含 echostr 即验证请求 →
    /// 通道 <c>VerifyUrlAsync</c> 双模式验签（安全 msg_signature 4 参 + AES 解密 echostr / 明文 signature 3 参）
    /// → 回显明文 echostr（text/plain）。安全模式回显密文必失败（微信后台统一"token 验证失败"）。</para>
    /// <para><b>门扩展（I2-2 2026-11-09，§3.6——DingTalk check_url 可达 + 业务事件恒回加密信封，P1-1/P1-2/P1-5）</b>：
    /// 非 echostr 门入站（POST 业务/check_url）<b>先试 <c>channel.VerifyUrlAsync</c></b>——WeChat/WeCom 无 echostr →
    /// 通道守卫 null 秒退（行为零变化，每笔 POST 多一次方法调用——P1-4 开销已声明）；<b>DingTalk 任意合法入站
    /// （check_url 或业务事件）→ 加密 JSON 应答信封</b>（P0-2，非明文 success）——保存供<b>段 4 恒回信封</b>（不短路，
    /// 业务事件仍落回 AuthenticateAsync→OrchestrateAsync 编排路径，P1-5 分派语义）；验签/解密失败/缺参 → null →
    /// 既有失败语义（400）。编排后对 <c>cfg.PlatformType == "dingtalk"</c> 恒回段 1 保存的加密信封
    /// （<c>application/json</c>）——<b>handler 回复被忽略</b>（钉钉协议不承载业务自由文本，P1-1）；WeChat/WeCom
    /// 保持既有回显（handler reply / 200 空兜底）。</para>
    /// <para><b>微信 5 秒超时约束（外部身份联邦 E3）</b>：handler 委托为空 → 200 空回复（text/xml）兜底——
    /// 异步客服消息机制归 Phase 2/消费方（本端点不实现客服 API）。</para></summary>
    private static async Task<IResult> HandleEvent(HttpContext ctx, string platformId, string? channelId, CancellationToken ct)
    {
        var logger = ctx.RequestServices.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>()
            .CreateLogger("Federation.Web.Event");
        logger.LogInformation("微信事件端点收到请求：Method={Method} Path={Path} PlatformId={PlatformId} ChannelId={ChannelId}",
            ctx.Request.Method, ctx.Request.Path, platformId, channelId ?? "");

        var registry = GetGuest(ctx).Use<IChannelRegistry>();
        var (cfg, failReason) = await ResolveChannelAsync(registry, platformId, channelId, ct);
        if (cfg is null)
        {
            // 审核 P2-15：GET echostr（微信后台 URL 验证）不受 S2/S3 降级影响——未知/停用通道按原错误码返回，
            // 否则 200 空会让「服务器配置验证」静默失败、运维无从排障。
            var isUrlVerification = HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Query.ContainsKey("echostr");
            if (isUrlVerification)
            {
                logger.LogWarning("微信事件端点 URL 验证请求通道解析失败：PlatformId={PlatformId} ChannelId={ChannelId} FailReason={FailReason}",
                    platformId, channelId ?? "", failReason ?? "");
                return MapFailReason(failReason);
            }

            // D03 §4.3 降级分级（S2/S3）——微信语义：非 200 会重试（重试风暴），故停用/未知通道按 200 空回复；
            // 提示文案的 XML 信封由平台库 + handler 层渲染（主包不构造 XML，见 FederationEventReplyOptions）。
            // 审核 P1-3：S2 开关与 S3 文案经运营配置面（IOperationsConfigQuery）DB 优先 → Options 兜底（单一事实源）
            var replyOptions = ResolveEventReplyOptions(ctx.RequestServices);
            var opsConfig = await ResolveOperationsConfigAsync(ctx, ct);
            if (string.Equals(failReason, "CHANNEL_DISABLED", StringComparison.Ordinal))
            {
                var replyText = opsConfig?.ReplyText?.DisabledChannelReplyTemplate ?? replyOptions.DisabledChannelReplyTemplate;
                logger.LogWarning("微信事件端点通道停用（S3）：PlatformId={PlatformId} ChannelId={ChannelId} 应提示文案={ReplyText}",
                    platformId, channelId ?? "", replyText);
                return Results.Text("", contentType: "text/xml");
            }
            var unknownReplyEnabled = opsConfig?.UnknownChannelReplyEnabled ?? replyOptions.UnknownChannelReplyEnabled;
            if (string.Equals(failReason, "CHANNEL_NOT_FOUND", StringComparison.Ordinal) && unknownReplyEnabled)
            {
                logger.LogWarning("微信事件端点未知通道（S2，已开启静默 200）：PlatformId={PlatformId} ChannelId={ChannelId}",
                    platformId, channelId ?? "");
                return Results.Text("", contentType: "text/xml");
            }
            logger.LogWarning("微信事件端点通道解析失败：PlatformId={PlatformId} ChannelId={ChannelId} FailReason={FailReason}",
                platformId, channelId ?? "", failReason ?? "");
            return MapFailReason(failReason);
        }
        logger.LogInformation("微信事件端点通道解析成功：ChannelId={ChannelId} PlatformType={PlatformType}",
            cfg.ChannelId, cfg.PlatformType);

        string rawBody;
        using (var reader = new StreamReader(ctx.Request.Body))
            rawBody = await reader.ReadToEndAsync(ct);

        // 参数字典：原始 body __raw + channel_id + query 透传（微信验签参数在 URL query——现有缺陷修复）
        var parameters = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["__raw"] = rawBody,
            ["channel_id"] = cfg.ChannelId,
        };
        foreach (var (key, value) in ctx.Request.Query)
            parameters[key] = value.ToString();
        // 本站点请求基址（scheme://host）——服务端可信填充，<b>最后写覆盖 query</b>（防伪造回调域——
        // 对齐 HandleAuthorizeStart 同款注入语义：攻击者 query 注入 ?base_url= 不得覆盖服务端权威值）；
        // handler 签票链接第三级基址兜底（ChannelBaseUrls → TestTicketEndpointBaseUrl → 本值）
        parameters["base_url"] = $"{ctx.Request.Scheme}://{ctx.Request.Host}";

        ISsoChannel? channel;
        try
        {
            // 按平台段推导 channelType（权威 = cfg.PlatformType，非路由段）——精确匹配 *_event 模板（缺陷修复）
            channel = await GetGuest(ctx).Use<ISsoChannelFactory>().CreateAsync(cfg.ChannelId, $"{cfg.PlatformType}_event", ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Results.Json(new ErrorResponse("CHANNEL_REGISTRY_UNAVAILABLE", null),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        if (channel is null)
            return Results.Json(new ErrorResponse("CHANNEL_NOT_FOUND", null),
                statusCode: StatusCodes.Status404NotFound);

        try
        {
            // URL 验证握手（GET——微信后台服务器配置验证契约，query 含 echostr 即验证请求）：
            // 通道 VerifyUrlAsync 双模式验签（安全 msg_signature 4 参 + AES 解密 echostr / 明文 signature 3 参）
            // → 回显明文 echostr（text/plain）。必须在 AuthenticateAsync 之前——验证请求无 msg_encrypt，
            // 走事件验签（要求 msg_encrypt）会被参数检查拦截（WECHAT_EVENT_PARAMS_MISSING）。
            if (parameters.TryGetValue("echostr", out var echo) && !string.IsNullOrEmpty(echo))
            {
                var echoPlain = await channel.VerifyUrlAsync(new ChannelInboundContext(parameters), ct);
                return echoPlain is null
                    ? Results.BadRequest(new ErrorResponse("WECHAT_URL_VERIFY_FAILED", null))
                    : Results.Text(echoPlain, contentType: "text/plain");
            }

            // 段 1（新增——门扩展，§3.6）：非 echostr 门入站（POST 业务/check_url）→ 先试 VerifyUrlAsync。
            // WeChat/WeCom：无 echostr → 通道守卫 null 秒退（行为零变化，每笔 POST 多一次方法调用——P1-4 已声明）；
            // DingTalk：任意合法入站（check_url 或业务事件）→ 加密 JSON 应答信封（P0-2）——保存供段 4 恒回，不短路
            //（业务事件仍落回 AuthenticateAsync→OrchestrateAsync 编排路径，P1-5 分派语义）；
            // 验签/解密失败/缺参 → null → 段 2 既有失败语义。
            string? dingTalkEnvelope = null;
            try
            {
                var urlVerify = await channel.VerifyUrlAsync(new ChannelInboundContext(parameters), ct);
                if (!string.IsNullOrEmpty(urlVerify)
                    && string.Equals(cfg.PlatformType, "dingtalk", StringComparison.Ordinal))
                {
                    dingTalkEnvelope = urlVerify;   // 加密应答信封——段 4 回显
                }
                // 非 dingtalk 平台：VerifyUrlAsync 结果忽略（POST 场景守卫 null——行为零变化）
            }
            catch (Exception) when (ct.IsCancellationRequested is false)
            {
                // 通道侧已 catch 归一 null；此处兜底不阻断事件路径（防通道实现回归抛异常炸端点）
            }

            // 验签（信任根一票否决——平台库通道内部完成）；失败 → FailReason 映射 4xx
            var result = await channel.AuthenticateAsync(new SsoChannelAuthContext(parameters), ct);
            if (!result.Success)
                return Results.BadRequest(new ErrorResponse(result.FailReason ?? "AUTHENTICATION_FAILED", null));

            // 已验签外部身份（供编排 uid 只读查询——评审 F7：GetByExternalIdAsync 只读不建号）
            parameters["external_user_id"] = result.ExternalUserId ?? "";

            // 事件编排（uid 只读查询 + 平台化回复 + handler first-non-null-wins）→ 微信 XML 被动回复（text/xml）
            var reply = await GetGuest(ctx).Use<IEventOrchestrator>()
                .OrchestrateAsync(cfg.ChannelId, $"{cfg.PlatformType}_event", new ChannelInboundContext(parameters), ct);

            // 段 4（新增——P1-1）：DingTalk 恒回加密应答信封（handler 回复被忽略——钉钉协议不承载业务自由文本；
            // check_url/组织事件经 P1-2 放行 success(null) 亦达此处——200 加密信封闭环，不再 400）
            if (string.Equals(cfg.PlatformType, "dingtalk", StringComparison.Ordinal) && !string.IsNullOrEmpty(dingTalkEnvelope))
                return Results.Text(dingTalkEnvelope, contentType: "application/json");

            // 平台化回复（微信 XML text/xml）/ 空回复 200 兜底（微信 5 秒超时——异步客服消息归 Phase 2/消费方）
            return reply is null
                ? Results.Text("", contentType: "text/xml")
                : Results.Text(reply.Content, reply.ContentType);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Results.Json(new ErrorResponse("CHANNEL_REGISTRY_UNAVAILABLE", null),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    // ─────────────────────────── 子应用消费方委托端点（ISsoSubAppBridge 编排，2026-10-11） ───────────────────────────

    /// <summary>发起外部认证（POST {prefix}/authorize/start，匿名）——<see cref="ISsoSubAppBridge.StartAsync"/>：
    /// redirect 白名单 + state 票据 + 通道授权 URL 构造。CallbackBaseUrl 由本 handler 服务端可信填充为
    /// <b>回调端点全 URL</b>（{mount}/{platformId}/oauth[/{channelId}]/callback——挂载前缀从当前请求路径 Ordinal
    /// 推导 + platformId 经 channel registry 选区；OAuth redirect_uri 落点，防子应用伪造回调域）。
    /// 建议消费方对前缀配 RateLimitingWebExtension IP 限流（Oracle 条件 5——匿名端点防滥用）。</summary>
    private static async Task<IResult> HandleAuthorizeStart(HttpContext ctx, [FromBody] AuthorizeStartRequest req, CancellationToken ct)
    {
        // ① 挂载前缀推导（P0-1 闭环）——不经配置属性（D-009 清理后 Web Options 无路由前缀；
        //    链接组装唯一真源 = FederationEventReplyOptions.RoutePrefix，默认 /feberation）：
        //    端点实际挂载 = v4.10.211 / ADR174 宿主根（OnHostRoot）+ [assembly: ExtensionModule("Federation","feberation")]
        //    = /feberation/...（宿主 PathBase 自动叠加，与 TKWF:Api:RestBasePath 解耦）。handler 仅在被挂载的
        //    authorize/start 端点上被调用 → 当前请求路径恒为 {mount}/authorize/start——Ordinal 去除尾部
        //    /authorize/start 段即真实挂载前缀（含 PathBase），与回调侧（HandleOAuthCallback 当前请求 URL 注入）
        //    天然逐字节一致。
        var mountPrefix = (ctx.Request.PathBase + ctx.Request.Path).Value![..^"/authorize/start".Length];

        // ② platformId 解析（P1-2 闭环）——channel registry 选区（GetByAliasOrIdAsync 双键 / 默认通道降级，
        //    语义对齐回调侧 ResolveChannelAsync：多活跃通道省略 channelId → CHANNEL_REQUIRED、0 活跃 →
        //    CHANNEL_NOT_FOUND、==1 → 唯一通道——无通道段形态 /{platformId}/oauth/callback 仍需 platformId 段；
        //    解析失败拒绝授权 fail-closed）
        var registry = GetGuest(ctx).Use<IChannelRegistry>();
        ChannelConfig? channel;
        if (!string.IsNullOrWhiteSpace(req.ChannelId))
        {
            channel = await registry.GetByAliasOrIdAsync(req.ChannelId, ct);   // 双键：alias/内部键
            if (channel is null)
                return MapFailReason("CHANNEL_NOT_FOUND");
            if (!channel.IsEnabled)
                return MapFailReason("CHANNEL_DISABLED");
        }
        else
        {
            var active = (await registry.GetAllAsync(ct)).Where(c => c.IsEnabled).ToList();
            if (active.Count != 1)
                return MapFailReason(active.Count == 0 ? "CHANNEL_NOT_FOUND" : "CHANNEL_REQUIRED");
            channel = active[0];
        }

        // ③ 回调端点全 URL 落点（B4 收口——请求体 CallbackBaseUrl 值仍被覆盖为服务端可信回跳目标）：
        //    完整落点 {mount}/{platformId}/oauth[/{channelId}]/callback（契约注释 ISsoSubAppBridge.cs L48-49
        //    预期形态）；发起侧 ChannelId 已知则带通道段（精确选区），null（默认通道）则无通道段形态
        //    （回调侧单活跃降级同语义）。该 URL 仅供 IdP 回跳与换取校验，与开放重定向无关（子应用回跳仍经 state 票据）。
        string callbackPath = $"{mountPrefix}/{channel.PlatformType}/oauth"
            + (!string.IsNullOrWhiteSpace(req.ChannelId) ? $"/{req.ChannelId}/callback" : "/callback");
        var request = req with
        {
            CallbackBaseUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}{callbackPath}",
        };
        var result = await GetGuest(ctx).Use<ISsoSubAppBridge>().StartAsync(request, ct);
        if (!result.Success)
            return MapFailReason(result.FailReason);
        return Results.Ok(new { authorize_url = result.AuthorizeUrl, state = result.State });
    }

    /// <summary>OAuth 回调落地（GET {prefix}/{platformId}/oauth[/{channelId}]/callback，匿名——<b>GET</b>：IdP 302 重定向语义，
    /// Oracle 条件 1）——query 包参数字典后 <b>服务端可信注入</b>（redirect_uri = 当前请求完整 URL，覆盖 query 伪造值——
    /// QQ-1/AL-1 P0 修复 + auth_code → code 归一，支付宝进程语义）→ <see cref="ISsoSubAppBridge.CompleteOAuthAsync"/>
    /// （验 state 票据 → ISsoLogin 纯通道认证 → 签 accesscode expectedClaimant=app_id）→ 302 跳回子应用（code + sub_state）。
    /// 无通道段形态（{prefix}/{platformId}/oauth/callback）→ 单通道降级 / 多通道 CHANNEL_REQUIRED（B 守卫，Oracle 评审条件 1）。</summary>
    private static async Task<IResult> HandleOAuthCallback(HttpContext ctx, string platformId, string? channelId, CancellationToken ct)
    {
        var registry = GetGuest(ctx).Use<IChannelRegistry>();
        var (cfg, failReason) = await ResolveChannelAsync(registry, platformId, channelId, ct);
        if (cfg is null)
            return MapFailReason(failReason);

        var parameters = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in ctx.Request.Query)
            parameters[key] = value.ToString();
        // 服务端可信注入（对齐 HandleEvent base_url L243-245 + HandleAuthorizeStart 同款注入语义——响应式注入）：
        // ① redirect_uri = 当前请求完整 URL（Scheme://Host + PathBase + Path，不含 query）——IdP 授权时收到的
        //    回跳目标即本端点，天然与授权时一致（RFC 6749 §4.1.3）；最后写覆盖 query——攻击者
        //    query 注入 ?redirect_uri= 不得覆盖服务端权威值（防伪造回调域，QQ-1/AL-1 P0 闭环）。
        parameters["redirect_uri"] = $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.PathBase}{ctx.Request.Path}";
        // ② auth_code 归一：支付宝回调授权码键名 → 通道统一 "code" 键（通道契约语义——通道只读 code；
        //    auth_code 原键保留；QQ/OIDC 天然 code 键零影响）
        if (parameters.TryGetValue("auth_code", out var authCode)
            && !string.IsNullOrWhiteSpace(authCode)
            && !parameters.ContainsKey("code"))
            parameters["code"] = authCode;

        var result = await GetGuest(ctx).Use<ISsoSubAppBridge>().CompleteOAuthAsync(cfg.ChannelId, parameters, ct);
        if (!result.Success)
            return MapFailReason(result.FailReason);
        return Results.Redirect(result.RedirectUrl!);
    }

    /// <summary>Platform 登录态签发（POST {prefix}/trust/issue，<b>已认证</b> Bearer token1——direct 模式）——
    /// 已认证帧（AuthCenterWebExtension 中间件写入 <c>Items["DomainUser"]</c>）→
    /// <see cref="ISsoSubAppBridge.IssueForPlatformUserAsync"/>（验白名单 → 签 accesscode payload=Platform uid）→
    /// 302 跳回子应用（code）。未认证 → 401 UNAUTHENTICATED（不经 AllowAnonymous——与 AuthCenter 中间件短路判定配合）。</summary>
    private static async Task<IResult> HandleTrustIssue(HttpContext ctx, [FromBody] TrustIssueRequest req, CancellationToken ct)
    {
        if (ctx.Items["DomainUser"] is not DomainUser<TUserInfo> user || !user.IsAuthenticated)
            return Results.Json(new ErrorResponse("UNAUTHENTICATED", null),
                statusCode: StatusCodes.Status401Unauthorized);

        var result = await user.Use<ISsoSubAppBridge>().IssueForPlatformUserAsync(req, user.UserInfo.UserIdString, ct);
        if (!result.Success)
            return MapFailReason(result.FailReason);
        return Results.Redirect(result.RedirectUrl!);
    }

    /// <summary>子应用兑现（POST {prefix}/identity/claim，匿名 + 子应用 credential）——
    /// <see cref="ISsoSubAppBridge.ClaimAsync"/>（credential 鉴权统一 AUTHENTICATION_FAILED 防枚举 →
    /// RedeemAsync 原子取回 payload）→ 200 身份载荷 JSON。</summary>
    private static async Task<IResult> HandleIdentityClaim(HttpContext ctx, [FromBody] IdentityClaimRequest req, CancellationToken ct)
    {
        var result = await GetGuest(ctx).Use<ISsoSubAppBridge>().ClaimAsync(req, ct);
        if (!result.Success)
            return MapFailReason(result.FailReason);
        return Results.Ok(new
        {
            mode = result.Mode,
            channel_id = result.ChannelId,
            external_user_id = result.ExternalUserId,
            platform_uid = result.PlatformUid,
        });
    }

    /// <summary>测试端点（GET {prefix}/{platformId}/test/{channelId}/{ticket}，匿名游客帧，默认关）——ticket 闭环验证：
    /// 平台段 + 通道段选区校验（<see cref="ResolveChannelAsync"/>——对齐平台集成面统一入口，防跨平台错配/探测）
    /// → <c>ISealedTicketService&lt;FederatedIdentity&gt;.RedeemAsync(ticket)</c>（面①密封票据——v4.10.77 TicketRedeemContext
    /// CAS，拆分命名 ADR109 D4）原子取回 payload → <b>200 HTML 展示页</b>（uid/channelId/openid/channelType——图文
    /// 卡片点击落点，微信内置浏览器渲染；channel_id 取自签入载荷 FederatedIdentity.ChannelId，单通道也可取出、
    /// 与选区分支无关）；失败/过期/已用/核销人不符 → null → 404（契约语义，JSON 机器可读）。</summary>
    private static async Task<IResult> HandleTestTicket(HttpContext ctx, string platformId, string channelId, string ticket, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ticket))
            return Results.BadRequest(new ErrorResponse("TICKET_REQUIRED", null));

        var registry = GetGuest(ctx).Use<IChannelRegistry>();
        var (cfg, failReason) = await ResolveChannelAsync(registry, platformId, channelId, ct);
        if (cfg is null)
            return MapFailReason(failReason);

        try
        {
            var payload = await GetGuest(ctx).Use<ISealedTicketService<FederatedTicketPayload>>()
                .RedeemAsync(ticket, context: null, ct);
            if (payload is null)
                return Results.Json(new ErrorResponse("TICKET_NOT_FOUND", null),
                    statusCode: StatusCodes.Status404NotFound);

            // 200 HTML 展示页（微信内置浏览器渲染——裸 JSON 白屏无反应，2026-10-26 修复）
            var html = BuildTestTicketHtml(payload);
            return Results.Content(html, "text/html; charset=utf-8");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 载荷解密失败等信任根问题——fail-closed 拒信任（错误码机器可读）；成功/失败/过期/已用由 null 分支覆盖
            var reason = ex.Message ?? "TICKET_REDEEM_FAILED";
            return Results.Json(new ErrorResponse(reason, null), statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>测试端点 HTML 展示页（图文卡片点击落点——内联样式零依赖，微信内置浏览器可渲染；
    /// 字段 HTML 转义防注入——externalUserId 来自微信回调外部输入；D03 1.3：载荷改
    /// <see cref="FederatedTicketPayload"/>——channel_type 显示协议类型（Extensions["protocol_type"]，缺省按
    /// 形态映射回退），并附平台/通道形态字段）。</summary>
    private static string BuildTestTicketHtml(FederatedTicketPayload payload)
    {
        static string Esc(string? v) => System.Net.WebUtility.HtmlEncode(v ?? "");
        var protocolType = payload.Extensions?.TryGetValue(FederatedTicketPayloadExtensions.ProtocolTypeKey, out var pt) == true
            && !string.IsNullOrEmpty(pt)
            ? pt
            : (FederatedTicketPayloadExtensions.ProtocolTypeFallback.TryGetValue(payload.ChannelType, out var fb) ? fb : payload.ChannelType);
        var rows = new[]
        {
            ("uid", Esc(payload.PlatformUid)),
            ("provider", Esc(payload.Provider)),
            ("channel_id", Esc(payload.ChannelId)),
            ("channel_alias", Esc(payload.ChannelAlias)),
            ("external_user_id", Esc(payload.ExternalUserId)),
            ("channel_type", Esc(payload.ChannelType)),
            ("protocol_type", Esc(protocolType)),
        };
        var trs = string.Concat(rows.Select(r => $"<tr><th align=\"left\" style=\"padding:8px 16px 8px 0;color:#666\">{r.Item1}</th><td style=\"padding:8px 0\">{r.Item2}</td></tr>"));
        return $"""
            <!DOCTYPE html>
            <html lang="zh-CN">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>票据兑验成功</title></head>
            <body style="margin:0;background:#f5f6f7;font-family:system-ui,-apple-system,sans-serif">
            <div style="max-width:480px;margin:48px auto;background:#fff;border-radius:12px;padding:32px;box-shadow:0 2px 8px rgba(0,0,0,.08)">
            <h2 style="margin:0 0 8px;font-size:18px">✅ 链路测试·票据兑验成功</h2>
            <p style="margin:0 0 24px;color:#888;font-size:13px">密封票据已兑现（SealedTicket Redeem）</p>
            <table style="border-collapse:collapse;font-size:14px">{trs}</table>
            <p style="margin:24px 0 0;color:#bbb;font-size:12px">Federation 测试端点 · 开发期联调验证</p>
            </div></body></html>
            """;
    }

    /// <summary>免登落地端点（GET {prefix}/land/{ticket}，匿名游客帧，默认关——v0.12.0 排他单模型登录闭环）：
    /// 兑换密封票据（<see cref="ISealedTicketService{T}.RedeemAsync"/> 原子取回 FederatedTicketPayload——复用
    /// <see cref="HandleTestTicket"/> 同款验票语义；D03 1.3 载荷切换）→ 302 到 <see cref="FederationEndpointOptions.LandRedirectUrl"/>
    /// 携带 <c>?ticket=&amp;uid=</c>（两步登录闭环——Federation 主包不引 AuthCenter 实现库门面，建会话归消费方
    /// 落地页调自有 <c>POST /login/ticket</c>）；失败/过期/已用 → 404（契约语义对齐测试端点）。
    /// <para>防开放重定向：<see cref="FederationEndpointOptions.LandRedirectUrl"/> 空 → 302 本服务根路径 /；
    /// 绝对 URL 须为消费方自有域（非本服务域白名单校验归消费方装配层）。</para></summary>
    private static async Task<IResult> HandleLandTicket(HttpContext ctx, string ticket, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ticket))
            return Results.BadRequest(new ErrorResponse("TICKET_REQUIRED", null));

        try
        {
            var payload = await GetGuest(ctx).Use<ISealedTicketService<FederatedTicketPayload>>()
                .RedeemAsync(ticket, context: null, ct);
            if (payload is null)
                return Results.Json(new ErrorResponse("TICKET_NOT_FOUND", null),
                    statusCode: StatusCodes.Status404NotFound);

            var options = ctx.RequestServices.GetRequiredService<IOptions<FederationEndpointOptions>>().Value;
            var redirectUrl = options.LandRedirectUrl;
            var target = string.IsNullOrWhiteSpace(redirectUrl)
                ? "/"
                : $"{redirectUrl}?ticket={Uri.EscapeDataString(ticket)}&uid={Uri.EscapeDataString(payload.PlatformUid ?? string.Empty)}";
            return Results.Redirect(target);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var reason = ex.Message ?? "TICKET_REDEEM_FAILED";
            return Results.Json(new ErrorResponse(reason, null), statusCode: StatusCodes.Status400BadRequest);
        }
    }

    // ─────────────────────────── 辅助 ───────────────────────────

    /// <summary>游客帧（V0.5.2 模式延伸）——匿名端点经 guest.Use&lt;门面&gt;() 调用守卫工厂门面。
    /// ⚠️ 依赖 UseWebSession（ContextExtraction 阶段 2 写游客 DomainUser）；未装配 → 抛守卫 = 正确 fail。</summary>
    private static DomainUser<TUserInfo> GetGuest(HttpContext ctx)
    {
        if (ctx.Items["DomainUser"] is not DomainUser<TUserInfo> guest)
            throw new InvalidOperationException(
                "游客帧缺失——FederationWebExtension 须与 UseWebSession 同装配（ContextExtraction 写游客 DomainUser）。");
        return guest;
    }

    /// <summary>FailReason → HTTP 状态码映射（对齐子应用消费方错误码映射表——Oracle 条件 4 防枚举：claim 统一 401、
    /// 认证类 401 / 限流 429 / CHANNEL_REQUIRED→400（B 守卫多通道省略通道段，Oracle 评审条件 1）/
    /// CHANNEL_DISABLED→403 / CHANNEL_NOT_FOUND→404 / CHANNEL_REGISTRY_UNAVAILABLE→503 / 其他业务码→400）。</summary>
    private static IResult MapFailReason(string? failReason)
        => failReason switch
        {
            "AUTHENTICATION_FAILED" => Results.Json(new ErrorResponse("AUTHENTICATION_FAILED", null),
                statusCode: StatusCodes.Status401Unauthorized),
            "UNAUTHENTICATED" => Results.Json(new ErrorResponse("UNAUTHENTICATED", null),
                statusCode: StatusCodes.Status401Unauthorized),
            "RATE_LIMITED" => Results.Json(new ErrorResponse("RATE_LIMITED", null),
                statusCode: StatusCodes.Status429TooManyRequests),
            "CHANNEL_REQUIRED" => Results.Json(new ErrorResponse("CHANNEL_REQUIRED", null),
                statusCode: StatusCodes.Status400BadRequest),
            "CHANNEL_DISABLED" => Results.Json(new ErrorResponse("CHANNEL_DISABLED", null),
                statusCode: StatusCodes.Status403Forbidden),
            "CHANNEL_NOT_FOUND" => Results.Json(new ErrorResponse("CHANNEL_NOT_FOUND", null),
                statusCode: StatusCodes.Status404NotFound),
            "CHANNEL_REGISTRY_UNAVAILABLE" => Results.Json(new ErrorResponse("CHANNEL_REGISTRY_UNAVAILABLE", null),
                statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => Results.BadRequest(new ErrorResponse(failReason ?? "LOGIN_FAILED", null)),
        };

    /// <summary>通道实例解析 + 平台段校验 + B 守卫（平台集成面端点统一入口，2026-10-11 对外路由命名空间）——
    /// 解析通道配置（channelId 空白 → 活跃通道枚举降级：0 → CHANNEL_NOT_FOUND、>1 → CHANNEL_REQUIRED、==1 → 唯一通道），
    /// 平台段 Ordinal 校验（<c>cfg.PlatformType == platformId</c>——不匹配统一 CHANNEL_NOT_FOUND 404 防跨平台错配/探测；
    /// Oracle 评审条件 2）。返回 (cfg, failReason)——failReason 非 null 时 cfg 为 null。</summary>
    private static async Task<(ChannelConfig? Cfg, string? FailReason)> ResolveChannelAsync(
        IChannelRegistry registry, string platformId, string? channelId, CancellationToken ct)
    {
        ChannelConfig? cfg;
        if (string.IsNullOrWhiteSpace(channelId))
        {
            // B 守卫（Oracle 评审条件 1）：多通道（活跃数 >1）+ 省略 channelId → CHANNEL_REQUIRED 硬失败；
            // 单通道（活跃数 ==1）→ 唯一活跃通道降级（无歧义）；0 → 判定（审核 P1-5：同平台族存在停用通道
            // → CHANNEL_DISABLED（让 S3 提示/200 空生效，避免单通道停用时被误判 CHANNEL_NOT_FOUND 走 404 触发重试））
            var all = await registry.GetAllAsync(ct);
            var active = all.Where(c => c.IsEnabled).ToList();
            if (active.Count > 1)
                return (null, "CHANNEL_REQUIRED");
            cfg = active.FirstOrDefault();
            if (cfg is null)
            {
                var disabledSamePlatform = all.Any(c => !c.IsEnabled
                    && string.Equals(c.PlatformType, platformId, StringComparison.Ordinal));
                return (null, disabledSamePlatform ? "CHANNEL_DISABLED" : "CHANNEL_NOT_FOUND");
            }
        }
        else
        {
            // 双键解析（alias → ChannelId）——对齐 GetByAliasOrIdAsync 语义（alias 全局解析，平台段为额外校验层，Oracle 评审条件 5c）
            cfg = await registry.GetByAliasOrIdAsync(channelId, ct);
            if (cfg is null)
                return (null, "CHANNEL_NOT_FOUND");
            if (!cfg.IsEnabled)
                return (null, "CHANNEL_DISABLED");
        }

        // 平台段 Ordinal 校验（统一 404 防枚举——不泄露"通道存在但平台写错" vs "通道不存在"，Oracle 评审条件 2）
        if (!string.Equals(cfg.PlatformType, platformId, StringComparison.Ordinal))
            return (null, "CHANNEL_NOT_FOUND");

        return (cfg, null);
    }

    /// <summary>端点 Options 解析（HealthCheck/AuthCenter 先例——IOptions → IConfiguration 直读 → 默认值 三段兜底）。</summary>
    private static FederationEndpointOptions ResolveOptions(IServiceProvider services)
    {
        var options = services.GetService<IOptions<FederationEndpointOptions>>()?.Value;
        if (options is not null) return options;
        var fallback = new FederationEndpointOptions();
        services.GetService<IConfiguration>()?.GetSection("TKWF:Federation:Web").Bind(fallback);
        return fallback;
    }

    /// <summary>事件回复领域配置解析（同 <see cref="ResolveOptions"/> 三段兜底——<c>TKWF:Federation:EventReply</c> 节）。</summary>
    private static FederationEventReplyOptions ResolveEventReplyOptions(IServiceProvider services)
    {
        var options = services.GetService<IOptions<FederationEventReplyOptions>>()?.Value;
        if (options is not null) return options;
        var fallback = new FederationEventReplyOptions();
        services.GetService<IConfiguration>()?.GetSection("TKWF:Federation:EventReply").Bind(fallback);
        return fallback;
    }

    /// <summary>运营配置面聚合读取（D03 1.10 / 审核 P1-3——S2 开关 + S3/S5 文案 DB 权威；未装配 WeChatOperations
    /// → 全 null → 调用方 Options 兜底。fail-safe：GetOptionalService 探测 + 读取异常吞为 null（降级不阻断事件端点））。</summary>
    private static async Task<OpsConfigSnapshot?> ResolveOperationsConfigAsync(HttpContext ctx, CancellationToken ct)
    {
        try
        {
            var query = GetGuest(ctx).GetOptionalService<IOperationsConfigQuery>();
            if (query is null) return null;
            return new OpsConfigSnapshot(
                UnknownChannelReplyEnabled: await query.GetUnknownChannelReplyEnabledAsync(ct),
                ReplyText: await query.GetReplyTextConfigAsync(ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ctx.RequestServices.GetService<ILoggerFactory>()?
                .CreateLogger("Federation.Web.Event").LogWarning(ex, "运营配置读取失败（回退 Options 默认）");
            return null;
        }
    }

    /// <summary>运营配置快照（事件端点降级判定用——null 字段 = 未配置/未装配 → Options 兜底）。</summary>
    private sealed record OpsConfigSnapshot(bool? UnknownChannelReplyEnabled, ReplyTextConfigDto? ReplyText);
}

// ─────────────────────────── 请求/响应 DTO（Web 层语义，T3 装配面） ───────────────────────────

/// <summary>联邦登录请求（body 参数——code 等渠道参数，逐项透传 <see cref="SsoChannelAuthContext"/>）。</summary>
/// <param name="Parameters">渠道认证参数（可扩展键值——code/state 等；平台库通道按需读取）。</param>
public sealed record SsoLoginWebRequest(IReadOnlyDictionary<string, string?>? Parameters);

/// <summary>统一错误响应（错误码 + 可选消息）。</summary>
public sealed record ErrorResponse(string Code, string? Message);