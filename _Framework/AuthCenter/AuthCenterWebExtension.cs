using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Hosting;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Web.Authentication;
using TKW.Framework.Domain.Web.Extensions;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心 Web 装配扩展（V0.6.0 归层迭代 T4——原 <c>JwtAuthenticationWebExtension</c> 归层更名 +
/// 内建标准对内端点；v4.10.45 Web 装配钩子 ADR87/D22/G18）——自描述 Web 装配需求，消费方
/// <c>UseWebExtensions</c> 一次声明。
/// <para>锚点：默认 <see cref="MiddlewareAnchor.BeforeAuthentication"/>——ContextExtraction 之后、
/// HttpAuthentication 之前执行（验签恢复 DomainUser 供框架认证判定——P0-1 锚点分桶设计目标）。</para>
/// <para>领域自治（G18 §3）：<see cref="ITokenVerifier"/> 等业务服务留 Domain 钩子
/// <see cref="AuthCenterExtensionInitializer{TUserInfo}"/> 注册——本 Web 钩子仅宿主注册（中间件 + 端点映射）。</para>
/// <para>配置分层（AGENTS §8）：领域决策在 <see cref="AuthCenterOptions"/>（TKWF:AuthCenter）；
/// 暴露面（端点开关）在 <see cref="AuthCenterEndpointOptions"/>（TKWF:AuthCenter:Web——
/// 不镜像领域配置，领域安全行为 Web 层不可关闭）；中间件行为（RejectInvalidToken）在框架通用
/// <see cref="BearerTokenAuthenticationOptions"/>（管线行为 POCO）。</para>
/// <para>v4.10.176（边界收敛 Phase 1）：HTTP Bearer 管线由框架 <see cref="BearerTokenAuthenticationMiddleware{TUserInfo}"/>
/// 承载（验签/短路/401/Option/三件套/认证标记/ambient 产物）；本扩展仅提供 <see cref="IBearerTokenVerifier"/>
/// 实现（Domain 钩子注册）与 <see cref="RestoreUser"/> 恢复委托（typed 验签结果 → <see cref="TokenValidationResult"/>）。
/// 委托直传（G18 §3）：restorer 经 <c>UseMiddleware</c> 实参直传，不经 Options；<see cref="RestoreUser"/> 消费方签名不变。</para>
/// <para>B3a/B3b（MapGenerated 生成化，Oracle1 2026-10-24 裁定）+ v0.20.0 Phase 3（12 端点契约切片/F3-1）：
/// REST 端点在 <see cref="DeclareEndpoints"/> 经
/// <see cref="IExtensionEndpointRegistry"/> 挂载门面全部 [ApiExpose] 端点（组路径 =
/// <c>TKWF:Api:RestBasePath</c>（缺省 /api）+ 程序集 [assembly: ExtensionModule("AuthCenter","auth")] 前缀 = /api/auth；
/// 旧 RoutePrefix 配置项已移除）。
/// 业务失败由门面抛类型化异常（DomainException 400 / RateLimitedException 429 / ServiceNotConfiguredException 503），
    /// 框架 <c>WebExceptionMiddleware</c> 统一映射，handler 内 FailReason→HTTP 重映射删除。</para>
/// <para>⚠️ 装配约束（V0.5.2 延伸）：须与 <c>UseWebSession</c> 同装配（ContextExtraction 阶段 2 写游客 DomainUser——
/// 匿名端点 handler 经游客帧 <c>guest.Use&lt;门面&gt;()</c> 调用守卫工厂门面；未装配 → 抛守卫 = 正确 fail 非静默降级）。</para>
/// </summary>
/// <typeparam name="TUserInfo">消费方用户类型。</typeparam>
public sealed class AuthCenterWebExtension<TUserInfo> : IWebExtension
    where TUserInfo : class, IUserInfo, new()
{
    /// <summary>消费方恢复委托（验签结果 → 已认证 DomainUser；UserHelper 子类内经 CreateUserInstance() 构建——需 Host 上下文）。
    /// <para>必填：消费方在 <c>Add&lt;AuthCenterWebExtension&lt;TUserInfo&gt;&gt;(x =&gt; x.RestoreUser = ...)</c> 设置；
    /// 未设置 → ConfigureMiddleware 抛 InvalidOperationException（启动期 fail-fast，避免运行时 NRE）。</para></summary>
    public Func<HttpContext, TokenValidationResult, Task<DomainUser<TUserInfo>>>? RestoreUser { get; set; }

    /// <summary>端点 Options 编程式配置（可选）——后于配置节 <c>TKWF:AuthCenter:Web</c> 应用。</summary>
    public Action<AuthCenterEndpointOptions>? ConfigureOptions { get; set; }

    /// <summary>中间件行为 Options 编程式配置（可选）——框架通用 <see cref="BearerTokenAuthenticationOptions.RejectInvalidToken"/>。</summary>
    public Action<BearerTokenAuthenticationOptions>? ConfigureMiddlewareOptions { get; set; }

    /// <summary>宿主注册（Build 前立即执行；configure 委托先于本方法——实例属性已就绪，零延迟闭包）。</summary>
    public void ConfigureServices(IServiceCollection services)
    {
        // Web 钩子仅宿主注册 Options（中间件行为/端点 Options）——IBearerTokenVerifier 实现由 Domain 钩子
        // TryAddScoped 注册（WEBEXT_001：Web 钩子禁注册扩展程序集普通类型；不得用 .Web 命名空间绕门）。
        services.AddOptions<BearerTokenAuthenticationOptions>();
        if (ConfigureMiddlewareOptions is not null)
            services.Configure(ConfigureMiddlewareOptions);
        services.AddOptions<AuthCenterEndpointOptions>();
        if (ConfigureOptions is not null)
            services.Configure(ConfigureOptions);
    }

    /// <summary>中间件挂载（BeforeAuthentication 锚点桶排空时执行）——restorer 委托直传框架 Bearer 中间件构造参数，不经 Options。</summary>
    public void ConfigureMiddleware(IApplicationBuilder app, DomainWebOptions options)
    {
        if (RestoreUser is null)
            throw new InvalidOperationException(
                "AuthCenterWebExtension.RestoreUser 未设置——消费方须在 UseWebExtensions 的 Add 委托内赋值（如 x.RestoreUser = ...）。");

        // 启动期 fail-fast（P7）：verifier 必须已由 Domain 钩子注册——建子 scope 解析（避免 ValidateScopes/根容器陷阱）；
        // 缺失 = 接线错误（Domain 钩子未随扩展启用执行），启动期暴露而非拖到首请求 503。
        using (var scope = app.ApplicationServices.GetRequiredService<IServiceScopeFactory>().CreateScope())
        {
            if (scope.ServiceProvider.GetService<IBearerTokenVerifier>() is null)
                throw new InvalidOperationException(
                    "IBearerTokenVerifier 未注册——请确认 AuthCenter 扩展已启用（Domain 钩子 AuthCenterExtensionInitializer.ConfigureServices 注册 AuthCenterBearerTokenVerifier）。");
        }

        var restoreUser = RestoreUser;
        Func<HttpContext, BearerTokenVerificationResult, CancellationToken, Task<DomainUser<TUserInfo>>> restorer =
            (ctx, verification, _) => restoreUser(ctx, ToTokenValidationResult(verification));
        app.UseMiddleware<BearerTokenAuthenticationMiddleware<TUserInfo>>(restorer);
    }

    /// <summary>typed 验签结果 → 消费方 <see cref="TokenValidationResult"/>（规范键经 <see cref="AuthCenterTokenClaimKeys"/> 单源读取；
    /// 缺键/形态非法 fail-closed <c>TOKEN_CLAIMS_INVALID</c> → 框架中间件 restorer 域恒 401）。</summary>
    private static TokenValidationResult ToTokenValidationResult(BearerTokenVerificationResult verification)
    {
        var claims = verification.Claims;
        if (!claims.TryGetValue(AuthCenterTokenClaimKeys.AuthType, out var authType) || string.IsNullOrWhiteSpace(authType))
            throw new AuthenticationException(AuthCenterTokenClaimKeys.InvalidClaimsCode);
        if (!claims.TryGetValue(AuthCenterTokenClaimKeys.AuthLevel, out var authLevelText)
            || string.IsNullOrWhiteSpace(authLevelText)
            || !int.TryParse(authLevelText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var authLevel))
            throw new AuthenticationException(AuthCenterTokenClaimKeys.InvalidClaimsCode);
        var channelType = claims.TryGetValue(AuthCenterTokenClaimKeys.ChannelType, out var rawChannelType)
            ? rawChannelType
            : null;
        return new TokenValidationResult(
            verification.UserId,
            authType,
            authLevel,
            verification.Jti,
            verification.ExpiresAtUtc.UtcDateTime,
            claims,
            channelType);
    }

    /// <summary>
    /// v0.20.0 Phase 3 P3-1/P3-2：经窄接口 <see cref="IExtensionEndpointRegistry"/> 按 12 个端点契约切片
    /// （Abstractions，F3-1 显式传主包注册程序集）逐端点挂载 [ApiExpose] 生成端点；每开关一一对应一个切片（无 OR 合并）。
    /// <para>⚠️ 路由前缀：组路径 = <c>TKWF:Api:RestBasePath</c>（缺省 /api）+ <c>TKWF:Api:Modules:AuthCenter:Prefix</c>
    /// （缺省回退程序集 [assembly: ExtensionModule("AuthCenter","auth")] 默认前缀 auth）；旧 RoutePrefix 配置项已移除。</para></summary>
    public void DeclareEndpoints(IExtensionEndpointRegistry registry)
    {
        var endpointOptions = ResolveOptions(registry.ServiceProvider);
        // v0.20.0 Phase 3 P3-1/P3-2（F3-1/ADR161）：12 个端点契约切片在 Abstractions（跨程序集）——
        // 显式传主包注册程序集（组/前缀/catalog 按 registrationAssembly 定位）；逐端点一一门控，无 OR 合并。
        var registrationAssembly = typeof(AuthCenterWebExtension<>).Assembly;

        if (endpointOptions.SmsSendCodeEndpointEnabled)
            registry.MapGenerated<ISmsSendCodeEndpoint>(registrationAssembly);
        if (endpointOptions.SmsVerifyEndpointEnabled)
            registry.MapGenerated<ISmsVerifyCodeEndpoint>(registrationAssembly);
        if (endpointOptions.SmsLoginEndpointEnabled)
            registry.MapGenerated<ISmsLoginEndpoint>(registrationAssembly);
        if (endpointOptions.PasswordLoginEndpointEnabled)
            registry.MapGenerated<IPasswordLoginEndpoint>(registrationAssembly);
        if (endpointOptions.ExternalLoginEndpointEnabled)
            registry.MapGenerated<IExternalIdpLoginEndpoint>(registrationAssembly);
        if (endpointOptions.TicketLoginEndpointEnabled)
            registry.MapGenerated<IExternalTicketLoginEndpoint>(registrationAssembly);
        if (endpointOptions.TicketRedeemEndpointEnabled)
            registry.MapGenerated<IExternalTicketRedeemEndpoint>(registrationAssembly);
        if (endpointOptions.RefreshEndpointEnabled)
            registry.MapGenerated<ITokenRefreshEndpoint>(registrationAssembly);
        if (endpointOptions.LogoutEndpointEnabled)
            registry.MapGenerated<ITokenLogoutEndpoint>(registrationAssembly);
        if (endpointOptions.TokenVerifyEndpointEnabled)
            registry.MapGenerated<ITokenVerifyEndpoint>(registrationAssembly);
        if (endpointOptions.GrantsEndpointEnabled)
            registry.MapGenerated<IGrantsEndpoint>(registrationAssembly);
        if (endpointOptions.TicketExchangeEndpointEnabled)
            registry.MapGenerated<IOAuthTicketExchangeEndpoint>(registrationAssembly);
        // V0.21.0：管理端 API 默认 false（opt-in 暴露；领域权限 fail-closed 双保险不受影响）
        if (endpointOptions.AdminAccountsEndpointsEnabled)
            registry.MapGenerated<IAdminAccountsEndpoint>(registrationAssembly);
    }

    /// <summary>
    /// v0.20.0 Phase 3 P3-4：协议端点（OIDC Discovery 最小元数据 + JWKS 公钥）——原生协议适配，非门面 REST；
    /// 匿名只读，经游客帧 <c>guest.Use&lt;ITokenMetadataService&gt;()</c> 读取当前签名验证公钥（只导出<strong>公钥</strong>参数）。
    /// <para>v4.10.211 / ADR174：稳定外部协议契约经 <see cref="IProtocolEndpointBuilder.OnHostRoot"/> 挂宿主根
    /// （<c>/auth/.well-known/openid-configuration</c>、<c>/auth/jwks</c>）；<c>MapGenerated</c> 厚领域 REST 仍留 REST 根 <c>/api/auth/*</c>。</para>
    /// </summary>
    public void DeclareProtocolEndpoints(IProtocolEndpointBuilder builder)
    {
        var endpointOptions = ResolveOptions(builder.ServiceProvider);
        var hostRoot = builder.OnHostRoot();
        if (endpointOptions.DiscoveryEndpointEnabled)
            hostRoot.Map("/.well-known/openid-configuration", "GET").WithHandler(HandleDiscoveryDocument);
        if (endpointOptions.JwksEndpointEnabled)
            hostRoot.Map("/jwks", "GET").WithHandler(HandleJwks);
    }

    internal static string BuildDiscoveryJwksUri(HttpContext ctx)
    {
        const string discoverySuffix = "/.well-known/openid-configuration";
        var requestPath = (ctx.Request.Path.Value ?? string.Empty).TrimEnd('/');
        if (!requestPath.EndsWith(discoverySuffix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Discovery 端点请求路径异常：{ctx.Request.Path}");
        var basePath = requestPath[..^discoverySuffix.Length];
        return $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.PathBase}{basePath}/jwks";
    }

    private static IResult HandleDiscoveryDocument(HttpContext ctx)
    {
        var metadata = GetGuest(ctx).Use<ITokenMetadataService>().GetMetadata();
        var document = new AuthCenterDiscoveryDocument(metadata.Issuer, BuildDiscoveryJwksUri(ctx));
        return Results.Text(System.Text.Json.JsonSerializer.Serialize(document), "application/json");
    }

    private static IResult HandleJwks(HttpContext ctx)
    {
        var metadata = GetGuest(ctx).Use<ITokenMetadataService>().GetMetadata();
        var payload = new Dictionary<string, object?> { ["keys"] = metadata.Keys };
        return Results.Text(System.Text.Json.JsonSerializer.Serialize(payload), "application/json");
    }

    private static DomainUser<TUserInfo> GetGuest(HttpContext ctx)
    {
        if (ctx.Items["DomainUser"] is not DomainUser<TUserInfo> guest)
            throw new InvalidOperationException(
                "游客帧缺失——AuthCenterWebExtension 协议端点须与 UseWebSession 同装配（ContextExtraction 写游客 DomainUser）。");
        return guest;
    }

    /// <summary>端点 Options 解析（HealthCheck 先例——IOptions → IConfiguration 直读 → 默认值 三段兜底）。</summary>
    private static AuthCenterEndpointOptions ResolveOptions(IServiceProvider services)
    {
        var options = services.GetService<IOptions<AuthCenterEndpointOptions>>()?.Value;
        if (options is not null) return options;
        var fallback = new AuthCenterEndpointOptions();
        services.GetService<IConfiguration>()?.GetSection("TKWF:AuthCenter:Web").Bind(fallback);
        return fallback;
    }
}