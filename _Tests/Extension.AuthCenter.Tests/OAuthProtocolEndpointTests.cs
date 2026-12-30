using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Hosting;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Web.Authentication;
using TKW.Framework.Domain.Web.Extensions;
using TKW.Framework.Domain.Web.Hosting;
using TKW.Framework.Utility.OAuthClient;
using TKW.Framework.Utility.OAuthServer;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using TKWF.Ext.Testing.Shared;
using Xunit;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.28.0 标准协议面 T3 端点黑盒/绑定测试（§5.2/§5.5/§7.2 中 T3 层职责）：
/// <list type="bullet">
/// <item><b>Handler 绑定级（<see cref="EndpointHarness"/>）</b>：经真实 <c>AuthCenterWebExtension.DeclareProtocolEndpoints</c>
/// 取得 handler 委托，在 <see cref="DefaultHttpContext"/> 上直接调用（游客帧 + <see cref="FakeOAuthProtocolService"/> 替换领域门面）——
/// 精确断言 T3 层职责：CORS 全响应/预检（无框架全局 CORS 中间件干扰）、Basic/Post/无凭据解析与转发、
/// form 内容类型/重复参数/64KB 体限、状态码/头映射（no-store / Pragma / WWW-Authenticate / Retry-After / Location）、
/// 异常 → 500 <c>server_error</c>、Domain Canceled 不吞、IP 传递。</item>
/// <item><b>真实 TestServer 宿主级（<see cref="StandardProtocolHost"/>）</b>：独立 TUserInfo 类型的
/// <c>ConfigWebAppDomain + UseWebSession + UseWebExtensions</c> 全链宿主（与共享 <see cref="AuthCenterEndpointHost"/>
/// 泛型静态 Root 不冲突），验证 /auth/* 标准端点路由可达、匿名放行、公开面挂载与 /api/auth/* 不挂协议端点。</item>
/// </list>
/// <para>说明：真实领域处理器（KeyRing/处理器/旧私有 token 隔离 P0-1 等）由领域层测试（T2/T2b/T1）锁定，本文件只验证 T3 Web 薄层；
/// 开关矩阵（DeclareProtocolEndpoints 路由集合）在 <see cref="AuthCenterWebExtensionTests"/> 单测。</para>
/// </summary>
public sealed class OAuthProtocolEndpointTests
{
    private const string AllowedOrigin = "https://spa.example.test";
    private const string RemoteIp = "203.0.113.7";
    private static readonly string[] CorsAllowed = [AllowedOrigin];

    // ═══════════════════════ Discovery / JWKS 转发 + 缓存头 ═══════════════════════

    [Fact]
    public async Task Discovery_Standard_ForwardsRemoteIp_AndWritesPublicCacheJson()
    {
        var harness = new EndpointHarness();
        harness.Service.DiscoveryResult = () => new OAuthEndpointResult(200, "{\"issuer\":\"https://auth.example.test/auth\"}");
        var resp = await harness.SendAsync("GET", "/.well-known/openid-configuration", ctx =>
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(RemoteIp));

        Assert.Equal(200, resp.StatusCode);
        Assert.Equal("{\"issuer\":\"https://auth.example.test/auth\"}", resp.Body);
        Assert.StartsWith("application/json", resp.ContentType, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("charset=utf-8", resp.ContentType, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("public, max-age=300", resp.Header("Cache-Control"));
        Assert.Null(resp.Header("Pragma"));
        Assert.False(resp.HasHeader("WWW-Authenticate"));
        Assert.Equal(1, harness.Service.DiscoveryCalls);
        Assert.Equal(RemoteIp, harness.Service.LastDiscoveryIp);
    }

    [Fact]
    public async Task Jwks_Standard_ForwardsRemoteIp_AndWritesPublicCacheJson()
    {
        var harness = new EndpointHarness();
        harness.Service.JwksResult = () => new OAuthEndpointResult(200, "{\"keys\":[{\"kty\":\"RSA\"}]}");
        var resp = await harness.SendAsync("GET", "/jwks", ctx =>
            ctx.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.5"));

        Assert.Equal(200, resp.StatusCode);
        Assert.Equal("{\"keys\":[{\"kty\":\"RSA\"}]}", resp.Body);
        Assert.Equal("public, max-age=300", resp.Header("Cache-Control"));
        Assert.StartsWith("application/json", resp.ContentType, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, harness.Service.JwksCalls);
        Assert.Equal("198.51.100.5", harness.Service.LastJwksIp);
    }

    [Fact]
    public async Task Discovery_Non200Result_UsesNoStore_AndWritesRetryAfter()
    {
        var harness = new EndpointHarness();
        harness.Service.DiscoveryResult = () => new OAuthEndpointResult(
            429, "{\"error\":\"temporarily_unavailable\",\"error_description\":\"rate limit exceeded\"}", RetryAfterSeconds: 45);
        var resp = await harness.SendAsync("GET", "/.well-known/openid-configuration");

        Assert.Equal(429, resp.StatusCode);
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
        Assert.Equal("45", resp.Header("Retry-After"));
        Assert.Contains("temporarily_unavailable", resp.Body);
    }

    // ═══════════════════════ /userinfo：Bearer / 状态映射 / CORS 全响应 ═══════════════════════

    [Fact]
    public async Task UserInfo_Get_ForwardsBearer_AndWritesNoStore_WithCorsWhenOriginAllowed()
    {
        var harness = new EndpointHarness(CorsAllowed);
        harness.Service.UserInfoResult = () => new OAuthEndpointResult(200, "{\"sub\":\"u-1\",\"name\":\"Alice\"}");
        var resp = await harness.SendAsync("GET", "/userinfo", ctx =>
        {
            ctx.Request.Headers.Authorization = "Bearer user-token-1";
            ctx.Request.Headers["Origin"] = AllowedOrigin;
        });

        Assert.Equal(200, resp.StatusCode);
        Assert.Equal("{\"sub\":\"u-1\",\"name\":\"Alice\"}", resp.Body);
        Assert.Equal("user-token-1", harness.Service.LastBearerToken);   // raw token（去掉 Bearer 前缀）
        Assert.Equal(1, harness.Service.UserInfoCalls);
        Assert.Equal(AllowedOrigin, resp.Header("Access-Control-Allow-Origin"));
        Assert.Equal("Origin", resp.Header("Vary"));
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
        Assert.StartsWith("application/json", resp.ContentType, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UserInfo_Post_ForwardsBearerToken_AsWell()
    {
        var harness = new EndpointHarness(CorsAllowed);
        harness.Service.UserInfoResult = () => new OAuthEndpointResult(200, "{\"sub\":\"u-2\"}");
        var resp = await harness.SendAsync("POST", "/userinfo", ctx =>
        {
            ctx.Request.Method = "POST";
            ctx.Request.Headers.Authorization = "Bearer post-token-2";
            ctx.Request.ContentType = "application/x-www-form-urlencoded";
            ctx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("access_token=ignored"));
        });

        Assert.Equal(200, resp.StatusCode);
        Assert.Equal("post-token-2", harness.Service.LastBearerToken);   // 仅 Bearer 头（表单 access_token 不回退）
        Assert.Equal("{\"sub\":\"u-2\"}", resp.Body);
    }

    [Fact]
    public async Task UserInfo_NoBearer_ForwardsNull_AndErrorResultKeepsCorsAndWwwAuthenticate()
    {
        var harness = new EndpointHarness(CorsAllowed);
        harness.Service.UserInfoResult = () => new OAuthEndpointResult(
            400, "{\"error\":\"invalid_request\"}", WwwAuthenticate: "Bearer error=\"invalid_request\"");
        var resp = await harness.SendAsync("GET", "/userinfo", ctx =>
        {
            ctx.Request.Headers["Origin"] = AllowedOrigin;
        });

        Assert.Equal(400, resp.StatusCode);
        Assert.Null(harness.Service.LastBearerToken);
        Assert.Equal("{\"error\":\"invalid_request\"}", resp.Body);   // 错误体可读（浏览器侧）
        Assert.Equal("Bearer error=\"invalid_request\"", resp.Header("WWW-Authenticate"));
        Assert.Equal(AllowedOrigin, resp.Header("Access-Control-Allow-Origin"));
        Assert.Equal("Origin", resp.Header("Vary"));
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
    }

    [Fact]
    public async Task UserInfo_MalformedBearerHeader_ForwardsNull()
    {
        var harness = new EndpointHarness();
        harness.Service.UserInfoResult = () => new OAuthEndpointResult(
            400, "{\"error\":\"invalid_request\"}", WwwAuthenticate: "Bearer error=\"invalid_request\"");
        var resp = await harness.SendAsync("GET", "/userinfo", ctx =>
        {
            ctx.Request.Headers.Authorization = "Bearer    ";   // 空 token
        });

        Assert.Equal(400, resp.StatusCode);
        Assert.Null(harness.Service.LastBearerToken);
    }

    [Fact]
    public async Task UserInfo_InvalidToken401_CorsKept_WwwAuthenticateReadable()
    {
        var harness = new EndpointHarness(CorsAllowed);
        harness.Service.UserInfoResult = () => new OAuthEndpointResult(
            401, "{\"error\":\"invalid_token\",\"error_description\":\"bad token\"}",
            WwwAuthenticate: "Bearer error=\"invalid_token\", error_description=\"bad token\"");
        var resp = await harness.SendAsync("GET", "/userinfo", ctx =>
        {
            ctx.Request.Headers.Authorization = "Bearer bad";
            ctx.Request.Headers["Origin"] = AllowedOrigin;
        });

        Assert.Equal(401, resp.StatusCode);
        Assert.Equal("Bearer error=\"invalid_token\", error_description=\"bad token\"", resp.Header("WWW-Authenticate"));
        Assert.Equal("{\"error\":\"invalid_token\",\"error_description\":\"bad token\"}", resp.Body);
        Assert.Equal(AllowedOrigin, resp.Header("Access-Control-Allow-Origin"));
        Assert.Equal("Origin", resp.Header("Vary"));
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
    }

    [Fact]
    public async Task UserInfo_InsufficientScope403_CorsKept()
    {
        var harness = new EndpointHarness(CorsAllowed);
        harness.Service.UserInfoResult = () => new OAuthEndpointResult(
            403, "{\"error\":\"insufficient_scope\"}",
            WwwAuthenticate: "Bearer error=\"insufficient_scope\", scope=\"openid\"");
        var resp = await harness.SendAsync("GET", "/userinfo", ctx =>
        {
            ctx.Request.Headers.Authorization = "Bearer tok";
            ctx.Request.Headers["Origin"] = AllowedOrigin;
        });

        Assert.Equal(403, resp.StatusCode);
        Assert.Equal("Bearer error=\"insufficient_scope\", scope=\"openid\"", resp.Header("WWW-Authenticate"));
        Assert.Equal(AllowedOrigin, resp.Header("Access-Control-Allow-Origin"));
        Assert.Equal("Origin", resp.Header("Vary"));
    }

    [Fact]
    public async Task UserInfo_RateLimited429_RetryAfter_AndCorsKept()
    {
        var harness = new EndpointHarness(CorsAllowed);
        harness.Service.UserInfoResult = () => new OAuthEndpointResult(
            429, "{\"error\":\"temporarily_unavailable\",\"error_description\":\"rate limit exceeded\"}", RetryAfterSeconds: 30);
        var resp = await harness.SendAsync("GET", "/userinfo", ctx =>
        {
            ctx.Request.Headers.Authorization = "Bearer tok";
            ctx.Request.Headers["Origin"] = AllowedOrigin;
        });

        Assert.Equal(429, resp.StatusCode);
        Assert.Equal("30", resp.Header("Retry-After"));
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
        Assert.Equal(AllowedOrigin, resp.Header("Access-Control-Allow-Origin"));
        Assert.Equal("Origin", resp.Header("Vary"));
    }

    [Fact]
    public async Task UserInfo_OriginNotAllowed_NoCorsHeadersAtAll()
    {
        var harness = new EndpointHarness(CorsAllowed);
        harness.Service.UserInfoResult = () => new OAuthEndpointResult(200, "{\"sub\":\"u-1\"}");
        var resp = await harness.SendAsync("GET", "/userinfo", ctx =>
        {
            ctx.Request.Headers.Authorization = "Bearer tok";
            ctx.Request.Headers["Origin"] = "https://evil.example.test";
        });

        Assert.Equal(200, resp.StatusCode);
        Assert.Equal("{\"sub\":\"u-1\"}", resp.Body);
        Assert.False(resp.HasHeader("Access-Control-Allow-Origin"));
        Assert.False(resp.HasHeader("Access-Control-Allow-Methods"));
        Assert.False(resp.HasHeader("Access-Control-Allow-Headers"));
        Assert.False(resp.HasHeader("Access-Control-Max-Age"));
        Assert.False(resp.HasHeader("Vary"));
    }

    [Fact]
    public async Task UserInfo_NoOrigin_NoCorsHeaders()
    {
        var harness = new EndpointHarness(CorsAllowed);
        var resp = await harness.SendAsync("GET", "/userinfo", ctx =>
            ctx.Request.Headers.Authorization = "Bearer tok");

        Assert.Equal(200, resp.StatusCode);
        Assert.False(resp.HasHeader("Access-Control-Allow-Origin"));
        Assert.False(resp.HasHeader("Vary"));
    }

    [Fact]
    public async Task UserInfo_OriginMatch_IsOrdinalExact_NoCaseInsensitiveOrWildcardMatch()
    {
        // 大小写不同 → 未命中（Ordinal 精确）
        var caseHarness = new EndpointHarness(CorsAllowed);
        var caseResp = await caseHarness.SendAsync("GET", "/userinfo", ctx =>
            ctx.Request.Headers["Origin"] = "https://SPA.example.test");
        Assert.False(caseResp.HasHeader("Access-Control-Allow-Origin"));

        // 配置含 *（AC-DIAG-013 启动拦截；Web 层纵深防御永不匹配）
        var wildcardHarness = new EndpointHarness(["*"]);
        var wildcardResp = await wildcardHarness.SendAsync("GET", "/userinfo", ctx =>
            ctx.Request.Headers["Origin"] = AllowedOrigin);
        Assert.False(wildcardResp.HasHeader("Access-Control-Allow-Origin"));
        var starOriginResp = await wildcardHarness.SendAsync("GET", "/userinfo", ctx =>
            ctx.Request.Headers["Origin"] = "*");
        Assert.False(starOriginResp.HasHeader("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task UserInfo_Options_Preflight_AllowedOrigin_204WithCorsHeaders()
    {
        var harness = new EndpointHarness(CorsAllowed);
        var resp = await harness.SendAsync("OPTIONS", "/userinfo", ctx =>
        {
            ctx.Request.Method = "OPTIONS";
            ctx.Request.Headers["Origin"] = AllowedOrigin;
            ctx.Request.Headers["Access-Control-Request-Method"] = "POST";
        });

        Assert.Equal(204, resp.StatusCode);
        Assert.Equal(string.Empty, resp.Body);
        Assert.Equal(AllowedOrigin, resp.Header("Access-Control-Allow-Origin"));
        Assert.Equal("Origin", resp.Header("Vary"));
        Assert.Equal("GET, POST", resp.Header("Access-Control-Allow-Methods"));
        Assert.Equal("Authorization, Content-Type", resp.Header("Access-Control-Allow-Headers"));
        Assert.Equal("600", resp.Header("Access-Control-Max-Age"));
        Assert.Equal(0, harness.Service.UserInfoCalls);   // 预检不调领域
    }

    [Fact]
    public async Task UserInfo_Options_Preflight_OriginNotAllowed_204WithoutCorsHeaders()
    {
        var harness = new EndpointHarness(CorsAllowed);
        var resp = await harness.SendAsync("OPTIONS", "/userinfo", ctx =>
        {
            ctx.Request.Method = "OPTIONS";
            ctx.Request.Headers["Origin"] = "https://evil.example.test";
        });

        Assert.Equal(204, resp.StatusCode);
        Assert.False(resp.HasHeader("Access-Control-Allow-Origin"));
        Assert.False(resp.HasHeader("Access-Control-Allow-Methods"));
        Assert.False(resp.HasHeader("Access-Control-Allow-Headers"));
        Assert.False(resp.HasHeader("Access-Control-Max-Age"));
        Assert.False(resp.HasHeader("Vary"));
    }

    public static IEnumerable<object[]> ServerErrorKinds()
    {
        yield return ["invalidop"];
        yield return ["protocol"];
        yield return ["ring"];
    }

    [Theory]
    [MemberData(nameof(ServerErrorKinds))]
    public async Task UserInfo_Exception_Converges500ServerError_KeepsCors_NoDetailLeak(string kind)
    {
        Exception exception = kind switch
        {
            "protocol" => new OAuthProtocolException("invalid_client_configuration", "secret-protocol-detail"),
            "ring" => new SigningKeyRingException(SigningKeyRingException.NoActiveKey, "secret-ring-detail"),
            _ => new InvalidOperationException("secret-invalidop-detail"),
        };
        var harness = new EndpointHarness(CorsAllowed);
        harness.Service.UserInfoResult = () => throw exception;
        var resp = await harness.SendAsync("GET", "/userinfo", ctx =>
        {
            ctx.Request.Headers.Authorization = "Bearer tok";
            ctx.Request.Headers["Origin"] = AllowedOrigin;
        });

        Assert.Equal(500, resp.StatusCode);
        Assert.Equal("{\"error\":\"server_error\"}", resp.Body);   // 不泄细节/堆栈
        Assert.DoesNotContain("secret-", resp.Body, StringComparison.Ordinal);
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
        Assert.Equal(AllowedOrigin, resp.Header("Access-Control-Allow-Origin"));   // P1-5：500 也带 CORS
        Assert.Equal("Origin", resp.Header("Vary"));
    }

    [Fact]
    public async Task UserInfo_OperationCanceled_IsNotSwallowedAs500()
    {
        var harness = new EndpointHarness(CorsAllowed);
        harness.Service.UserInfoResult = () => throw new OperationCanceledException();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            harness.SendAsync("GET", "/userinfo", ctx =>
            {
                ctx.Request.Headers.Authorization = "Bearer tok";
                ctx.Request.Headers["Origin"] = AllowedOrigin;
            }));
    }

    // ═══════════════════════ /introspect：Basic/Post 解析 + 错误 + form 校验 + 体限 ═══════════════════════

    [Fact]
    public async Task Introspect_BasicAuth_ParsesRawCredentials_AndPassesFormValues()
    {
        var harness = new EndpointHarness();
        harness.Service.IntrospectResult = () => new OAuthEndpointResult(200, "{\"active\":true}");
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
        {
            SetupForm(ctx, "token=tok-1&token_type_hint=access_token");
            ctx.Request.Headers.Authorization = BasicHeader("client-1:s3cret");
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(RemoteIp);
        });

        Assert.Equal(200, resp.StatusCode);
        Assert.Equal("{\"active\":true}", resp.Body);
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
        Assert.StartsWith("application/json", resp.ContentType, StringComparison.OrdinalIgnoreCase);

        var auth = harness.Service.LastIntrospectAuth;
        Assert.NotNull(auth);
        Assert.True(auth!.HasBasic);
        Assert.False(auth.HasPost);
        Assert.Equal("client-1", auth.BasicClientId);
        Assert.Equal("s3cret", auth.BasicClientSecret);
        Assert.Equal("tok-1", harness.Service.LastIntrospectToken);
        Assert.Equal("access_token", harness.Service.LastIntrospectTokenTypeHint);
        Assert.Equal(RemoteIp, harness.Service.LastIntrospectIp);
        Assert.Equal(1, harness.Service.IntrospectCalls);
    }

    [Fact]
    public async Task Introspect_BasicAuth_PassesRawFormEncodedStrings_FrameworkDecodes()
    {
        // RFC 6749 §2.3.1：Basic 内 client_id/client_secret 先 form-urlencoded——Web 层不解码，原样传框架
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
        {
            SetupForm(ctx, "token=tok-1");
            ctx.Request.Headers.Authorization = BasicHeader("client%201:sec%3Aret");
        });

        var auth = harness.Service.LastIntrospectAuth;
        Assert.NotNull(auth);
        Assert.Equal("client%201", auth!.BasicClientId);
        Assert.Equal("sec%3Aret", auth.BasicClientSecret);
    }

    [Fact]
    public async Task Introspect_PostCredentials_ParsesFormClientIdAndSecret()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
            SetupForm(ctx, "token=tok-2&client_id=client-2&client_secret=sec%2D2"));

        var auth = harness.Service.LastIntrospectAuth;
        Assert.NotNull(auth);
        Assert.False(auth!.HasBasic);
        Assert.True(auth.HasPost);
        Assert.Equal("client-2", auth.PostClientId);
        Assert.Equal("sec-2", auth.PostClientSecret);   // 表单已 URL 解码
        Assert.Equal("tok-2", harness.Service.LastIntrospectToken);
    }

    [Fact]
    public async Task Introspect_PublicClientIdOnly_PostSecretIsNull()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
            SetupForm(ctx, "token=tok-3&client_id=public-client"));

        var auth = harness.Service.LastIntrospectAuth;
        Assert.NotNull(auth);
        Assert.True(auth!.HasPost);
        Assert.Equal("public-client", auth.PostClientId);
        Assert.Null(auth.PostClientSecret);
    }

    [Fact]
    public async Task Introspect_NoCredentials_PassesEmptyPostRequest_AndDomain401Maps()
    {
        var harness = new EndpointHarness();
        harness.Service.IntrospectResult = () => new OAuthEndpointResult(
            401, "{\"error\":\"invalid_client\"}", WwwAuthenticate: "Basic realm=\"authcenter\"");
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
            SetupForm(ctx, "token=tok-4"));

        var auth = harness.Service.LastIntrospectAuth;
        Assert.NotNull(auth);
        Assert.False(auth!.HasBasic);
        Assert.False(auth.HasPost);
        Assert.Null(auth.PostClientId);
        Assert.Null(auth.PostClientSecret);
        Assert.Equal(1, harness.Service.IntrospectCalls);

        Assert.Equal(401, resp.StatusCode);
        Assert.Equal("{\"error\":\"invalid_client\"}", resp.Body);
        Assert.Equal("Basic realm=\"authcenter\"", resp.Header("WWW-Authenticate"));
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
    }

    [Fact]
    public async Task Introspect_BothBasicAndPost_PassedTogether_FrameworkDetectsMultipleMethods()
    {
        var harness = new EndpointHarness();
        harness.Service.IntrospectResult = () => new OAuthEndpointResult(
            401, "{\"error\":\"invalid_client\"}", WwwAuthenticate: "Basic realm=\"authcenter\"");
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
        {
            SetupForm(ctx, "token=tok-5&client_id=post-client&client_secret=post-secret");
            ctx.Request.Headers.Authorization = BasicHeader("basic-client:basic-secret");
        });

        var auth = harness.Service.LastIntrospectAuth;
        Assert.NotNull(auth);
        Assert.True(auth!.HasBasic && auth.HasPost);   // 同现交框架 → invalid_client（多方法禁用）
        Assert.Equal("basic-client", auth.BasicClientId);
        Assert.Equal("basic-secret", auth.BasicClientSecret);
        Assert.Equal("post-client", auth.PostClientId);
        Assert.Equal("post-secret", auth.PostClientSecret);
        Assert.Equal(1, harness.Service.IntrospectCalls);
        Assert.Equal(401, resp.StatusCode);
    }

    [Fact]
    public async Task Introspect_InvalidBasicHeader_Base64Invalid_401InvalidClient_RoutesThroughDomainReject()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
        {
            SetupForm(ctx, "token=tok");
            ctx.Request.Headers.Authorization = "Basic !!!not-base64!!!";
        });

        Assert.Equal(401, resp.StatusCode);
        Assert.Equal("{\"error\":\"invalid_client\"}", resp.Body);
        Assert.Equal("Basic realm=\"authcenter\"", resp.Header("WWW-Authenticate"));
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
        Assert.Equal(0, harness.Service.IntrospectCalls);
        Assert.Equal(1, harness.Service.RejectClientAuthCalls);   // P2-2：统一走领域门面限流/审计
        Assert.Equal("introspect", harness.Service.LastRejectEndpoint);
    }

    public static IEnumerable<object[]> InvalidBasicHeaders()
    {
        yield return ["Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("no-colon"))];
        yield return ["Basic"];
        yield return ["Basic   "];
        yield return ["Bearer some-access-token"];
        yield return ["BasicMg=="];   // 非 Basic scheme（畸形头）
    }

    [Theory]
    [MemberData(nameof(InvalidBasicHeaders))]
    public async Task Introspect_InvalidAuthorizationHeader_401InvalidClient_RoutesThroughDomainReject(string header)
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
        {
            SetupForm(ctx, "token=tok");
            ctx.Request.Headers.Authorization = header;
        });

        Assert.Equal(401, resp.StatusCode);
        Assert.Equal("{\"error\":\"invalid_client\"}", resp.Body);
        Assert.Equal("Basic realm=\"authcenter\"", resp.Header("WWW-Authenticate"));
        Assert.Equal(0, harness.Service.IntrospectCalls);
        Assert.Equal(1, harness.Service.RejectClientAuthCalls);
        Assert.Equal("introspect", harness.Service.LastRejectEndpoint);
    }

    [Fact]
    public async Task Introspect_WrongContentType_400InvalidRequest_WithoutCallingDomain()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
        {
            SetupForm(ctx, "token=tok", "application/json");
            ctx.Request.Headers.Authorization = BasicHeader("client:secret");
        });

        Assert.Equal(400, resp.StatusCode);
        Assert.Equal("{\"error\":\"invalid_request\",\"error_description\":\"invalid request body\"}", resp.Body);
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
        Assert.Equal(0, harness.Service.IntrospectCalls);
    }

    [Fact]
    public async Task Introspect_MissingContentType_400InvalidRequest()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
            SetupForm(ctx, "token=tok", contentType: null));

        Assert.Equal(400, resp.StatusCode);
        Assert.Contains("\"error\":\"invalid_request\"", resp.Body);
        Assert.Equal(0, harness.Service.IntrospectCalls);
    }

    [Fact]
    public async Task Introspect_ContentTypeWithCharsetAndMixedCase_IsAccepted()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
            SetupForm(ctx, "token=tok", "Application/X-WWW-Form-Urlencoded; charset=UTF-8"));

        Assert.Equal(200, resp.StatusCode);
        Assert.Equal("tok", harness.Service.LastIntrospectToken);
    }

    public static IEnumerable<object[]> DuplicateKeyForms()
    {
        yield return ["token=a&token=b"];
        yield return ["token=t&client_id=a&client_id=b"];
        yield return ["token=t&client_id=a&client_secret=s1&client_secret=s2"];
        yield return ["token=t&token_type_hint=a&token_type_hint=b"];
    }

    [Theory]
    [MemberData(nameof(DuplicateKeyForms))]
    public async Task Introspect_DuplicateCriticalParameter_400InvalidRequest_WithoutCallingDomain(string form)
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
        {
            SetupForm(ctx, form);
            ctx.Request.Headers.Authorization = BasicHeader("client:secret");
        });

        Assert.Equal(400, resp.StatusCode);
        Assert.Contains("\"error\":\"invalid_request\"", resp.Body);
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal(0, harness.Service.IntrospectCalls);
    }

    [Fact]
    public async Task Introspect_BodyOver64KB_413InvalidRequest_BoundedRead_WithoutCallingDomain()
    {
        // ContentLength 未声明（流式）——验证有界读取在超限时立即截断（不无限读）
        var huge = "token=" + new string('a', OAuthProtocolTestConstants.OverLimitBodyLength);
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
        {
            SetupFormStreamOnly(ctx, huge);
            ctx.Request.Headers.Authorization = BasicHeader("client:secret");
        });

        Assert.Equal(413, resp.StatusCode);
        Assert.Contains("\"error\":\"invalid_request\"", resp.Body);
        Assert.Contains("request body too large", resp.Body);
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
        Assert.Equal(0, harness.Service.IntrospectCalls);
    }

    [Fact]
    public async Task Introspect_ContentLengthOver64KB_413_WithoutReadingBody()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
        {
            SetupForm(ctx, "token=t", "application/x-www-form-urlencoded", contentLengthOverride: 70_000);
            ctx.Request.Headers.Authorization = BasicHeader("client:secret");
        });

        Assert.Equal(413, resp.StatusCode);
        Assert.Contains("\"error\":\"invalid_request\"", resp.Body);
        Assert.Equal(0, harness.Service.IntrospectCalls);
    }

    [Fact]
    public async Task Introspect_MissingToken_IsForwardedAsNull_NotRejectedByWebLayer()
    {
        var harness = new EndpointHarness();
        harness.Service.IntrospectResult = () => new OAuthEndpointResult(400, "{\"error\":\"invalid_request\"}");
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
        {
            SetupForm(ctx, "client_id=c&client_secret=s");
            ctx.Request.Headers.Authorization = BasicHeader("");
        });

        // Basic("") → 无冒号 → Web 层 401 invalid_client；改用仅表单凭据验证 token 缺失透传
        Assert.Equal(401, resp.StatusCode);
        Assert.Equal(0, harness.Service.IntrospectCalls);

        var harness2 = new EndpointHarness();
        harness2.Service.IntrospectResult = () => new OAuthEndpointResult(400, "{\"error\":\"invalid_request\"}");
        var resp2 = await harness2.SendAsync("POST", "/introspect", ctx =>
            SetupForm(ctx, "client_id=c&client_secret=s"));
        Assert.Equal(400, resp2.StatusCode);
        Assert.Null(harness2.Service.LastIntrospectToken);
        Assert.Equal(1, harness2.Service.IntrospectCalls);
    }

    [Fact]
    public async Task Introspect_Exception_Converges500ServerError_NoStore()
    {
        var harness = new EndpointHarness();
        harness.Service.IntrospectResult = () => throw new InvalidOperationException("secret-detail");
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
        {
            SetupForm(ctx, "token=t");
            ctx.Request.Headers.Authorization = BasicHeader("client:secret");
        });

        Assert.Equal(500, resp.StatusCode);
        Assert.Equal("{\"error\":\"server_error\"}", resp.Body);
        Assert.DoesNotContain("secret-detail", resp.Body, StringComparison.Ordinal);
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
    }

    [Fact]
    public async Task Introspect_DuplicateAuthorizationHeader_401InvalidClient()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/introspect", ctx =>
        {
            SetupForm(ctx, "token=t");
            ctx.Request.Headers["Authorization"] = new Microsoft.Extensions.Primitives.StringValues(
                new[] { BasicHeader("c1:s1"), BasicHeader("c2:s2") });
        });

        Assert.Equal(401, resp.StatusCode);
        Assert.Equal(0, harness.Service.IntrospectCalls);
    }

    // ═══════════════════════ /revoke：空体 200 / 401 invalid_client / 参数 / 异常 ═══════════════════════

    [Fact]
    public async Task Revoke_BasicAuth_Success_200EmptyBody_NoStore_NoContentType()
    {
        var harness = new EndpointHarness();
        harness.Service.RevokeResult = () => new OAuthEndpointResult(200, null);
        var resp = await harness.SendAsync("POST", "/revoke", ctx =>
        {
            SetupForm(ctx, "token=rt-1&token_type_hint=refresh_token");
            ctx.Request.Headers.Authorization = BasicHeader("client-1:s3cret");
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(RemoteIp);
        });

        Assert.Equal(200, resp.StatusCode);
        Assert.Equal(string.Empty, resp.Body);
        Assert.Null(resp.ContentType);   // 空体不写 Content-Type
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
        Assert.False(resp.HasHeader("WWW-Authenticate"));

        var auth = harness.Service.LastRevokeAuth;
        Assert.NotNull(auth);
        Assert.True(auth!.HasBasic);
        Assert.Equal("client-1", auth.BasicClientId);
        Assert.Equal("s3cret", auth.BasicClientSecret);
        Assert.Equal("rt-1", harness.Service.LastRevokeToken);
        Assert.Equal("refresh_token", harness.Service.LastRevokeTokenTypeHint);
        Assert.Equal(RemoteIp, harness.Service.LastRevokeIp);
        Assert.Equal(1, harness.Service.RevokeCalls);
    }

    [Fact]
    public async Task Revoke_PostCredentials_Success()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/revoke", ctx =>
            SetupForm(ctx, "token=rt-2&client_id=c2&client_secret=s2"));

        Assert.Equal(200, resp.StatusCode);
        var auth = harness.Service.LastRevokeAuth;
        Assert.NotNull(auth);
        Assert.True(auth!.HasPost);
        Assert.False(auth.HasBasic);
        Assert.Equal("c2", auth.PostClientId);
        Assert.Equal("s2", auth.PostClientSecret);
    }

    [Fact]
    public async Task Revoke_InvalidBasic_401InvalidClient_RoutesThroughDomainReject()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/revoke", ctx =>
        {
            SetupForm(ctx, "token=rt-1");
            ctx.Request.Headers.Authorization = "Basic @@notbase64@@";
        });

        Assert.Equal(401, resp.StatusCode);
        Assert.Equal("{\"error\":\"invalid_client\"}", resp.Body);
        Assert.Equal("Basic realm=\"authcenter\"", resp.Header("WWW-Authenticate"));
        Assert.Equal(0, harness.Service.RevokeCalls);
        Assert.Equal(1, harness.Service.RejectClientAuthCalls);
        Assert.Equal("revoke", harness.Service.LastRejectEndpoint);
    }

    [Fact]
    public async Task Revoke_DomainInvalidClient401_WithChallenge_AndNoStore()
    {
        var harness = new EndpointHarness();
        harness.Service.RevokeResult = () => new OAuthEndpointResult(
            401, "{\"error\":\"invalid_client\"}", WwwAuthenticate: "Basic realm=\"authcenter\"");
        var resp = await harness.SendAsync("POST", "/revoke", ctx =>
        {
            SetupForm(ctx, "token=rt-1");
            ctx.Request.Headers.Authorization = BasicHeader("public-client:");
        });

        Assert.Equal(401, resp.StatusCode);
        Assert.Equal("Basic realm=\"authcenter\"", resp.Header("WWW-Authenticate"));
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal(1, harness.Service.RevokeCalls);
    }

    [Fact]
    public async Task Revoke_DuplicateToken_400InvalidRequest()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/revoke", ctx =>
        {
            SetupForm(ctx, "token=a&token=b");
            ctx.Request.Headers.Authorization = BasicHeader("c:s");
        });

        Assert.Equal(400, resp.StatusCode);
        Assert.Contains("\"error\":\"invalid_request\"", resp.Body);
        Assert.Equal(0, harness.Service.RevokeCalls);
    }

    [Fact]
    public async Task Revoke_WrongContentType_400InvalidRequest()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/revoke", ctx =>
            SetupForm(ctx, "token=a", "text/plain"));

        Assert.Equal(400, resp.StatusCode);
        Assert.Equal(0, harness.Service.RevokeCalls);
    }

    [Fact]
    public async Task Revoke_Exception_Converges500ServerError_NoStore()
    {
        var harness = new EndpointHarness();
        harness.Service.RevokeResult = () => throw new SigningKeyRingException(SigningKeyRingException.SigningKeyLoadFailed, "secret-ring");
        var resp = await harness.SendAsync("POST", "/revoke", ctx =>
        {
            SetupForm(ctx, "token=t");
            ctx.Request.Headers.Authorization = BasicHeader("c:s");
        });

        Assert.Equal(500, resp.StatusCode);
        Assert.Equal("{\"error\":\"server_error\"}", resp.Body);
        Assert.Equal("no-store", resp.Header("Cache-Control"));
    }

    // ═══════════════════════ /end_session：GET query / POST form / 302 Location / 参数语义 ═══════════════════════

    [Fact]
    public async Task EndSession_Get_QueryParamsForwarded_Writes302Location_NoStore()
    {
        var harness = new EndpointHarness();
        harness.Service.EndSessionResult = () => new OAuthEndpointResult(
            302, null, Headers: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Location"] = "https://app.example.test/bye?state=xyz"
            });
        var resp = await harness.SendAsync("GET", "/end_session", ctx =>
        {
            ctx.Request.QueryString = new QueryString(
                "?id_token_hint=hint-1&post_logout_redirect_uri=https%3A%2F%2Fapp.example.test%2Fbye&state=xyz");
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(RemoteIp);
        });

        Assert.Equal(302, resp.StatusCode);
        Assert.Equal(string.Empty, resp.Body);
        Assert.Null(resp.ContentType);
        Assert.Equal("https://app.example.test/bye?state=xyz", resp.Header("Location"));
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
        Assert.Equal("hint-1", harness.Service.LastIdTokenHint);
        Assert.Equal("https://app.example.test/bye", harness.Service.LastPostLogoutRedirectUri);
        Assert.Equal("xyz", harness.Service.LastState);
        Assert.Equal(RemoteIp, harness.Service.LastEndSessionIp);
        Assert.Equal(1, harness.Service.EndSessionCalls);
    }

    [Fact]
    public async Task EndSession_Post_FormParamsForwarded_Writes200Json_NoStore()
    {
        var harness = new EndpointHarness();
        harness.Service.EndSessionResult = () => new OAuthEndpointResult(200, "{\"logged_out\":true}");
        var resp = await harness.SendAsync("POST", "/end_session", ctx =>
        {
            SetupForm(ctx, "id_token_hint=hint-2&post_logout_redirect_uri=https%3A%2F%2Fapp.example.test%2Fbye&state=st%202");
            ctx.Request.Method = "POST";
        });

        Assert.Equal(200, resp.StatusCode);
        Assert.Equal("{\"logged_out\":true}", resp.Body);
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
        Assert.StartsWith("application/json", resp.ContentType, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("hint-2", harness.Service.LastIdTokenHint);
        Assert.Equal("https://app.example.test/bye", harness.Service.LastPostLogoutRedirectUri);
        Assert.Equal("st 2", harness.Service.LastState);
    }

    [Fact]
    public async Task EndSession_Get_StateRepeated_TakesFirstValue()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("GET", "/end_session", ctx =>
            ctx.Request.QueryString = new QueryString("?id_token_hint=h&state=first&state=second"));

        Assert.Equal(200, resp.StatusCode);
        Assert.Equal("first", harness.Service.LastState);
        Assert.Equal(1, harness.Service.EndSessionCalls);
    }

    public static IEnumerable<object[]> DuplicateEndSessionQueries()
    {
        yield return ["?id_token_hint=a&id_token_hint=b"];
        yield return ["?post_logout_redirect_uri=https%3A%2F%2Fa&post_logout_redirect_uri=https%3A%2F%2Fb"];
    }

    [Theory]
    [MemberData(nameof(DuplicateEndSessionQueries))]
    public async Task EndSession_Get_DuplicateCriticalParameter_400InvalidRequest_WithoutCallingDomain(string query)
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("GET", "/end_session", ctx =>
            ctx.Request.QueryString = new QueryString(query));

        Assert.Equal(400, resp.StatusCode);
        Assert.Contains("\"error\":\"invalid_request\"", resp.Body);
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal(0, harness.Service.EndSessionCalls);
    }

    [Fact]
    public async Task EndSession_Post_DuplicatePostLogoutRedirectUri_400InvalidRequest()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/end_session", ctx =>
            SetupForm(ctx, "post_logout_redirect_uri=https%3A%2F%2Fa&post_logout_redirect_uri=https%3A%2F%2Fb"));

        Assert.Equal(400, resp.StatusCode);
        Assert.Equal(0, harness.Service.EndSessionCalls);
    }

    [Fact]
    public async Task EndSession_Post_WrongContentType_400InvalidRequest()
    {
        var harness = new EndpointHarness();
        var resp = await harness.SendAsync("POST", "/end_session", ctx =>
            SetupForm(ctx, "id_token_hint=h", "application/json"));

        Assert.Equal(400, resp.StatusCode);
        Assert.Equal(0, harness.Service.EndSessionCalls);
    }

    [Fact]
    public async Task EndSession_Get_NoParams_ForwardsNulls_AndFailure400HasNoLocation()
    {
        var harness = new EndpointHarness();
        harness.Service.EndSessionResult = () => new OAuthEndpointResult(
            400, "{\"error\":\"invalid_request\",\"error_description\":\"id_token_hint is required\"}");
        var resp = await harness.SendAsync("GET", "/end_session");

        Assert.Equal(400, resp.StatusCode);
        Assert.Null(harness.Service.LastIdTokenHint);
        Assert.Null(harness.Service.LastPostLogoutRedirectUri);
        Assert.Null(harness.Service.LastState);
        Assert.Equal(1, harness.Service.EndSessionCalls);
        Assert.False(resp.HasHeader("Location"));   // 失败不跳转
        Assert.Contains("\"error\":\"invalid_request\"", resp.Body);
        Assert.Equal("no-store", resp.Header("Cache-Control"));
    }

    [Fact]
    public async Task EndSession_Exception_Converges500ServerError_NoLocation_NoStore()
    {
        var harness = new EndpointHarness();
        harness.Service.EndSessionResult = () => throw new InvalidOperationException("secret-end-session");
        var resp = await harness.SendAsync("GET", "/end_session", ctx =>
            ctx.Request.QueryString = new QueryString("?id_token_hint=h"));

        Assert.Equal(500, resp.StatusCode);
        Assert.Equal("{\"error\":\"server_error\"}", resp.Body);
        Assert.False(resp.HasHeader("Location"));
        Assert.Equal("no-store", resp.Header("Cache-Control"));
        Assert.Equal("no-cache", resp.Header("Pragma"));
    }

    // ═══════════════════════ 真实 TestServer 宿主（独立 TUserInfo 泛型） ═══════════════════════

    [Fact]
    public async Task StandardHost_DiscoveryAndJwks_Anonymous_ReturnFakeBodies_WithPublicCache()
    {
        StandardProtocolHost.Protocol.DiscoveryResult = () => new OAuthEndpointResult(200, "{\"issuer\":\"https://auth.example.test/auth\"}");
        StandardProtocolHost.Protocol.JwksResult = () => new OAuthEndpointResult(200, "{\"keys\":[]}");
        var client = StandardProtocolHost.Server.CreateClient();

        var discovery = await client.GetAsync("/auth/.well-known/openid-configuration", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
        Assert.Equal("{\"issuer\":\"https://auth.example.test/auth\"}",
            await discovery.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("application/json", discovery.Content.Headers.ContentType?.MediaType);
        Assert.Equal("public, max-age=300", HeaderValue(discovery, "Cache-Control"));

        var jwks = await client.GetAsync("/auth/jwks", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, jwks.StatusCode);
        Assert.Equal("{\"keys\":[]}", await jwks.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("public, max-age=300", HeaderValue(jwks, "Cache-Control"));
    }

    [Fact]
    public async Task StandardHost_UserInfo_WithAllowedOriginAndBearer_ReturnsBodyWithExactCorsAndNoStore()
    {
        StandardProtocolHost.Protocol.UserInfoResult = () => new OAuthEndpointResult(200, "{\"sub\":\"u-1\"}");
        var client = StandardProtocolHost.Server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/auth/userinfo");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer host-token-1");
        request.Headers.TryAddWithoutValidation("Origin", AllowedOrigin);

        var resp = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("{\"sub\":\"u-1\"}", await resp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(AllowedOrigin, HeaderValue(resp, "Access-Control-Allow-Origin"));   // 精确回显（非 *）
        Assert.Equal("Origin", HeaderValue(resp, "Vary"));
        Assert.Equal("no-store", HeaderValue(resp, "Cache-Control"));
        Assert.Equal("no-cache", HeaderValue(resp, "Pragma"));
        Assert.StartsWith("application/json", resp.Content.Headers.ContentType?.MediaType, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StandardHost_UserInfo_NoBearer_ReachesHandler_ReturnsStandardErrorNotPrivateEnvelope()
    {
        StandardProtocolHost.Protocol.UserInfoResult = () => new OAuthEndpointResult(
            400, "{\"error\":\"invalid_request\"}", WwwAuthenticate: "Bearer error=\"invalid_request\"");
        var client = StandardProtocolHost.Server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/auth/userinfo");

        var resp = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"error\":\"invalid_request\"", body);
        Assert.DoesNotContain("errorCode", body, StringComparison.Ordinal);   // 不走私有 ProblemDetails 信封
        Assert.Equal("Bearer error=\"invalid_request\"", HeaderValue(resp, "WWW-Authenticate"));
        Assert.Equal("no-store", HeaderValue(resp, "Cache-Control"));
        Assert.Null(StandardProtocolHost.Protocol.LastBearerToken);
    }

    [Fact]
    public async Task StandardHost_Introspect_PostFormBasic_PassesCredentialsAndReturnsBody()
    {
        StandardProtocolHost.Protocol.IntrospectResult = () => new OAuthEndpointResult(200, "{\"active\":true}");
        StandardProtocolHost.Protocol.LastIntrospectAuth = null;
        var client = StandardProtocolHost.Server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/introspect")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["token"] = "host-token-9",
                ["token_type_hint"] = "access_token"
            })
        };
        request.Headers.TryAddWithoutValidation("Authorization", BasicHeader("host-client:host-secret"));

        var resp = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("{\"active\":true}", await resp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("no-store", HeaderValue(resp, "Cache-Control"));
        var auth = StandardProtocolHost.Protocol.LastIntrospectAuth;
        Assert.NotNull(auth);
        Assert.True(auth!.HasBasic);
        Assert.Equal("host-client", auth.BasicClientId);
        Assert.Equal("host-secret", auth.BasicClientSecret);
        Assert.Equal("host-token-9", StandardProtocolHost.Protocol.LastIntrospectToken);
        Assert.Equal("access_token", StandardProtocolHost.Protocol.LastIntrospectTokenTypeHint);
    }

    [Fact]
    public async Task StandardHost_Introspect_NoClientAuth_Domain401ReachesClient_WithBasicChallenge()
    {
        StandardProtocolHost.Protocol.IntrospectResult = () => new OAuthEndpointResult(
            401, "{\"error\":\"invalid_client\"}", WwwAuthenticate: "Basic realm=\"authcenter\"");
        StandardProtocolHost.Protocol.LastIntrospectAuth = null;
        var client = StandardProtocolHost.Server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/introspect")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = "t" })
        };

        var resp = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Equal("{\"error\":\"invalid_client\"}", await resp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Basic realm=\"authcenter\"", HeaderValue(resp, "WWW-Authenticate"));
        Assert.Equal("no-store", HeaderValue(resp, "Cache-Control"));
        var auth = StandardProtocolHost.Protocol.LastIntrospectAuth;
        Assert.NotNull(auth);
        Assert.False(auth!.HasBasic);
        Assert.False(auth.HasPost);
    }

    [Fact]
    public async Task StandardHost_Revoke_Success_200EmptyBody_NoStore()
    {
        StandardProtocolHost.Protocol.RevokeResult = () => new OAuthEndpointResult(200, null);
        var client = StandardProtocolHost.Server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/revoke")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = "rt-host" })
        };
        request.Headers.TryAddWithoutValidation("Authorization", BasicHeader("host-client:host-secret"));

        var resp = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal(string.Empty, await resp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("no-store", HeaderValue(resp, "Cache-Control"));
        Assert.Equal("no-cache", HeaderValue(resp, "Pragma"));
        Assert.Equal("rt-host", StandardProtocolHost.Protocol.LastRevokeToken);
    }

    [Fact]
    public async Task StandardHost_EndSession_Get_Returns302WithLocation()
    {
        StandardProtocolHost.Protocol.EndSessionResult = () => new OAuthEndpointResult(
            302, null, Headers: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Location"] = "https://app.example.test/bye?state=s1"
            });
        var client = StandardProtocolHost.Server.CreateClient();

        var resp = await client.GetAsync(
            "/auth/end_session?id_token_hint=h1&post_logout_redirect_uri=https%3A%2F%2Fapp.example.test%2Fbye&state=s1",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.Equal("https://app.example.test/bye?state=s1", HeaderValue(resp, "Location"));
        Assert.Equal("no-store", HeaderValue(resp, "Cache-Control"));
        Assert.Equal("h1", StandardProtocolHost.Protocol.LastIdTokenHint);
        Assert.Equal("https://app.example.test/bye", StandardProtocolHost.Protocol.LastPostLogoutRedirectUri);
        Assert.Equal("s1", StandardProtocolHost.Protocol.LastState);
    }

    [Fact]
    public async Task StandardHost_2bEndpointsAndRestRootProtocolPaths_AreNotMapped()
    {
        var client = StandardProtocolHost.Server.CreateClient();

        // 2a 不映射 /authorize、/token（2b）
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/auth/authorize", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsync("/auth/token", new FormUrlEncodedContent(new Dictionary<string, string>()), TestContext.Current.CancellationToken)).StatusCode);

        // 协议端点只在宿主根 /auth/*，不在 REST 根 /api/auth/*
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/api/auth/.well-known/openid-configuration", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/api/auth/jwks", TestContext.Current.CancellationToken)).StatusCode);
    }

    // ═══════════════════════ 测试基建 ═══════════════════════

    private static string BasicHeader(string rawCredentials)
        => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(rawCredentials));

    private static string? HeaderValue(HttpResponseMessage response, string name)
        => response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault()
            : response.Content.Headers.TryGetValues(name, out var contentValues) ? contentValues.FirstOrDefault()
            : null;

    private static void SetupForm(DefaultHttpContext ctx, string body, string? contentType = "application/x-www-form-urlencoded", long? contentLengthOverride = null)
    {
        ctx.Request.Method = "POST";
        ctx.Request.ContentType = contentType;
        var bytes = Encoding.UTF8.GetBytes(body);
        ctx.Request.Body = new MemoryStream(bytes);
        ctx.Request.ContentLength = contentLengthOverride ?? bytes.Length;
    }

    private static void SetupFormStreamOnly(DefaultHttpContext ctx, string body, string? contentType = "application/x-www-form-urlencoded")
    {
        ctx.Request.Method = "POST";
        ctx.Request.ContentType = contentType;
        ctx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        ctx.Request.ContentLength = null;
    }

    private static class OAuthProtocolTestConstants
    {
        /// <summary>&gt; 64KB 上限的体长（70_000 字符 &gt; 65_536 字节）。</summary>
        public const int OverLimitBodyLength = 70_000;
    }

    private sealed record RouteRecord(
        string Template, string Method, bool AllowAnonymous, bool RequireAuthorization, bool IsHostRoot, Delegate? Handler);

    private sealed class RecordingProtocolEndpointBuilder : IProtocolEndpointBuilder
    {
        private readonly List<RouteRecord> _routes;
        private readonly bool _isHostRoot;

        public RecordingProtocolEndpointBuilder(IServiceProvider services, bool isHostRoot = false, List<RouteRecord>? routes = null)
        {
            ServiceProvider = services;
            _isHostRoot = isHostRoot;
            _routes = routes ?? new List<RouteRecord>();
        }

        public IServiceProvider ServiceProvider { get; }
        public bool IsHostRoot => _isHostRoot;
        public IReadOnlyList<RouteRecord> Routes => _routes;

        public IProtocolEndpointBuilder OnHostRoot()
            => new RecordingProtocolEndpointBuilder(ServiceProvider, isHostRoot: true, _routes);

        public IProtocolRoute Map(string template, string method, bool allowAnonymous = true)
            => new RecordingRoute(this, template, [method], allowAnonymous);

        public IProtocolRoute Map(string template, params string[] methods)
            => new RecordingRoute(this, template, methods, allowAnonymous: true);

        private void Record(RecordingRoute route)
        {
            foreach (var method in route.Methods)
                _routes.Add(new RouteRecord(route.Template, method, route.AllowAnonymous, route.RequireAuth, route.Builder.IsHostRoot, route.Handler));
        }

        private sealed class RecordingRoute : IProtocolRoute
        {
            private readonly RecordingProtocolEndpointBuilder _builder;

            public RecordingRoute(RecordingProtocolEndpointBuilder builder, string template, string[] methods, bool allowAnonymous)
            {
                _builder = builder;
                Template = template;
                Methods = methods;
                AllowAnonymous = allowAnonymous;
            }

            public string Template { get; }
            public string[] Methods { get; }
            public bool AllowAnonymous { get; }
            public bool RequireAuth { get; private set; }
            public Delegate? Handler { get; private set; }
            public RecordingProtocolEndpointBuilder Builder => _builder;

            public IProtocolRoute RequireAuthorization() { RequireAuth = true; return this; }

            public IProtocolRoute WithHandler(Delegate handler)
            {
                Handler = handler;
                _builder.Record(this);
                return this;
            }
        }
    }

    private sealed record RawResponse(DefaultHttpContext Context, string Body)
    {
        public int StatusCode => Context.Response.StatusCode;
        public string? ContentType => Header("Content-Type");
        public bool HasHeader(string name) => Context.Response.Headers.ContainsKey(name);
        public string? Header(string name) => Context.Response.Headers.TryGetValue(name, out var value) ? value.ToString() : null;
    }

    /// <summary>
    /// Handler 绑定级测试夹具：真实 <see cref="AuthCenterWebExtension{TUserInfo}.DeclareProtocolEndpoints"/> +
    /// 录制 handler 委托 + 游客帧 + <see cref="FakeOAuthProtocolService"/>（领域门面 Fake）。
    /// </summary>
    private sealed class EndpointHarness
    {
        private readonly ServiceProvider _provider;

        public EndpointHarness(string[]? corsAllowedOrigins = null, Action<AuthCenterEndpointOptions>? configure = null)
        {
            AuthCenterOptions.OAuth.CorsAllowedOrigins = corsAllowedOrigins ?? [];
            var endpointOptions = new AuthCenterEndpointOptions
            {
                OAuthProtocolEndpointsEnabled = true,
                UserInfoEndpointEnabled = true,
                IntrospectEndpointEnabled = true,
                RevokeEndpointEnabled = true,
                EndSessionEndpointEnabled = true,
            };
            configure?.Invoke(endpointOptions);

            var services = new ServiceCollection();
            services.AddSingleton<IOptions<AuthCenterOptions>>(Options.Create(AuthCenterOptions));
            services.AddSingleton<IOptions<AuthCenterEndpointOptions>>(Options.Create(endpointOptions));
            services.AddSingleton<IAuthCenterOAuthProtocolService>(Service);
            _provider = services.BuildServiceProvider();

            var builder = new RecordingProtocolEndpointBuilder(_provider);
            new AuthCenterWebExtension<TestUserInfo>().DeclareProtocolEndpoints(builder);
            Routes = builder.Routes;
        }

        public FakeOAuthProtocolService Service { get; } = new();
        public AuthCenterOptions AuthCenterOptions { get; } = new();
        public IReadOnlyList<RouteRecord> Routes { get; }

        public RequestDelegate Handler(string template, string method)
            => (RequestDelegate)Routes.Single(r => r.Template == template && r.Method == method).Handler!;

        public async Task<RawResponse> SendAsync(string method, string template, Action<DefaultHttpContext>? setup = null)
        {
            var handler = Handler(template, method);
            var ctx = new DefaultHttpContext { RequestServices = _provider };
            ctx.Request.Method = method;
            ctx.Request.Scheme = "https";
            ctx.Request.Host = new HostString("auth.example.test");
            ctx.Response.Body = new MemoryStream();
            ctx.Items["DomainUser"] = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("guest", "Guest") };
            setup?.Invoke(ctx);

            var scope = DomainUser<TestUserInfo>.EnterAmbientScope(_provider);
            try
            {
                await handler(ctx);
            }
            finally
            {
                await scope.DisposeAsync();
            }

            ctx.Response.Body.Position = 0;
            string body;
            using (var reader = new StreamReader(ctx.Response.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
                body = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);

            return new RawResponse(ctx, body);
        }
    }

    /// <summary>领域门面 Fake（IAuthCenterOAuthProtocolService）——捕获入参 + 可配置返回值/异常（T3 层断言用）。</summary>
    private sealed class FakeOAuthProtocolService : IAuthCenterOAuthProtocolService
    {
        public int DiscoveryCalls { get; private set; }
        public string? LastDiscoveryIp { get; private set; }
        public int JwksCalls { get; private set; }
        public string? LastJwksIp { get; private set; }

        public int UserInfoCalls { get; private set; }
        public string? LastBearerToken { get; private set; }
        public string? LastUserInfoIp { get; private set; }

        public int RejectClientAuthCalls { get; private set; }
        public string? LastRejectEndpoint { get; private set; }
        public string? LastRejectIp { get; private set; }
        public string? LastRejectClientId { get; private set; }
        public Func<OAuthEndpointResult>? RejectClientAuthResult { get; set; }

        public int IntrospectCalls { get; private set; }
        public ClientAuthenticationRequest? LastIntrospectAuth { get; set; }
        public string? LastIntrospectToken { get; private set; }
        public string? LastIntrospectTokenTypeHint { get; private set; }
        public string? LastIntrospectIp { get; private set; }

        public int RevokeCalls { get; private set; }
        public ClientAuthenticationRequest? LastRevokeAuth { get; private set; }
        public string? LastRevokeToken { get; private set; }
        public string? LastRevokeTokenTypeHint { get; private set; }
        public string? LastRevokeIp { get; private set; }

        public int EndSessionCalls { get; private set; }
        public string? LastIdTokenHint { get; private set; }
        public string? LastPostLogoutRedirectUri { get; private set; }
        public string? LastState { get; private set; }
        public string? LastEndSessionIp { get; private set; }

        public Func<OAuthEndpointResult>? DiscoveryResult { get; set; }
        public Func<OAuthEndpointResult>? JwksResult { get; set; }
        public Func<OAuthEndpointResult>? UserInfoResult { get; set; }
        public Func<OAuthEndpointResult>? IntrospectResult { get; set; }
        public Func<OAuthEndpointResult>? RevokeResult { get; set; }
        public Func<OAuthEndpointResult>? EndSessionResult { get; set; }

        public Task<OAuthEndpointResult> GetDiscoveryAsync(string? remoteIp, CancellationToken ct = default)
        {
            DiscoveryCalls++;
            LastDiscoveryIp = remoteIp;
            return Task.FromResult(DiscoveryResult is not null ? DiscoveryResult() : DefaultDiscovery());
        }

        public Task<OAuthEndpointResult> GetJwksAsync(string? remoteIp, CancellationToken ct = default)
        {
            JwksCalls++;
            LastJwksIp = remoteIp;
            return Task.FromResult(JwksResult is not null ? JwksResult() : DefaultJwks());
        }

        public Task<OAuthEndpointResult> GetUserInfoAsync(string? bearerAccessToken, string? remoteIp, CancellationToken ct = default)
        {
            UserInfoCalls++;
            LastBearerToken = bearerAccessToken;
            LastUserInfoIp = remoteIp;
            return Task.FromResult(UserInfoResult is not null ? UserInfoResult() : DefaultUserInfo());
        }

        public Task<OAuthEndpointResult> RejectClientAuthenticationAsync(
            string endpoint, string? remoteIp, string? clientId = null, CancellationToken ct = default)
        {
            RejectClientAuthCalls++;
            LastRejectEndpoint = endpoint;
            LastRejectIp = remoteIp;
            LastRejectClientId = clientId;
            return Task.FromResult(RejectClientAuthResult is not null
                ? RejectClientAuthResult()
                : new OAuthEndpointResult(401, "{\"error\":\"invalid_client\"}", WwwAuthenticate: "Basic realm=\"authcenter\""));
        }

        public Task<OAuthEndpointResult> IntrospectAsync(
            ClientAuthenticationRequest auth, string? token, string? tokenTypeHint, string? remoteIp, CancellationToken ct = default)
        {
            IntrospectCalls++;
            LastIntrospectAuth = auth;
            LastIntrospectToken = token;
            LastIntrospectTokenTypeHint = tokenTypeHint;
            LastIntrospectIp = remoteIp;
            return Task.FromResult(IntrospectResult is not null ? IntrospectResult() : DefaultIntrospect());
        }

        public Task<OAuthEndpointResult> RevokeAsync(
            ClientAuthenticationRequest auth, string? token, string? tokenTypeHint, string? remoteIp, CancellationToken ct = default)
        {
            RevokeCalls++;
            LastRevokeAuth = auth;
            LastRevokeToken = token;
            LastRevokeTokenTypeHint = tokenTypeHint;
            LastRevokeIp = remoteIp;
            return Task.FromResult(RevokeResult is not null ? RevokeResult() : DefaultRevoke());
        }

        public Task<OAuthEndpointResult> EndSessionAsync(
            string? idTokenHint, string? postLogoutRedirectUri, string? state, string? remoteIp, CancellationToken ct = default)
        {
            EndSessionCalls++;
            LastIdTokenHint = idTokenHint;
            LastPostLogoutRedirectUri = postLogoutRedirectUri;
            LastState = state;
            LastEndSessionIp = remoteIp;
            return Task.FromResult(EndSessionResult is not null ? EndSessionResult() : DefaultEndSession());
        }

        private static OAuthEndpointResult DefaultDiscovery() => new(200, "{\"issuer\":\"https://auth.example.test/auth\"}");
        private static OAuthEndpointResult DefaultJwks() => new(200, "{\"keys\":[]}");
        private static OAuthEndpointResult DefaultUserInfo() => new(200, "{\"sub\":\"u-1\"}");
        private static OAuthEndpointResult DefaultIntrospect() => new(200, "{\"active\":true}");
        private static OAuthEndpointResult DefaultRevoke() => new(200, null);
        private static OAuthEndpointResult DefaultEndSession() => new(200, null);
    }

    // ─── 独立泛型 TUserInfo 真实 TestServer 宿主（避免与共享 AuthCenterEndpointHost 的 TestUserInfo Root 冲突） ───

    private static class StandardProtocolHost
    {
        public static readonly FakeOAuthProtocolService Protocol = new();
        private static readonly Lazy<TestServer> LazyServer = new(CreateServer);

        public static TestServer Server => LazyServer.Value;

        private static TestServer CreateServer()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Environment.EnvironmentName = "Development";   // ValidateScopes=true 回归哨兵
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TKWDomain:Name"] = "OAuthProtocolEndpointSmoke"
            });

            var app = builder.ConfigWebAppDomain<OAuthProtocolTestUserInfo, OAuthProtocolTestHostInitializer, DomainWebOptions>(configure: cfg =>
            {
                cfg.UseNoEntityDAC();
                cfg.HttpAuth.ExcludedPathPrefixes.Add("/api");
                cfg.HttpAuth.ExcludedPathPrefixes.Add("/auth");
            })
            .RegisterServices((svc, _) =>
            {
                svc.Replace(ServiceDescriptor.Scoped<ITokenVerifier>(_ => new AuthCenterEndpointHost.FakeTokenVerifier()));
                svc.AddScoped<IBearerTokenVerifier, AuthCenterBearerTokenVerifier>();
                svc.Replace(ServiceDescriptor.Scoped<ITokenMetadataService>(_ => new AuthCenterEndpointHost.FakeTokenMetadataService()));
                svc.Replace(ServiceDescriptor.Scoped<IAuthCenterOAuthProtocolService>(_ => Protocol));
                svc.Configure<AuthCenterOptions>(o =>
                {
                    o.Issuer = "https://auth.example.test/auth";
                    o.OAuth.CorsAllowedOrigins = [AllowedOrigin];
                });
            })
            .UseWebSession()
            .UseWebExtensions<OAuthProtocolTestUserInfo>(e =>
            {
                e.Add<AuthCenterWebExtension<OAuthProtocolTestUserInfo>>(x =>
                {
                    x.RestoreUser = RestoreUser;
                    x.ConfigureOptions = o =>
                    {
                        o.OAuthProtocolEndpointsEnabled = true;
                        o.UserInfoEndpointEnabled = true;
                        o.IntrospectEndpointEnabled = true;
                        o.RevokeEndpointEnabled = true;
                        o.EndSessionEndpointEnabled = true;
                    };
                });
            })
            .BeforeRouting((_, _) => { })
            .UseAspNetCoreRouting()
            .AfterRouting((_, _) => { })
            .Build();

            app.StartAsync().GetAwaiter().GetResult();
            return app.GetTestServer();
        }

        private static Task<DomainUser<OAuthProtocolTestUserInfo>> RestoreUser(HttpContext ctx, TokenValidationResult token)
        {
            var user = new DomainUser<OAuthProtocolTestUserInfo> { UserInfo = new OAuthProtocolTestUserInfo() };
            AuthenticationTestHost.MarkAuthenticated(user);
            return Task.FromResult(user);
        }
    }
}

// ─── 独立泛型 TUserInfo 测试宿主类型（顶层 internal：DomainHost<TUserInfo>.Root 按闭合泛型隔离，不与共享 TestUserInfo 冲突） ───

internal sealed class OAuthProtocolTestUserInfo : TestUserInfo
{
    public OAuthProtocolTestUserInfo() { }
}

internal sealed class OAuthProtocolTestUserHelper : DomainUserHelperBase<OAuthProtocolTestUserInfo>
{
}

[TKWFEnabledExtension(typeof(AuthCenterExtensionInitializer<>))]
internal sealed class OAuthProtocolTestHostInitializer : DomainHostInitializerBase<OAuthProtocolTestUserInfo>
{
    public OAuthProtocolTestHostInitializer() { }

    protected override void ConfigureExtensions(ITkExtensionRegistry registry, IServiceCollection services)
    {
        // 仅测试宿主：无 SG1 元数据（Extensions 为空跳过）——服务由 RegisterServices 显式挂载 Fake（对齐 AuthCenterEndpointHost）
        if (registry.Extensions.Count == 0) return;
        registry.Enable("AuthCenter");
    }

    protected override IProjectMetaContext OnRegisterInfrastructureServices(
        IServiceCollection services, IConfiguration? configuration, IDomainHostOptions options)
        => new TestMetaContext();

    protected override DomainUserHelperBase<OAuthProtocolTestUserInfo> OnRegisterDomainServices(
        IServiceCollection services, IConfiguration? configuration)
        => new OAuthProtocolTestUserHelper();
}
