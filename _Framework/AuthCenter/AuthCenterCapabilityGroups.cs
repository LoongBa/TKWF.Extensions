using System;
using System.Collections.Generic;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Web.Authentication;
using TKW.Framework.Utility.Caching;
using TKW.Framework.Utility.OAuthServer.KeyRing;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// v0.20.0 Phase 3 P3-3：AuthCenter 能力组注册清单单一事实源（结构化表驱动实际 DI 注册，消除手写双源）。
/// <para>组：Token / Account / Login / Authorization / Ticket / OAuth / LoginInteraction；每组由 Token/Account/Login/Authorization/Ticket partial 调用
/// <see cref="RegisterGroup"/> 及 OAuth/LoginInteraction 组注册执行；每项含 Group/ServiceType/ImplementationType/Register 动作（编译期泛型，无反射）。</para>
/// <para>运行时整组禁用不做（静态拆组 + 端点外部可选；见 v0.20.0 Phase 3 方案 §4.2）；<see cref="Dependencies"/> 仅元数据/测试期断言。</para>
/// </summary>
internal static class AuthCenterCapabilityGroups
{
    public const string Token = "Token";
    public const string Account = "Account";
    public const string Login = "Login";
    public const string Authorization = "Authorization";
    public const string Ticket = "Ticket";
    public const string OAuth = "OAuth";
    public const string LoginInteraction = "LoginInteraction";
    public const string Lifecycle = "Lifecycle";

    public sealed record Registration(string Group, Type ServiceType, Type ImplementationType, Action<IServiceCollection> Register);

    public static readonly IReadOnlyList<string> Groups = [Token, Account, Login, Authorization, Ticket, OAuth, LoginInteraction, Lifecycle];

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Dependencies =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [Token] = [],
            [Account] = [],
            [Login] = [Token, Account],
            [Authorization] = [Token, Account],
            [Ticket] = [Token, Account, Login],
            [OAuth] = [Token, Account],
            [LoginInteraction] = [Token, Account, Login, OAuth],
            [Lifecycle] = [Token, Account, OAuth]
        };

    public static readonly IReadOnlyList<Registration> Registrations =
    [
        // ── Token（8：含 ITokenMetadataService P3-4 与 3 个端点适配器） ──
        new(Token, typeof(ITokenService), typeof(TokenService), s => s.AddConstructibleService<ITokenService, TokenService>()),
        new(Token, typeof(ITokenMetadataService), typeof(TokenService), s => s.AddConstructibleService<ITokenMetadataService, TokenService>()),
        new(Token, typeof(ITokenBlacklistCleanupService), typeof(TokenBlacklistCleanupService), s => s.AddConstructibleService<ITokenBlacklistCleanupService, TokenBlacklistCleanupService>()),
        new(Token, typeof(IAuthLoginAttemptService), typeof(AuthLoginAttemptService), s => s.AddConstructibleService<IAuthLoginAttemptService, AuthLoginAttemptService>()),
        new(Token, typeof(ITokenVerifier), typeof(LocalJwtTokenVerifier), s => s.AddConstructibleService<ITokenVerifier, LocalJwtTokenVerifier>()),
        new(Token, typeof(IBearerTokenVerifier), typeof(AuthCenterBearerTokenVerifier), s => s.TryAddScoped<IBearerTokenVerifier, AuthCenterBearerTokenVerifier>()),
        new(Token, typeof(ITokenRefreshEndpoint), typeof(TokenRefreshEndpointAdapter), s => s.AddConstructibleService<ITokenRefreshEndpoint, TokenRefreshEndpointAdapter>()),
        new(Token, typeof(ITokenLogoutEndpoint), typeof(TokenLogoutEndpointAdapter), s => s.AddConstructibleService<ITokenLogoutEndpoint, TokenLogoutEndpointAdapter>()),
        new(Token, typeof(ITokenVerifyEndpoint), typeof(TokenVerifyEndpointAdapter), s => s.AddConstructibleService<ITokenVerifyEndpoint, TokenVerifyEndpointAdapter>()),

        // ── Account（17：10 + V0.21.0 管理端 2 + V0.25.0 口令校验/账号供应 2 + v0.26.0 WP-C 服务端写核 2 + v0.31.0 C4 无帧只读状态端口 1） ──
        new(Account, typeof(IAuthAccountQueryService), typeof(AuthAccountQueryService), s => s.AddConstructibleService<IAuthAccountQueryService, AuthAccountQueryService>()),
        new(Account, typeof(ISsoAccountQueryService), typeof(AuthAccountQueryService), s => s.AddConstructibleService<ISsoAccountQueryService, AuthAccountQueryService>()),
        new(Account, typeof(IAuthAccountService), typeof(AuthAccountService), s => s.AddConstructibleService<IAuthAccountService, AuthAccountService>()),
        new(Account, typeof(IPlatformAccountMapService), typeof(PlatformAccountMapService), s => s.AddConstructibleService<IPlatformAccountMapService, PlatformAccountMapService>()),
        new(Account, typeof(IAuthFactorService), typeof(AuthFactorService), s => s.AddConstructibleService<IAuthFactorService, AuthFactorService>()),
        new(Account, typeof(IFreezeService), typeof(FreezeService), s => s.AddConstructibleService<IFreezeService, FreezeService>()),
        new(Account, typeof(IFreezeStateProvider), typeof(FreezeStateProvider), s => s.AddConstructibleService<IFreezeStateProvider, FreezeStateProvider>()),
        // v0.31.0 C4（EduPlatform A″ restorer）：无 AOP 帧只读账号状态端口（接线型 Scoped——DI 注入 IEntityReadOnlyDAC）
        new(Account, typeof(IAccountStatusReadPort), typeof(AccountStatusReadPort), s => s.TryAddScoped<IAccountStatusReadPort, AccountStatusReadPort>()),
        new(Account, typeof(IExternalIdentityService), typeof(PlatformAccountMapService), s => s.AddConstructibleService<IExternalIdentityService, PlatformAccountMapService>()),
        new(Account, typeof(IExternalIdentityProvisioningService), typeof(ExternalIdentityProvisioningService), s => s.AddConstructibleService<IExternalIdentityProvisioningService, ExternalIdentityProvisioningService>()),
        new(Account, typeof(IWeakIdentityCleanupService), typeof(WeakIdentityCleanupService), s => s.AddConstructibleService<IWeakIdentityCleanupService, WeakIdentityCleanupService>()),
        // V0.21.0 管理端：领域管理门面 + 端点适配器
        new(Account, typeof(IAuthAccountAdminService), typeof(AuthAccountAdminService), s => s.AddConstructibleService<IAuthAccountAdminService, AuthAccountAdminService>()),
        new(Account, typeof(IAdminAccountsEndpoint), typeof(AdminAccountsEndpointAdapter), s => s.AddConstructibleService<IAdminAccountsEndpoint, AdminAccountsEndpointAdapter>()),
        // V0.25.0 WP-E 开发者复用面：口令校验门面（过渡/内部）+ 账号供应门面（进程内持久门面）
        new(Account, typeof(IPasswordVerificationService), typeof(PasswordVerificationService), s => s.AddConstructibleService<IPasswordVerificationService, PasswordVerificationService>()),
        new(Account, typeof(IAccountProvisioningService), typeof(AccountProvisioningService), s => s.AddConstructibleService<IAccountProvisioningService, AccountProvisioningService>()),
        // v0.26.0 WP-C §4.3/§6.4：账号凭据单一服务端写核（public IAccountCredentialService + internal ICredentialWriteCore 同实现双注册）
        new(Account, typeof(IAccountCredentialService), typeof(AccountCredentialService), s => s.AddConstructibleService<IAccountCredentialService, AccountCredentialService>()),
        new(Account, typeof(ICredentialWriteCore), typeof(AccountCredentialService), s => s.AddConstructibleService<ICredentialWriteCore, AccountCredentialService>()),

        // ── Login（14：2 Provider + 7 门面 + 5 端点适配器） ──
        new(Login, typeof(IAuthenticationProvider), typeof(SmsAuthenticationProvider), s => s.TryAddEnumerableConstructible<IAuthenticationProvider, SmsAuthenticationProvider>()),
        new(Login, typeof(IAuthenticationProvider), typeof(PasswordAuthenticationProvider), s => s.TryAddEnumerableConstructible<IAuthenticationProvider, PasswordAuthenticationProvider>()),
        new(Login, typeof(ISmsVerificationService), typeof(SmsVerificationService), s => s.AddConstructibleService<ISmsVerificationService, SmsVerificationService>()),
        new(Login, typeof(ISmsLoginService), typeof(SmsLoginService), s => s.AddConstructibleService<ISmsLoginService, SmsLoginService>()),
        new(Login, typeof(IPasswordLoginService), typeof(PasswordLoginService), s => s.AddConstructibleService<IPasswordLoginService, PasswordLoginService>()),
        new(Login, typeof(IPasswordLoginServiceContract), typeof(PasswordLoginService), s => s.AddConstructibleService<IPasswordLoginServiceContract, PasswordLoginService>()),
        new(Login, typeof(IExternalIdpLoginService), typeof(ExternalIdpLoginService), s => s.AddConstructibleService<IExternalIdpLoginService, ExternalIdpLoginService>()),
        new(Login, typeof(IPasswordResetService), typeof(PasswordResetService), s => s.AddConstructibleService<IPasswordResetService, PasswordResetService>()),
        new(Login, typeof(IFederatedLoginOrchestrator), typeof(FederatedLoginOrchestrator), s => s.AddConstructibleService<IFederatedLoginOrchestrator, FederatedLoginOrchestrator>()),
        new(Login, typeof(ISmsSendCodeEndpoint), typeof(SmsSendCodeEndpointAdapter), s => s.AddConstructibleService<ISmsSendCodeEndpoint, SmsSendCodeEndpointAdapter>()),
        new(Login, typeof(ISmsVerifyCodeEndpoint), typeof(SmsVerifyCodeEndpointAdapter), s => s.AddConstructibleService<ISmsVerifyCodeEndpoint, SmsVerifyCodeEndpointAdapter>()),
        new(Login, typeof(ISmsLoginEndpoint), typeof(SmsLoginEndpointAdapter), s => s.AddConstructibleService<ISmsLoginEndpoint, SmsLoginEndpointAdapter>()),
        new(Login, typeof(IPasswordLoginEndpoint), typeof(PasswordLoginEndpointAdapter), s => s.AddConstructibleService<IPasswordLoginEndpoint, PasswordLoginEndpointAdapter>()),
        new(Login, typeof(IExternalIdpLoginEndpoint), typeof(ExternalIdpLoginEndpointAdapter), s => s.AddConstructibleService<IExternalIdpLoginEndpoint, ExternalIdpLoginEndpointAdapter>()),

        // ── Authorization（3） ──
        new(Authorization, typeof(IAuthGrantQueryService), typeof(AuthGrantQueryService), s => s.AddConstructibleService<IAuthGrantQueryService, AuthGrantQueryService>()),
        new(Authorization, typeof(IAuthGrantCommandService), typeof(AuthGrantCommandService), s => s.AddConstructibleService<IAuthGrantCommandService, AuthGrantCommandService>()),
        new(Authorization, typeof(IGrantsEndpoint), typeof(GrantsEndpointAdapter), s => s.AddConstructibleService<IGrantsEndpoint, GrantsEndpointAdapter>()),

        // ── Ticket（7：IExternalTicketLoginService 唯一 Ticket 组） ──
        new(Ticket, typeof(IOAuthTicketService), typeof(OAuthTicketService), s => s.AddConstructibleService<IOAuthTicketService, OAuthTicketService>()),
        new(Ticket, typeof(IExternalTicketLoginService), typeof(ExternalTicketLoginService), s => s.AddConstructibleService<IExternalTicketLoginService, ExternalTicketLoginService>()),
        new(Ticket, typeof(IExternalTicketLoginServiceContract), typeof(ExternalTicketLoginService), s => s.AddConstructibleService<IExternalTicketLoginServiceContract, ExternalTicketLoginService>()),
        new(Ticket, typeof(IExternalTicketRedeemService), typeof(ExternalTicketRedeemService), s => s.AddConstructibleService<IExternalTicketRedeemService, ExternalTicketRedeemService>()),
        new(Ticket, typeof(IExternalTicketLoginEndpoint), typeof(ExternalTicketLoginEndpointAdapter), s => s.AddConstructibleService<IExternalTicketLoginEndpoint, ExternalTicketLoginEndpointAdapter>()),
        new(Ticket, typeof(IExternalTicketRedeemEndpoint), typeof(ExternalTicketRedeemEndpointAdapter), s => s.AddConstructibleService<IExternalTicketRedeemEndpoint, ExternalTicketRedeemEndpointAdapter>()),
        new(Ticket, typeof(IOAuthTicketExchangeEndpoint), typeof(OAuthTicketExchangeEndpointAdapter), s => s.AddConstructibleService<IOAuthTicketExchangeEndpoint, OAuthTicketExchangeEndpointAdapter>()),

        // ── OAuth（14：v0.28.0 标准协议面 11 + v0.29.0 2b 授权/令牌门面与 WP-C 端口 B 实现 3） ──
        new(OAuth, typeof(IAuthCenterOAuthClientRegistry), typeof(OAuthClientRegistryAdapter), s => s.AddConstructibleService<IAuthCenterOAuthClientRegistry, OAuthClientRegistryAdapter>()),
        new(OAuth, typeof(IAuthCenterOAuthUserClaimsProvider), typeof(OAuthUserClaimsAdapter), s => s.AddConstructibleService<IAuthCenterOAuthUserClaimsProvider, OAuthUserClaimsAdapter>()),
        new(OAuth, typeof(IAuthCenterOAuthProtocolService), typeof(AuthCenterOAuthProtocolService), s => s.AddConstructibleService<IAuthCenterOAuthProtocolService, AuthCenterOAuthProtocolService>()),
        new(OAuth, typeof(IOAuthClientAdminService), typeof(OAuthClientAdminService), s => s.AddConstructibleService<IOAuthClientAdminService, OAuthClientAdminService>()),
        // 密钥运维门面（§4.7：GetKeysAsync 同源 KeyRing 元数据 / ReloadKeysAsync manifest 原子换钥；仅领域调用不开 REST 面）
        new(OAuth, typeof(IAuthCenterOAuthKeyService), typeof(AuthCenterOAuthKeyService), s => s.AddConstructibleService<IAuthCenterOAuthKeyService, AuthCenterOAuthKeyService>()),
        new(OAuth, typeof(IOAuthClientsEndpoint), typeof(OAuthClientsEndpointAdapter), s => s.AddConstructibleService<IOAuthClientsEndpoint, OAuthClientsEndpointAdapter>()),
        // T1 存储 SPI 适配器 + 会话清理服务（约定类名：T1 创建）
        new(OAuth, typeof(IAuthCenterOAuthAuthorizationCodeStore), typeof(OAuthAuthorizationCodeStoreAdapter), s => s.AddConstructibleService<IAuthCenterOAuthAuthorizationCodeStore, OAuthAuthorizationCodeStoreAdapter>()),
        new(OAuth, typeof(IAuthCenterOAuthRefreshTokenStore), typeof(OAuthRefreshTokenStoreAdapter), s => s.AddConstructibleService<IAuthCenterOAuthRefreshTokenStore, OAuthRefreshTokenStoreAdapter>()),
        new(OAuth, typeof(IAuthCenterOAuthSessionStore), typeof(OAuthSessionStoreAdapter), s => s.AddConstructibleService<IAuthCenterOAuthSessionStore, OAuthSessionStoreAdapter>()),
        new(OAuth, typeof(IAuthCenterOAuthTokenStateInspector), typeof(OAuthTokenStateAdapter), s => s.AddConstructibleService<IAuthCenterOAuthTokenStateInspector, OAuthTokenStateAdapter>()),
        new(OAuth, typeof(IOAuthSessionCleanupService), typeof(OAuthSessionCleanupService), s => s.AddConstructibleService<IOAuthSessionCleanupService, OAuthSessionCleanupService>()),
        // v0.29.0 2b §4.3：/authorize 编排 + WP-C 冻结端口 B（IAuthorizationCodeIssuer 实现）+ /token 编排
        new(OAuth, typeof(IAuthCenterOAuthAuthorizeService), typeof(AuthCenterOAuthAuthorizeService), s => s.AddConstructibleService<IAuthCenterOAuthAuthorizeService, AuthCenterOAuthAuthorizeService>()),
        new(OAuth, typeof(IAuthorizationCodeIssuer), typeof(AuthCenterOAuthAuthorizeService), s => s.AddConstructibleService<IAuthorizationCodeIssuer, AuthCenterOAuthAuthorizeService>()),
        new(OAuth, typeof(IAuthCenterOAuthTokenService), typeof(AuthCenterOAuthTokenService), s => s.AddConstructibleService<IAuthCenterOAuthTokenService, AuthCenterOAuthTokenService>()),

        // ── LoginInteraction（6：v0.26.0 WP-C §6.4——4 因子 + 协调器 + 步骤 API 内部面） ──
        new(LoginInteraction, typeof(IAuthenticationMethod), typeof(PasswordFactor), s => s.TryAddEnumerableConstructible<IAuthenticationMethod, PasswordFactor>()),
        new(LoginInteraction, typeof(IAuthenticationMethod), typeof(SmsFactor), s => s.TryAddEnumerableConstructible<IAuthenticationMethod, SmsFactor>()),
        new(LoginInteraction, typeof(IAuthenticationMethod), typeof(EmailOtpFactor), s => s.TryAddEnumerableConstructible<IAuthenticationMethod, EmailOtpFactor>()),
        new(LoginInteraction, typeof(IAuthenticationMethod), typeof(FederatedFactor), s => s.TryAddEnumerableConstructible<IAuthenticationMethod, FederatedFactor>()),
        new(LoginInteraction, typeof(ILoginInteractionCoordinator), typeof(LoginInteractionService), s => s.AddConstructibleService<ILoginInteractionCoordinator, LoginInteractionService>()),
        new(LoginInteraction, typeof(ILoginInteractionStepService), typeof(LoginInteractionService), s => s.AddConstructibleService<ILoginInteractionStepService, LoginInteractionService>()),

        // ── Lifecycle（v0.27.0 WP-D：SCIM 2.0 协议面 + 账号迁移门面，+3；总 72） ──
        new(Lifecycle, typeof(IAuthCenterScimProtocolService), typeof(AuthCenterScimProtocolService), s => s.AddConstructibleService<IAuthCenterScimProtocolService, AuthCenterScimProtocolService>()),
        new(Lifecycle, typeof(IScimUserService), typeof(ScimUserService), s => s.AddConstructibleService<IScimUserService, ScimUserService>()),
        new(Lifecycle, typeof(IAccountMigrationService), typeof(AccountMigrationService), s => s.AddConstructibleService<IAccountMigrationService, AccountMigrationService>())
    ];

    /// <summary>Token 组基础设施注册（KeyRing provider/ISigningKeyRing 单例 + IMemoryCache fallback；非领域接口清单）。</summary>
    private static readonly Action<IServiceCollection>[] TokenInfrastructure =
    [
        // v0.28.0 §4.7：唯一 KeyRing 单例 provider（TokenService/标准协议面/legacy Discovery 同源）+ ISigningKeyRing 单例
        s => s.AddSingleton<AuthCenterSigningKeyRingProvider>(),
        s => s.AddSingleton<ISigningKeyRing>(sp => sp.GetRequiredService<AuthCenterSigningKeyRingProvider>().Ring),
        s => s.TryAddSingleton<IMemoryCache, MemoryCache>(),
        // V0.21.0：黑名单读路径缓存抽象（默认单机内存；消费方可 services.Replace 为 Redis 等分布式实现）
        s => s.TryAddSingleton<ITokenBlacklistCache, MemoryTokenBlacklistCache>(),
    ];

    /// <summary>执行指定能力组的全部注册（唯一注册入口；partial 组方法仅调用本方法）。</summary>
    public static void RegisterGroup(IServiceCollection services, string group)
    {
        foreach (var registration in Registrations)
        {
            if (registration.Group == group)
                registration.Register(services);
        }

        if (group == Token)
        {
            foreach (var infrastructure in TokenInfrastructure)
                infrastructure(services);
        }
    }
}
