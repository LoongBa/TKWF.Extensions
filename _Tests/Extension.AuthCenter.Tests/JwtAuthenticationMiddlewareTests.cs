using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Web.Authentication;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.18.0 Phase 1（v4.10.176 边界收敛）：<see cref="AuthCenterWebExtension{TUserInfo}"/> 经框架通用 Bearer 管线
/// （<see cref="BearerTokenAuthenticationMiddleware{TUserInfo}"/>）驱动——验证 AuthCenter verifier（Domain 钩子注册）
/// + restorer 映射端到端：有效恢复三件套/ambient 清理、401+WWW-Authenticate、RejectInvalidToken=false 验签透传、
/// restorer 恒 401（含 RejectInvalidToken=false）、OPTIONS 预检绕行、规范键映射、启动期缺 verifier fail-fast。
/// </summary>
public class JwtAuthenticationMiddlewareTests
{
    private const string DomainUserKey = "DomainUser"; // 对齐主框架 ContextExtractionMiddleware.DomainUserKey 常量值

    private static async Task<TestServer> CreateServer(
        Func<HttpContext, TokenValidationResult, Task<DomainUser<TestUserInfo>>>? restoreUser = null,
        bool invalidToken = false,
        bool rejectInvalidToken = true,
        TokenValidationResult? validation = null)
    {
        var helper = new TestAuthUserHelper();
        var extension = new AuthCenterWebExtension<TestUserInfo>
        {
            RestoreUser = (ctx, token) =>
                restoreUser != null
                    ? restoreUser(ctx, token)
                    : Task.FromResult(helper.CreateAuthenticatedUserForTest()),
            ConfigureMiddlewareOptions = rejectInvalidToken ? null : o => o.RejectInvalidToken = false,
        };

        var host = await new HostBuilder()
            .ConfigureWebHost(webBuilder =>
            {
                webBuilder.UseTestServer();
                webBuilder.ConfigureServices(services =>
                {
                    extension.ConfigureServices(services);
                    // ambient 设施（v4.10.176 框架 Bearer 中间件写入——生产由 WebAppBuilder 自动注册）
                    services.AddTokenVerificationContext();
                    // 生产注册归 Domain 钩子（AuthCenterExtensionInitializer.TryAddScoped）；隔离宿主显式补挂（fail-fast 可解析）
                    services.AddScoped<IBearerTokenVerifier, AuthCenterBearerTokenVerifier>();
                    if (invalidToken)
                        services.Replace(ServiceDescriptor.Scoped<ITokenVerifier>(_ => new ThrowingTokenVerifier()));
                    else if (validation is not null)
                        services.Replace(ServiceDescriptor.Scoped<ITokenVerifier>(_ => new StaticTokenVerifier(validation)));
                    else
                        services.Replace(ServiceDescriptor.Scoped<ITokenVerifier>(_ => new FakeTokenVerifier()));
                });
                webBuilder.Configure(app =>
                {
                    // BeforeAuthentication 锚点语义：框架 Bearer 中间件（验签 → restorer → 三件套/ambient）
                    extension.ConfigureMiddleware(app, new TKW.Framework.Domain.Hosting.DomainWebOptions());
                    app.Use((ctx, next) =>
                    {
                        var user = ctx.Items[DomainUserKey] as DomainUser<TestUserInfo>;
                        if (user != null)
                            ctx.Response.Headers["X-Auth-User"] = "restored";
                        if (user?.IsAuthenticated == true)
                            ctx.Response.Headers["X-Is-Authenticated"] = "true";
                        if (ctx.User.Identity?.IsAuthenticated == true)
                            ctx.Response.Headers["X-Principal"] = "true";
                        var ambient = ctx.RequestServices.GetService<ITokenVerificationContext>()?.Current;
                        if (ambient != null)
                            ctx.Response.Headers["X-Ambient-Jti"] = ambient.Jti;
                        return next(ctx);
                    });
                    app.Run(ctx => { ctx.Response.StatusCode = 200; return Task.CompletedTask; });
                });
            })
            .StartAsync();
        return host.GetTestServer();
    }

    [Fact]
    public async Task BearerRequest_RestoresAuthenticatedDomainUser_WithAmbient()
    {
        using var server = await CreateServer();
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "valid-token");

        var resp = await client.GetAsync("/api/test", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("restored", resp.Headers.GetValues("X-Auth-User").FirstOrDefault());
        Assert.Equal("true", resp.Headers.GetValues("X-Is-Authenticated").FirstOrDefault());
        Assert.Equal("true", resp.Headers.GetValues("X-Principal").FirstOrDefault());
        Assert.Equal("jti-test", resp.Headers.GetValues("X-Ambient-Jti").FirstOrDefault());
    }

    [Fact]
    public async Task NoBearer_NoDomainUserInItems()
    {
        using var server = await CreateServer();
        var client = server.CreateClient();

        var resp = await client.GetAsync("/api/test", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.False(resp.Headers.Contains("X-Auth-User"));
        Assert.False(resp.Headers.Contains("X-Ambient-Jti"));
    }

    [Fact]
    public async Task InvalidBearer_Rejected_401_WithWwwAuthenticate()
    {
        using var server = await CreateServer(invalidToken: true);
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "forged-token");

        var resp = await client.GetAsync("/api/test", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        var wwwAuth = resp.Headers.WwwAuthenticate.ToString();
        Assert.Contains("Bearer", wwwAuth);
        Assert.Contains("invalid_token", wwwAuth);
        Assert.False(resp.Headers.Contains("X-Auth-User"));
    }

    [Fact]
    public async Task InvalidBearer_RejectInvalidTokenFalse_PassesThroughAnonymous()
    {
        using var server = await CreateServer(invalidToken: true, rejectInvalidToken: false);
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "forged-token");

        var resp = await client.GetAsync("/api/test", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.False(resp.Headers.Contains("X-Auth-User"));
        Assert.False(resp.Headers.Contains("X-Ambient-Jti"));
        Assert.False(resp.Headers.WwwAuthenticate.Any());
    }

    [Fact]
    public async Task RestoreUser_ReturnsNull_Rejected_401()
    {
        // v4.10.176 差异 D1/D2：restorer 返回 null/未认证 → 恒 401（不再写空帧后放行）
        using var server = await CreateServer((ctx, token) => Task.FromResult<DomainUser<TestUserInfo>>(null!));
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "valid-token");

        var resp = await client.GetAsync("/api/test", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Contains("invalid_token", resp.Headers.WwwAuthenticate.ToString());
        Assert.False(resp.Headers.Contains("X-Auth-User"));
        Assert.False(resp.Headers.Contains("X-Ambient-Jti"));
    }

    [Fact]
    public async Task RestoreUser_Throws_Rejected_401_EvenWhenRejectInvalidTokenFalse()
    {
        // v4.10.176：restorer 阶段任何异常（含 AuthenticationException）恒 401，无视 RejectInvalidToken=false
        using var server = await CreateServer(
            (ctx, token) => throw new AuthenticationException("ACCOUNT_NOT_FOUND"),
            rejectInvalidToken: false);
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "valid-token");

        var resp = await client.GetAsync("/api/test", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Contains("invalid_token", resp.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task Restorer_MissingCanonicalClaims_Rejected_401()
    {
        // 规范键缺失/非法 → restorer 映射 fail-closed TOKEN_CLAIMS_INVALID → 框架恒 401（不调消费方 RestoreUser）
        var bad = new TokenValidationResult(
            "u-100", "", (int)AuthLevel.Phone, "jti-test", DateTime.UtcNow.AddHours(2),
            new Dictionary<string, string> { ["iss"] = "auth-test" });
        var restoreCalled = false;
        using var server = await CreateServer(
            (ctx, token) => { restoreCalled = true; return Task.FromResult<DomainUser<TestUserInfo>>(null!); },
            validation: bad);
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "valid-token");

        var resp = await client.GetAsync("/api/test", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.False(restoreCalled);
    }

    [Fact]
    public async Task Options_Request_BypassesBearerVerification()
    {
        // v4.10.176：OPTIONS 预检透传（不解析 verifier/restorer）——即使带无效 Bearer 也 200
        using var server = await CreateServer(invalidToken: true);
        var client = server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/test");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "forged-token");

        var resp = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.False(resp.Headers.Contains("X-Auth-User"));
        Assert.False(resp.Headers.WwwAuthenticate.Any());
    }

    [Fact]
    public async Task BearerRequest_WritesAmbient_ReadableInPipeline()
    {
        using var server = await CreateServer();
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "valid-token");

        var resp = await client.GetAsync("/api/test", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("jti-test", resp.Headers.GetValues("X-Ambient-Jti").FirstOrDefault());
    }

    [Fact]
    public async Task Ambient_ClearedAfterRequest_NoLeakToNextRequest()
    {
        // G13 泄漏守卫：请求结束时 finally 置 null——下一请求（无 Bearer）管线内读 ambient 必须为 null
        using var server = await CreateServer();
        var client = server.CreateClient();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "valid-token");
        var resp1 = await client.GetAsync("/api/test", TestContext.Current.CancellationToken);
        Assert.Equal("jti-test", resp1.Headers.GetValues("X-Ambient-Jti").FirstOrDefault());

        client.DefaultRequestHeaders.Remove("Authorization");
        var resp2 = await client.GetAsync("/api/test", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, resp2.StatusCode);
        Assert.False(resp2.Headers.Contains("X-Ambient-Jti"));
    }

    [Fact]
    public async Task Verifier_MapsTokenValidationResult_ToCanonicalClaims()
    {
        var expires = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var validation = new TokenValidationResult(
            "u-200", AuthTypes.Password, (int)AuthLevel.Federated, "jti-200", expires,
            new Dictionary<string, string> { ["iss"] = "auth-test" }, "wechat_oauth");
        using var services = new ServiceCollection()
            .AddScoped<ITokenVerifier>(_ => new StaticTokenVerifier(validation))
            .BuildServiceProvider();
        var verifier = new AuthCenterBearerTokenVerifier();

        var result = await verifier.VerifyAsync(null, services, "tok", TestContext.Current.CancellationToken);

        Assert.Equal("u-200", result.UserId);
        Assert.Equal("jti-200", result.Jti);
        Assert.Equal(new DateTimeOffset(expires), result.ExpiresAtUtc);
        Assert.Equal("u-200", result.Claims[AuthCenterTokenClaimKeys.UserId]);
        Assert.Equal("jti-200", result.Claims[AuthCenterTokenClaimKeys.Jti]);
        var expectedExp = new DateTimeOffset(expires).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expectedExp, result.Claims[AuthCenterTokenClaimKeys.Exp]);
        Assert.Equal(AuthTypes.Password, result.Claims[AuthCenterTokenClaimKeys.AuthType]);
        Assert.Equal(((int)AuthLevel.Federated).ToString(), result.Claims[AuthCenterTokenClaimKeys.AuthLevel]);
        Assert.Equal("wechat_oauth", result.Claims[AuthCenterTokenClaimKeys.ChannelType]);
    }

    [Fact]
    public void ConfigureMiddleware_MissingVerifier_StartupFailFast()
    {
        var extension = new AuthCenterWebExtension<TestUserInfo>
        {
            RestoreUser = (_, _) => Task.FromResult(new DomainUser<TestUserInfo>()),
        };
        using var provider = new ServiceCollection().AddOptions().BuildServiceProvider();
        var app = new ApplicationBuilder(provider);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            extension.ConfigureMiddleware(app, new TKW.Framework.Domain.Hosting.DomainWebOptions()));
        Assert.Contains("IBearerTokenVerifier", ex.Message);
    }

    // ── 测试桩 ───────────────────────────────────────────────────────

    private sealed class StaticTokenVerifier(TokenValidationResult validation) : ITokenVerifier
    {
        public Task<TokenValidationResult> VerifyAsync(string token, CancellationToken ct = default)
            => Task.FromResult(validation);
    }

    private sealed class FakeTokenVerifier : ITokenVerifier
    {
        public Task<TokenValidationResult> VerifyAsync(string token, CancellationToken ct = default)
            => Task.FromResult(new TokenValidationResult(
                "u-100", AuthTypes.Sms, (int)AuthLevel.Phone,
                "jti-test", DateTime.UtcNow.AddHours(2),
                new Dictionary<string, string> { ["iss"] = "auth-test" }));
    }

    private sealed class ThrowingTokenVerifier : ITokenVerifier
    {
        public Task<TokenValidationResult> VerifyAsync(string token, CancellationToken ct = default)
            => throw new AuthenticationException("TOKEN_MALFORMED");
    }

    private sealed class TestAuthUserHelper : AuthenticationUserHelperBase<TestUserInfo>
    {
        protected override TestUserInfo CreateUserInfoFromAccount(AuthAccountEntity account, IReadOnlyList<string> roles)
            => new(account.UId, account.UId) { Roles = roles.ToList() };

        protected override TestUserInfo CreateUserInfoFromToken(TokenValidationResult token, IReadOnlyList<string> roles)
            => new(token.UserId, token.UserId) { Roles = roles.ToList() };

        /// <summary>CreateUserInstance 经 UserHelper 子类可调（protected internal）——测试补 UserInfo + 标记已认证（v4.10.176 契约）。</summary>
        public DomainUser<TestUserInfo> CreateAuthenticatedUserForTest()
        {
            var user = CreateUserInstance();
            user.UserInfo = new TestUserInfo("u-100", "u-100");
            AuthenticationTestHost.MarkAuthenticated(user);
            return user;
        }
    }
}
