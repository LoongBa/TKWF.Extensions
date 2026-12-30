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
using TKW.Framework.Utility.OAuthServer;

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
        // v0.28.0：OAuth 客户端管理端点（opt-in 特权运维面；[RequirePermission(AuthCenter.Clients.Manage)] + 门面 fail-closed 双保险）
        if (endpointOptions.ClientsAdminEndpointsEnabled)
            registry.MapGenerated<IOAuthClientsEndpoint>(registrationAssembly);
    }

    /// <summary>
    /// v0.20.0 Phase 3 P3-4 + v0.28.0 标准协议面 v1：协议端点（Discovery / JWKS + 标准协议面端点）——原生协议适配，
    /// 非门面 REST；匿名只读，经游客帧 <c>guest.Use&lt;...&gt;()</c> 调领域门面（Web 层零业务编排）。
    /// <para>v4.10.211 / ADR174：稳定外部协议契约经 <see cref="IProtocolEndpointBuilder.OnHostRoot"/> 挂宿主根
    /// （<c>/auth/.well-known/openid-configuration</c>、<c>/auth/jwks</c>、<c>/auth/userinfo</c> 等）；
    /// <c>MapGenerated</c> 厚领域 REST 仍留 REST 根 <c>/api/auth/*</c>。</para>
    /// <para>§6.2 开关矩阵：master <see cref="AuthCenterEndpointOptions.OAuthProtocolEndpointsEnabled"/> 默认 false
    /// （fail-safe opt-in）——false 时**保持 legacy 响应行为**（仅 <see cref="AuthCenterEndpointOptions.DiscoveryEndpointEnabled"/>/
    /// <see cref="AuthCenterEndpointOptions.JwksEndpointEnabled"/> 两最小端点，Discovery 仅 <c>issuer</c>+<c>jwks_uri</c>
    /// 由请求路径推导；JWKS 读 <see cref="ITokenMetadataService.GetMetadataAsync"/> 同一 KeyRing），新端点开关一律不生效；
    /// true 时挂标准 Discovery/JWKS 并按各端点独立开关挂 <c>/userinfo</c>（GET/POST/OPTIONS）、<c>/introspect</c>（POST）、
    /// <c>/revoke</c>（POST）、<c>/end_session</c>（GET/POST）。全部端点匿名挂宿主根。</para>
    /// </summary>
    public void DeclareProtocolEndpoints(IProtocolEndpointBuilder builder)
    {
        var endpointOptions = ResolveOptions(builder.ServiceProvider);
        var hostRoot = builder.OnHostRoot();

        // v0.27.0 WP-D §2.1/§2.4：SCIM 2.0 协议面子集（独立于 OAuth master；默认关闭；9 条路由挂宿主根 /auth/scim/v2/*）
        if (endpointOptions.ScimEndpointsEnabled)
        {
            hostRoot.Map("/scim/v2/Users", "GET").WithHandler((RequestDelegate)AuthCenterScimHttpBinding.HandleListUsersAsync);
            hostRoot.Map("/scim/v2/Users", "POST").WithHandler((RequestDelegate)AuthCenterScimHttpBinding.HandleCreateUserAsync);
            hostRoot.Map("/scim/v2/Users/{id}", "GET").WithHandler((RequestDelegate)AuthCenterScimHttpBinding.HandleGetUserAsync);
            hostRoot.Map("/scim/v2/Users/{id}", "PUT").WithHandler((RequestDelegate)AuthCenterScimHttpBinding.HandleReplaceUserAsync);
            hostRoot.Map("/scim/v2/Users/{id}", "PATCH").WithHandler((RequestDelegate)AuthCenterScimHttpBinding.HandlePatchUserAsync);
            hostRoot.Map("/scim/v2/Users/{id}", "DELETE").WithHandler((RequestDelegate)AuthCenterScimHttpBinding.HandleDeleteUserAsync);
            hostRoot.Map("/scim/v2/ServiceProviderConfig", "GET").WithHandler((RequestDelegate)AuthCenterScimHttpBinding.HandleServiceProviderConfigAsync);
            hostRoot.Map("/scim/v2/ResourceTypes", "GET").WithHandler((RequestDelegate)AuthCenterScimHttpBinding.HandleResourceTypesAsync);
            hostRoot.Map("/scim/v2/Schemas", "GET").WithHandler((RequestDelegate)AuthCenterScimHttpBinding.HandleSchemasAsync);
        }

        // v0.27.0 WP-D §3.3：账号迁移管理面（REST 根 3 路由 + RequireAuthorization；默认关闭）
        if (endpointOptions.MigrationEndpointsEnabled)
        {
            builder.Map("/admin/migration/export", "POST").RequireAuthorization()
                .WithHandler((RequestDelegate)AuthCenterMigrationHttpBinding.HandleMigrationExportAsync);
            builder.Map("/admin/migration/import/preview", "POST").RequireAuthorization()
                .WithHandler((RequestDelegate)AuthCenterMigrationHttpBinding.HandleMigrationPreviewAsync);
            builder.Map("/admin/migration/import", "POST").RequireAuthorization()
                .WithHandler((RequestDelegate)AuthCenterMigrationHttpBinding.HandleMigrationImportAsync);
        }

        if (!endpointOptions.OAuthProtocolEndpointsEnabled)
        {
            // legacy 模式（默认）：响应形状与现状一致（Discovery 仅 issuer + 请求推导 jwks_uri；JWKS {keys:[...]}；
            // 数据源改读同一 KeyRing 的 GetMetadataAsync；新标准端点不映射——不出"半可用"）。
            if (endpointOptions.DiscoveryEndpointEnabled)
                hostRoot.Map("/.well-known/openid-configuration", "GET").WithHandler((RequestDelegate)HandleLegacyDiscoveryDocumentAsync);
            if (endpointOptions.JwksEndpointEnabled)
                hostRoot.Map("/jwks", "GET").WithHandler((RequestDelegate)HandleLegacyJwksAsync);
            return;
        }

        // 标准协议面（master=true）：全部匿名挂宿主根 /auth/*，逐端点开关独立门控（P13：本处仅控制 HTTP 暴露面）。
        if (endpointOptions.DiscoveryEndpointEnabled)
            hostRoot.Map("/.well-known/openid-configuration", "GET").WithHandler((RequestDelegate)HandleDiscoveryAsync);
        if (endpointOptions.JwksEndpointEnabled)
            hostRoot.Map("/jwks", "GET").WithHandler((RequestDelegate)HandleJwksAsync);
        if (endpointOptions.UserInfoEndpointEnabled)
            hostRoot.Map("/userinfo", "GET", "POST", "OPTIONS").WithHandler((RequestDelegate)HandleUserInfoAsync);
        if (endpointOptions.IntrospectEndpointEnabled)
            hostRoot.Map("/introspect", "POST").WithHandler((RequestDelegate)HandleIntrospectAsync);
        if (endpointOptions.RevokeEndpointEnabled)
            hostRoot.Map("/revoke", "POST").WithHandler((RequestDelegate)HandleRevokeAsync);
        if (endpointOptions.EndSessionEndpointEnabled)
            hostRoot.Map("/end_session", "GET", "POST").WithHandler((RequestDelegate)HandleEndSessionAsync);
        // v0.29.0 2b §2.1/§3.1：/authorize（GET）与 /token（POST/OPTIONS）——仅 master=true + 逐开关；只追加不重排
        if (endpointOptions.AuthorizeEndpointEnabled)
            hostRoot.Map("/authorize", "GET").WithHandler((RequestDelegate)HandleAuthorizeAsync);
        if (endpointOptions.TokenEndpointEnabled)
            hostRoot.Map("/token", "POST", "OPTIONS").WithHandler((RequestDelegate)HandleTokenAsync);
        // v0.26.0 WP-C §5.1：登录交互步骤 API 4 端点——仅 master=true + LoginInteractionEndpointsEnabled
        if (endpointOptions.LoginInteractionEndpointsEnabled)
        {
            hostRoot.Map(AuthCenterLoginInteractionHttpBinding.RouteTemplate, "GET")
                .WithHandler((RequestDelegate)AuthCenterLoginInteractionHttpBinding.HandleGetMetadataAsync);
            hostRoot.Map(AuthCenterLoginInteractionHttpBinding.ChallengeRouteTemplate, "POST")
                .WithHandler((RequestDelegate)AuthCenterLoginInteractionHttpBinding.HandleChallengeAsync);
            hostRoot.Map(AuthCenterLoginInteractionHttpBinding.VerifyRouteTemplate, "POST")
                .WithHandler((RequestDelegate)AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync);
            hostRoot.Map(AuthCenterLoginInteractionHttpBinding.CompleteRouteTemplate, "POST")
                .WithHandler((RequestDelegate)AuthCenterLoginInteractionHttpBinding.HandleCompleteAsync);
        }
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

    private static async Task HandleLegacyDiscoveryDocumentAsync(HttpContext ctx)
    {
        var metadata = await GetGuest(ctx).Use<ITokenMetadataService>()
            .GetMetadataAsync(ctx.RequestAborted).ConfigureAwait(false);
        var document = new AuthCenterDiscoveryDocument(metadata.Issuer, BuildDiscoveryJwksUri(ctx));
        await AuthCenterOAuthHttpBinding.WriteLegacyJsonAsync(ctx, System.Text.Json.JsonSerializer.Serialize(document)).ConfigureAwait(false);
    }

    private static async Task HandleLegacyJwksAsync(HttpContext ctx)
    {
        var metadata = await GetGuest(ctx).Use<ITokenMetadataService>()
            .GetMetadataAsync(ctx.RequestAborted).ConfigureAwait(false);
        var payload = new Dictionary<string, object?> { ["keys"] = metadata.Keys };
        await AuthCenterOAuthHttpBinding.WriteLegacyJsonAsync(ctx, System.Text.Json.JsonSerializer.Serialize(payload)).ConfigureAwait(false);
    }

    private static async Task HandleDiscoveryAsync(HttpContext ctx)
    {
        var guest = GetGuest(ctx);
        await AuthCenterOAuthHttpBinding.ExecuteAsync(
            ctx,
            ct => guest.Use<IAuthCenterOAuthProtocolService>().GetDiscoveryAsync(AuthCenterOAuthHttpBinding.GetRemoteIp(ctx), ct),
            OAuthHttpCachePolicy.PublicShort).ConfigureAwait(false);
    }

    private static async Task HandleJwksAsync(HttpContext ctx)
    {
        var guest = GetGuest(ctx);
        await AuthCenterOAuthHttpBinding.ExecuteAsync(
            ctx,
            ct => guest.Use<IAuthCenterOAuthProtocolService>().GetJwksAsync(AuthCenterOAuthHttpBinding.GetRemoteIp(ctx), ct),
            OAuthHttpCachePolicy.PublicShort).ConfigureAwait(false);
    }

    private static async Task HandleUserInfoAsync(HttpContext ctx)
    {
        var guest = GetGuest(ctx);
        if (HttpMethods.IsOptions(ctx.Request.Method))
        {
            await AuthCenterOAuthHttpBinding.WriteUserInfoPreflightAsync(ctx).ConfigureAwait(false);
            return;
        }

        // P1-5：/userinfo 单一出口——入口一次预置 CORS 头（Origin 命中时），成功/400/401/403/429/500 分支
        // 均经 ExecuteAsync → WriteResultAsync 统一写出并保留这些头（错误体与 WWW-Authenticate 浏览器可读）。
        AuthCenterOAuthHttpBinding.ApplyUserInfoCorsHeaders(ctx);
        var bearer = AuthCenterOAuthHttpBinding.ReadBearerToken(ctx);
        var remoteIp = AuthCenterOAuthHttpBinding.GetRemoteIp(ctx);
        await AuthCenterOAuthHttpBinding.ExecuteAsync(
            ctx,
            ct => guest.Use<IAuthCenterOAuthProtocolService>().GetUserInfoAsync(bearer, remoteIp, ct),
            OAuthHttpCachePolicy.NoStore).ConfigureAwait(false);
    }

    private static async Task HandleIntrospectAsync(HttpContext ctx)
    {
        var guest = GetGuest(ctx);
        var form = await AuthCenterOAuthHttpBinding.ReadFormAsync(ctx).ConfigureAwait(false);
        if (form.Status != OAuthFormReadStatus.Ok)
        {
            await AuthCenterOAuthHttpBinding
                .WriteResultAsync(ctx, AuthCenterOAuthHttpBinding.ToErrorResult(form.Status), OAuthHttpCachePolicy.NoStore)
                .ConfigureAwait(false);
            return;
        }

        var remoteIp = AuthCenterOAuthHttpBinding.GetRemoteIp(ctx);
        var basicStatus = AuthCenterOAuthHttpBinding.TryReadBasicCredentials(ctx, out var basicId, out var basicSecret);
        if (basicStatus == OAuthBasicHeaderStatus.Invalid)
        {
            // P2-2：Basic 头非法统一走领域门面（同 oauth:auth:{ip} 限流 + ClientAuthFailed 审计），Web 层不自行短路
            await AuthCenterOAuthHttpBinding.ExecuteAsync(
                ctx,
                ct => guest.Use<IAuthCenterOAuthProtocolService>().RejectClientAuthenticationAsync("introspect", remoteIp, ct: ct),
                OAuthHttpCachePolicy.NoStore).ConfigureAwait(false);
            return;
        }

        var auth = AuthCenterOAuthHttpBinding.BuildClientAuthenticationRequest(basicStatus, basicId, basicSecret, form.Values);
        var token = AuthCenterOAuthHttpBinding.GetValue(form.Values, "token");
        var tokenTypeHint = AuthCenterOAuthHttpBinding.GetValue(form.Values, "token_type_hint");
        await AuthCenterOAuthHttpBinding.ExecuteAsync(
            ctx,
            ct => guest.Use<IAuthCenterOAuthProtocolService>().IntrospectAsync(auth, token, tokenTypeHint, remoteIp, ct),
            OAuthHttpCachePolicy.NoStore).ConfigureAwait(false);
    }

    private static async Task HandleRevokeAsync(HttpContext ctx)
    {
        var guest = GetGuest(ctx);
        var form = await AuthCenterOAuthHttpBinding.ReadFormAsync(ctx).ConfigureAwait(false);
        if (form.Status != OAuthFormReadStatus.Ok)
        {
            await AuthCenterOAuthHttpBinding
                .WriteResultAsync(ctx, AuthCenterOAuthHttpBinding.ToErrorResult(form.Status), OAuthHttpCachePolicy.NoStore)
                .ConfigureAwait(false);
            return;
        }

        var remoteIp = AuthCenterOAuthHttpBinding.GetRemoteIp(ctx);
        var basicStatus = AuthCenterOAuthHttpBinding.TryReadBasicCredentials(ctx, out var basicId, out var basicSecret);
        if (basicStatus == OAuthBasicHeaderStatus.Invalid)
        {
            // P2-2：Basic 头非法统一走领域门面（同 oauth:auth:{ip} 限流 + ClientAuthFailed 审计），Web 层不自行短路
            await AuthCenterOAuthHttpBinding.ExecuteAsync(
                ctx,
                ct => guest.Use<IAuthCenterOAuthProtocolService>().RejectClientAuthenticationAsync("revoke", remoteIp, ct: ct),
                OAuthHttpCachePolicy.NoStore).ConfigureAwait(false);
            return;
        }

        var auth = AuthCenterOAuthHttpBinding.BuildClientAuthenticationRequest(basicStatus, basicId, basicSecret, form.Values);
        var token = AuthCenterOAuthHttpBinding.GetValue(form.Values, "token");
        var tokenTypeHint = AuthCenterOAuthHttpBinding.GetValue(form.Values, "token_type_hint");
        await AuthCenterOAuthHttpBinding.ExecuteAsync(
            ctx,
            ct => guest.Use<IAuthCenterOAuthProtocolService>().RevokeAsync(auth, token, tokenTypeHint, remoteIp, ct),
            OAuthHttpCachePolicy.NoStore).ConfigureAwait(false);
    }

    private static async Task HandleEndSessionAsync(HttpContext ctx)
    {
        var guest = GetGuest(ctx);
        var source = HttpMethods.IsPost(ctx.Request.Method)
            ? await AuthCenterOAuthHttpBinding.ReadFormAsync(ctx).ConfigureAwait(false)
            : AuthCenterOAuthHttpBinding.ReadQuery(ctx);
        if (source.Status != OAuthFormReadStatus.Ok)
        {
            await AuthCenterOAuthHttpBinding
                .WriteResultAsync(ctx, AuthCenterOAuthHttpBinding.ToErrorResult(source.Status), OAuthHttpCachePolicy.NoStore)
                .ConfigureAwait(false);
            return;
        }

        var idTokenHint = AuthCenterOAuthHttpBinding.GetValue(source.Values, "id_token_hint");
        var postLogoutRedirectUri = AuthCenterOAuthHttpBinding.GetValue(source.Values, "post_logout_redirect_uri");
        var state = AuthCenterOAuthHttpBinding.GetValue(source.Values, "state");
        var remoteIp = AuthCenterOAuthHttpBinding.GetRemoteIp(ctx);
        await AuthCenterOAuthHttpBinding.ExecuteAsync(
            ctx,
            ct => guest.Use<IAuthCenterOAuthProtocolService>().EndSessionAsync(idTokenHint, postLogoutRedirectUri, state, remoteIp, ct),
            OAuthHttpCachePolicy.NoStore).ConfigureAwait(false);
    }

    private static async Task HandleAuthorizeAsync(HttpContext ctx)
    {
        var guest = GetGuest(ctx);
        // 重复关键参数（client_id/redirect_uri/response_type/scope/state/nonce/code_challenge/prompt/max_age/acr_values...）
        // → 400 最小 HTML 错误页（不回跳、零入参回显；§2.1/§2.2）
        var query = AuthCenterOAuthHttpBinding.ReadQuery(ctx, AuthCenterOAuthHttpBinding.AuthorizeSingleValueKeys);
        if (query.Status != OAuthFormReadStatus.Ok)
        {
            await AuthCenterOAuthHttpBinding
                .WriteResultAsync(ctx, OAuthAuthorizeErrorPage.BadRequest(OAuthErrorCodes.InvalidRequest), OAuthHttpCachePolicy.NoStore)
                .ConfigureAwait(false);
            return;
        }

        var values = query.Values;
        var request = new OAuthAuthorizeHttpRequest(
            ClientId: AuthCenterOAuthHttpBinding.GetValue(values, "client_id"),
            RedirectUri: AuthCenterOAuthHttpBinding.GetValue(values, "redirect_uri"),
            ResponseType: AuthCenterOAuthHttpBinding.GetValue(values, "response_type"),
            Scope: AuthCenterOAuthHttpBinding.GetValue(values, "scope"),
            State: AuthCenterOAuthHttpBinding.GetValue(values, "state"),
            Nonce: AuthCenterOAuthHttpBinding.GetValue(values, "nonce"),
            CodeChallenge: AuthCenterOAuthHttpBinding.GetValue(values, "code_challenge"),
            CodeChallengeMethod: AuthCenterOAuthHttpBinding.GetValue(values, "code_challenge_method"),
            Prompt: AuthCenterOAuthHttpBinding.GetValue(values, "prompt"),
            MaxAge: AuthCenterOAuthHttpBinding.GetValue(values, "max_age"),
            AcrValues: AuthCenterOAuthHttpBinding.GetValue(values, "acr_values"),
            LoginHint: AuthCenterOAuthHttpBinding.GetValue(values, "login_hint"),
            ResponseMode: AuthCenterOAuthHttpBinding.GetValue(values, "response_mode"),
            SsoCookieValue: ReadSsoSessionCookie(ctx));

        var remoteIp = AuthCenterOAuthHttpBinding.GetRemoteIp(ctx);
        await AuthCenterOAuthHttpBinding.ExecuteAsync(
            ctx,
            ct => guest.Use<IAuthCenterOAuthAuthorizeService>().AuthorizeAsync(request, remoteIp, ct),
            OAuthHttpCachePolicy.NoStore).ConfigureAwait(false);
    }

    private static async Task HandleTokenAsync(HttpContext ctx)
    {
        var guest = GetGuest(ctx);
        if (HttpMethods.IsOptions(ctx.Request.Method))
        {
            await AuthCenterOAuthHttpBinding.WriteTokenPreflightAsync(ctx).ConfigureAwait(false);
            return;
        }

        // /token 入口一次预置 CORS 头（Origin 命中白名单时）——全部成功/错误/异常分支经 WriteResultAsync 保留（无 Allow-Credentials）
        AuthCenterOAuthHttpBinding.ApplyCorsHeaders(ctx);

        var form = await AuthCenterOAuthHttpBinding.ReadFormAsync(ctx).ConfigureAwait(false);
        if (form.Status != OAuthFormReadStatus.Ok)
        {
            await AuthCenterOAuthHttpBinding
                .WriteResultAsync(ctx, AuthCenterOAuthHttpBinding.ToErrorResult(form.Status), OAuthHttpCachePolicy.NoStore)
                .ConfigureAwait(false);
            return;
        }

        var remoteIp = AuthCenterOAuthHttpBinding.GetRemoteIp(ctx);
        var basicStatus = AuthCenterOAuthHttpBinding.TryReadBasicCredentials(ctx, out var basicId, out var basicSecret);
        if (basicStatus == OAuthBasicHeaderStatus.Invalid)
        {
            // P2-2 同口径：Basic 头非法统一走领域门面（oauth:auth:{ip} 限流 + ClientAuthFailed 审计）
            await AuthCenterOAuthHttpBinding.ExecuteAsync(
                ctx,
                ct => guest.Use<IAuthCenterOAuthProtocolService>().RejectClientAuthenticationAsync("token", remoteIp, ct: ct),
                OAuthHttpCachePolicy.NoStore).ConfigureAwait(false);
            return;
        }

        var auth = AuthCenterOAuthHttpBinding.BuildClientAuthenticationRequest(basicStatus, basicId, basicSecret, form.Values);
        var tokenRequest = new OAuthTokenHttpRequest(
            GrantType: AuthCenterOAuthHttpBinding.GetValue(form.Values, "grant_type"),
            Code: AuthCenterOAuthHttpBinding.GetValue(form.Values, "code"),
            RedirectUri: AuthCenterOAuthHttpBinding.GetValue(form.Values, "redirect_uri"),
            CodeVerifier: AuthCenterOAuthHttpBinding.GetValue(form.Values, "code_verifier"),
            RefreshToken: AuthCenterOAuthHttpBinding.GetValue(form.Values, "refresh_token"),
            Scope: AuthCenterOAuthHttpBinding.GetValue(form.Values, "scope"));
        await AuthCenterOAuthHttpBinding.ExecuteAsync(
            ctx,
            ct => guest.Use<IAuthCenterOAuthTokenService>().TokenAsync(auth, tokenRequest, remoteIp, ct),
            OAuthHttpCachePolicy.NoStore).ConfigureAwait(false);
    }

    /// <summary>读取 <c>__Secure-ac-sess</c> SSO 会话 cookie 原值（缺失/多值 → null；验签/解密归领域）。</summary>
    private static string? ReadSsoSessionCookie(HttpContext ctx)
    {
        if (!ctx.Request.Headers.TryGetValue("Cookie", out var cookieHeaders) || cookieHeaders.Count == 0)
            return null;

        string? value = null;
        var matches = 0;
        foreach (var header in cookieHeaders)
        {
            if (string.IsNullOrEmpty(header))
                continue;
            foreach (var part in header.Split(';'))
            {
                var pair = part.Trim();
                var eq = pair.IndexOf('=');
                if (eq <= 0)
                    continue;
                if (!string.Equals(pair[..eq].Trim(), OAuthSessionCookie.Name, StringComparison.Ordinal))
                    continue;
                matches++;
                value = pair[(eq + 1)..].Trim();
            }
        }

        return matches == 1 && !string.IsNullOrEmpty(value) ? value : null;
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