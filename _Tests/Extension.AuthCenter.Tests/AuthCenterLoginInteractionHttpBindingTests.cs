using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// 登录交互步骤 API Web 绑定薄层单测（v0.26.0 WP-C §5.1/§7.1）：<see cref="AuthCenterLoginInteractionHttpBinding"/>——
/// 同源 <c>Origin</c> 强制（缺失/跨源 403）、<c>application/json</c> 媒体类型与 16KB 有界体、JSON 解析、
/// 路由句柄/cookie/IP/UserAgent 提取、统一响应出口（成功 JSON / RFC 9457 ProblemDetails
/// <c>application/problem+json</c> + <c>errorCode</c>）、多条 <c>Set-Cookie</c>、无 CORS 头、异常收敛 500。
/// <para>步骤领域面用 Fake <see cref="ILoginInteractionStepService"/>（薄层零业务编排：断言只做 HTTP 提取/写出）。</para>
/// </summary>
public class AuthCenterLoginInteractionHttpBindingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Issuer = "https://auth.example.com/auth";
    private const string Handle = "handle-1";
    private const string VerifyPath = "/auth/login-interaction/handle-1/verify";
    private const string ChallengePath = "/auth/login-interaction/handle-1/challenge";
    private const string CompletePath = "/auth/login-interaction/handle-1/complete";
    private const string MetadataPath = "/auth/login-interaction/handle-1";

    // ── 路由模板常量 ──

    [Fact]
    public void RouteTemplates_AreHostRootLoginInteractionPaths()
    {
        Assert.Equal("/login-interaction/{authRequest}", AuthCenterLoginInteractionHttpBinding.RouteTemplate);
        Assert.Equal("/login-interaction/{authRequest}/challenge", AuthCenterLoginInteractionHttpBinding.ChallengeRouteTemplate);
        Assert.Equal("/login-interaction/{authRequest}/verify", AuthCenterLoginInteractionHttpBinding.VerifyRouteTemplate);
        Assert.Equal("/login-interaction/{authRequest}/complete", AuthCenterLoginInteractionHttpBinding.CompleteRouteTemplate);
        Assert.Equal("authRequest", AuthCenterLoginInteractionHttpBinding.AuthRequestRouteKey);
    }

    // ── Origin 同源 ──

    [Fact]
    public async Task Verify_WithoutOrigin_Returns403ProblemDetails_WithoutCallingDomain()
    {
        var h = new BindingHarness();
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        BindingHarness.SetJson(ctx, "{\"method\":\"password\"}");

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        var (status, body, headers, contentType) = await BindingHarness.ReadAsync(ctx);
        Assert.Equal(403, status);
        Assert.Equal(AuthCenterLoginInteractionHttpBinding.ProblemJsonContentType, contentType);
        Assert.Equal("no-store", headers["Cache-Control"].ToString());
        Assert.Equal("no-cache", headers["Pragma"].ToString());
        Assert.Equal(0, h.Service.Calls);
        using var doc = JsonDocument.Parse(body);
        AssertProblem(doc.RootElement, 403, LoginInteractionErrorCodes.InvalidRequest, VerifyPath);
        Assert.False(headers.ContainsKey("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("https://evil.example.com")]
    [InlineData("http://auth.example.com")]
    [InlineData("https://auth.example.com:8443")]
    [InlineData("https://auth.example.com/extra")]
    [InlineData("not-an-origin")]
    public async Task Verify_CrossOriginOrMalformedOrigin_Returns403(string origin)
    {
        var h = new BindingHarness();
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        ctx.Request.Headers.Origin = origin;
        BindingHarness.SetJson(ctx, "{\"method\":\"password\"}");

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        var (status, _, _, contentType) = await BindingHarness.ReadAsync(ctx);
        Assert.Equal(403, status);
        Assert.Equal(AuthCenterLoginInteractionHttpBinding.ProblemJsonContentType, contentType);
        Assert.Equal(0, h.Service.Calls);
    }

    [Fact]
    public async Task Verify_SameOrigin_IsAccepted()
    {
        var h = new BindingHarness();
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, "{\"method\":\"password\"}");

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        var (status, _, headers, contentType) = await BindingHarness.ReadAsync(ctx);
        Assert.Equal(200, status);
        Assert.Equal(1, h.Service.Calls);
        Assert.Equal(AuthCenterLoginInteractionHttpBinding.JsonContentType, contentType);
        Assert.Equal("no-store", headers["Cache-Control"].ToString());
        Assert.False(headers.ContainsKey("Access-Control-Allow-Origin"));
    }

    // ── Content-Type / 体上限 / JSON 解析 ──

    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData(null)]
    public async Task Verify_NonJsonContentType_Returns400(string? contentType)
    {
        var h = new BindingHarness();
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, "{\"method\":\"password\"}", contentType);

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        var (status, body, _, contentTypeResponse) = await BindingHarness.ReadAsync(ctx);
        Assert.Equal(400, status);
        Assert.Equal(AuthCenterLoginInteractionHttpBinding.ProblemJsonContentType, contentTypeResponse);
        using var doc = JsonDocument.Parse(body);
        AssertProblem(doc.RootElement, 400, LoginInteractionErrorCodes.InvalidRequest, VerifyPath);
        Assert.Equal(0, h.Service.Calls);
    }

    [Fact]
    public async Task Verify_JsonContentTypeWithCharsetParameter_IsAccepted()
    {
        var h = new BindingHarness();
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, "{\"method\":\"password\"}", "application/json; charset=utf-8");

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        Assert.Equal(200, (await BindingHarness.ReadAsync(ctx)).Status);
        Assert.Equal(1, h.Service.Calls);
    }

    [Fact]
    public async Task Verify_BodyOver16K_Returns413()
    {
        var h = new BindingHarness();
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, new string('a', AuthCenterLoginInteractionHttpBinding.MaxJsonBodyBytes + 1));

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        var (status, body, _, contentType) = await BindingHarness.ReadAsync(ctx);
        Assert.Equal(413, status);
        Assert.Equal(AuthCenterLoginInteractionHttpBinding.ProblemJsonContentType, contentType);
        using var doc = JsonDocument.Parse(body);
        AssertProblem(doc.RootElement, 413, LoginInteractionErrorCodes.InvalidRequest, VerifyPath);
        Assert.Equal(0, h.Service.Calls);
    }

    [Fact]
    public async Task Verify_BodyOver16K_WithoutContentLength_StillReturns413()
    {
        var h = new BindingHarness();
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        var bytes = Encoding.UTF8.GetBytes(new string('a', AuthCenterLoginInteractionHttpBinding.MaxJsonBodyBytes + 10));
        ctx.Request.ContentType = "application/json";
        ctx.Request.Body = new MemoryStream(bytes);
        ctx.Request.ContentLength = null;

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        Assert.Equal(413, (await BindingHarness.ReadAsync(ctx)).Status);
        Assert.Equal(0, h.Service.Calls);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"text\"")]
    [InlineData("{\"parameters\":[1,2]}")]
    public async Task Verify_MalformedOrNonObjectJson_Returns400(string json)
    {
        var h = new BindingHarness();
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, json);

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        var (status, _, _, contentType) = await BindingHarness.ReadAsync(ctx);
        Assert.Equal(400, status);
        Assert.Equal(AuthCenterLoginInteractionHttpBinding.ProblemJsonContentType, contentType);
        Assert.Equal(0, h.Service.Calls);
    }

    [Fact]
    public async Task Verify_EmptyBody_Returns400()
    {
        var h = new BindingHarness();
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, "");

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        Assert.Equal(400, (await BindingHarness.ReadAsync(ctx)).Status);
        Assert.Equal(0, h.Service.Calls);
    }

    // ── 请求提取（路由句柄 / cookie / IP / UserAgent / DTO） ──

    [Fact]
    public async Task Verify_PassesRouteHandleCookieIpUserAgentAndParsedBody()
    {
        var h = new BindingHarness();
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        ctx.Request.Headers.Cookie = "__Secure-ac-lr=cookie-value-1; other=1";
        ctx.Request.Headers.UserAgent = "ua/test-1";
        ctx.Connection.RemoteIpAddress = IPAddress.Parse("1.2.3.4");
        BindingHarness.SetJson(ctx,
            "{\"method\":\"password\",\"identifier\":\"alice@example.com\",\"credential\":\"pw\",\"challengeId\":\"ch-1\",\"secondFactorProof\":null,\"parameters\":{\"k\":\"v\",\"n\":1}}");

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        var input = h.Service.LastVerify!;
        Assert.Equal(Handle, h.Service.LastAuthRequest);
        Assert.Equal("cookie-value-1", h.Service.LastCookie);
        Assert.Equal("1.2.3.4", h.Service.LastRemoteIp);
        Assert.Equal("ua/test-1", h.Service.LastUserAgent);
        Assert.Equal("password", input.Method);
        Assert.Equal("alice@example.com", input.Identifier);
        Assert.Equal("pw", input.Credential);
        Assert.Equal("ch-1", input.ChallengeId);
        Assert.Null(input.SecondFactorProof);
        Assert.Equal("v", input.Parameters!["k"]);
        Assert.Equal("1", input.Parameters["n"]);
    }

    [Fact]
    public async Task Challenge_PassesParsedBody()
    {
        var h = new BindingHarness();
        var ctx = h.NewContext("POST", ChallengePath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx,
            "{\"method\":\"sms\",\"identifier\":\"13800000000\",\"captchaToken\":\"cap-1\",\"parameters\":{\"channel\":\"sms\"}}");

        await AuthCenterLoginInteractionHttpBinding.HandleChallengeAsync(ctx);

        var input = h.Service.LastChallenge!;
        Assert.Equal("sms", input.Method);
        Assert.Equal("13800000000", input.Identifier);
        Assert.Equal("cap-1", input.CaptchaToken);
        Assert.Equal("sms", input.Parameters!["channel"]);
        Assert.Equal(Handle, h.Service.LastAuthRequest);
    }

    // ── 响应写出 ──

    [Fact]
    public async Task Verify_MultipleSetCookies_AreWrittenAsSeparateHeaders()
    {
        var h = new BindingHarness();
        h.Service.Result = new LoginInteractionEndpointResult(
            200,
            Body: "{\"success\":true}",
            ContentType: AuthCenterLoginInteractionHttpBinding.JsonContentType,
            SetCookieHeaders:
            [
                "__Secure-ac-lr=rotated; Path=/auth/login-interaction; HttpOnly; Secure; SameSite=Lax; Max-Age=290",
                "__Secure-ac-sess=sso-value; Path=/auth/; HttpOnly; Secure; SameSite=Lax",
            ]);
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, "{\"method\":\"password\"}");

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        var (status, _, headers, contentType) = await BindingHarness.ReadAsync(ctx);
        Assert.Equal(200, status);
        Assert.Equal(AuthCenterLoginInteractionHttpBinding.JsonContentType, contentType);
        var setCookies = headers["Set-Cookie"].ToArray();
        Assert.Equal(2, setCookies.Length);
        Assert.Contains(setCookies, c => c.StartsWith("__Secure-ac-lr=rotated;", StringComparison.Ordinal));
        Assert.Contains(setCookies, c => c.StartsWith("__Secure-ac-sess=sso-value;", StringComparison.Ordinal));
        Assert.Equal("no-store", headers["Cache-Control"].ToString());
        Assert.Equal("no-cache", headers["Pragma"].ToString());
    }

    [Fact]
    public async Task Complete_Success302_WritesLocationAndClearCookie_WithoutBody()
    {
        var h = new BindingHarness();
        h.Service.Result = new LoginInteractionEndpointResult(
            302,
            Location: "https://client.example.com/cb?code=abc&state=s1",
            SetCookieHeaders: ["__Secure-ac-lr=; Max-Age=0; Path=/auth/login-interaction; HttpOnly; Secure; SameSite=Lax"]);
        var ctx = h.NewContext("POST", CompletePath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, "");

        await AuthCenterLoginInteractionHttpBinding.HandleCompleteAsync(ctx);

        var (status, body, headers, _) = await BindingHarness.ReadAsync(ctx);
        Assert.Equal(302, status);
        Assert.Equal("", body);
        Assert.Equal("https://client.example.com/cb?code=abc&state=s1", headers["Location"].ToString());
        Assert.Equal("__Secure-ac-lr=; Max-Age=0; Path=/auth/login-interaction; HttpOnly; Secure; SameSite=Lax", headers["Set-Cookie"].ToString());
        Assert.Equal("no-store", headers["Cache-Control"].ToString());
        Assert.Equal(1, h.Service.Calls);
    }

    [Fact]
    public async Task Complete_WithJsonObjectBody_IsAccepted()
    {
        var h = new BindingHarness();
        var ctx = h.NewContext("POST", CompletePath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, "{}");

        await AuthCenterLoginInteractionHttpBinding.HandleCompleteAsync(ctx);

        Assert.Equal(200, (await BindingHarness.ReadAsync(ctx)).Status);
        Assert.Equal(1, h.Service.Calls);
    }

    [Fact]
    public async Task Complete_WithNonObjectBody_Returns400()
    {
        var h = new BindingHarness();
        var ctx = h.NewContext("POST", CompletePath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, "[]");

        await AuthCenterLoginInteractionHttpBinding.HandleCompleteAsync(ctx);

        Assert.Equal(400, (await BindingHarness.ReadAsync(ctx)).Status);
        Assert.Equal(0, h.Service.Calls);
    }

    [Fact]
    public async Task GetMetadata_NoOriginRequired_WritesJson_WithNoStoreAndNoCorsHeaders()
    {
        var h = new BindingHarness();
        h.Service.Result = new LoginInteractionEndpointResult(
            200, Body: "{\"stepUpRequired\":false,\"methods\":[]}", ContentType: AuthCenterLoginInteractionHttpBinding.JsonContentType);
        var ctx = h.NewContext("GET", MetadataPath, Handle);
        ctx.Request.Headers.Cookie = "__Secure-ac-lr=cookie-value-2";

        await AuthCenterLoginInteractionHttpBinding.HandleGetMetadataAsync(ctx);

        var (status, body, headers, contentType) = await BindingHarness.ReadAsync(ctx);
        Assert.Equal(200, status);
        Assert.Equal("{\"stepUpRequired\":false,\"methods\":[]}", body);
        Assert.Equal(AuthCenterLoginInteractionHttpBinding.JsonContentType, contentType);
        Assert.Equal("no-store", headers["Cache-Control"].ToString());
        Assert.Equal("no-cache", headers["Pragma"].ToString());
        Assert.False(headers.ContainsKey("Access-Control-Allow-Origin"));
        Assert.Equal("cookie-value-2", h.Service.LastCookie);
        Assert.Equal(1, h.Service.Calls);
    }

    [Fact]
    public async Task ProblemResult_IsWrittenAsRfc9457ProblemDetails_WithErrorCodeAndInstance()
    {
        var h = new BindingHarness();
        h.Service.Result = new LoginInteractionEndpointResult(401, ErrorCode: LoginInteractionErrorCodes.InvalidCredentials);
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, "{\"method\":\"password\"}");

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        var (status, body, headers, contentType) = await BindingHarness.ReadAsync(ctx);
        Assert.Equal(401, status);
        Assert.Equal("application/problem+json; charset=utf-8", contentType);
        Assert.Equal("no-store", headers["Cache-Control"].ToString());
        using var doc = JsonDocument.Parse(body);
        AssertProblem(doc.RootElement, 401, LoginInteractionErrorCodes.InvalidCredentials, VerifyPath);
        // 不泄露内部细节（固定文案）
        Assert.DoesNotContain("stack", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RateLimitedResult_WritesRetryAfterHeader()
    {
        var h = new BindingHarness();
        h.Service.Result = new LoginInteractionEndpointResult(
            429, ErrorCode: LoginInteractionErrorCodes.RateLimited, RetryAfterSeconds: 12);
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, "{\"method\":\"password\"}");

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        var (status, _, headers, contentType) = await BindingHarness.ReadAsync(ctx);
        Assert.Equal(429, status);
        Assert.Equal("12", headers["Retry-After"].ToString());
        Assert.Equal(AuthCenterLoginInteractionHttpBinding.ProblemJsonContentType, contentType);
    }

    [Fact]
    public async Task UnauthorizedClientErrorCode_IsPreservedVerbatimInProblemDetails()
    {
        var h = new BindingHarness();
        h.Service.Result = new LoginInteractionEndpointResult(400, ErrorCode: LoginInteractionErrorCodes.UnauthorizedClient);
        var ctx = h.NewContext("POST", CompletePath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, "");

        await AuthCenterLoginInteractionHttpBinding.HandleCompleteAsync(ctx);

        var (status, body, _, _) = await BindingHarness.ReadAsync(ctx);
        Assert.Equal(400, status);
        using var doc = JsonDocument.Parse(body);
        AssertProblem(doc.RootElement, 400, "unauthorized_client", CompletePath);
    }

    [Fact]
    public async Task UnexpectedException_Returns500ProblemDetails_WithoutInternalMessage()
    {
        var h = new BindingHarness();
        h.Service.Throw = new InvalidOperationException("internal-secret-detail");
        var ctx = h.NewContext("POST", VerifyPath, Handle);
        ctx.Request.Headers.Origin = "https://auth.example.com";
        BindingHarness.SetJson(ctx, "{\"method\":\"password\"}");

        await AuthCenterLoginInteractionHttpBinding.HandleVerifyAsync(ctx);

        var (status, body, _, contentType) = await BindingHarness.ReadAsync(ctx);
        Assert.Equal(500, status);
        Assert.Equal("application/problem+json; charset=utf-8", contentType);
        Assert.DoesNotContain("internal-secret-detail", body, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(body);
        AssertProblem(doc.RootElement, 500, LoginInteractionErrorCodes.ServerError, VerifyPath);
    }

    // ── helpers ──

    private static void AssertProblem(JsonElement root, int expectedStatus, string expectedErrorCode, string expectedInstance)
    {
        Assert.Equal("about:blank", root.GetProperty("type").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("title").GetString()));
        Assert.Equal(expectedStatus, root.GetProperty("status").GetInt32());
        Assert.Equal(expectedErrorCode, root.GetProperty("errorCode").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("detail").GetString()));
        Assert.Equal(expectedInstance, root.GetProperty("instance").GetString());
    }

    private sealed class BindingHarness
    {
        private readonly ServiceProvider _provider;

        public BindingHarness()
        {
            var services = new ServiceCollection();
            services.AddSingleton<IOptions<AuthCenterOptions>>(Options.Create(new AuthCenterOptions { Issuer = Issuer }));
            services.AddSingleton<ILoginInteractionStepService>(Service);
            services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
            _provider = services.BuildServiceProvider();
            Stub = new StubDomainUser { ServiceProvider = _provider };
        }

        public FakeStepService Service { get; } = new();
        public StubDomainUser Stub { get; }

        public DefaultHttpContext NewContext(string method, string path, string? authRequest = null)
        {
            var ctx = new DefaultHttpContext { RequestServices = _provider };
            ctx.Request.Method = method;
            ctx.Request.Scheme = "https";
            ctx.Request.Host = new HostString("auth.example.com");
            ctx.Request.Path = path;
            if (authRequest is not null)
                ctx.Request.RouteValues[AuthCenterLoginInteractionHttpBinding.AuthRequestRouteKey] = authRequest;
            ctx.Response.Body = new MemoryStream();
            ctx.Items["DomainUser"] = Stub;
            return ctx;
        }

        public static void SetJson(DefaultHttpContext ctx, string json, string? contentType = "application/json")
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            ctx.Request.ContentType = contentType;
            ctx.Request.Body = new MemoryStream(bytes);
            ctx.Request.ContentLength = bytes.Length;
        }

        public static async Task<(int Status, string Body, IHeaderDictionary Headers, string? ContentType)> ReadAsync(DefaultHttpContext ctx)
        {
            ctx.Response.Body.Position = 0;
            using var reader = new StreamReader(ctx.Response.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            var body = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
            return (ctx.Response.StatusCode, body, ctx.Response.Headers, ctx.Response.ContentType);
        }
    }

    private sealed class FakeStepService : ILoginInteractionStepService
    {
        public LoginInteractionEndpointResult Result { get; set; } =
            new(200, "{\"ok\":true}", AuthCenterLoginInteractionHttpBinding.JsonContentType);

        public Exception? Throw { get; set; }
        public int Calls { get; private set; }
        public string? LastAuthRequest { get; private set; }
        public string? LastCookie { get; private set; }
        public string? LastRemoteIp { get; private set; }
        public string? LastUserAgent { get; private set; }
        public LoginInteractionChallengeInput? LastChallenge { get; private set; }
        public LoginInteractionVerifyInput? LastVerify { get; private set; }

        public Task<LoginInteractionEndpointResult> GetMetadataAsync(
            string? authRequest, string? bindingCookie, string? remoteIp, string? userAgent, CancellationToken ct = default)
            => Record(authRequest, bindingCookie, remoteIp, userAgent);

        public Task<LoginInteractionEndpointResult> ChallengeAsync(
            string? authRequest, string? bindingCookie, LoginInteractionChallengeInput input,
            string? remoteIp, string? userAgent, CancellationToken ct = default)
        {
            LastChallenge = input;
            return Record(authRequest, bindingCookie, remoteIp, userAgent);
        }

        public Task<LoginInteractionEndpointResult> VerifyAsync(
            string? authRequest, string? bindingCookie, LoginInteractionVerifyInput input,
            string? remoteIp, string? userAgent, CancellationToken ct = default)
        {
            LastVerify = input;
            return Record(authRequest, bindingCookie, remoteIp, userAgent);
        }

        public Task<LoginInteractionEndpointResult> CompleteAsync(
            string? authRequest, string? bindingCookie, string? remoteIp, string? userAgent, CancellationToken ct = default)
            => Record(authRequest, bindingCookie, remoteIp, userAgent);

        private Task<LoginInteractionEndpointResult> Record(
            string? authRequest, string? bindingCookie, string? remoteIp, string? userAgent)
        {
            Calls++;
            LastAuthRequest = authRequest;
            LastCookie = bindingCookie;
            LastRemoteIp = remoteIp;
            LastUserAgent = userAgent;
            if (Throw is not null)
                throw Throw;
            return Task.FromResult(Result);
        }
    }
}
