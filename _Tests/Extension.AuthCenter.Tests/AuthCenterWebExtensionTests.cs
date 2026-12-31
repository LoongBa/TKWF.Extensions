using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Web.Extensions;
using TKWF.Ext.SmsCode;
using TKWF.Ext.Testing.Shared;
using Xunit;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// AuthCenterWebExtension 端点黑盒冒烟（V0.6.0 归层迭代 T4/T5）——共享宿主 <see cref="AuthCenterEndpointHost"/>
/// （模式 A 全链宿主：ConfigWebAppDomain + ConsumerHostInitializer + UseWebSession + AuthCenterWebExtension——
/// DomainHost Root 进程内单例，全项目仅 1 个 Web 宿主，JwtAuth 顺序冒烟共用；游客帧真实）。
/// <para>领域门面为 Fake（RegisterServices 替换守卫工厂——普通 Scoped，guest.Use 帧内解析）：聚焦端点行为
/// 路由映射 / 匿名帧 / 认证登出 / 异常→HTTP / 免认证。领域 fail-closed（EnabledAuthTypes）由 Domain 层
/// 测试锁定（AuthenticationProductionPathTests）。</para>
/// <para>B3b（MapGenerated 生成化）：错误响应为 RFC 9457 ProblemDetails 信封——失败断言读
/// <c>errorCode</c> 扩展字段（读原始 JSON，不用 ReadFromJsonAsync&lt;ErrorResponse&gt;——类型已删）。</para>
/// <para>端点开关的可配性：黑盒需独立宿主（DomainHost 单例不可）——改**配置绑定单测**
/// （IConfiguration → AuthCenterEndpointOptions 绑定链路）+ 配置分层断言（Web Options 不镜像领域配置）。</para>
/// </summary>
public sealed class AuthCenterWebExtensionTests
{
    private const string DefaultPrefix = "/api/auth";

    /// <summary>B3b：读 ProblemDetails 信封 <c>errorCode</c> 扩展字段（camelCase——source-gen 序列化扩展键直写；
    /// 系统字段 Type/Title/Status/Detail/Instance 为 PascalCase 属性名。Oracle1 核心断言 = errorCode 存活）。</summary>
    private static async Task<string> ReadErrorCodeAsync(HttpContent content)
    {
        using var doc = JsonDocument.Parse(await content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.True(root.TryGetProperty("Title", out _) || root.TryGetProperty("title", out _), "ProblemDetails 信封缺 Title");
        Assert.True(root.TryGetProperty("errorCode", out var code), "ProblemDetails 信封缺 errorCode");
        return code.GetString()!;
    }

    /// <summary>D-001 频控 429 信封断言：HTTP 429 + <c>Retry-After</c> 精确等于 <paramref name="expectedRetryAfterSeconds"/> +
    /// ProblemDetails <c>errorCode=RATE_LIMITED</c> / <c>translationKey=Exception_RateLimited</c> / <c>messageArgs=["{expected}"]</c>
    /// （框架 RateLimitedException 的 MessageArgs = RetryAfterSeconds，经中间件 ToWireArgs 字符串化）。</summary>
    private static async Task AssertRateLimitedAsync(HttpResponseMessage resp, int expectedRetryAfterSeconds)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, resp.StatusCode);
        Assert.True(resp.Headers.TryGetValues("Retry-After", out var retryAfterValues), "429 响应缺 Retry-After 头");
        Assert.Equal(expectedRetryAfterSeconds.ToString(), retryAfterValues.Single());

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.Equal("RATE_LIMITED", root.GetProperty("errorCode").GetString());
        Assert.Equal("Exception_RateLimited", root.GetProperty("translationKey").GetString());
        var messageArgs = root.GetProperty("messageArgs");
        Assert.Equal(JsonValueKind.Array, messageArgs.ValueKind);
        Assert.Equal(expectedRetryAfterSeconds.ToString(), messageArgs[0].GetString());
    }

    // ═══════════════════ 端点冒烟（共享宿主） ═══════════════════

    [Fact]
    public async Task SmsLogin_Success_ReturnsTokenResponse()
    {
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/sms", new SmsLoginRequest("13800138000", "123456"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Equal("at-1", body!.AccessToken);
        Assert.Equal("Bearer", body.TokenType);
        Assert.Equal(7200, body.ExpiresIn);
        Assert.True(AuthCenterEndpointHost.SmsLogin.Invoked);
    }

    [Fact]
    public async Task SmsLogin_MissingParams_400()
    {
        // 400 已证明 handler 参数校验拦截（若门面被调会走 Fake 成功 200——无需断言 Invoked，共享 Fake 状态跨用例残留）
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/sms", new SmsLoginRequest("", ""), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task SmsLogin_FailReason_MapsTo400()
    {
        // B3b：门面抛类型化异常（DomainException SMS_CODE_MISMATCH——替代 LoginResult FailReason）
        // 中间件映射 400 + ProblemDetails.errorCode；末尾还原（共享 Fake——串行下防污染）
        AuthCenterEndpointHost.SmsLogin.Throw = new DomainException("SMS_CODE_MISMATCH") { ErrorCode = "SMS_CODE_MISMATCH" };
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();
            var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/sms", new SmsLoginRequest("13800138000", "000000"), cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            Assert.Equal("SMS_CODE_MISMATCH", await ReadErrorCodeAsync(resp.Content));
        }
        finally
        {
            AuthCenterEndpointHost.SmsLogin.Throw = null;
        }
    }

    [Fact]
    public async Task SmsLogin_RateLimited_429()
    {
        // D-001 条件 1 Web 冒烟：频控异常（RateLimitedException）经 SmsLoginService 直达中间件 → 429 + Retry-After + RATE_LIMITED 信封
        AuthCenterEndpointHost.SmsLogin.Throw = new RateLimitedException(30, "sms:13800138000:login");
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();
            var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/sms", new SmsLoginRequest("13800138000", "000000"), cancellationToken: TestContext.Current.CancellationToken);

            await AssertRateLimitedAsync(resp, expectedRetryAfterSeconds: 30);
        }
        finally
        {
            AuthCenterEndpointHost.SmsLogin.Throw = null;
        }
    }

    [Fact]
    public async Task SmsSendCode_ValidScene_200()
    {
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/sms/send-code", new SendSmsCodeRequest("13800138000", SmsScenes.Login), cancellationToken: TestContext.Current.CancellationToken);

        // B3b：生成端点对 Task（void）默认 200（原 hand-written minimal API 显式 Results.NoContent → 204）
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(AuthCenterEndpointHost.SmsVerification.SendCodeInvoked);
    }

    [Fact]
    public async Task SmsSendCode_InvalidScene_400()
    {
        AuthCenterEndpointHost.SmsVerification.Reset(); // 共享宿主——负向断言前置重置（V0.8.0）
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/sms/send-code", new SendSmsCodeRequest("13800138000", "hack"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.Equal("INVALID_SCENE", await ReadErrorCodeAsync(resp.Content));
        Assert.False(AuthCenterEndpointHost.SmsVerification.SendCodeInvoked);
    }

    [Fact]
    public async Task ExternalLogin_Success_ReturnsTokenResponse()
    {
        // T5（2026-10-09）：POST /login/external/{channelType}（替代 /login/wechat）——body = 参数字典
        AuthCenterEndpointHost.ExternalLogin.GuardExceptionMessage = null;
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/external/wechat_oauth",
            new Dictionary<string, string?> { ["code"] = "wx-code", ["channel_id"] = "fake-mp" }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Equal("at-1", body!.AccessToken);
        Assert.True(AuthCenterEndpointHost.ExternalLogin.Invoked);
        Assert.Equal("wechat_oauth", AuthCenterEndpointHost.ExternalLogin.LastChannelType);       // 路径参数透传
        Assert.Equal("wx-code", AuthCenterEndpointHost.ExternalLogin.LastParameters!["code"]);   // body 参数透传
    }

    [Fact]
    public async Task ExternalLogin_FederationNotAssembled_503()
    {
        // fail-hard（P7→B3b）：Federation 未装配 → 门面捕获守卫转 ServiceNotConfiguredException（503）
        AuthCenterEndpointHost.ExternalLogin.GuardExceptionMessage = "领域架构守卫：AddConstructibleService 实现类（ExternalIdpLoginService）帧外解析";
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();
            var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/external/wechat_oauth",
                new Dictionary<string, string?> { ["code"] = "wx-code", ["channel_id"] = "fake-mp" }, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, resp.StatusCode);
            Assert.Equal("EXTERNAL_IDP_NOT_CONFIGURED", await ReadErrorCodeAsync(resp.Content));
        }
        finally
        {
            AuthCenterEndpointHost.ExternalLogin.GuardExceptionMessage = null;   // 共享宿主还原
        }
    }

    [Fact]
    public async Task ExternalLogin_MissingCode_400()
    {
        AuthCenterEndpointHost.ExternalLogin.GuardExceptionMessage = null;
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/external/wechat_oauth",
            new Dictionary<string, string?> { ["channel_id"] = "fake-mp" }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.Equal("INVALID_ARGUMENT", await ReadErrorCodeAsync(resp.Content));
    }

    [Fact]
    public async Task ExternalLogin_FailReason_MapsTo400()
    {
        // B3b：门面抛类型化异常（DomainException EXTERNAL_AUTH_FAILED）→ 400 + ProblemDetails.errorCode
        AuthCenterEndpointHost.ExternalLogin.GuardExceptionMessage = null;
        AuthCenterEndpointHost.ExternalLogin.Throw = new DomainException("EXTERNAL_AUTH_FAILED") { ErrorCode = "EXTERNAL_AUTH_FAILED" };
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();
            var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/external/qq_oauth",
                new Dictionary<string, string?> { ["code"] = "qq-code", ["channel_id"] = "qq-mp" }, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            Assert.Equal("EXTERNAL_AUTH_FAILED", await ReadErrorCodeAsync(resp.Content));
        }
        finally
        {
            AuthCenterEndpointHost.ExternalLogin.Throw = null;
        }
    }

    [Fact]
    public async Task Refresh_Success_ReturnsTokenResponse()
    {
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/refresh", new RefreshRequest("rt-1"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Equal("at-2", body!.AccessToken);
        Assert.True(AuthCenterEndpointHost.Token.RefreshInvoked);
    }

    [Fact]
    public async Task Refresh_SnakeCaseRefreshToken_Binds()
    {
        var client = AuthCenterEndpointHost.Server.CreateClient();

        using var content = new StringContent(
            """{"refresh_token":"rt-2"}""",
            System.Text.Encoding.UTF8, "application/json");
        var resp = await client.PostAsync($"{DefaultPrefix}/refresh", content, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("rt-2", AuthCenterEndpointHost.Token.LastRefreshToken);
    }

    [Fact]
    public async Task TokenResponse_SerializesOnlySnakeCaseKeys()
    {
        // 契约响应唯一形态 = {access_token, refresh_token, token_type, expires_in}（无 camelCase 双发）
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/refresh", new RefreshRequest("rt-1"), cancellationToken: TestContext.Current.CancellationToken);
        var raw = await resp.Content.ReadAsStringAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains("\"access_token\":\"at-2\"", raw);
        Assert.Contains("\"refresh_token\":\"rt-2\"", raw);
        Assert.Contains("\"token_type\":\"Bearer\"", raw);
        Assert.Contains("\"expires_in\":7200", raw);
        Assert.DoesNotContain("\"accessToken\"", raw);
        Assert.DoesNotContain("\"refreshToken\"", raw);
        Assert.DoesNotContain("\"tokenType\"", raw);
        Assert.DoesNotContain("\"expiresIn\"", raw);
    }

    [Fact]
    public async Task Logout_WithBearer_200()
    {
        // 已认证端点：共享宿主已注册 FakeTokenVerifier（Bearer 验签 → RestoreUser 替换已认证帧 +
        // 中间件写 Items[AuthCenter.TokenValidationResult]）→ 生成端点调 RevokeCurrentSessionAsync
        // （void——记录 RevokedJti 模拟 ambient 撤销；B3b：Task 默认 200，原 handler 显式 204）
        var client = AuthCenterEndpointHost.Server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "valid-token");

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/logout", new { }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("jti-test", AuthCenterEndpointHost.Token.RevokedJti);
    }

    [Fact]
    public void Logout_EndpointMetadata_RequireAuthorization_AndUniqueMapping()
    {
        // BD-013 / 框架 v4.10.250（A+）：/api/auth/* 唯一归属 AuthCenter 扩展——POST /api/auth/logout 仅 1 条映射，
        // 且端点元数据带 RequireAuthorization（不依赖框架 HttpAuthenticationOptions 前缀匿名通道，框架已移除
        // /api/auth/login|logout 生命线前缀；匿名端点凭 AllowAnonymous 元数据、认证端点凭 RequireAuthorization 元数据）。
        var endpoints = AuthCenterEndpointHost.Server.Services
            .GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>()
            .SelectMany(ds => ds.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } raw
                && raw.TrimEnd('/').EndsWith("/logout", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var endpoint = Assert.Single(endpoints);
        var methods = endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>()?.HttpMethods;
        Assert.NotNull(methods);
        Assert.Contains("POST", methods!);
        Assert.Contains(endpoint.Metadata, m => m is Microsoft.AspNetCore.Authorization.IAuthorizeData);
        Assert.DoesNotContain(endpoint.Metadata, m => m is Microsoft.AspNetCore.Authorization.IAllowAnonymous);
    }

    [Fact]
    public async Task TicketExchange_Success_ReturnsTokenResponse()
    {
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/ticket/exchange",
            new TicketExchangeRequest("t-1", "verifier", "app-1", "state-1"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Equal("at-3", body!.AccessToken);
        Assert.True(AuthCenterEndpointHost.Ticket.ExchangeInvoked);
    }

    [Fact]
    public async Task TicketExchange_SnakeCaseCodeVerifierAppId_Binds()
    {
        var client = AuthCenterEndpointHost.Server.CreateClient();

        using var content = new StringContent(
            """{"ticket":"t-3","code_verifier":"pkce-3","app_id":"app-3","state":"st-3"}""",
            System.Text.Encoding.UTF8, "application/json");
        var resp = await client.PostAsync($"{DefaultPrefix}/ticket/exchange", content, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.NotNull(AuthCenterEndpointHost.Ticket.LastRequest);
        // snake_case 单一契约键经 [JsonPropertyName] 直接绑定到 DTO 属性
        Assert.Equal("pkce-3", AuthCenterEndpointHost.Ticket.LastRequest!.CodeVerifier);
        Assert.Equal("app-3", AuthCenterEndpointHost.Ticket.LastRequest.AppId);
        Assert.Equal("st-3", AuthCenterEndpointHost.Ticket.LastRequest.State);
    }

    // ═══════════════════ V0.8.0 认证 API 补全（3 端点冒烟——共享宿主模式 A） ═══════════════════

    [Fact]
    public async Task Verify_WithBearer_ReturnsSnapshot()
    {
        // 已认证内省：判别器 = 中间件验签产物 Items[TokenValidationResult]——FakeTokenVerifier 验签 →
        // Items 写入 → handler 映射快照（零二次验签）
        var client = AuthCenterEndpointHost.Server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "valid-token");

        var resp = await client.GetAsync($"{DefaultPrefix}/verify", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<VerifyResponse>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.True(body!.Valid);
        Assert.Equal("u-100", body.UserId);                     // FakeTokenVerifier 载荷
        Assert.Equal(AuthTypes.Sms, body.AuthType);
        Assert.Equal((int)AuthLevel.Phone, body.AuthLevel);
        Assert.Equal("jti-test", body.Jti);
        Assert.True(body.Exp > 0);                              // ExpiresAtUtc → unix 秒
    }

    [Fact]
    public async Task Verify_NoBearer_401()
    {
        // B3b：/verify 生成端点挂 RequireAuthorization()（ASP.NET 授权层）；测试宿主 /api 前缀免认证排除
        // （HttpAuth.ExcludedPathPrefixes）→ 401 语义下沉门面 ambient 判定——Fake 设 AuthRequired 模拟
        // 无 Bearer → 门面抛 AuthenticationException("AUTH_REQUIRED") → 中间件 401（认证异常正确语义）
        AuthCenterEndpointHost.Token.VerifyRequiresAuth = true;
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();

            var resp = await client.GetAsync($"{DefaultPrefix}/verify", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }
        finally
        {
            AuthCenterEndpointHost.Token.VerifyRequiresAuth = false;
        }
    }

    [Fact]
    public async Task Grants_WithBearer_ReturnsList()
    {
        // /grants：已认证帧 + appId（B3b 查询键微差——生成器不透传 [FromQuery]，camelCase appId 文档化）→
        // FakeAuthGrantQueryService 返回 app-1 授权行 → GrantsResponse
        var client = AuthCenterEndpointHost.Server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "valid-token");

        var resp = await client.GetAsync($"{DefaultPrefix}/grants?appId=app-1", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<GrantsResponse>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        var grant = Assert.Single(body!.Grants);
        Assert.Equal("app-1", grant.AppId);
        Assert.Equal(new[] { "a", "b" }, grant.Scopes);         // 逗号串拆分（门面 GrantView 构造器）
        Assert.Equal(AuthGrantSources.Login, grant.Source);
        Assert.Equal(0, grant.Status);
        Assert.True(AuthCenterEndpointHost.Grants.Invoked);
        Assert.Equal("app-1", AuthCenterEndpointHost.Grants.LastAppId);   // B3b：appId 透传门面
    }

    [Fact]
    public async Task Grants_NoBearer_401()
    {
        // B3b：同 Verify——生成端点 RequireAuthorization 之外，测试宿主 /api 免认证排除 → 401 语义下沉门面
        // ambient 判定；Fake 设 AuthRequired 模拟无 Bearer → 抛 AUTH_REQUIRED（认证异常 → 401）
        // ⚠️ 请求须带 appId：生成 handler 的 string appId 非可空 query 参数——缺参 model 绑定先 400（未达门面）
        AuthCenterEndpointHost.Grants.Reset(); // 共享宿主——负向断言前置重置（V0.8.0）
        AuthCenterEndpointHost.Grants.AuthRequired = true;
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();

            var resp = await client.GetAsync($"{DefaultPrefix}/grants?appId=app-1", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
            Assert.False(AuthCenterEndpointHost.Grants.Invoked);   // 认证守卫先于查询——门面未执行查询
        }
        finally
        {
            AuthCenterEndpointHost.Grants.AuthRequired = false;
        }
    }

    [Fact]
    public async Task SmsVerify_ValidScene_200()
    {
        // 匿名游客帧（AllowAnonymous）：合法 scene → VerifyCodeAsync（Fake 恒 true）→ 200 verified
        AuthCenterEndpointHost.SmsVerification.Reset(); // 共享宿主——负向断言前置重置（V0.8.0）
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/sms/verify",
            new SmsVerifyRequest("13800138000", "123456", SmsScenes.Bind), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<SmsVerifyResponse>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.True(body!.Verified);
        Assert.True(AuthCenterEndpointHost.SmsVerification.SendCodeInvoked is false); // 独立校验不触发发送
    }

    [Fact]
    public async Task SmsVerify_InvalidScene_400()
    {
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/sms/verify",
            new SmsVerifyRequest("13800138000", "123456", "hack"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.Equal("INVALID_SCENE", await ReadErrorCodeAsync(resp.Content));
    }

    // ═══════════════════ V0.10.0 票据 SPA 兑现（POST /login/ticket——独立路由，P2-1） ═══════════════════

    [Fact]
    public async Task TicketLogin_Success_ReturnsTokenResponse()
    {
        // 匿名游客帧 + 独立路由：body = {ticket, channel_id?} → 门面成功 → TokenResponse（官方形态）
        AuthCenterEndpointHost.TicketLogin.GuardExceptionMessage = null;
        AuthCenterEndpointHost.TicketLogin.RateLimitedScope = null;
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/ticket",
            new ExternalTicketLoginRequest("ticket-32B-base64url-abcdefghijklmnop", "wechat-event-1"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Equal("at-t", body!.AccessToken);
        Assert.Equal("Bearer", body.TokenType);
        Assert.True(AuthCenterEndpointHost.TicketLogin.Invoked);
        Assert.Equal("ticket-32B-base64url-abcdefghijklmnop", AuthCenterEndpointHost.TicketLogin.LastTicket);  // ticket 透传
        Assert.Equal("wechat-event-1", AuthCenterEndpointHost.TicketLogin.LastChannelId);                       // channel_id 透传
    }

    [Fact]
    public async Task TicketLogin_SnakeCaseChannelId_BindsChannelId()
    {
        AuthCenterEndpointHost.TicketLogin.GuardExceptionMessage = null;
        AuthCenterEndpointHost.TicketLogin.RateLimitedScope = null;
        var client = AuthCenterEndpointHost.Server.CreateClient();

        using var content = new StringContent(
            """{"ticket":"ticket-32B-base64url-abcdefghijklmnop","channel_id":"wechat-event-1"}""",
            System.Text.Encoding.UTF8, "application/json");
        var resp = await client.PostAsync($"{DefaultPrefix}/login/ticket", content, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("wechat-event-1", AuthCenterEndpointHost.TicketLogin.LastChannelId);
    }

    [Fact]
    public async Task TicketLogin_MissingTicket_400()
    {
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/ticket",
            new ExternalTicketLoginRequest("", null), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.Equal("INVALID_ARGUMENT", await ReadErrorCodeAsync(resp.Content));
    }

    [Fact]
    public async Task TicketLogin_TicketInvalid_400()
    {
        // B3b：门面抛类型化异常（DomainException TICKET_INVALID）→ 400 + ProblemDetails.errorCode
        AuthCenterEndpointHost.TicketLogin.Throw = new DomainException("TICKET_INVALID") { ErrorCode = "TICKET_INVALID" };
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();
            var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/ticket",
                new ExternalTicketLoginRequest("ticket-expired-xxx", null), cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            Assert.Equal("TICKET_INVALID", await ReadErrorCodeAsync(resp.Content));
        }
        finally
        {
            AuthCenterEndpointHost.TicketLogin.Throw = null;
        }
    }

    [Fact]
    public async Task TicketLogin_RateLimited_429()
    {
        // 频控（P2-4→B3b）：RateLimitedException 默认 RATE_LIMITED → 429 + ProblemDetails.errorCode + Retry-After 头
        AuthCenterEndpointHost.TicketLogin.RateLimitedScope = "ext:ticket:test";
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();
            var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/ticket",
                new ExternalTicketLoginRequest("ticket-32B-base64url-abcdefghijklmnop", null), cancellationToken: TestContext.Current.CancellationToken);

            await AssertRateLimitedAsync(resp, expectedRetryAfterSeconds: 5);   // Fake 设定 RetryAfterSeconds=5 — Retry-After 头精确透传
        }
        finally
        {
            AuthCenterEndpointHost.TicketLogin.RateLimitedScope = null;
        }
    }

    [Fact]
    public async Task TicketLogin_Guard_503()
    {
        // fail-hard→B3b：ISealedTicketService 未装配 → 门面捕获守卫转 ServiceNotConfiguredException（503）
        AuthCenterEndpointHost.TicketLogin.GuardExceptionMessage = "领域架构守卫：AddConstructibleService 实现类（ExternalTicketLoginService）帧外解析";
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();
            var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/ticket",
                new ExternalTicketLoginRequest("ticket-32B-base64url-abcdefghijklmnop", null), cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, resp.StatusCode);
            Assert.Equal("TICKET_SERVICE_NOT_CONFIGURED", await ReadErrorCodeAsync(resp.Content));
        }
        finally
        {
            AuthCenterEndpointHost.TicketLogin.GuardExceptionMessage = null;   // 共享宿主还原
        }
    }

    // ═══════════════════ V0.14.0 业务兑票（POST /login/ticket/redeem——DMP ADR05 方案 B 冻结契约） ═══════════════════

    [Fact]
    public async Task TicketRedeem_Success_ReturnsPayload()
    {
        // 匿名游客帧 + 独立路由：body = {ticket} → 门面成功 → FederatedTicketPayload 明文
        // 11 契约键逐字吻合（camelCase）+ extensions 第 12 键容忍（P1-3——Federation 契约原样透传）
        AuthCenterEndpointHost.TicketRedeem.GuardExceptionMessage = null;
        AuthCenterEndpointHost.TicketRedeem.RateLimitedScope = null;
        AuthCenterEndpointHost.TicketRedeem.Throw = null;
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/ticket/redeem",
            new ExternalTicketRedeemRequest("ticket-32B-base64url-abcdefghijklmnop"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(AuthCenterEndpointHost.TicketRedeem.Invoked);
        Assert.Equal("ticket-32B-base64url-abcdefghijklmnop", AuthCenterEndpointHost.TicketRedeem.LastTicket);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cancellationToken: TestContext.Current.CancellationToken));
        var root = doc.RootElement;
        foreach (var key in new[] { "provider", "channelType", "channelId", "channelAlias", "externalUserId", "unionId", "platformUid", "assurance", "iat", "exp", "jti" })
            Assert.True(root.TryGetProperty(key, out _), $"契约键 {key} 缺失");
        Assert.True(root.TryGetProperty("extensions", out _));   // 第 12 键容忍（RFC：未知键不拒收）
    }

    [Fact]
    public async Task TicketRedeem_MissingTicket_400_TicketInvalid()
    {
        // V0.14.0 生产显式校验语义——缺 ticket → 400 TICKET_INVALID（与生产同码，不复制既有
        // /login/ticket Fake 的 INVALID_ARGUMENT 分裂——P1-4）
        AuthCenterEndpointHost.TicketRedeem.Throw = null;
        AuthCenterEndpointHost.TicketRedeem.GuardExceptionMessage = null;
        AuthCenterEndpointHost.TicketRedeem.RateLimitedScope = null;
        var client = AuthCenterEndpointHost.Server.CreateClient();

        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/ticket/redeem",
            new ExternalTicketRedeemRequest(""), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.Equal("TICKET_INVALID", await ReadErrorCodeAsync(resp.Content));
    }

    [Fact]
    public async Task TicketRedeem_AccountFrozen_400()
    {
        // L2 守卫（R1 折中）：冻结账号 → 400 + errorCode=ACCOUNT_FROZEN（契约 403 偏差点，P0-1 回执确认项）
        AuthCenterEndpointHost.TicketRedeem.Throw = new DomainException("ACCOUNT_FROZEN") { ErrorCode = "ACCOUNT_FROZEN" };
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();
            var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/ticket/redeem",
                new ExternalTicketRedeemRequest("ticket-32B-base64url-abcdefghijklmnop"), cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            Assert.Equal("ACCOUNT_FROZEN", await ReadErrorCodeAsync(resp.Content));
        }
        finally
        {
            AuthCenterEndpointHost.TicketRedeem.Throw = null;
        }
    }

    [Fact]
    public async Task TicketRedeem_RateLimited_429()
    {
        // 频控（P0-2 独立桶）：RateLimitedException 默认 RATE_LIMITED → 429 + ProblemDetails.errorCode + Retry-After 头
        AuthCenterEndpointHost.TicketRedeem.RateLimitedScope = "ext:ticket-redeem:test";
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();
            var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/ticket/redeem",
                new ExternalTicketRedeemRequest("ticket-32B-base64url-abcdefghijklmnop"), cancellationToken: TestContext.Current.CancellationToken);

            await AssertRateLimitedAsync(resp, expectedRetryAfterSeconds: 7);   // Fake 设定 RetryAfterSeconds=7 — Retry-After 头精确透传
        }
        finally
        {
            AuthCenterEndpointHost.TicketRedeem.RateLimitedScope = null;   // 共享宿主还原
        }
    }

    [Fact]
    public async Task TicketRedeem_Guard_503()
    {
        // fail-hard→B3b：ISealedTicketService 未装配 → 门面捕获守卫转 ServiceNotConfiguredException（503）
        AuthCenterEndpointHost.TicketRedeem.GuardExceptionMessage = "领域架构守卫：AddConstructibleService 实现类（ExternalTicketRedeemService）帧外解析";
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();
            var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/ticket/redeem",
                new ExternalTicketRedeemRequest("ticket-32B-base64url-abcdefghijklmnop"), cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, resp.StatusCode);
            Assert.Equal("TICKET_SERVICE_NOT_CONFIGURED", await ReadErrorCodeAsync(resp.Content));
        }
        finally
        {
            AuthCenterEndpointHost.TicketRedeem.GuardExceptionMessage = null;   // 共享宿主还原
        }
    }

    // ═══════════════════ 配置绑定（端点开关可配性——DomainHost 单例禁多宿主黑盒） ═══════════════════

    [Fact]
    public void ConfigBinding_EndpointOptions_BindsFromConfiguration()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TKWF:AuthCenter:Web:SmsLoginEndpointEnabled"] = "false",
            ["TKWF:AuthCenter:Web:ExternalLoginEndpointEnabled"] = "false",   // T5 新开关（替代 WechatLoginEndpointEnabled）
            ["TKWF:AuthCenter:Web:TokenVerifyEndpointEnabled"] = "false",   // V0.8.0 新开关
            ["TKWF:AuthCenter:Web:GrantsEndpointEnabled"] = "false",         // V0.8.0 新开关
            ["TKWF:AuthCenter:Web:SmsVerifyEndpointEnabled"] = "false",       // V0.8.0 新开关
            ["TKWF:AuthCenter:Web:TicketLoginEndpointEnabled"] = "false",      // V0.10.0 新开关（票据 SPA 兑现）
            ["TKWF:AuthCenter:Web:TicketRedeemEndpointEnabled"] = "false",     // V0.14.0 新开关（业务兑票）
            ["TKWF:AuthCenter:Web:DiscoveryEndpointEnabled"] = "false",        // v0.20.0 P3-4
            ["TKWF:AuthCenter:Web:JwksEndpointEnabled"] = "false",             // v0.20.0 P3-4
            ["TKWF:AuthCenter:Web:OAuthProtocolEndpointsEnabled"] = "false",   // v0.28.0 标准协议面 master
            ["TKWF:AuthCenter:Web:UserInfoEndpointEnabled"] = "false",         // v0.28.0 标准协议面端点
            ["TKWF:AuthCenter:Web:IntrospectEndpointEnabled"] = "false",       // v0.28.0 标准协议面端点
            ["TKWF:AuthCenter:Web:RevokeEndpointEnabled"] = "false",           // v0.28.0 标准协议面端点
            ["TKWF:AuthCenter:Web:EndSessionEndpointEnabled"] = "false",       // v0.28.0 标准协议面端点
            ["TKWF:AuthCenter:Web:ClientsAdminEndpointsEnabled"] = "false"     // v0.28.0 管理面（opt-in）
        }).Build();
        var options = new AuthCenterEndpointOptions();
        config.GetSection("TKWF:AuthCenter:Web").Bind(options);

        Assert.False(options.SmsLoginEndpointEnabled);      // 配置覆盖
        Assert.False(options.ExternalLoginEndpointEnabled); // T5 配置覆盖
        Assert.False(options.TokenVerifyEndpointEnabled);   // V0.8.0 新开关配置覆盖
        Assert.False(options.GrantsEndpointEnabled);
        Assert.False(options.SmsVerifyEndpointEnabled);
        Assert.False(options.TicketLoginEndpointEnabled);   // V0.10.0 新开关配置覆盖
        Assert.False(options.TicketRedeemEndpointEnabled);  // V0.14.0 新开关配置覆盖
        Assert.False(options.DiscoveryEndpointEnabled);     // v0.20.0 P3-4 配置覆盖
        Assert.False(options.JwksEndpointEnabled);          // v0.20.0 P3-4 配置覆盖
        Assert.False(options.OAuthProtocolEndpointsEnabled); // v0.28.0 配置覆盖
        Assert.False(options.UserInfoEndpointEnabled);       // v0.28.0 配置覆盖
        Assert.False(options.IntrospectEndpointEnabled);
        Assert.False(options.RevokeEndpointEnabled);
        Assert.False(options.EndSessionEndpointEnabled);
        Assert.False(options.ClientsAdminEndpointsEnabled);
        Assert.True(options.SmsSendCodeEndpointEnabled);    // 未配置保持默认
        Assert.True(options.TicketExchangeEndpointEnabled); // 未配置保持默认
    }

    [Fact]
    public void ConfigBinding_StandardProtocolSwitches_BindTrue_AndDefaultsFailSafeOff()
    {
        // v0.28.0 §6.2：新开关默认全部 false（fail-safe opt-in），配置 true 可逐项开启
        var defaults = new AuthCenterEndpointOptions();
        Assert.False(defaults.OAuthProtocolEndpointsEnabled);
        Assert.False(defaults.UserInfoEndpointEnabled);
        Assert.False(defaults.IntrospectEndpointEnabled);
        Assert.False(defaults.RevokeEndpointEnabled);
        Assert.False(defaults.EndSessionEndpointEnabled);
        Assert.False(defaults.ClientsAdminEndpointsEnabled);
        Assert.True(defaults.DiscoveryEndpointEnabled);
        Assert.True(defaults.JwksEndpointEnabled);

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TKWF:AuthCenter:Web:OAuthProtocolEndpointsEnabled"] = "true",
            ["TKWF:AuthCenter:Web:UserInfoEndpointEnabled"] = "true",
            ["TKWF:AuthCenter:Web:IntrospectEndpointEnabled"] = "true",
            ["TKWF:AuthCenter:Web:RevokeEndpointEnabled"] = "true",
            ["TKWF:AuthCenter:Web:EndSessionEndpointEnabled"] = "true",
            ["TKWF:AuthCenter:Web:ClientsAdminEndpointsEnabled"] = "true"
        }).Build();
        var options = new AuthCenterEndpointOptions();
        config.GetSection("TKWF:AuthCenter:Web").Bind(options);

        Assert.True(options.OAuthProtocolEndpointsEnabled);
        Assert.True(options.UserInfoEndpointEnabled);
        Assert.True(options.IntrospectEndpointEnabled);
        Assert.True(options.RevokeEndpointEnabled);
        Assert.True(options.EndSessionEndpointEnabled);
        Assert.True(options.ClientsAdminEndpointsEnabled);
    }

    [Fact]
    public void ConfigBinding_NewEndpointOptions_DefaultTrue()
    {
        // V0.8.0 3 新开关默认 true = 暴露面默认开放（领域 EnabledAuthTypes 未启用 Provider 时领域层 fail-closed 拒绝）
        var options = new AuthCenterEndpointOptions();
        Assert.True(options.TokenVerifyEndpointEnabled);
        Assert.True(options.GrantsEndpointEnabled);
        Assert.True(options.SmsVerifyEndpointEnabled);
        Assert.True(options.ExternalLoginEndpointEnabled);   // T5 外部 IdP 登录端点默认开放
        Assert.True(options.TicketLoginEndpointEnabled);     // V0.10.0 票据兑现端点默认开放（暴露面，安全由领域频控承载）
        Assert.True(options.TicketRedeemEndpointEnabled);    // V0.14.0 业务兑票端点默认开放（暴露面，安全由领域频控承载）
        Assert.True(options.DiscoveryEndpointEnabled);       // v0.20.0 P3-4 元数据端点默认开放
        Assert.True(options.JwksEndpointEnabled);            // v0.20.0 P3-4 公钥端点默认开放
        Assert.False(options.AdminAccountsEndpointsEnabled); // V0.21.0 管理端 API 默认关闭（opt-in 暴露）
        Assert.False(options.OAuthProtocolEndpointsEnabled); // v0.28.0 标准协议面 master 默认关（fail-safe opt-in）
        Assert.False(options.UserInfoEndpointEnabled);       // v0.28.0 标准协议面端点默认关
        Assert.False(options.IntrospectEndpointEnabled);
        Assert.False(options.RevokeEndpointEnabled);
        Assert.False(options.EndSessionEndpointEnabled);
        Assert.False(options.ClientsAdminEndpointsEnabled);  // v0.28.0 客户端管理面默认关（opt-in）
    }

    [Fact]
    public void ConfigLayering_WebOptions_DoNotMirrorDomainConfig()
    {
        // 表现层暴露面 Options 不得镜像领域安全行为（EnabledAuthTypes/LoginProtection——防"Web 层关掉频控/口令校验"绕过）
        var webProps = typeof(AuthCenterEndpointOptions).GetProperties();
        Assert.DoesNotContain(webProps, p => p.Name == nameof(AuthCenterOptions.EnabledAuthTypes));
        Assert.DoesNotContain(webProps, p => p.Name == nameof(AuthCenterOptions.LoginProtection));

        // 表现层/领域 Options 均不得再含已移除的 RoutePrefix（组路径由 TKWF:Api 控制——旧键无兼容残留）
        Assert.DoesNotContain(webProps, p => p.Name == "RoutePrefix");
        var domainProps = typeof(AuthCenterOptions).GetProperties();
        Assert.DoesNotContain(domainProps, p => p.Name == "RoutePrefix");
    }

    // ═══════════════════ B3b 新增：errorCode 存活断言（Oracle1 核心） ═══════════════════

    [Fact]
    public async Task ErrorResponse_ProblemDetailsEnvelope_PreservesErrorCode()
    {
        // Oracle1 核心断言：门面抛 DomainException SMS_CODE_MISMATCH → 中间件映射 400 ProblemDetails——
        // errorCode 扩展字段在信封内完整存活（实测：系统字段 PascalCase——Type/Title/Status/Detail/Instance，
        // 扩展字段 camelCase——errorCode/exception）
        AuthCenterEndpointHost.SmsLogin.Throw = new DomainException("SMS_CODE_MISMATCH") { ErrorCode = "SMS_CODE_MISMATCH" };
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();
            var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/sms", new SmsLoginRequest("13800138000", "999999"), cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            var raw = await resp.Content.ReadAsStringAsync(cancellationToken: TestContext.Current.CancellationToken);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            Assert.Equal("https://httpstatuses.io/400", root.GetProperty("Type").GetString());
            Assert.Equal(400, root.GetProperty("Status").GetInt32());
            Assert.Equal("SMS_CODE_MISMATCH", root.GetProperty("errorCode").GetString());
            Assert.True(root.TryGetProperty("Instance", out _));
        }
        finally
        {
            AuthCenterEndpointHost.SmsLogin.Throw = null;
        }
    }

    // ═══════════════════ v0.20.0 Phase 3 P3-2：逐端点切片门控（12 切片） ═══════════════════

    /// <summary>记录 MapGenerated&lt;TFacade&gt; 调用（泛型类型列表 + 注册程序集）的 Fake registry——DeclareEndpoints 门控行为单测。</summary>
    private sealed class FakeEndpointRegistry : IExtensionEndpointRegistry
    {
        public FakeEndpointRegistry(IServiceProvider services) => ServiceProvider = services;

        public IServiceProvider ServiceProvider { get; }
        public List<Type> MappedFacades { get; } = new();
        public List<Assembly> MappedRegistrationAssemblies { get; } = new();

        public void MapGenerated<TFacade>() where TFacade : class
        {
            MappedFacades.Add(typeof(TFacade));
            MappedRegistrationAssemblies.Add(typeof(TFacade).Assembly);
        }

        // v4.10.178 F3-1（ADR161）：显式注册程序集重载（Phase 3 全部切片经此重载——主包注册表）
        public void MapGenerated<TFacade>(Assembly registrationAssembly) where TFacade : class
        {
            MappedFacades.Add(typeof(TFacade));
            MappedRegistrationAssemblies.Add(registrationAssembly);
        }

        public void MapInfrastructure(EndpointKind kind) { }

        public void MapHub<THub>(string path, bool requireAuthorization = true) where THub : class { }
    }

    private static FakeEndpointRegistry MapEndpoints(Dictionary<string, string?>? values = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(values ?? new Dictionary<string, string?>())
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        var registry = new FakeEndpointRegistry(services.BuildServiceProvider());
        new AuthCenterWebExtension<TestUserInfo>().DeclareEndpoints(registry);
        return registry;
    }

    public static IEnumerable<object[]> EndpointSliceFlags()
    {
        yield return ["SmsSendCodeEndpointEnabled", typeof(ISmsSendCodeEndpoint)];
        yield return ["SmsVerifyEndpointEnabled", typeof(ISmsVerifyCodeEndpoint)];
        yield return ["SmsLoginEndpointEnabled", typeof(ISmsLoginEndpoint)];
        yield return ["PasswordLoginEndpointEnabled", typeof(IPasswordLoginEndpoint)];
        yield return ["ExternalLoginEndpointEnabled", typeof(IExternalIdpLoginEndpoint)];
        yield return ["TicketLoginEndpointEnabled", typeof(IExternalTicketLoginEndpoint)];
        yield return ["TicketRedeemEndpointEnabled", typeof(IExternalTicketRedeemEndpoint)];
        yield return ["RefreshEndpointEnabled", typeof(ITokenRefreshEndpoint)];
        yield return ["LogoutEndpointEnabled", typeof(ITokenLogoutEndpoint)];
        yield return ["TokenVerifyEndpointEnabled", typeof(ITokenVerifyEndpoint)];
        yield return ["GrantsEndpointEnabled", typeof(IGrantsEndpoint)];
        yield return ["TicketExchangeEndpointEnabled", typeof(IOAuthTicketExchangeEndpoint)];
        yield return ["AdminAccountsEndpointsEnabled", typeof(IAdminAccountsEndpoint)];
    }

    [Fact]
    public void DeclareEndpoints_AllEnabled_Maps12Slices_WithMainRegistrationAssembly()
    {
        // 默认配置：12 切片默认 true；AdminAccountsEndpointsEnabled 默认 false（opt-in）不映射
        var registry = MapEndpoints();

        Assert.Equal(12, registry.MappedFacades.Count);
        Assert.Equal(12, registry.MappedFacades.Distinct().Count());
        Assert.DoesNotContain(typeof(IAdminAccountsEndpoint), registry.MappedFacades);
        var main = typeof(AuthCenterWebExtension<>).Assembly;
        Assert.All(registry.MappedRegistrationAssemblies, a => Assert.Same(main, a));
        Assert.Contains(typeof(ISmsSendCodeEndpoint), registry.MappedFacades);
        Assert.Contains(typeof(ISmsVerifyCodeEndpoint), registry.MappedFacades);
        Assert.Contains(typeof(ITokenRefreshEndpoint), registry.MappedFacades);
        Assert.Contains(typeof(ITokenLogoutEndpoint), registry.MappedFacades);
        Assert.Contains(typeof(ITokenVerifyEndpoint), registry.MappedFacades);
        Assert.Contains(typeof(IGrantsEndpoint), registry.MappedFacades);
    }

    [Fact]
    public void DeclareEndpoints_AllDisabled_MapsNothing()
    {
        var values = EndpointSliceFlags().ToDictionary(r => $"TKWF:AuthCenter:Web:{r[0]}", r => (string?)"false");
        var registry = MapEndpoints(values);
        Assert.Empty(registry.MappedFacades);
    }

    [Theory]
    [MemberData(nameof(EndpointSliceFlags))]
    public void DeclareEndpoints_EachFlagGatesExactlyItsOwnSlice(string flag, Type sliceType)
    {
        var values = EndpointSliceFlags().ToDictionary(r => $"TKWF:AuthCenter:Web:{r[0]}", r => (string?)"true");
        values[$"TKWF:AuthCenter:Web:{flag}"] = "false";

        var registry = MapEndpoints(values);

        Assert.DoesNotContain(sliceType, registry.MappedFacades);
        Assert.Equal(12, registry.MappedFacades.Count); // 其余 12 切片全部映射（无 OR 合并牵连；含 admin opt-in）
    }

    [Fact]
    public void DeclareEndpoints_AdminAccountsOptIn_TrueMaps13()
    {
        var registry = MapEndpoints(new() { ["TKWF:AuthCenter:Web:AdminAccountsEndpointsEnabled"] = "true" });

        Assert.Contains(typeof(IAdminAccountsEndpoint), registry.MappedFacades);
        Assert.Equal(13, registry.MappedFacades.Count);
    }

    // ═══════════════════ v0.28.0：OAuth 客户端管理端点 opt-in（ClientsAdminEndpointsEnabled） ═══════════════════

    [Fact]
    public void DeclareEndpoints_ClientsAdminOptIn_DefaultOff_NotMapped()
    {
        var registry = MapEndpoints();

        Assert.DoesNotContain(typeof(IOAuthClientsEndpoint), registry.MappedFacades);
        Assert.Equal(12, registry.MappedFacades.Count);   // 12 默认切片（AdminAccounts/ClientsAdmin 均 opt-in false）
    }

    [Fact]
    public void DeclareEndpoints_ClientsAdminOptIn_TrueMapsAdminClientsSlice_WithMainRegistrationAssembly()
    {
        var registry = MapEndpoints(new() { ["TKWF:AuthCenter:Web:ClientsAdminEndpointsEnabled"] = "true" });

        Assert.Contains(typeof(IOAuthClientsEndpoint), registry.MappedFacades);
        Assert.Equal(13, registry.MappedFacades.Count);   // 12 默认 + ClientsAdmin（AdminAccounts 仍默认 false）
        var index = registry.MappedFacades.IndexOf(typeof(IOAuthClientsEndpoint));
        Assert.Same(typeof(AuthCenterWebExtension<>).Assembly, registry.MappedRegistrationAssemblies[index]);
    }

    [Fact]
    public void DeclareEndpoints_SmsSendCodeOnVerifyOff_MapsOnlySendEndpoint()
    {
        var registry = MapEndpoints(new() { ["TKWF:AuthCenter:Web:SmsVerifyEndpointEnabled"] = "false" });

        Assert.Contains(typeof(ISmsSendCodeEndpoint), registry.MappedFacades);
        Assert.DoesNotContain(typeof(ISmsVerifyCodeEndpoint), registry.MappedFacades);
    }

    [Fact]
    public void DeclareEndpoints_TokenRefreshOnLogoutVerifyOff_MapsOnlyRefreshEndpoint()
    {
        var registry = MapEndpoints(new()
        {
            ["TKWF:AuthCenter:Web:LogoutEndpointEnabled"] = "false",
            ["TKWF:AuthCenter:Web:TokenVerifyEndpointEnabled"] = "false"
        });

        Assert.Contains(typeof(ITokenRefreshEndpoint), registry.MappedFacades);
        Assert.DoesNotContain(typeof(ITokenLogoutEndpoint), registry.MappedFacades);
        Assert.DoesNotContain(typeof(ITokenVerifyEndpoint), registry.MappedFacades);
    }

    [Fact]
    public void DeclareEndpoints_TicketRedeemOff_OnlyRedeemNotMapped_LoginStillMapped()
    {
        var registry = MapEndpoints(new() { ["TKWF:AuthCenter:Web:TicketRedeemEndpointEnabled"] = "false" });

        Assert.DoesNotContain(typeof(IExternalTicketRedeemEndpoint), registry.MappedFacades);
        Assert.Contains(typeof(IExternalTicketLoginEndpoint), registry.MappedFacades);
        Assert.Contains(typeof(IOAuthTicketExchangeEndpoint), registry.MappedFacades);
    }

    [Fact]
    public void EndpointSlices_GqlMetadataPreserved_AndGeneratedCatalogCoversAll14()
    {
        // C2：GraphQL 元数据随切片保留——9 默认 true + 5 显式 false（ISmsLogin/ExternalIdpLogin/TicketLogin/AdminAccounts +
        // v0.28.0 IOAuthClientsEndpoint）
        var gqlExpected = new Dictionary<Type, bool>
        {
            [typeof(ISmsSendCodeEndpoint)] = true,
            [typeof(ISmsVerifyCodeEndpoint)] = true,
            [typeof(ISmsLoginEndpoint)] = false,
            [typeof(IPasswordLoginEndpoint)] = true,
            [typeof(IExternalIdpLoginEndpoint)] = false,
            [typeof(IExternalTicketLoginEndpoint)] = false,
            [typeof(IExternalTicketRedeemEndpoint)] = true,
            [typeof(ITokenRefreshEndpoint)] = true,
            [typeof(ITokenLogoutEndpoint)] = true,
            [typeof(ITokenVerifyEndpoint)] = true,
            [typeof(IGrantsEndpoint)] = true,
            [typeof(IOAuthTicketExchangeEndpoint)] = true,
            [typeof(IAdminAccountsEndpoint)] = false,
            [typeof(IOAuthClientsEndpoint)] = false
        };
        Assert.Equal(9, gqlExpected.Values.Count(v => v));
        Assert.Equal(5, gqlExpected.Values.Count(v => !v));
        foreach (var (slice, expected) in gqlExpected)
        {
            if (slice == typeof(IAdminAccountsEndpoint))
            {
                var adminMethods = slice.GetMethods().Where(m => m.DeclaringType == slice).ToArray();
                Assert.Equal(6, adminMethods.Length);
                Assert.All(adminMethods, m =>
                {
                    Assert.False(m.GetCustomAttribute<TKW.Framework.CodeGeneration.ApiExposeAttribute>()!.ExposeGraphQL);
                    Assert.False(m.GetCustomAttribute<TKW.Framework.CodeGeneration.ApiExposeAttribute>()!.ExposeRest == false);
                });
                continue;
            }
            if (slice == typeof(IOAuthClientsEndpoint))
            {
                var clientAdminMethods = slice.GetMethods().Where(m => m.DeclaringType == slice).ToArray();
                Assert.Equal(6, clientAdminMethods.Length);
                Assert.All(clientAdminMethods, m =>
                {
                    var attr = m.GetCustomAttribute<TKW.Framework.CodeGeneration.ApiExposeAttribute>();
                    Assert.NotNull(attr);
                    Assert.False(attr!.ExposeGraphQL);
                });
                continue;
            }
            var method = slice.GetMethods().Single(m => m.DeclaringType == slice);
            Assert.Equal(expected, method.GetCustomAttribute<TKW.Framework.CodeGeneration.ApiExposeAttribute>()!.ExposeGraphQL);
        }

        // SG1b B4 自注册目录精确 14 切片（含 InterfaceNames/RestRegisteredFacades 精确集合，无遗留第 15 门面）
        var catalog = typeof(AuthCenterWebExtension<>).Assembly.GetType("TKW.Framework.SourceGen.GeneratedControllerCatalog");
        Assert.NotNull(catalog);
        var expectedFullNames = gqlExpected.Keys.Select(t => t.FullName!).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        var rawInterfaceNames = ((string?)catalog!.GetField("InterfaceNames")?.GetRawConstantValue() ?? string.Empty)
            .Split('|', StringSplitOptions.RemoveEmptyEntries);
        var interfaceNames = rawInterfaceNames.OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(expectedFullNames, interfaceNames);

        var rest = ((string?)catalog.GetField("RestRegisteredFacades")?.GetRawConstantValue() ?? string.Empty)
            .Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Select(n => n.Replace("global::", string.Empty, StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(expectedFullNames, rest);

        // ADR121 (v4.10.97): ImplementationTypes 须可被消费方 SG1b 解析——接口在 Abstractions、实现在主包的
        // 跨程序集形态同样命中 IsValidExtensionImplementation（public、非抽象、继承 DomainServiceBase）：
        // v0.20.0 12 个适配器曾为 internal → 消费方（DMP-Lite Platform.Domain/Merchant.Domain）各报 12 条
        // TKWF_SG1b_EXTIMPL001（控制器/装饰器/DI 注册不生成）。此断言锁死可见性回归。
        var implNames = ((string?)catalog.GetField("ImplementationTypes")?.GetRawConstantValue() ?? string.Empty)
            .Split('|', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(14, implNames.Length);
        Assert.Equal(rawInterfaceNames.Length, implNames.Length);
        for (var i = 0; i < implNames.Length; i++)
        {
            var implName = implNames[i];
            var implType = typeof(AuthCenterWebExtension<>).Assembly.GetType(implName, throwOnError: false);
            Assert.NotNull(implType);
            Assert.True(implType!.IsPublic, $"{implName} 必须 public（消费方 SG1b IsValidExtensionImplementation 硬要求）");
            Assert.True(implType.IsSealed && !implType.IsAbstract && !implType.IsGenericType,
                $"{implName} 应为非抽象非泛型具体类");
            Assert.True(typeof(TKW.Framework.Domain.DomainServiceBase).IsAssignableFrom(implType),
                $"{implName} 必须继承 DomainServiceBase");
            var matched = gqlExpected.Keys.Where(iface => iface.IsAssignableFrom(implType)).ToArray();
            Assert.Single(matched);
            // 消费方 SG1b 按同一索引把 InterfaceNames[i] 与 ImplementationTypes[i] 配对（ADR121 D1 索引对齐）
            Assert.Equal(rawInterfaceNames[i], matched[0].FullName);
        }
    }

    [Fact]
    public void DiscoveryJwksUri_CustomPrefixPathBase_TrailingSlash_ComputedCorrectly()
    {
        HttpContext Ctx(string path, string? pathBase = null)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Scheme = "https";
            ctx.Request.Host = new HostString("auth.example.test");
            ctx.Request.PathBase = pathBase ?? string.Empty;
            ctx.Request.Path = path;
            return ctx;
        }

        // v4.10.211 / ADR174：宿主根 /auth + 部署 PathBase /gw
        Assert.Equal("https://auth.example.test/auth/jwks",
            AuthCenterWebExtension<TestUserInfo>.BuildDiscoveryJwksUri(Ctx("/auth/.well-known/openid-configuration")));
        Assert.Equal("https://auth.example.test/gw/auth/jwks",
            AuthCenterWebExtension<TestUserInfo>.BuildDiscoveryJwksUri(Ctx("/auth/.well-known/openid-configuration/", "/gw")));
        Assert.Equal("https://auth.example.test/gw/custom/auth/jwks",
            AuthCenterWebExtension<TestUserInfo>.BuildDiscoveryJwksUri(Ctx("/custom/auth/.well-known/openid-configuration/", "/gw")));
        Assert.Equal("https://auth.example.test/v2/auth/jwks",
            AuthCenterWebExtension<TestUserInfo>.BuildDiscoveryJwksUri(Ctx("/v2/auth/.well-known/openid-configuration")));
    }

    private static TKW.Framework.CodeGeneration.ApiExposeAttribute ApiExposeOf<TInterface>(string methodName)
    {
        var method = typeof(TInterface).GetMethod(methodName)!;
        return method.GetCustomAttribute<TKW.Framework.CodeGeneration.ApiExposeAttribute>()!;
    }

    /// <summary>协议路由声明记录（含宿主根作用域标记——v4.10.211 / ADR174 验证 OnHostRoot 根选择）。</summary>
    private sealed record ProtocolRouteRecord(
        string Template, string Method, bool AllowAnonymous, bool RequireAuthorization, bool IsHostRoot, Delegate? Handler);

    private sealed class FakeProtocolEndpointBuilder : IProtocolEndpointBuilder
    {
        private readonly List<ProtocolRouteRecord> _routes;

        public FakeProtocolEndpointBuilder(IServiceProvider services, bool isHostRoot = false, List<ProtocolRouteRecord>? routes = null)
        {
            ServiceProvider = services;
            IsHostRoot = isHostRoot;
            _routes = routes ?? new List<ProtocolRouteRecord>();
        }

        public IServiceProvider ServiceProvider { get; }
        /// <summary>当前作用域根：false = 默认 REST 根，true = <see cref="OnHostRoot"/> 宿主根。</summary>
        public bool IsHostRoot { get; }
        public IReadOnlyList<ProtocolRouteRecord> Routes => _routes;

        /// <summary>与框架一致：返回新作用域 builder、不突变接收者，共享记录列表便于断言根归属。</summary>
        public IProtocolEndpointBuilder OnHostRoot()
            => new FakeProtocolEndpointBuilder(ServiceProvider, isHostRoot: true, _routes);

        public IProtocolRoute Map(string template, string method, bool allowAnonymous = true)
            => new FakeProtocolRoute(this, template, [method], allowAnonymous);

        public IProtocolRoute Map(string template, params string[] methods)
            => new FakeProtocolRoute(this, template, methods, allowAnonymous: true);

        internal void Record(FakeProtocolRoute route)
        {
            // 多动词 Map（v0.28.0 /userinfo GET+POST+OPTIONS）按动词逐条记录，便于开关矩阵逐方法断言。
            foreach (var method in route.Methods)
                _routes.Add(new ProtocolRouteRecord(
                    route.Template, method, route.AllowAnonymous, route.RequireAuth, route.Builder.IsHostRoot, route.Handler));
        }
    }

    private sealed class FakeProtocolRoute : IProtocolRoute
    {
        private readonly FakeProtocolEndpointBuilder _builder;
        public FakeProtocolRoute(FakeProtocolEndpointBuilder builder, string template, IReadOnlyList<string> methods, bool allowAnonymous)
        {
            _builder = builder;
            Template = template;
            Methods = methods;
            AllowAnonymous = allowAnonymous;
        }
        public string Template { get; }
        public IReadOnlyList<string> Methods { get; }
        public string Method => Methods[0];
        public bool AllowAnonymous { get; }
        public bool RequireAuth { get; private set; }
        public Delegate? Handler { get; private set; }
        public FakeProtocolEndpointBuilder Builder => _builder;

        public IProtocolRoute RequireAuthorization() { RequireAuth = true; return this; }
        public IProtocolRoute WithHandler(Delegate handler) { Handler = handler; _builder.Record(this); return this; }
    }

    private static FakeProtocolEndpointBuilder MapProtocolEndpoints(Dictionary<string, string?>? values = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(values ?? new Dictionary<string, string?>())
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        var builder = new FakeProtocolEndpointBuilder(services.BuildServiceProvider());
        new AuthCenterWebExtension<TestUserInfo>().DeclareProtocolEndpoints(builder);
        return builder;
    }

    [Fact]
    public void DeclareProtocolEndpoints_Defaults_MapsDiscoveryAndJwksOnHostRoot()
    {
        var builder = MapProtocolEndpoints();
        Assert.False(builder.IsHostRoot);   // OnHostRoot 不突变接收者
        Assert.Equal(2, builder.Routes.Count);
        Assert.Contains(builder.Routes, r => r.Template == "/.well-known/openid-configuration" && r.Method == "GET"
            && r.AllowAnonymous && r.IsHostRoot && r.Handler is not null);
        Assert.Contains(builder.Routes, r => r.Template == "/jwks" && r.Method == "GET"
            && r.AllowAnonymous && r.IsHostRoot && r.Handler is not null);
        Assert.All(builder.Routes, r => Assert.True(r.IsHostRoot));
    }

    [Fact]
    public void DeclareProtocolEndpoints_DisabledFlags_MapNothing()
    {
        var builder = MapProtocolEndpoints(new()
        {
            ["TKWF:AuthCenter:Web:DiscoveryEndpointEnabled"] = "false",
            ["TKWF:AuthCenter:Web:JwksEndpointEnabled"] = "false"
        });
        Assert.Empty(builder.Routes);

        var onlyJwks = MapProtocolEndpoints(new() { ["TKWF:AuthCenter:Web:DiscoveryEndpointEnabled"] = "false" });
        Assert.Single(onlyJwks.Routes);
        Assert.Equal("/jwks", onlyJwks.Routes[0].Template);
    }

    // ═══════════════════ v0.28.0 标准协议面开关矩阵（master + 逐端点） ═══════════════════

    private static Dictionary<string, string?> StandardProtocolSwitchesOn() => new()
    {
        ["TKWF:AuthCenter:Web:OAuthProtocolEndpointsEnabled"] = "true",
        ["TKWF:AuthCenter:Web:DiscoveryEndpointEnabled"] = "true",
        ["TKWF:AuthCenter:Web:JwksEndpointEnabled"] = "true",
        ["TKWF:AuthCenter:Web:UserInfoEndpointEnabled"] = "true",
        ["TKWF:AuthCenter:Web:IntrospectEndpointEnabled"] = "true",
        ["TKWF:AuthCenter:Web:RevokeEndpointEnabled"] = "true",
        ["TKWF:AuthCenter:Web:EndSessionEndpointEnabled"] = "true"
    };

    [Fact]
    public void DeclareProtocolEndpoints_MasterOff_NewSwitchesOn_StillLegacyOnly()
    {
        // master=false（默认）→ 新开关即使 true 也不生效（不出"半可用"；仅 legacy Discovery/JWKS 两最小端点）
        var builder = MapProtocolEndpoints(new()
        {
            ["TKWF:AuthCenter:Web:UserInfoEndpointEnabled"] = "true",
            ["TKWF:AuthCenter:Web:IntrospectEndpointEnabled"] = "true",
            ["TKWF:AuthCenter:Web:RevokeEndpointEnabled"] = "true",
            ["TKWF:AuthCenter:Web:EndSessionEndpointEnabled"] = "true",
            ["TKWF:AuthCenter:Web:ClientsAdminEndpointsEnabled"] = "true"
        });

        Assert.Equal(2, builder.Routes.Count);
        Assert.Contains(builder.Routes, r => r.Template == "/.well-known/openid-configuration" && r.Method == "GET" && r.IsHostRoot && r.AllowAnonymous);
        Assert.Contains(builder.Routes, r => r.Template == "/jwks" && r.Method == "GET" && r.IsHostRoot && r.AllowAnonymous);
    }

    [Fact]
    public void DeclareProtocolEndpoints_MasterOn_Defaults_OnlyDiscoveryAndJwks()
    {
        // master=true + 新端点开关默认 false → 只映射 Discovery/JWKS（标准模式），不出任何新端点
        var builder = MapProtocolEndpoints(new() { ["TKWF:AuthCenter:Web:OAuthProtocolEndpointsEnabled"] = "true" });

        Assert.Equal(2, builder.Routes.Count);
        Assert.Contains(builder.Routes, r => r.Template == "/.well-known/openid-configuration" && r.Method == "GET");
        Assert.Contains(builder.Routes, r => r.Template == "/jwks" && r.Method == "GET");
        Assert.All(builder.Routes, r => Assert.True(r.IsHostRoot && r.AllowAnonymous && r.Handler is not null));
    }

    [Fact]
    public void DeclareProtocolEndpoints_MasterOn_AllStandardEndpoints_MapsExpectedRoutesOnHostRootAnonymous()
    {
        var builder = MapProtocolEndpoints(StandardProtocolSwitchesOn());

        Assert.False(builder.IsHostRoot);   // OnHostRoot 不突变接收者
        Assert.Equal(9, builder.Routes.Count);
        Assert.Contains(builder.Routes, r => r.Template == "/.well-known/openid-configuration" && r.Method == "GET");
        Assert.Contains(builder.Routes, r => r.Template == "/jwks" && r.Method == "GET");
        Assert.Contains(builder.Routes, r => r.Template == "/userinfo" && r.Method == "GET");
        Assert.Contains(builder.Routes, r => r.Template == "/userinfo" && r.Method == "POST");
        Assert.Contains(builder.Routes, r => r.Template == "/userinfo" && r.Method == "OPTIONS");   // 预检（§5.2）
        Assert.Contains(builder.Routes, r => r.Template == "/introspect" && r.Method == "POST");
        Assert.Contains(builder.Routes, r => r.Template == "/revoke" && r.Method == "POST");
        Assert.Contains(builder.Routes, r => r.Template == "/end_session" && r.Method == "GET");
        Assert.Contains(builder.Routes, r => r.Template == "/end_session" && r.Method == "POST");

        // 公开面/匿名：全部匿名 + 宿主根 + 有 handler
        Assert.All(builder.Routes, r =>
        {
            Assert.True(r.IsHostRoot);
            Assert.True(r.AllowAnonymous);
            Assert.False(r.RequireAuthorization);
            Assert.NotNull(r.Handler);
        });

        // 2b 端点不映射（不伪造 authorize/token/register）
        Assert.DoesNotContain(builder.Routes, r => r.Template is "/authorize" or "/token" or "/register");
    }

    public static IEnumerable<object[]> StandardEndpointFlagMatrix()
    {
        yield return ["DiscoveryEndpointEnabled", "/.well-known/openid-configuration"];
        yield return ["JwksEndpointEnabled", "/jwks"];
        yield return ["UserInfoEndpointEnabled", "/userinfo"];
        yield return ["IntrospectEndpointEnabled", "/introspect"];
        yield return ["RevokeEndpointEnabled", "/revoke"];
        yield return ["EndSessionEndpointEnabled", "/end_session"];
    }

    [Theory]
    [MemberData(nameof(StandardEndpointFlagMatrix))]
    public void DeclareProtocolEndpoints_MasterOn_EachFlagOff_OmitsOnlyThatEndpoint(string flag, string template)
    {
        var values = StandardProtocolSwitchesOn();
        values[$"TKWF:AuthCenter:Web:{flag}"] = "false";

        var builder = MapProtocolEndpoints(values);

        Assert.DoesNotContain(builder.Routes, r => r.Template == template);
        var expectedPresent = new[]
        {
            "/.well-known/openid-configuration", "/jwks", "/userinfo", "/introspect", "/revoke", "/end_session"
        }.Where(t => t != template);
        var presentTemplates = builder.Routes.Select(r => r.Template).Distinct().ToArray();
        Assert.All(expectedPresent, t => Assert.Contains(t, presentTemplates));
    }

    [Fact]
    public async Task DiscoveryEndpoint_ReturnsIssuerAndJwksUri()
    {
        var client = AuthCenterEndpointHost.Server.CreateClient();
        // v4.10.211 / ADR174：宿主根 + 模块前缀 /auth（匿名）
        var resp = await client.GetAsync("/auth/.well-known/openid-configuration", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("application/json", resp.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("auth-test", doc.RootElement.GetProperty("issuer").GetString());
        var jwksUri = doc.RootElement.GetProperty("jwks_uri").GetString();
        Assert.NotNull(jwksUri);
        Assert.EndsWith("/auth/jwks", jwksUri);
        Assert.StartsWith("http://", jwksUri);
    }

    [Fact]
    public async Task ProtocolEndpoints_NotMappedOnRestRoot()
    {
        var client = AuthCenterEndpointHost.Server.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/api/auth/.well-known/openid-configuration", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/api/auth/jwks", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task JwksEndpoint_ReturnsPublicKeyMetadata_NoPrivateMaterial()
    {
        var client = AuthCenterEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync("/auth/jwks", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var keys = doc.RootElement.GetProperty("keys");
        Assert.Equal(JsonValueKind.Array, keys.ValueKind);
        Assert.Equal(1, keys.GetArrayLength());
        var key = keys[0];
        Assert.Equal("RSA", key.GetProperty("kty").GetString());
        Assert.Equal("sig", key.GetProperty("use").GetString());
        Assert.Equal("RS256", key.GetProperty("alg").GetString());
        Assert.Equal("test-key-1", key.GetProperty("kid").GetString());
        Assert.False(string.IsNullOrWhiteSpace(key.GetProperty("n").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(key.GetProperty("e").GetString()));
        // 绝不导出私有参数
        Assert.False(key.TryGetProperty("d", out _));
        Assert.False(key.TryGetProperty("p", out _));
        Assert.False(key.TryGetProperty("q", out _));
    }
    // ═══════════════════ V0.3.0 契约包门面提取：POST /login/password 端点冒烟（门面留主包） ═══════════════════

    [Fact]
    public async Task PasswordLogin_Success_ReturnsTokenResponse()
    {
        var client = AuthCenterEndpointHost.Server.CreateClient();
        var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/password",
            new PasswordLoginRequest("u-p", "client-hash", "salt"),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Equal("at-p", body!.AccessToken);
        Assert.True(AuthCenterEndpointHost.PasswordLogin.Invoked);
        Assert.Equal("u-p", AuthCenterEndpointHost.PasswordLogin.LastIdentifier);
    }

    [Fact]
    public async Task PasswordLogin_BusinessFailure_ProblemDetails_CarriesErrorCode()
    {
        AuthCenterEndpointHost.PasswordLogin.Throw = new DomainException("PASSWORD_MISMATCH") { ErrorCode = "PASSWORD_MISMATCH" };
        try
        {
            var client = AuthCenterEndpointHost.Server.CreateClient();
            var resp = await client.PostAsJsonAsync($"{DefaultPrefix}/login/password",
                new PasswordLoginRequest("u-p", "bad-hash", "salt"),
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            Assert.Equal("PASSWORD_MISMATCH", await ReadErrorCodeAsync(resp.Content));
        }
        finally { AuthCenterEndpointHost.PasswordLogin.Throw = null; }
    }
}
