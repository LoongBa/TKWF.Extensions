using System;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.KeyManagement;
using TKW.Framework.Domain.Web.Authentication;
using TKW.Framework.Utility.Caching;
using TKWF.Sms;
using TKWF.Sms.Aliyun;
using TKWF.Sms.TencentCloud;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心扩展初始化器——经 [TKWFExtension] 被 SG1 发现，三钩子接线（方案 §5.11）：
/// <list type="bullet">
    /// <item><see cref="ConfigureServices"/>——V4 推荐（领域自治根治，ADR90）三态注册：
    ///     <b>门面</b>（接口 : IDomainService）→ <c>AddConstructibleService</c>（接口可构造守卫工厂 + 实现类
    ///     throw-factory，消费方经 <c>User.Use&lt;接口&gt;()</c> 解析）；<b>多 Provider</b>（<see cref="IAuthenticationProvider"/>
    ///     短信 + 密码）→ <c>TryAddEnumerableConstructible</c>（多实现集合守卫工厂）。
    ///     <b>零 DataService 手动注册</b>——ADR61/D17 铁律，12 实体 DataService 经 SG1 消费方聚合自动注册；
    ///     Options（AuthCenterOptions）+ IMemoryCache（TokenService 黑名单前置过滤）兜底注册；</item>
/// <item>ConfigureFilters——空（认证中心非过滤器扩展；AuthorityFilter 由主框架管线处理）；</item>
/// <item><see cref="InitializeAsync"/>——签名密钥 fail-fast 预检（幂等；IServiceProvider 参数——ADR78 断代签名）。</item>
/// </list>
/// </summary>
[TKWFExtension("AuthCenter")]
    [TKWFExtensionCapability(ServiceType = typeof(ITokenService), QuerySurface = "FullIQueryable")]
    [TKWFExtensionDependency(DependencyType = typeof(TKWF.Ext.Emailing.IEmailSender), MinVersion = "0.1.1")]
    public class AuthCenterExtensionInitializer<TUserInfo> : ExtensionInitializer<TUserInfo>
    where TUserInfo : class, IUserInfo, new()
{
    /// <summary>扩展名称。</summary>
    public override string Name => "AuthCenter";

    /// <summary>扩展描述。</summary>
    public override string Description => "认证中心扩展——令牌体系（RS256 JWT + Refresh rotation + 黑名单）/ 认证矩阵 / 登录保护 / 票据换令牌（PKCE）/ 身份适配层 / 跨系统映射 / 平台凭证";

    /// <summary>
    /// 注册认证中心服务。
    /// <para>V4.10.53（领域自治根治，正确路线）三态注册：</para>
    /// <list type="bullet">
    /// <item><b>门面（AddConstructibleService）</b>——14 个接口 : IDomainService（ITokenService /
    ///     IAuthLoginAttemptService / IOAuthTicketService / ISmsVerificationService / IPlatformCredentialService /
    ///     IPlatformAccountMapService / ITokenVerifier / IAuthAccountQueryService /
    ///     IAuthAccountService / IAuthGrantQueryService / IAuthGrantCommandService（V0.8.0 应用授权双门面）/
    ///     ISmsLoginService / IPasswordLoginService / IExternalIdpLoginService（T5 桥接消费门面））→ 接口可构造
    ///     守卫工厂（CurrentAopUser 守卫）+ 实现类 throw-factory；
    ///     消费方统一经 <c>User.Use&lt;接口&gt;()</c> 解析（AOP 路径先设 CurrentAopUser 再 GetRequiredService）。
    ///     旧形态 TryAddScoped 构造注入 <see cref="IDomainUser"/>（永不注册 DI——D01）生产解析必失败（v0.3.3 同根缺陷）。</item>
    /// <item><b>多 Provider（TryAddEnumerableConstructible）</b>——<see cref="IAuthenticationProvider"/> 短信 + 密码：多实现集合
    ///     （按实现类型去重，集合版守卫工厂 ADR92），AddConstructibleService 单实现不适用；实现继承 DomainServiceBase，内部 Use&lt;T&gt; 经基类 User。
    ///     ⚠️ T5（2026-10-09 三层边界）：微信双源（WeChatAuthenticationProvider/IWeChatApiClient/IWechatLoginService）已删除——
    ///     微信认证经 <see cref="IExternalIdpLoginService"/> 桥接借道 Federation（<see cref="IExternalIdpAuthenticator"/> 契约）。</item>
    /// </list>
    /// <para><see cref="IAuthorizationMapper{TUserInfo}"/> 不注册默认实现——消费方实现
    /// （TryAdd 语义扩展默认优先，消费方覆盖——对齐 Emailing IEmailSender / Approval IApprovalAssigneeResolver 先例）。
    /// <see cref="ISmsSender"/> 自 V0.17.0 起由本扩展按 <c>TKWF:AuthCenter:Sms:Provider</c> 装配内建提供方
    /// （腾讯云/阿里云）；未配置 Provider 时 sender 走 null 分支（生产 503 / 开发日志 mock），消费方仍可经
    /// <c>AddScoped</c> 后注册覆盖（TryAdd 语义）。</para>
    /// <para>零 DataService 手动注册（ADR61/D17 铁律）——9 实体 DataService 经 SG1 消费方聚合自动注册（throw-factory），
    /// 运行期 <c>User.Use&lt;具体类&gt;()</c> NoAop 直建。</para>
    /// <para>Options：AuthCenterOptions 标 [Options("TKWF:AuthCenter")]——SG1 消费方自动绑定（模式 A 双通道）；
    /// 此处 <c>AddOptions</c> 兜底默认值（AddConstructibleService 守卫工厂经 ActivatorUtilities 解析剩余参数需
    /// IOptions 可解析；无可配置节时默认值兜底，对齐 Settings/Identity 先例）。缓存：TokenService 黑名单短 TTL
    /// 前置过滤（Oracle C3）依赖 IMemoryCache——TryAddSingleton 兜底，消费方可覆盖。</para>
    /// <para>E4 密钥管理抽象（V0.7.0）：注册 keyed <see cref="ISymmetricKeyProvider"/> 单例
    /// （<see cref="SymmetricKeyProviderKeys.AuthCenter"/> 键 → <c>FileSymmetricKeyProvider</c>——构造即加载密钥：
    /// 生产缺密钥 fail-fast / 开发随机兜底；AddKeyedSingleton 惰性构造，首次解析门面时触发，启动语义与旧
    /// PlatformCredentialKeyStore.Initialize 等价）——<see cref="PlatformCredentialService"/> 经
    /// <c>[FromKeyedServices]</c> 注入；另注册 <see cref="DevKeyCache{TKey}"/> 单例（开发模式临时 RSA 密钥集
    /// 缓存——<see cref="TokenService"/> ctor 注入，dev 分支共享密钥集，签发/验签一致性；非静态可测试并行化）。</para>
    /// </summary>
    public override void ConfigureServices(IServiceCollection services)
    {
        // Options 默认值兜底（门面 ctor 依赖 IOptions<AuthCenterOptions>；SG1 [Options] 已在消费方自动绑定 TKWF:AuthCenter 节）
        services.AddOptions<AuthCenterOptions>();

        // V0.17.0（T-10 项 2）：短信接入模块——Provider + 凭证/模板单源 TKWF:AuthCenter:Sms（领域安全决策，P13）。
        // 未选 Provider → sender null 分支（生产 503 / 开发日志 mock，既有语义）；缺凭证/模板 → 发送时 503；
        // 厂商失败/超时 → 502（UpstreamServiceException）。transport 按具体类型注册、工厂按 Provider 选择（无集合歧义）。
        // TryAdd 保留消费方覆盖权（后注册 AddScoped<ISmsSender, 自有实现> 生效）。
        services.AddHttpClient();
        services.TryAddTransient(sp => new TencentCloudSmsTransport(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("tkwf-sms-tencentcloud"),
            sp.GetRequiredService<IOptions<AuthCenterOptions>>().Value.Sms.TencentCloud));
        services.TryAddTransient(sp => new AliyunSmsTransport(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("tkwf-sms-aliyun"),
            sp.GetRequiredService<IOptions<AuthCenterOptions>>().Value.Sms.Aliyun));
        services.TryAddScoped<ISmsSender>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AuthCenterOptions>>();
            ISmsTransport? transport = options.Value.Sms.Provider switch
            {
                SmsProviderKind.TencentCloud => sp.GetRequiredService<TencentCloudSmsTransport>(),
                SmsProviderKind.Aliyun => sp.GetRequiredService<AliyunSmsTransport>(),
                _ => null
            };
            return new AuthCenterSmsSender(transport, options, sp.GetRequiredService<ILogger<AuthCenterSmsSender>>());
        });

        // E4 密钥管理抽象（V0.7.0）：keyed ISymmetricKeyProvider（FileSymmetricKeyProvider——构造即加载密钥：
        // 生产缺密钥 fail-fast / 开发随机兜底；AddKeyedSingleton 惰性构造，首次解析门面时触发，启动语义与旧
        // PlatformCredentialKeyStore.Initialize 等价）——PlatformCredentialService ctor 经 [FromKeyedServices] 注入
        services.AddKeyedSingleton<ISymmetricKeyProvider, FileSymmetricKeyProvider>(SymmetricKeyProviderKeys.AuthCenter, (sp, _) =>
        {
            var o = sp.GetRequiredService<IOptions<AuthCenterOptions>>().Value;
            return new FileSymmetricKeyProvider(o.SecretEncryptionKeyPath, o.IsProduction, sp.GetService<ILogger<FileSymmetricKeyProvider>>());
        });

        // E4 密钥管理抽象（V0.7.0）：开发模式临时 RSA 密钥集缓存 DI 单例（DevKeyCache——非静态，替代 V0.5.3
        // DevRsaKeyCache 进程内静态缓存；测试可并行化）——TokenService ctor 注入，dev 分支经 _devKeys.GetOrCreate 共享
        services.AddSingleton(new DevKeyCache<TokenService.RsaKeySet>());

        // 缓存：TokenService 黑名单 IMemoryCache 短 TTL 前置过滤（Oracle C3）——TryAddSingleton 消费方可覆盖
        services.TryAddSingleton<IMemoryCache, MemoryCache>();

        // V0.9.0（ADR-密码策略与口令协议 决策 2——频控接线 T9 恢复）：点检查限流原语 fallback——
        // MemoryRateLimitCheck（框架 v4.10.67 已发布）——未启用扩展限流时密码频控"始终在"（fail-closed）；
        // 消费方显式注册 SqlCountRateLimitCheck（RateLimiting 扩展 R2）得 DB 跨实例版（TryAdd 语义业务可覆盖）。
        services.TryAddSingleton<TKW.Framework.Utility.RateLimitChecks.IRateLimitCheck, TKW.Framework.Utility.RateLimitChecks.MemoryRateLimitCheck>();

        // V4.10.53（领域自治根治）：11 门面 TryAddScoped → AddConstructibleService——接口可构造守卫工厂 + 实现类 throw-factory
        services.AddConstructibleService<ITokenService, TokenService>();
        services.AddConstructibleService<IAuthLoginAttemptService, AuthLoginAttemptService>();
        services.AddConstructibleService<IOAuthTicketService, OAuthTicketService>();
        services.AddConstructibleService<ISmsVerificationService, SmsVerificationService>();
        services.AddConstructibleService<IPlatformCredentialService, PlatformCredentialService>();
        services.AddConstructibleService<IPlatformAccountMapService, PlatformAccountMapService>();
        services.AddConstructibleService<ITokenVerifier, LocalJwtTokenVerifier>();

        // V0.18.0（v4.10.176 AuthCenter 边界收敛 Phase 1 / Oracle P0-1）：框架通用 Bearer 管线端口实现——
        // 接线型适配器注册归 **Domain 钩子**（TryAddScoped）；Web 钩子注册扩展程序集普通类型会撞
        // TKWF_SG1b_WEBEXT_001 Error（禁止，且不得以 .Web 命名空间绕门）。与 ITokenVerifier 同属域启用语义：
        // 扩展未 Enable → verifier 必缺 → Web 接线启动期 fail-fast / 运行期 503 fail-closed。
        services.TryAddScoped<IBearerTokenVerifier, AuthCenterBearerTokenVerifier>();

        // V0.2.0：账号查询契约（对外只读查询——装配实例 / 内部复用；委托 DataService 红线合规）
        services.AddConstructibleService<IAuthAccountQueryService, AuthAccountQueryService>();

        // V0.6.0（SSO 立项，ADR-SSO Oracle P1-2）：SSO 账号快照契约——实现类复用既有 AuthAccountQueryService
        // （补实现 ISsoAccountQueryService，返回不可变 DTO）；注册 AddConstructibleService（门面标准形态）
        // V0.11.0（方案 §4.10 T4）：ISsoChannelMapService / ISsoAccountLinkService 两旧契约已退役删除——
        // 联邦身份映射统一经 IExternalIdentityService（见本方法末段注册）。
        services.AddConstructibleService<ISsoAccountQueryService, AuthAccountQueryService>();

        // V0.2.0：账号写契约（DMP 渐进替换影子账号 upsert——ADR-Authentication-账号写契约；委托 DataService 红线合规）
        services.AddConstructibleService<IAuthAccountService, AuthAccountService>();

        // V0.8.0：应用授权双门面（Oracle P1-1——跨聚合写归门面：OAuthTicketService.ExchangeAsync 成功经
        // User.Use<IAuthGrantCommandService>() 落登录授权，不直触 AuthGrantEntityDataService）——
        // 查询只读（/grants 端点消费面）+ 写入门面（upsert 幂等，唯一约束 UX_AuthGrant_User_App_Source 兜底 TOCTOU）
        services.AddConstructibleService<IAuthGrantQueryService, AuthGrantQueryService>();
        services.AddConstructibleService<IAuthGrantCommandService, AuthGrantCommandService>();

        // 多 Provider：V4.10.55 (ADR92) 改 TryAddEnumerableConstructible——集合版守卫工厂：
        // 集合元素以守卫工厂形态注册，帧内（登录门面 User.Use<ISmsLoginService>() 等调用链）经 CurrentAopUser
        // 供给 IDomainUser 构造；帧外枚举（如控制器 [FromServices] IEnumerable<IAuthenticationProvider>）抛守卫
        // （禁止形态——表现层必须经登录编排门面消费，见 tkwf-use-extension §4.6 集合行）
        // ⚠️ T5（2026-10-09 三层边界）：微信 Provider 已删——微信认证经 IExternalIdpLoginService 桥接借道 Federation
        services.TryAddEnumerableConstructible<IAuthenticationProvider, SmsAuthenticationProvider>();
        services.TryAddEnumerableConstructible<IAuthenticationProvider, PasswordAuthenticationProvider>();

        // V4.10.55 (ADR92/T3 闭环)：登录编排门面——表现层零编排终态（EduPlatform 3 端点修复配套）。
        // 控制器改 User.Use<ISmsLoginService>().LoginAsync(...) / User.Use<IExternalIdpLoginService>().LoginAsync(...)，
        // 门面内帧内枚举 IAuthenticationProvider 集合（ctor 注入 IEnumerable——守卫工厂经 CurrentAopUser 供给）。
        services.AddConstructibleService<ISmsLoginService, SmsLoginService>();

        // T5（2026-10-09 三层边界）：外部 IdP 桥接消费门面——桥接认证（IExternalIdpAuthenticator 契约借道
        // Federation，fail-hard：未装配 → User.Use 抛守卫）→ 构建 FederatedIdentity → 委托共享编排
        services.AddConstructibleService<IExternalIdpLoginService, ExternalIdpLoginService>();

        // V0.10.0（P2-2 全局最优）：联邦登录共享编排门面——code 通道（ExternalIdpLoginService）与
        // 票据通道（ExternalTicketLoginService）统一委托"identity → 账号回读/建号 → 签发"子编排（P1-1 fallback）
        services.AddConstructibleService<IFederatedLoginOrchestrator, FederatedLoginOrchestrator>();

        // V0.10.0：外部 IdP 票据 SPA 兑现门面——RedeemAsync 验票（P1-3 统一 TICKET_INVALID）→ 委托共享编排；
        // 频控强制（P2-4——ctor IRateLimitCheck，Initializer 已 fallback MemoryRateLimitCheck 兜底"始终在"）
        services.AddConstructibleService<IExternalTicketLoginService, ExternalTicketLoginService>();

        // V0.14.0：外部 IdP 业务兑票门面——RedeemAsync 验票（P1-3 统一 TICKET_INVALID）→ L2 账号状态检查
        // → 返回 payload 明文（不建会话不发 token）；频控独立桶 ext:ticket-redeem:{ip}（服务间调用 IP 集中，
        // 阈值 TicketRedeemServicePerMinutePerIp 默认 60——防重试风暴 + DoS 纵深，不联动登录桶）
        services.AddConstructibleService<IExternalTicketRedeemService, ExternalTicketRedeemService>();

        // V0.9.0（B.9）：密码登录编排门面——镜像 SmsLoginService（Identifier+Password → Password Provider → 签发）
        services.AddConstructibleService<IPasswordLoginService, PasswordLoginService>();

        // V0.9.0（B.10/B.11）：找回密码多通道门面——SMS（SmsScenes.Reset 现成）/ Email（IEmailSender 可空降级）/
        // 扫码（OAuthTicket 前置，编排归装配层）；UId-keyed 不实现 IAccountPasswordManager 第二实现
        services.AddConstructibleService<IPasswordResetService, PasswordResetService>();

        // V0.11.0（方案 §4.7 D4 / §4.6 D3）：认证关系模型门面——认证因素（凭据绑定/解绑/验证/重置 + 派生值）/
        // 多原因冻结（AuthAccountFreeze 行集合）。
        services.AddConstructibleService<IAuthFactorService, AuthFactorService>();
        services.AddConstructibleService<IFreezeService, FreezeService>();

        // V0.11.0（方案 §4.10 D6）：外部身份统一契约——实现归 PlatformAccountMapService（全仓唯一实现方），
        // 四方法全部委托 IAuthFactorService（因素行 = 绑定关系唯一权威）；旧两契约 ISsoChannelMapService /
        // ISsoAccountLinkService 已随 T4 契约合并退役删除（单实现，无过渡双实现）。
        services.AddConstructibleService<IExternalIdentityService, PlatformAccountMapService>();

        // V0.11.0（方案 §4.6 D3）：冻结状态读取提供者——帧内（请求级）快照缓存；活跃判据单点仍在 IFreezeService，
        // 写路径（Freeze/ReleaseFreeze/ReleaseAllFreezes）变更后经 Invalidate 主动失效同帧快照。
        services.AddConstructibleService<IFreezeStateProvider, FreezeStateProvider>();

        // D03 1.4（§6.1/§6.3）：外部身份 L2 预置 + 档案合并门面（事件路径专用——与登录路径 FederatedLoginOrchestrator
        // 共享映射/建号内核）+ 弱身份清理能力门面（能力归 AuthCenter、策略归业务——调用方传 inactiveDays）。
        services.AddConstructibleService<IExternalIdentityProvisioningService, ExternalIdentityProvisioningService>();
        services.AddConstructibleService<IWeakIdentityCleanupService, WeakIdentityCleanupService>();
        // V0.3.0（契约包门面提取）：登录/票据契约基接口双注册——消费方仅引 Abstractions 即可
        // User.Use<I*Contract>()；实现类同时满足契约基接口 + 主包门面（门面继承契约基接口 + new 重声明端点面）
        services.AddConstructibleService<IPasswordLoginServiceContract, PasswordLoginService>();
        services.AddConstructibleService<IExternalTicketLoginServiceContract, ExternalTicketLoginService>();
    }

    /// <summary>
    /// 幂等初始化——签名密钥 fail-fast 预检（生产缺 Issuer/密钥 → InvalidOperationException 拒绝启动；开发自动生成临时密钥 + Warning）。
    /// <para>V4.10.25 (ADR78)：sp 经参数传入（替代 IServiceProviderAware setter 注入）。</para>
    /// <para>V0.3.1 修复（A' 裁定）：<c>ITokenService</c> 构造注入 3 个 *EntityDataService（经
    /// <c>AddConstructibleDataService</c> 可构造工厂注册，解析需 <c>DomainUserContext.CurrentAopUser</c> 域作用域）——
    /// 启动期 <c>InitializeExtensionsAsync(sp)</c> 无 <c>Use&lt;T&gt;()</c> 上下文，裸 <c>sp.GetService</c> 会抛守卫异常
    /// （ADR61 Oracle B4）。改为经 <c>BeginSystemScopeAsync</c> 进入系统作用域 + <c>scope.System.Use&lt;ITokenService&gt;()</c>
    /// 解析——<c>Use&lt;T&gt;()</c> 内设 <c>CurrentAopUser=SystemUser</c>（领域自治铁律零妥协，Oracle 方案 A' 裁决；
    /// <c>ITokenService : IDomainService</c> 空标记准入）。fail-fast 语义不变（同一 <c>LoadKeysCore</c> 单一真相源）。</para>
    /// <para><b>V0.5.4 修复（Development 模式启动崩溃——框架组转达 2026-10-05）</b>：
    /// <c>BeginSystemScopeAsync(externalSp)</c> 传参 <b>不建子 scope</b>——按 M1 所有权契约（DomainHost.cs）原样绑定
    /// 传入 provider，而 <c>InitializeAsync(IServiceProvider sp)</c> 收到的是 <b>根容器</b>（DomainHostInitializerBase
    /// ServiceProviderBuiltCallbackAsync 保持根容器）；<c>System.Use&lt;ITokenService&gt;()</c> 于是从根解析
    /// <c>AddScoped</c> 的守卫工厂 → <c>ValidateScopes=true</c>（Development）必崩
    /// （"%SERVICE%' ... from root provider"）。<b>修复：不传参</b> <c>host.BeginSystemScopeAsync()</c>——框架内部
    /// <c>_ServiceProvider.CreateScope()</c> 建子 scope 并自拥生命周期（DomainHost.cs L405-409，SystemActorApiTests
    /// "必须使用独立 IServiceScope 而非根容器"），Scoped 解析合法。同 defect 修复 Federation/Tagging/Permissions/Identity
    /// 四处（方案 A' 复制链）。</para>
    /// </summary>
    public override async Task InitializeAsync(IServiceProvider sp)
    {
        var host = sp.GetRequiredService<DomainHost<TUserInfo>>();
        await using var sysScope = await host.BeginSystemScopeAsync(); // V0.5.4：不传 sp——框架内部建子 scope（传 root 不建 scope，ValidateScopes 下 Scoped 解析崩）

        var tokenService = sysScope.System.Use<ITokenService>();
        if (tokenService is TokenService concrete)
            concrete.EnsureKeysLoaded(); // 触发 _keys 懒加载（生产 fail-fast）
    }
}
