using System.Linq;
using System.Reflection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Web.Authentication;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// AuthCenterExtensionInitializer 测试——[TKWFExtension] 特性声明、DI 注册形态（V4.10.53 领域自治根治三态）。
/// <para>V4.10.53（领域自治根治，ADR90，正确路线）注册形态：</para>
/// <list type="bullet">
/// <item>22 门面（接口 : IDomainService）→ <c>AddConstructibleService</c>：接口 = 可构造守卫工厂
///     （非实现映射）+ 实现类 = throw-factory；域作用域外（无 CurrentAopUser）直接 DI 解析接口必抛领域架构守卫；</item>
/// <item><see cref="IAuthenticationProvider"/> 双实现 → V4.10.55（ADR92）<c>TryAddEnumerableConstructible</c>
///     （集合版守卫工厂——工厂委托形态 + 帧内 CurrentAopUser 供给；帧外枚举抛守卫）。</item>
/// <item><see cref="ISmsLoginService"/>/<see cref="IExternalIdpLoginService"/> 登录编排门面（V4.10.55 ADR92/T3 闭环）→
///     <c>AddConstructibleService</c>——表现层经 <c>User.Use&lt;门面&gt;()</c> 帧内编排。
///     ⚠️ T5（2026-10-09 三层边界）：微信门面（IWechatLoginService）/微信客户端（IWeChatApiClient）已删——
///     外部 IdP 登录统一经 <see cref="IExternalIdpLoginService"/> 桥接。
///     V0.10.0（P2-2 全局最优）：新增 <see cref="IFederatedLoginOrchestrator"/>（共享编排——code 通道 +
///     票据通道统一委托）+ <see cref="IExternalTicketLoginService"/>（票据 SPA 兑现）——同款 AddConstructibleService。</item>
/// </list>
/// </summary>
public class AuthCenterInitializerTests
{
    /// <summary>22 个 AddConstructibleService 门面（接口 → 实现）——覆盖 Initializer ConfigureServices 全部门面注册。
    /// V0.10.0 补齐：+IFederatedLoginOrchestrator / +IExternalTicketLoginService（P1-1 审核闭环）；
    /// 顺带补全既有缺漏：+ISsoAccountQueryService / +IAuthGrantQueryService / +IAuthGrantCommandService /
    /// +IPasswordLoginService / +IPasswordResetService。
    /// V0.11.0（T4 契约合并）：−ISsoChannelMapService / −ISsoAccountLinkService（并入 IExternalIdentityService）；
    /// 新增 +IExternalIdentityService / +IAuthFactorService / +IFreezeService / +IFreezeStateProvider。</summary>
    private static readonly (System.Type Interface, System.Type Impl)[] Facades =
    [
        (typeof(ITokenService), typeof(TokenService)),
        (typeof(IAuthLoginAttemptService), typeof(AuthLoginAttemptService)),
        (typeof(IOAuthTicketService), typeof(OAuthTicketService)),
        (typeof(ISmsVerificationService), typeof(SmsVerificationService)),
        (typeof(IPlatformAccountMapService), typeof(PlatformAccountMapService)),
        (typeof(ITokenVerifier), typeof(LocalJwtTokenVerifier)),
        (typeof(IAuthAccountQueryService), typeof(AuthAccountQueryService)),
        (typeof(IAuthAccountService), typeof(AuthAccountService)),
        (typeof(ISmsLoginService), typeof(SmsLoginService)),
        (typeof(IExternalIdpLoginService), typeof(ExternalIdpLoginService)),
        // V0.6.0 SSO 消费面契约（T4：ISsoChannelMapService/ISsoAccountLinkService 已并入 IExternalIdentityService）
        (typeof(ISsoAccountQueryService), typeof(AuthAccountQueryService)),
        // V0.8.0 应用授权双门面
        (typeof(IAuthGrantQueryService), typeof(AuthGrantQueryService)),
        (typeof(IAuthGrantCommandService), typeof(AuthGrantCommandService)),
        // V0.9.0 密码能力
        (typeof(IPasswordLoginService), typeof(PasswordLoginService)),
        (typeof(IPasswordResetService), typeof(PasswordResetService)),
        // V0.10.0 外部 IdP 票据 SPA 兑现（P2-2 共享编排 + 票据门面）
        (typeof(IFederatedLoginOrchestrator), typeof(FederatedLoginOrchestrator)),
        (typeof(IExternalTicketLoginService), typeof(ExternalTicketLoginService)),
        // V0.14.0 业务兑票（纯兑票端点——不建会话不发 token）
        (typeof(IExternalTicketRedeemService), typeof(ExternalTicketRedeemService)),
        // V0.11.0（Iteration 1）：因素/冻结门面 + 外部身份统一契约（T4 合并落点，实现类复用 PlatformAccountMapService）
        (typeof(IAuthFactorService), typeof(AuthFactorService)),
        (typeof(IFreezeService), typeof(FreezeService)),
        (typeof(IFreezeStateProvider), typeof(FreezeStateProvider)),
        (typeof(IExternalIdentityService), typeof(PlatformAccountMapService)),
        // V0.3.0 契约包基接口双注册（门面留主包，契约面进 Abstractions——消费方只引契约包即可 User.Use<IContract>()）
        (typeof(IPasswordLoginServiceContract), typeof(PasswordLoginService)),
        (typeof(IExternalTicketLoginServiceContract), typeof(ExternalTicketLoginService)),
        // V0.21.0 黑名单清理 + 管理端领域门面
        (typeof(ITokenBlacklistCleanupService), typeof(TokenBlacklistCleanupService)),
        (typeof(IAuthAccountAdminService), typeof(AuthAccountAdminService)),
        // V0.25.0 WP-E 开发者复用面：口令校验门面 + 账号供应门面（AddConstructibleService 守卫工厂）
        (typeof(IPasswordVerificationService), typeof(PasswordVerificationService)),
        (typeof(IAccountProvisioningService), typeof(AccountProvisioningService)),
        // v0.28.0 WP-B 2a 标准协议面：OAuth SPI 适配器 + 协议门面 + 客户端管理门面（AddConstructibleService 守卫工厂）
        (typeof(IAuthCenterOAuthClientRegistry), typeof(OAuthClientRegistryAdapter)),
        (typeof(IAuthCenterOAuthUserClaimsProvider), typeof(OAuthUserClaimsAdapter)),
        (typeof(IAuthCenterOAuthProtocolService), typeof(AuthCenterOAuthProtocolService)),
        (typeof(IOAuthClientAdminService), typeof(OAuthClientAdminService)),
        // v0.28.0 §4.7 密钥运维门面（GetKeysAsync 同源 KeyRing 元数据 / ReloadKeysAsync manifest 原子换钥）
        (typeof(IAuthCenterOAuthKeyService), typeof(AuthCenterOAuthKeyService)),
        // v0.29.0 2b 标准协议面：/authorize 编排 + WP-C 端口 B（IAuthorizationCodeIssuer）/token 编排
        (typeof(IAuthCenterOAuthAuthorizeService), typeof(AuthCenterOAuthAuthorizeService)),
        (typeof(IAuthorizationCodeIssuer), typeof(AuthCenterOAuthAuthorizeService)),
        (typeof(IAuthCenterOAuthTokenService), typeof(AuthCenterOAuthTokenService)),
        // v0.26.0 WP-C：服务端凭据写核（public + internal 双界面）与登录交互（协调器 + 步骤 API 内部面）
        (typeof(IAccountCredentialService), typeof(AccountCredentialService)),
        (typeof(ICredentialWriteCore), typeof(AccountCredentialService)),
        (typeof(ILoginInteractionCoordinator), typeof(LoginInteractionService)),
        (typeof(ILoginInteractionStepService), typeof(LoginInteractionService)),
        // v0.27.0 WP-D：SCIM 2.0 协议面 + 账号迁移门面
        (typeof(IAuthCenterScimProtocolService), typeof(AuthCenterScimProtocolService)),
        (typeof(IScimUserService), typeof(ScimUserService)),
        (typeof(IAccountMigrationService), typeof(AccountMigrationService))
    ];

    [Fact]
    public void ExtensionAttribute_Declared()
    {
        var attr = typeof(AuthCenterExtensionInitializer<TestUserInfo>)
            .GetCustomAttributes(typeof(TKWFExtensionAttribute), false)
            .Cast<TKWFExtensionAttribute>()
            .FirstOrDefault();

        Assert.NotNull(attr);
        Assert.Equal("AuthCenter", attr!.Name);
    }

    /// <summary>V4.10.53：全部门面接口注册为可构造守卫工厂（ImplementationFactory，非实现映射）+ Scoped。</summary>
    [Fact]
    public void ConfigureServices_Registers_FacadeInterfaces_GuardFactory()
    {
        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        foreach (var (interfaceType, _) in Facades)
        {
            var descriptors = services.Where(d => d.ServiceType == interfaceType).ToList();
            Assert.Single(descriptors);
            var descriptor = descriptors[0];
            Assert.Null(descriptor.ImplementationType);      // 非实现映射——可构造守卫工厂
            Assert.NotNull(descriptor.ImplementationFactory);
            Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
        }
    }

    /// <summary>V4.10.53：全部门面实现类注册为 throw-factory——禁止直接 DI 解析（必须经 User.Use&lt;接口&gt;()）。</summary>
    [Fact]
    public void ConfigureServices_Registers_Implementations_ThrowFactory()
    {
        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        foreach (var (_, implType) in Facades)
        {
            var descriptor = services.FirstOrDefault(d => d.ServiceType == implType);
            Assert.NotNull(descriptor);
            Assert.NotNull(descriptor!.ImplementationFactory);
        }

        var provider = services.BuildServiceProvider();
        foreach (var (_, implType) in Facades)
        {
            Assert.Throws<DomainGuardException>(() => provider.GetRequiredService(implType));
        }
    }

    /// <summary>AddConstructibleService 的 CurrentAopUser 守卫——非 User.Use&lt;T&gt;() 调用链内解析接口必抛（DI004 运行期兜底）。</summary>
    [Fact]
    public void InterfaceFactories_OutsideUseScope_Throw()
    {
        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        services.AddLogging();
        var provider = services.BuildServiceProvider();

        var ex = Assert.Throws<DomainGuardException>(() => provider.GetRequiredService<ITokenService>());
        Assert.Contains("领域架构守卫", ex.Message);
        Assert.Contains("ITokenService", ex.Message);
    }

    /// <summary>多 Provider——V4.10.55（ADR92）改 TryAddEnumerableConstructible（集合版守卫工厂）：实现以工厂委托形态注册（ImplementationType=null + ImplementationFactory 非空）。
    /// ⚠️ T5（2026-10-09）：微信 Provider 已删——短信 + 密码双实现（WeChatAuthenticationProvider 移除）。</summary>
    [Fact]
    public void ConfigureServices_Registers_TwoProviders_Enumerable()
    {
        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        var descriptors = services.Where(d => d.ServiceType == typeof(IAuthenticationProvider)).ToList();
        Assert.Equal(2, descriptors.Count);   // 短信 + 密码（V0.9.0 B.9；微信已删 T5）
        // TryAddEnumerableConstructible：工厂委托形态（ImplementationType=null + ImplementationFactory 非空）——
        // 帧内（User.Use 链）经 CurrentAopUser 供给构造；实现类 SmsAuthenticationProvider 另有 throw-factory 描述符
        Assert.DoesNotContain(descriptors, d => d.ImplementationType != null);
        Assert.All(descriptors, d => Assert.NotNull(d.ImplementationFactory));
        Assert.All(descriptors, d => Assert.Equal(ServiceLifetime.Scoped, d.Lifetime));
    }

    /// <summary>实现类 throw-factory（禁直接 DI 直取——须经 User.Use&lt;接口&gt;() 帧内集合枚举创建）。</summary>
    [Fact]
    public void ConfigureServices_ProviderImpl_ThrowFactory()
    {
        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        foreach (var implType in new[] { typeof(SmsAuthenticationProvider), typeof(PasswordAuthenticationProvider) })
        {
            var descriptor = services.FirstOrDefault(d => d.ServiceType == implType);
            Assert.NotNull(descriptor);
            Assert.NotNull(descriptor!.ImplementationFactory);
            Assert.Throws<DomainGuardException>(() =>
            {
                var sp = services.BuildServiceProvider();
                _ = sp.GetRequiredService(implType);
            });
        }

        // 登录编排门面（V4.10.55 ADR92/T3 闭环）：AddConstructibleService 守卫工厂注册
        foreach (var facade in new[] { typeof(ISmsLoginService), typeof(IExternalIdpLoginService) })
        {
            Assert.Contains(services, d => d.ServiceType == facade);
        }
    }

    /// <summary>⚠️ D14 核心验收：零 DataService 手动注册（ADR61 铁律）——Initializer 不得注册任何 *EntityDataService。</summary>
    [Fact]
    public void ConfigureServices_ZeroDataServiceManualRegistration()
    {
        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        var dataServiceDescriptors = services
            .Where(d => d.ServiceType.Name.EndsWith("DataService", System.StringComparison.Ordinal))
            .ToList();
        Assert.Empty(dataServiceDescriptors);
    }

    /// <summary>消费方覆盖语义（V4.10.53）：扩展钩子先于消费方 OnRegisterDomainServices——消费方 AddScoped 后注册覆盖守卫工厂（MS DI 后注册者胜）。</summary>
    [Fact]
    public void ConfigureServices_ConsumerRegisteredAfter_OverridesGuardFactory()
    {
        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        services.AddScoped<ITokenService, ConsumerTokenService>(); // 消费方 OnRegisterDomainServices（扩展钩子之后）

        var descriptors = services.Where(d => d.ServiceType == typeof(ITokenService)).ToList();
        // AddConstructibleService 接口守卫工厂 + 消费方 AddScoped = 2 描述符；解析取最后一个（消费方实现）
        Assert.Equal(2, descriptors.Count);
        Assert.Equal(typeof(ConsumerTokenService), descriptors[^1].ImplementationType);
    }

    /// <summary>Options 兜底 + IMemoryCache 兜底（AddConstructibleService 守卫工厂经 ActivatorUtilities 解析剩余参数需可解析）。</summary>
    [Fact]
    public void ConfigureServices_Registers_Options_And_Cache()
    {
        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetRequiredService<IOptions<AuthCenterOptions>>());   // AddOptions 默认值兜底
        Assert.NotNull(provider.GetRequiredService<IMemoryCache>());                  // TryAddSingleton<IMemoryCache, MemoryCache>
    }

    /// <summary>v0.20.0 Phase 3 P3-3：能力组清单单源——每组接口实现注册唯一归属；全部条目在 ConfigureServices 可解析；
    /// 12 端点切片适配器归组；ITokenMetadataService 归 Token 组；无运行时整组禁用（静态拆组 + 端点可选）。</summary>
    [Fact]
    public void Phase3_CapabilityGroups_InventoryCoversAllRegistrations_Uniquely()
    {
        Assert.Equal(8, AuthCenterCapabilityGroups.Groups.Count);
        Assert.NotEmpty(AuthCenterCapabilityGroups.Registrations);
        Assert.Equal(73, AuthCenterCapabilityGroups.Registrations.Count); // 58 + 2b OAuth +3 + WP-C Account +2/LoginInteraction +6 + WP-D Lifecycle +3 + v0.31.0 Account/StatusReadPort +1（Account 17 / OAuth 14 / LoginInteraction 6 / Lifecycle 3）
        var keys = AuthCenterCapabilityGroups.Registrations.Select(r => (r.Group, r.ServiceType, r.ImplementationType)).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.All(AuthCenterCapabilityGroups.Registrations, r => Assert.Contains(r.Group, AuthCenterCapabilityGroups.Groups));
        Assert.Equal(14, AuthCenterCapabilityGroups.Registrations.Count(r => r.ServiceType.Namespace == typeof(ITokenService).Namespace
            && r.ServiceType.Name.EndsWith("Endpoint", StringComparison.Ordinal)));
        foreach (var pair in AuthCenterCapabilityGroups.Dependencies)
        {
            Assert.Contains(pair.Key, AuthCenterCapabilityGroups.Groups);
            Assert.All(pair.Value, dep => Assert.Contains(dep, AuthCenterCapabilityGroups.Groups));
        }

        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        // 双向精确比对：实际接口注册（排除基础设施 IMemoryCache/IRateLimitCheck/Options）⇔ 单源清单
        var actual = services
            .Where(d => d.ServiceType.IsInterface
                && d.ServiceType != typeof(IAuthCenterSystemUserProvider)   // 内部桥基础设施（非领域门面，显式排除）
                && (d.ServiceType.Namespace == typeof(ITokenService).Namespace || d.ServiceType == typeof(IBearerTokenVerifier)))
            .Select(d => d.ServiceType)
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();
        var expected = AuthCenterCapabilityGroups.Registrations
            .Select(r => r.ServiceType)
            .Append(typeof(ITokenBlacklistCache))   // V0.21.0 基础设施端口（TokenInfrastructure 注册）
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(expected, actual);
        Assert.Contains(services, d => d.ServiceType == typeof(ITokenBlacklistCache));
        Assert.Contains(services, d => d.ServiceType == typeof(ITokenMetadataService));
        Assert.Contains(services, d => d.ServiceType == typeof(TKW.Framework.Domain.BackgroundJobs.IBackgroundJob));
        Assert.Contains(services, d => d.ServiceType == typeof(AuthTokenBlacklistCleanupJob));
        // 每项实现类均实际注册（组归属/实现映射由单源 action 保证；AddConstructible throw-factory 由既有测试锁定；
        // IBearerTokenVerifier 为接线型 TryAddScoped 适配器——仅接口描述符 ImplementationType 指向实现，无独立 throw-factory 描述符）
        foreach (var reg in AuthCenterCapabilityGroups.Registrations)
        {
            if (reg.ServiceType == typeof(IBearerTokenVerifier) || reg.ServiceType == typeof(IAccountStatusReadPort))
            {
                Assert.Contains(services, d => d.ServiceType == reg.ServiceType && d.ImplementationType == reg.ImplementationType);
                continue;
            }
            Assert.Contains(services, d => d.ServiceType == reg.ImplementationType);
        }
    }

    /// <summary>MAJOR 2：主包领域门面零 [ApiExpose] 元数据（端点元数据唯一在 Abstractions 切片）。</summary>
    [Fact]
    public void Phase3_MainPackageInterfaces_HaveNoApiExposeMetadata()
    {
        var offenders = new List<string>();
        foreach (var type in typeof(ITokenService).Assembly.GetTypes().Where(t => t.IsInterface))
        {
            if (type.GetCustomAttribute<TKW.Framework.CodeGeneration.ApiExposeAttribute>() is not null)
                offenders.Add(type.FullName!);
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (method.GetCustomAttribute<TKW.Framework.CodeGeneration.ApiExposeAttribute>() is not null)
                    offenders.Add($"{type.FullName}.{method.Name}");
            }
        }
        Assert.Empty(offenders);
    }

    /// <summary>v0.20.0 Phase 3 P3-4：VerifyMode 死枚举/属性断代删除（P11）。</summary>
    [Fact]
    public void Phase3P4_VerifyMode_Removed()
    {
        Assert.Null(typeof(AuthCenterOptions).GetProperty("VerifyMode"));
        Assert.Null(typeof(AuthCenterOptions).Assembly.GetType("TKWF.Ext.AuthCenter.VerifyMode"));
    }

    /// <summary>v0.19.0 Phase 2c（Oracle 方向 A）：短信引擎唯一归 SmsCode——AuthCenter 删自有 Sms 配置/ISmsSender，
    /// 保留 ISmsVerificationService 委托门面；声明 SmsCode 依赖（不强制消费方 Enable，运行期缺引擎 503）。</summary>
    [Fact]
    public void Phase2c_SmsEngineDelegated_AuthCenterOwnSmsRemoved()
    {
        Assert.Null(typeof(AuthCenterOptions).GetProperty("Sms"));
        Assert.Null(typeof(AuthCenterOptions).GetProperty("SecretEncryptionKeyPath"));

        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        Assert.Contains(services, d => d.ServiceType == typeof(ISmsVerificationService));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(TKWF.Ext.SmsCode.ISmsSender));
        Assert.DoesNotContain(services, d => d.ImplementationType?.Name == "AuthCenterSmsSender");
    }

    /// <summary>v0.19.0 Phase 2a（PlatformCredential 下线）：死配置 `SecretEncryptionKeyPath` 与 keyed `ISymmetricKeyProvider`
    /// 注册清理锁定；initializer 不再注册任何 PlatformCredential 门面。</summary>
    [Fact]
    public void Phase2a_PlatformCredentialRemoved_OptionsAndRegistrationsClean()
    {
        Assert.Null(typeof(AuthCenterOptions).GetProperty("SecretEncryptionKeyPath"));

        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        Assert.DoesNotContain(services, d => d.ServiceType.FullName?.Contains("PlatformCredential") == true);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(TKW.Framework.Domain.KeyManagement.ISymmetricKeyProvider));
    }

    /// <summary>v0.18.0 Phase 1（v4.10.176 / Oracle P0-1）：框架 Bearer 管线端口实现注册归 **Domain 钩子**（TryAddScoped）；
    /// Web 钩子仅 Options（禁注册扩展普通类型——否则 TKWF_SG1b_WEBEXT_001 Error）。</summary>
    [Fact]
    public void ConfigureServices_RegistersBearerTokenVerifier_InDomainHookOnly()
    {
        var domainServices = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(domainServices);

        var descriptor = Assert.Single(domainServices, d => d.ServiceType == typeof(IBearerTokenVerifier));
        Assert.Equal(typeof(AuthCenterBearerTokenVerifier), descriptor.ImplementationType);
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);

        var webServices = new ServiceCollection();
        new AuthCenterWebExtension<TestUserInfo>().ConfigureServices(webServices);
        Assert.DoesNotContain(webServices, d => d.ServiceType == typeof(IBearerTokenVerifier));
    }

    private sealed class ConsumerTokenService : ITokenService
    {
        public System.Threading.Tasks.Task<TokenIssueResult> IssueTokenAsync(TokenIssueRequest request, System.Threading.CancellationToken ct = default)
            => throw new System.NotImplementedException();
        public System.Threading.Tasks.Task<TokenValidationResult> ValidateTokenAsync(string accessToken, System.Threading.CancellationToken ct = default)
            => throw new System.NotImplementedException();
        public System.Threading.Tasks.Task<TokenResponse> RefreshTokenAsync(RefreshRequest request, System.Threading.CancellationToken ct = default)
            => throw new System.NotImplementedException();
        public System.Threading.Tasks.Task RevokeTokenAsync(string jti, string reason, string? userId = null, System.DateTime? tokenExpiresAt = null, System.Threading.CancellationToken ct = default)
            => throw new System.NotImplementedException();
        public System.Threading.Tasks.Task<VerifyResponse> GetCurrentTokenInfoAsync(System.Threading.CancellationToken ct = default)
            => throw new System.NotImplementedException();
        public System.Threading.Tasks.Task RevokeCurrentSessionAsync(System.Threading.CancellationToken ct = default)
            => throw new System.NotImplementedException();
        public System.Threading.Tasks.Task<int> RevokeAllForUserAsync(string userId, string reason = "security", System.Threading.CancellationToken ct = default)
            => throw new System.NotImplementedException();
    }
}
