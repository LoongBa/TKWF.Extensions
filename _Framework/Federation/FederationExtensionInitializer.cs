using System;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.KeyManagement;
using TKWF.Ext.WeChatChannels;

namespace TKWF.Ext.Federation;

/// <summary>
/// Federation 扩展初始化器（连接层壳——TrustCenter 剥离后瘦身）——经 [TKWFExtension] 被 SG1 发现，三钩子接线。
/// <para>注册形态（对齐 AuthCenterExtensionInitializer V4.10.53 三态 + ADR92）：
/// <b>门面（AddConstructibleService）</b>——ISsoProfileService（server-to-server profile API，唯一信任内核
/// 迁出后保留的门面）/ ISsoChannelFactory（通道工厂）/ ISsoLogin（登录编排）/ IEventOrchestrator / IFollowStateService /
/// ILoginEntryService；<b>普通 DI</b>——StaticChannelRegistry（通道来源聚合）+ IChannelRegistry（Composite 组合）；
/// <b>多实现集合（TryAddEnumerableConstructible）</b>——<see cref="ISsoChannel"/>（契约在 TrustCenter.Abstractions；
/// <b>集合注册责任归平台网关库扩展方法</b> <c>AddXxxFederationChannels()</c> 内部
/// <c>TryAddEnumerableConstructible&lt;ISsoChannel, X&gt;()</c>（方案 §5.4 Oracle P1-4/评审点 7），
/// Federation 初始器零 ISsoChannel 具体实现故<b>不注册任何集合元素</b>——未装配库时
/// <c>IEnumerable&lt;ISsoChannel&gt;</c> 帧内解析为空（"未注册通道自然跳过" F5）；另注册
/// <see cref="IChannelUsageGuard"/>（E8：FollowEvent/FollowState 按 ChannelId 关联数据守卫）。</para>
/// <para><b>E9 断代移除（2026-12-25 用户裁定）</b>：原 Federation DB 通道注册表系（契约/实现/实体/读实现）整批删除
/// （无 <c>[Obsolete]</c>/无兼容过渡）；微信通道 DB 权威唯一归 WeChatChannels（<c>WeChatChannelRegistrySource</c> Priority=100）。</para>
/// <para><b>TrustCenter 剥离（2026-10-09）</b>：信任内核（IToken2Service/ISsoClientService/SsoClientEntity/
/// FederationOptions）迁 TrustCenter——本初始器删除 3 信任门面注册 + DevKeyCache + FederationOptions 绑定；
/// <c>[TKWFExtensionCapability(IToken2Service)]</c> 删除（token2 归 TrustCenter）；
/// <c>[TKWFExtensionDependency(ISsoAccountQueryService)]</c> 保留（SsoProfileService 仍消费 AuthCenter.Abstractions 契约）。</para>
/// </summary>
[TKWFExtension("Federation")]
    [TKWFExtensionDependency(DependencyType = typeof(TKWF.Ext.AuthCenter.ISsoAccountQueryService), MinVersion = "0.2.0-preview.0")]
    [TKWFExtensionDependency(DependencyType = typeof(TKWF.Ext.WeChatChannels.IChannelUsageGuard), MinVersion = "0.4.0-preview.0")]
    public class FederationExtensionInitializer<TUserInfo> : ExtensionInitializer<TUserInfo>
    where TUserInfo : class, IUserInfo, new()
{
    /// <summary>扩展名称。</summary>
    public override string Name => "Federation";

    /// <summary>扩展描述。</summary>
    public override string Description => "联邦互联连接层（Federation——外部统一出口，TrustCenter 剥离后）——多通道选区设施（IChannelRegistry 系列 + 平台库静态源）/ 通道工厂 / 登录编排 / profile API / 关注关系域；经 TrustCenter.Abstractions 契约消费信任内核（ISsoChannel/IToken2Service/IAuthorizationCodeService）";

    /// <summary>
    /// 注册 Federation 连接层服务。
    /// <para>门面（AddConstructibleService——V4.10.53 ADR90 正确路线）：接口 : IDomainService，
    /// 接口可构造守卫工厂 + 实现类 throw-factory，消费方经 <c>User.Use&lt;接口&gt;()</c> 帧内解析；
    /// 多实现集合（TryAddEnumerableConstructible——V4.10.55 ADR92）：ISsoChannel 集合元素由平台网关库
    /// 扩展方法追加（如 <c>AddWeChatFederationChannels()</c>——方案 §5.4 Oracle P1-4/评审点 7）；
    /// IChannelUsageGuard 集合元素本初始器注册（E8：FollowEvent/FollowState 守卫）。</para>
    /// <para>Options：<see cref="FederationStaticChannelOptions"/>（TKWF:Federation:Channels——跨平台通用设置）
    /// + <see cref="FederationChannelRegistryOptions"/>（TKWF:Federation:ChannelRegistry——keyed Federation 密钥/缓存 TTL）；
    /// 此处 AddOptions 兜底默认值（守卫工厂经 ActivatorUtilities 解析剩余参数需 IOptions 可解析，对齐 AuthCenter 先例）。</para>
    /// </summary>
    public override void ConfigureServices(IServiceCollection services)
    {
        // Options 默认值兜底（SG1 [Options] 已在消费方自动绑定 TKWF:Federation:Channels / :ChannelRegistry 节）
        services.AddOptions<FederationStaticChannelOptions>();
        services.AddOptions<FederationChannelRegistryOptions>();

        // 对称密钥提供者（keyed singleton，键 SymmetricKeyProviderKeys.Federation——主框架常量已存在，直接复用）
        // ——SsoSubAppBridge state 票据 HMAC 签名 / 开发/生产密钥路径门控（E9 删除通道注册表后仍被 SsoSubAppBridge 消费）。
        services.AddKeyedSingleton<ISymmetricKeyProvider, FileSymmetricKeyProvider>(
            SymmetricKeyProviderKeys.Federation,
            (sp, _) =>
            {
                var o = sp.GetRequiredService<IOptions<FederationChannelRegistryOptions>>().Value;
                return new FileSymmetricKeyProvider(o.SecretEncryptionKeyPath, o.IsProduction, sp.GetService<ILogger<FileSymmetricKeyProvider>>());
            });

        // ── 多通道联邦（v0.3.0，方案 docs/Federation/v0.1.0-多通道联邦-开发方案.md §3.2/3.4；D03 1.7 改造）──
        // 通道注册表门面：Composite = 组合 + 缓存单点（按 IChannelSource.Priority 降序选区 + IMemoryCache 三键
        // + 三机制失效——D03 §4.2.3，方案 §8.4）；来源 = 平台静态源（Priority 0）+ WeChatChannels DB 源（Priority=100）
        services.TryAddSingleton<IMemoryCache, MemoryCache>();
        services.AddConstructibleService<IChannelRegistry, CompositeChannelRegistry>();

        // 通道来源集合（普通 DI Scoped——平台库 IChannelSource 与 WeChatChannels DB 源由各自扩展注册）
        services.AddScoped<StaticChannelRegistry>();

        // E8 / CO-EXT-UI1010：通道在用守卫（关注事件/状态按 ChannelId 关联数据存在即拒删；
        //   集合版守卫工厂——WeChatChannels IChannelConfigService.DeleteChannelAsync 帧内枚举）
        services.TryAddEnumerableConstructible<IChannelUsageGuard, FollowChannelUsageGuard>();

        // 通道工厂 + 登录编排门面（Oracle M8：Singleton 守卫工厂，CreateAsync 帧内构造供给 IDomainUser）
        services.AddConstructibleService<ISsoChannelFactory, SsoChannelFactory>();
        services.AddConstructibleService<ISsoLogin, SsoLogin>();

        // 外部 IdP 借道验证桥接（三层边界 2026-10-09，方案 §5.4）——AuthCenter 经 Abstractions 契约
        // 借道 Federation 连接层（IExternalIdpAuthenticator 契约 : IDomainService → 守卫工厂门面形态；
        // 实现继承 DomainServiceBase，消费方 User.Use<IExternalIdpAuthenticator>() 帧内解析——委托平台库通道非双实现）
        services.AddConstructibleService<TKWF.Ext.AuthCenter.IExternalIdpAuthenticator, ExternalIdpAuthenticator>();

        // profile API 门面（server-to-server——scope 强制 + 审计，经 AuthCenter.Abstractions 契约消费认证内核）
        services.AddConstructibleService<ISsoProfileService, SsoProfileService>();

        // 子应用消费方桥接门面（2026-10-11——仅共享 Federation 模式编排：authorize/start · oauth/callback ·
        // trust/issue · identity/claim 四端点编排——state 票据 AES-GCM Federation 密钥 + L2 契约消费 TrustCenter 校验面）
        services.AddConstructibleService<ISsoSubAppBridge, SsoSubAppBridge>();

        // 事件编排门面（外部身份联邦 E3——平台化回复 + uid 只读查询 + handler first-non-null-wins）：
        // IEventReplyHandler 集合由消费方注册（TryAddEnumerableConstructible——事件回复是业务决策，
        // Federation 只提供契约 + 编排；平台库不注册 handler 防过度设计——空集合自然跳过）
        services.AddConstructibleService<IEventOrchestrator, EventOrchestrator>();

        // 关注域门面（I2 渠道关注关系域 §3.6——事件事实追加写 + 状态聚合根更新；幂等 + 排序守卫；
        // 编排层经 User.Use<IFollowStateService>() 帧内解析——I2-3 接入事件链记录在后）
        services.AddConstructibleService<IFollowStateService, FollowStateService>();

        // 免登入口门面（I2-8 微信免登闭环 {ticket} 缺口 §3.8——签密封票据（ISealedTicketService<FederatedIdentity> 原语）
        // + 组装免登链接 / 静默授权 URL；契约在 Federation.Abstractions（ILoginEntryService）——守卫工厂门面形态，
        // 消费方 User.Use<ILoginEntryService>() 帧内解析；Options 默认值兜底（TKWF:Federation:LoginEntry 节——
        // 基址复用 FederationEventReplyOptions.TestTicketEndpointBaseUrl，不新增 BaseUrl，单一事实源）
        services.AddConstructibleService<ILoginEntryService, LoginEntryService>();
        services.AddOptions<FederationLoginEntryOptions>()
            .Validate(o => o.TicketTtlSeconds > 0,
                "FederationLoginEntryOptions.TicketTtlSeconds 必须 > 0 秒（免登票据 TTL，方案 §6.4）")
            .Validate(o => o.MaxTicketTtlSeconds > 0 && o.TicketTtlSeconds <= o.MaxTicketTtlSeconds,
                "FederationLoginEntryOptions.TicketTtlSeconds 必须 ≤ MaxTicketTtlSeconds（须与 TKWF:TrustCenter:SealedTicketExpirationSeconds 对齐或更小，方案 §6.4 启动期 fail-fast）")
            .ValidateOnStart();

        // 事件回复领域 Options（TestTicketEndpointBaseUrl/RoutePrefix——EventReplyHandlerBase 签密封票据
        // 图文链接拼接用；测试端点是 Federation 主包编排面能力，此处 AddOptions 兜底默认值——守卫工厂
        // ActivatorUtilities 解析 IOptions 需可解析，对齐上方 AuthCenter 先例）。
        // 内置测试 handler 注册已删除（方案 docs/Federation/v0.4.0-Wechat事件回复Handler基类与二级分发-开发方案.md §3.6
        // ——能力迁平台层 Template/Probe：WechatProbeEventReplyHandler 平台库无条件注册 + IOptions 门控
        // 惰性判断，WechatTemplateEventReplyHandler 消费方显式注册；用户裁定 2026-10-17 不保留过渡）。
        services.AddOptions<FederationEventReplyOptions>();
    }
}
