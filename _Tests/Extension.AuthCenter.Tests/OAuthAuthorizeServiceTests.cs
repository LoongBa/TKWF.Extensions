using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Utility.OAuthClient;
using TKW.Framework.Utility.OAuthServer;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.29.0 2b §5.2-A：<c>/authorize</c> 领域编排（<see cref="AuthCenterOAuthAuthorizeService"/>）+
/// <see cref="IAuthorizationCodeIssuer"/> 实现单测。SQLite 内存库 + 真实存储适配器（授权码/会话/客户端注册表）+
/// 真实框架 <c>AuthorizationRequestValidator</c>/<c>AuthorizationCodeHandler</c>；登录交互协调端口用假实现。
/// </summary>
public class OAuthAuthorizeServiceTests
{
    private const string Issuer = "https://auth.example.com/auth";
    private const string RedirectUri = "https://client.example.com/cb";
    private const string ClientId = "c1";
    private const string Verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
    private const string Challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";
    private const string LoginUiRedirectUrl = "https://login.example.com/ui?auth_request=handle-1";
    private const string BindingCookieHeader = "__Secure-ac-lr=secret-binding; Path=/auth/login-interaction; HttpOnly; Secure; SameSite=Lax; Max-Age=600";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ── 1. SSO 合格 → 直发码 + 绑定落库 + 审计 + Touch ──

    [Fact]
    public async Task SsoQualified_IssuesCode302_BindsAllFields_Audits_AndTouchesSession()
    {
        var f = await CreateFixtureAsync();
        var authTime = f.Time.Now.AddMinutes(-5);
        await f.SaveSessionAsync("sid-1", "u-1", authTime, ["pwd"], "urn:tk:acr:password");

        var cookie = OAuthSessionCookie.CreateValue(f.Protector, "sid-1");
        Assert.False(cookie.Contains("sid-1", StringComparison.Ordinal), "cookie 值不得含明文 sid");

        f.Time.Now = f.Time.Now.AddMinutes(2);
        var request = BaseRequest() with { SsoCookieValue = cookie };
        var result = await f.Service.AuthorizeAsync(request, "9.9.9.9", Ct);

        Assert.Equal(302, result.StatusCode);
        Assert.Null(result.Body);
        var location = result.Headers!["Location"];
        Assert.StartsWith(RedirectUri + "?", location, StringComparison.Ordinal);
        Assert.Equal("st-1", QueryParam(location, "state"));
        Assert.Equal(Issuer, QueryParam(location, "iss"));
        var code = QueryParam(location, "code");

        var row = await f.User.Use<OAuthAuthorizationCodeEntityDataService>().GetByCodeHashAsync(HashToken(code), Ct);
        Assert.NotNull(row);
        Assert.Equal(ClientId, row!.ClientId);
        Assert.Equal("u-1", row.Subject);
        Assert.Equal(RedirectUri, row.RedirectUri);
        Assert.Equal("openid profile", row.Scope);
        Assert.Equal("n-1", row.Nonce);
        Assert.Equal(Challenge, row.CodeChallenge);
        Assert.Equal("S256", row.CodeChallengeMethod);
        Assert.Equal("sid-1", row.SessionId);
        Assert.Equal(authTime.UtcDateTime, row.AuthTime);
        Assert.Contains("pwd", row.Amr);
        Assert.Equal("urn:tk:acr:password", row.Acr);

        var audit = Assert.Single(f.Sink.Entries, e => e.EventType == SecurityLogEventTypes.AuthorizationCodeIssued);
        Assert.Equal("u-1", audit.UserName);
        Assert.Equal(SecurityLogEventTypes.ResultSuccess, audit.Result);
        Assert.Contains("client_id=c1", audit.Detail!, StringComparison.Ordinal);
        Assert.Contains("sid=sid-1", audit.Detail!, StringComparison.Ordinal);
        Assert.Contains("via=sso", audit.Detail!, StringComparison.Ordinal);
        Assert.DoesNotContain(code, audit.Detail!, StringComparison.Ordinal);

        // TouchAsync：会话 LastSeenUtc 顺延到本次 now
        var sessionRow = await f.User.Use<OAuthSessionEntityDataService>().GetBySessionIdAsync("sid-1", Ct);
        Assert.NotNull(sessionRow);
        Assert.Equal(f.Time.Now.UtcDateTime, sessionRow!.LastSeenUtc);
    }

    // ── 2. 无会话 → 调 ILoginInteractionCoordinator.BeginAsync ──

    [Fact]
    public async Task NoSession_DelegatesToLoginInteraction_WithFullFields()
    {
        var f = await CreateFixtureAsync();
        var request = BaseRequest() with
        {
            Prompt = "login",
            MaxAge = "300",
            LoginHint = "alice@example.com",
            AcrValues = "urn:tk:acr:mfa",
        };

        var result = await f.Service.AuthorizeAsync(request, "9.9.9.9", Ct);

        Assert.Equal(302, result.StatusCode);
        Assert.Equal(LoginUiRedirectUrl, result.Headers!["Location"]);
        Assert.Equal(BindingCookieHeader, result.Headers!["Set-Cookie"]);
        Assert.Equal(1, f.Coordinator.BeginCalls);
        var begin = f.Coordinator.LastBeginRequest!;
        Assert.Equal(ClientId, begin.ClientId);
        Assert.Equal(RedirectUri, begin.RedirectUri);
        Assert.Equal("openid profile", begin.Scope);
        Assert.Equal("st-1", begin.State);
        Assert.Equal("n-1", begin.Nonce);
        Assert.Equal(Challenge, begin.CodeChallenge);
        Assert.Equal("S256", begin.CodeChallengeMethod);
        Assert.Equal("login", begin.Prompt);
        Assert.Equal(300, begin.MaxAge);
        Assert.Equal("alice@example.com", begin.LoginHint);
        Assert.Equal("urn:tk:acr:mfa", begin.AcrValues);
        Assert.Empty(await ListCodesAsync(f.User));
    }

    [Fact]
    public async Task BeginAsync_LoginRequiredGuard_Returns302LoginRequired()
    {
        var f = await CreateFixtureAsync();
        f.Coordinator.ThrowLoginRequired = true;

        var result = await f.Service.AuthorizeAsync(BaseRequest(), "9.9.9.9", Ct);

        Assert.Equal(302, result.StatusCode);
        var location = result.Headers!["Location"];
        Assert.Equal(OidcAuthorizeErrorCodes.LoginRequired, QueryParam(location, "error"));
        Assert.Equal("st-1", QueryParam(location, "state"));
        Assert.Equal(Issuer, QueryParam(location, "iss"));
        Assert.Null(TryQueryParam(location, "code"));
        Assert.Empty(await ListCodesAsync(f.User));
    }

    // ── 4. 不可回跳错误 → 400 最小 HTML（零入参回显） ──

    [Fact]
    public async Task UnredirectableErrors_Return400MinimalHtml_WithNoEcho()
    {
        var f = await CreateFixtureAsync();
        var cases = new[]
        {
            BaseRequest() with { ClientId = "evil-client" },
            BaseRequest() with { RedirectUri = null },
            BaseRequest() with { RedirectUri = "https://evil.example.com/steal" },
            BaseRequest() with { RedirectUri = "https://client.example.com/cb#frag" },
        };

        foreach (var request in cases)
        {
            var result = await f.Service.AuthorizeAsync(request, "9.9.9.9", Ct);
            Assert.Equal(400, result.StatusCode);
            Assert.Equal(OAuthAuthorizeErrorPage.HtmlContentType, result.ContentType);
            Assert.NotNull(result.Body);
            Assert.StartsWith("<!DOCTYPE html>", result.Body!, StringComparison.Ordinal);
            Assert.NotNull(result.Headers);
            Assert.Equal("default-src 'none'", result.Headers!["Content-Security-Policy"]);
            Assert.Equal("nosniff", result.Headers!["X-Content-Type-Options"]);
            Assert.False(result.Headers!.ContainsKey("Location"));
            Assert.DoesNotContain("evil-client", result.Body!, StringComparison.Ordinal);
            Assert.DoesNotContain("evil.example.com", result.Body!, StringComparison.Ordinal);
            Assert.DoesNotContain("client.example.com", result.Body!, StringComparison.Ordinal);
            Assert.Equal(0, f.Coordinator.BeginCalls);
        }
    }

    // ── 5/6. 可回跳框架校验错误 → 302（带 state + iss、无 code） ──

    [Fact]
    public async Task FrameworkValidationErrors_RedirectWithError_State_Iss()
    {
        var f = await CreateFixtureAsync();
        await f.SeedPublicClientAsync("pub");
        var cases = new (OAuthAuthorizeHttpRequest Request, string ExpectedError)[]
        {
            (BaseRequest() with { ResponseType = "token" }, OAuthErrorCodes.UnsupportedResponseType),
            (BaseRequest() with { Scope = "openid admin" }, OAuthErrorCodes.InvalidScope),
            (BaseRequest() with { ClientId = "pub", CodeChallenge = null, CodeChallengeMethod = null }, OAuthErrorCodes.InvalidRequest),
            (BaseRequest() with { CodeChallengeMethod = "plain" }, OAuthErrorCodes.InvalidRequest),
        };

        foreach (var (request, expectedError) in cases)
        {
            var result = await f.Service.AuthorizeAsync(request, "9.9.9.9", Ct);
            Assert.Equal(302, result.StatusCode);
            var location = result.Headers!["Location"];
            Assert.Equal(expectedError, QueryParam(location, "error"));
            Assert.Equal("st-1", QueryParam(location, "state"));
            Assert.Equal(Issuer, QueryParam(location, "iss"));
            Assert.Null(TryQueryParam(location, "code"));
        }
        Assert.Empty(await ListCodesAsync(f.User));
    }

    // ── 3. 2b 语义校验 → 302 invalid_request ──

    [Fact]
    public async Task SemanticErrors_Return302InvalidRequest()
    {
        var f = await CreateFixtureAsync();
        var cases = new[]
        {
            BaseRequest() with { Prompt = "none login" },
            BaseRequest() with { Prompt = "select_account" },
            BaseRequest() with { Prompt = "bogus" },
            BaseRequest() with { MaxAge = "abc" },
            BaseRequest() with { MaxAge = "-1" },
            BaseRequest() with { ResponseMode = "fragment" },
            BaseRequest() with { AcrValues = new string('a', 129) },
        };

        foreach (var request in cases)
        {
            var result = await f.Service.AuthorizeAsync(request, "9.9.9.9", Ct);
            Assert.Equal(302, result.StatusCode);
            var location = result.Headers!["Location"];
            Assert.Equal(OAuthErrorCodes.InvalidRequest, QueryParam(location, "error"));
            Assert.Equal("st-1", QueryParam(location, "state"));
            Assert.Equal(Issuer, QueryParam(location, "iss"));
            Assert.Null(TryQueryParam(location, "code"));
        }
        Assert.Equal(0, f.Coordinator.BeginCalls);
        Assert.Empty(await ListCodesAsync(f.User));
    }

    // ── 7. prompt=none 全分支（绝不调 BeginAsync） ──

    [Fact]
    public async Task PromptNone_NoSession_ReturnsLoginRequired_WithoutBegin()
    {
        var f = await CreateFixtureAsync();
        var result = await f.Service.AuthorizeAsync(BaseRequest() with { Prompt = "none" }, "9.9.9.9", Ct);

        Assert.Equal(302, result.StatusCode);
        var location = result.Headers!["Location"];
        Assert.Equal(OidcAuthorizeErrorCodes.LoginRequired, QueryParam(location, "error"));
        Assert.Equal("st-1", QueryParam(location, "state"));
        Assert.Equal(Issuer, QueryParam(location, "iss"));
        Assert.Equal(0, f.Coordinator.BeginCalls);
    }

    [Fact]
    public async Task PromptNone_SessionAgeExceeded_ReturnsLoginRequired_WithoutBegin()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-old", "u-1", f.Time.Now.AddMinutes(-10), ["pwd"], "urn:tk:acr:password");
        var cookie = OAuthSessionCookie.CreateValue(f.Protector, "sid-old");

        var result = await f.Service.AuthorizeAsync(
            BaseRequest() with { Prompt = "none", MaxAge = "60", SsoCookieValue = cookie }, "9.9.9.9", Ct);

        Assert.Equal(302, result.StatusCode);
        Assert.Equal(OidcAuthorizeErrorCodes.LoginRequired, QueryParam(result.Headers!["Location"], "error"));
        Assert.Equal(0, f.Coordinator.BeginCalls);
    }

    [Fact]
    public async Task PromptNone_AcrUnmet_ReturnsUnmetAuthenticationRequirements_WithoutBegin()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-1", "u-1", f.Time.Now, ["pwd"], "urn:tk:acr:password");
        var cookie = OAuthSessionCookie.CreateValue(f.Protector, "sid-1");

        var result = await f.Service.AuthorizeAsync(
            BaseRequest() with { Prompt = "none", AcrValues = "urn:tk:acr:mfa", SsoCookieValue = cookie }, "9.9.9.9", Ct);

        Assert.Equal(302, result.StatusCode);
        Assert.Equal(OidcAuthorizeErrorCodes.UnmetAuthenticationRequirements, QueryParam(result.Headers!["Location"], "error"));
        Assert.Equal(0, f.Coordinator.BeginCalls);
    }

    [Fact]
    public async Task PromptNone_AcrSatisfiedByAmrOrAcr_IssuesCode()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-mfa", "u-1", f.Time.Now, ["pwd", "mfa"], "urn:tk:acr:password");
        var cookie = OAuthSessionCookie.CreateValue(f.Protector, "sid-mfa");

        // acr_values 含 urn:tk:acr:mfa 且 amr 含 mfa → 满足
        var result = await f.Service.AuthorizeAsync(
            BaseRequest() with { Prompt = "none", AcrValues = "urn:tk:acr:mfa", SsoCookieValue = cookie }, "9.9.9.9", Ct);
        Assert.Equal(302, result.StatusCode);
        Assert.NotNull(TryQueryParam(result.Headers!["Location"], "code"));

        // session.Acr ∈ acrValues → 满足
        await f.SaveSessionAsync("sid-acr", "u-1", f.Time.Now, ["pwd"], "urn:tk:acr:password");
        var cookie2 = OAuthSessionCookie.CreateValue(f.Protector, "sid-acr");
        var result2 = await f.Service.AuthorizeAsync(
            BaseRequest() with { Prompt = "none", AcrValues = "urn:tk:acr:password other", SsoCookieValue = cookie2 }, "9.9.9.9", Ct);
        Assert.Equal(302, result2.StatusCode);
        Assert.NotNull(TryQueryParam(result2.Headers!["Location"], "code"));
    }

    // ── 8. prompt=login / max_age=0 强制重交互（即使有有效会话） ──

    [Fact]
    public async Task PromptLogin_And_MaxAgeZero_ForceInteraction_EvenWithValidSession()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-1", "u-1", f.Time.Now, ["pwd"], "urn:tk:acr:password");
        var cookie = OAuthSessionCookie.CreateValue(f.Protector, "sid-1");

        var login = await f.Service.AuthorizeAsync(
            BaseRequest() with { Prompt = "login", SsoCookieValue = cookie }, "9.9.9.9", Ct);
        Assert.Equal(302, login.StatusCode);
        Assert.Equal(LoginUiRedirectUrl, login.Headers!["Location"]);

        var maxAgeZero = await f.Service.AuthorizeAsync(
            BaseRequest() with { MaxAge = "0", SsoCookieValue = cookie }, "9.9.9.9", Ct);
        Assert.Equal(302, maxAgeZero.StatusCode);
        Assert.Equal(LoginUiRedirectUrl, maxAgeZero.Headers!["Location"]);

        Assert.Equal(2, f.Coordinator.BeginCalls);
        Assert.Empty(await ListCodesAsync(f.User));
    }

    // ── 9. max_age 超龄/未超龄 ──

    [Fact]
    public async Task MaxAge_AgedOutGoesToInteraction_WithinAgeIssuesCode()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-1", "u-1", f.Time.Now.AddMinutes(-10), ["pwd"], "urn:tk:acr:password");
        var cookie = OAuthSessionCookie.CreateValue(f.Protector, "sid-1");

        var aged = await f.Service.AuthorizeAsync(
            BaseRequest() with { MaxAge = "300", SsoCookieValue = cookie }, "9.9.9.9", Ct);
        Assert.Equal(302, aged.StatusCode);
        Assert.Equal(LoginUiRedirectUrl, aged.Headers!["Location"]);

        var within = await f.Service.AuthorizeAsync(
            BaseRequest() with { MaxAge = "900", SsoCookieValue = cookie }, "9.9.9.9", Ct);
        Assert.Equal(302, within.StatusCode);
        Assert.NotNull(TryQueryParam(within.Headers!["Location"], "code"));
    }

    // ── 10. acr_values：null acr / 空 amr 不满足（直发路径走交互）；空 acr_values 满足 ──

    [Fact]
    public async Task AcrValues_NullAcrOrEmptyAmr_GoesToInteraction_EmptyAcrValuesSatisfied()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-1", "u-1", f.Time.Now, [], null);
        var cookie = OAuthSessionCookie.CreateValue(f.Protector, "sid-1");

        var unmet = await f.Service.AuthorizeAsync(
            BaseRequest() with { AcrValues = "urn:tk:acr:mfa", SsoCookieValue = cookie }, "9.9.9.9", Ct);
        Assert.Equal(302, unmet.StatusCode);
        Assert.Equal(LoginUiRedirectUrl, unmet.Headers!["Location"]);

        var empty = await f.Service.AuthorizeAsync(
            BaseRequest() with { AcrValues = "  ", SsoCookieValue = cookie }, "9.9.9.9", Ct);
        Assert.Equal(302, empty.StatusCode);
        Assert.NotNull(TryQueryParam(empty.Headers!["Location"], "code"));
    }

    // ── 11. Trusted=false → 302 unauthorized_client；Trusted=true + prompt=consent → no-op ──

    [Fact]
    public async Task UntrustedClient_Returns302UnauthorizedClient_NoBeginNoCode()
    {
        var f = await CreateFixtureAsync();
        await f.SeedClientAsync("untrusted", confidential: true, trusted: false, enabled: true);
        await f.SaveSessionAsync("sid-1", "u-1", f.Time.Now, ["pwd"], "urn:tk:acr:password");
        var cookie = OAuthSessionCookie.CreateValue(f.Protector, "sid-1");

        var result = await f.Service.AuthorizeAsync(
            BaseRequest() with { ClientId = "untrusted", SsoCookieValue = cookie }, "9.9.9.9", Ct);
        Assert.Equal(302, result.StatusCode);
        var location = result.Headers!["Location"];
        Assert.Equal(OAuthErrorCodes.UnauthorizedClient, QueryParam(location, "error"));
        Assert.Equal("st-1", QueryParam(location, "state"));
        Assert.Equal(Issuer, QueryParam(location, "iss"));
        Assert.Equal(0, f.Coordinator.BeginCalls);
        Assert.Empty(await ListCodesAsync(f.User));
    }

    [Fact]
    public async Task UntrustedClient_PromptNone_StillUnauthorizedClient_OrderLocked()
    {
        var f = await CreateFixtureAsync();
        await f.SeedClientAsync("untrusted", confidential: true, trusted: false, enabled: true);

        var result = await f.Service.AuthorizeAsync(
            BaseRequest() with { ClientId = "untrusted", Prompt = "none" }, "9.9.9.9", Ct);

        Assert.Equal(302, result.StatusCode);
        Assert.Equal(OAuthErrorCodes.UnauthorizedClient, QueryParam(result.Headers!["Location"], "error"));
        Assert.Equal(0, f.Coordinator.BeginCalls);
    }

    [Fact]
    public async Task TrustedClient_PromptConsent_IsNoOp_IssuesCode()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-1", "u-1", f.Time.Now, ["pwd"], "urn:tk:acr:password");
        var cookie = OAuthSessionCookie.CreateValue(f.Protector, "sid-1");

        var result = await f.Service.AuthorizeAsync(
            BaseRequest() with { Prompt = "consent", SsoCookieValue = cookie }, "9.9.9.9", Ct);
        Assert.Equal(302, result.StatusCode);
        Assert.NotNull(TryQueryParam(result.Headers!["Location"], "code"));
        Assert.Equal(0, f.Coordinator.BeginCalls);
    }

    // ── 11b. 绑定字段超长（P1-1）→ 302 invalid_request 且不调用 BeginAsync/不落库 ──

    [Fact]
    public async Task OverlongBindingFields_Return302InvalidRequest_NoBegin()
    {
        var f = await CreateFixtureAsync();
        var requests = new[]
        {
            BaseRequest() with { Prompt = string.Join(" ", Enumerable.Repeat("login", 20)) },
            BaseRequest() with { State = new string('s', 513) },
            BaseRequest() with { Nonce = new string('n', 257) },
            BaseRequest() with { AcrValues = string.Join(" ", Enumerable.Repeat("urn:tk:acr:password", 20)) },
            BaseRequest() with { LoginHint = new string('h', 257) },
        };
        foreach (var request in requests)
        {
            var result = await f.Service.AuthorizeAsync(request, "9.9.9.9", Ct);
            Assert.Equal(302, result.StatusCode);
            Assert.Equal(OAuthErrorCodes.InvalidRequest, QueryParam(result.Headers!["Location"], "error"));
        }
        Assert.Equal(0, f.Coordinator.BeginCalls);
        Assert.Empty(await ListCodesAsync(f.User));
    }

    // ── 11c. 防御性长度上限 scope≤1024 / redirect_uri≤512 可达性（注册异常超长 scope/redirect_uri 的客户端）→ 302 invalid_request ──

    [Fact]
    public async Task OverlongScopeAndRedirectUri_Return302InvalidRequest_WhenPassFrameworkValidator()
    {
        // P1-1 补测：框架 AuthorizationRequestValidator 只校验 scope ⊆ client.Scopes 与 redirect_uri 已注册；
        // 对「注册了超长 scope / 超长 redirect_uri 的异常客户端」请求可通过框架校验，随后 2b 语义守卫 fail-closed（302 invalid_request）。
        var f = await CreateFixtureAsync();

        // scope > 1024（client.Scopes 含该超长 token → 框架 invalid_scope 不触发，命中 2b 长度守卫）
        var longScope = new string('s', 1025);
        await f.SeedClientRawAsync("c-long-scope", [RedirectUri], [longScope]);
        var scopeResult = await f.Service.AuthorizeAsync(
            BaseRequest() with { ClientId = "c-long-scope", Scope = longScope }, "9.9.9.9", Ct);
        Assert.Equal(302, scopeResult.StatusCode);
        var scopeLocation = scopeResult.Headers!["Location"];
        Assert.StartsWith(RedirectUri + "?", scopeLocation, StringComparison.Ordinal);
        Assert.Equal(OAuthErrorCodes.InvalidRequest, QueryParam(scopeLocation, "error"));
        Assert.Equal("scope is too long (max 1024)", QueryParam(scopeLocation, "error_description"));
        Assert.Equal("st-1", QueryParam(scopeLocation, "state"));
        Assert.Equal(Issuer, QueryParam(scopeLocation, "iss"));
        Assert.Null(TryQueryParam(scopeLocation, "code"));

        // redirect_uri > 512（注册了超长 redirect_uri → 框架精确匹配通过，命中 2b 长度守卫）
        var longRedirect = "https://client.example.com/cb?payload=" + new string('r', 500);
        Assert.True(longRedirect.Length > 512, $"len={longRedirect.Length}");
        await f.SeedClientRawAsync("c-long-redirect", [longRedirect], ["openid"]);
        var redirectResult = await f.Service.AuthorizeAsync(
            BaseRequest() with { ClientId = "c-long-redirect", RedirectUri = longRedirect, Scope = "openid" }, "9.9.9.9", Ct);
        Assert.Equal(302, redirectResult.StatusCode);
        var redirectLocation = redirectResult.Headers!["Location"];
        Assert.StartsWith(longRedirect + "&", redirectLocation, StringComparison.Ordinal);
        Assert.Equal(OAuthErrorCodes.InvalidRequest, QueryParam(redirectLocation, "error"));
        Assert.Equal("redirect_uri is too long (max 512)", QueryParam(redirectLocation, "error_description"));
        Assert.Equal("st-1", QueryParam(redirectLocation, "state"));
        Assert.Equal(Issuer, QueryParam(redirectLocation, "iss"));
        Assert.Null(TryQueryParam(redirectLocation, "code"));

        Assert.Equal(0, f.Coordinator.BeginCalls);
        Assert.Empty(await ListCodesAsync(f.User));
    }

    // ── 12. 限流 → 429 HTML + Retry-After ──

    [Fact]
    public async Task RateLimited_Returns429Html_WithRetryAfter()
    {
        var f = await CreateFixtureAsync(configureOptions: o => o.OAuth.RateLimits.AuthorizePerMinutePerIp = 1);

        var first = await f.Service.AuthorizeAsync(BaseRequest(), "9.9.9.9", Ct);
        Assert.Equal(302, first.StatusCode);

        var limited = await f.Service.AuthorizeAsync(BaseRequest(), "9.9.9.9", Ct);
        Assert.Equal(429, limited.StatusCode);
        Assert.Equal(OAuthAuthorizeErrorPage.HtmlContentType, limited.ContentType);
        Assert.True(limited.RetryAfterSeconds.HasValue && limited.RetryAfterSeconds.Value > 0);
        Assert.Equal("default-src 'none'", limited.Headers!["Content-Security-Policy"]);
        Assert.Equal("nosniff", limited.Headers!["X-Content-Type-Options"]);
        Assert.StartsWith("<!DOCTYPE html>", limited.Body!, StringComparison.Ordinal);
        Assert.DoesNotContain("9.9.9.9", limited.Body!, StringComparison.Ordinal);
    }

    // ── 13. SSO cookie 安全（OAuthSessionCookie + 真实 AES-GCM 保护器） ──

    [Fact]
    public void SsoCookie_ValueContainsNoPlainSid_AndTamperForgeryReturnsNull()
    {
        var protector = new AesGcmCredentialProtector();
        var value = OAuthSessionCookie.CreateValue(protector, "sid-secret");
        Assert.False(value.Contains("sid-secret", StringComparison.Ordinal));
        Assert.Equal("sid-secret", OAuthSessionCookie.TryReadSessionId(protector, value));

        // 明文 sid 直传 / 非 base64url / 伪造随机密文 / 篡改一字节 / 缺 "sso:" 前缀 / 空 sid → null
        Assert.Null(OAuthSessionCookie.TryReadSessionId(protector, "sid-secret"));
        Assert.Null(OAuthSessionCookie.TryReadSessionId(protector, "!!!not-base64!!!"));
        Assert.Null(OAuthSessionCookie.TryReadSessionId(
            protector, Base64Url.Encode(Encoding.UTF8.GetBytes("forged-blob-not-protected"))));

        var bytes = Base64Url.Decode(value);
        bytes[bytes.Length - 1] ^= 0x01;
        Assert.Null(OAuthSessionCookie.TryReadSessionId(protector, Base64Url.Encode(bytes)));

        var wrongPrefixBlob = protector.Protect(Encoding.UTF8.GetBytes("other:abc"));
        Assert.Null(OAuthSessionCookie.TryReadSessionId(
            protector, Base64Url.Encode(Encoding.UTF8.GetBytes(wrongPrefixBlob))));

        var emptySidBlob = protector.Protect(Encoding.UTF8.GetBytes("sso:"));
        Assert.Null(OAuthSessionCookie.TryReadSessionId(
            protector, Base64Url.Encode(Encoding.UTF8.GetBytes(emptySidBlob))));

        // 属性断言
        var setCookie = OAuthSessionCookie.BuildSetCookieHeader(protector, "sid-secret");
        Assert.StartsWith("__Secure-ac-sess=", setCookie, StringComparison.Ordinal);
        Assert.Contains("Path=/auth/", setCookie, StringComparison.Ordinal);
        Assert.Contains("HttpOnly", setCookie, StringComparison.Ordinal);
        Assert.Contains("Secure", setCookie, StringComparison.Ordinal);
        Assert.Contains("SameSite=Lax", setCookie, StringComparison.Ordinal);
        Assert.Equal(
            "__Secure-ac-sess=; Max-Age=0; Path=/auth/; HttpOnly; Secure; SameSite=Lax",
            OAuthSessionCookie.BuildClearCookieHeader());
    }

    [Fact]
    public void SsoCookie_NullProtector_ThrowsInvalidOperationException()
    {
        var value = Base64Url.Encode(Encoding.UTF8.GetBytes("anything"));
        Assert.Throws<InvalidOperationException>(() => OAuthSessionCookie.TryReadSessionId(new NullCredentialProtector(), value));
    }

    [Fact]
    public async Task InvalidOrUnknownSsoCookie_FallsBackToInteraction()
    {
        var f = await CreateFixtureAsync();
        var forged = Base64Url.Encode(Encoding.UTF8.GetBytes("not-a-protected-blob"));
        var result = await f.Service.AuthorizeAsync(BaseRequest() with { SsoCookieValue = forged }, "9.9.9.9", Ct);
        Assert.Equal(302, result.StatusCode);
        Assert.Equal(LoginUiRedirectUrl, result.Headers!["Location"]);

        // 合法 cookie 但未知 sid（FindAsync null）→ 走交互
        var unknown = OAuthSessionCookie.CreateValue(f.Protector, "sid-unknown");
        var result2 = await f.Service.AuthorizeAsync(BaseRequest() with { SsoCookieValue = unknown }, "9.9.9.9", Ct);
        Assert.Equal(302, result2.StatusCode);
        Assert.Equal(LoginUiRedirectUrl, result2.Headers!["Location"]);
        Assert.Equal(2, f.Coordinator.BeginCalls);
    }

    [Fact]
    public async Task NullCredentialProtector_WithSsoCookie_Returns500ServerError()
    {
        var f = await CreateFixtureAsync(protector: new NullCredentialProtector());
        var result = await f.Service.AuthorizeAsync(
            BaseRequest() with { SsoCookieValue = Base64Url.Encode(Encoding.UTF8.GetBytes("blob")) }, "9.9.9.9", Ct);
        Assert.Equal(500, result.StatusCode);
        using var doc = System.Text.Json.JsonDocument.Parse(result.Body!);
        Assert.Equal("server_error", doc.RootElement.GetProperty("error").GetString());
    }

    // ── 14. IAuthorizationCodeIssuer 成功 ──

    [Fact]
    public async Task IssueAsync_Success_BindsFromInput_AndAuditsViaLoginInteraction()
    {
        var f = await CreateFixtureAsync();
        var authTime = f.Time.Now.AddMinutes(-1);
        await f.SaveSessionAsync("sid-c", "u-9", authTime, ["pwd"], "urn:tk:acr:password");
        var input = new AuthorizationCodeIssueInput(
            ClientId: ClientId,
            Subject: "u-9",
            RedirectUri: RedirectUri,
            Scope: "openid profile",
            Nonce: "nonce-x",
            CodeChallenge: Challenge,
            CodeChallengeMethod: "S256",
            SessionId: "sid-c",
            AuthTime: authTime.AddSeconds(30),
            Amr: ["pwd", "mfa"],
            Acr: "urn:tk:acr:mfa",
            State: "st-9");

        var result = await f.Service.IssueAsync(input, Ct);

        Assert.True(result.Succeeded);
        Assert.Null(result.FailureCode);
        var location = result.RedirectLocation!;
        Assert.StartsWith(RedirectUri + "?", location, StringComparison.Ordinal);
        Assert.Equal("st-9", QueryParam(location, "state"));
        Assert.Equal(Issuer, QueryParam(location, "iss"));
        var code = QueryParam(location, "code");

        var row = await f.User.Use<OAuthAuthorizationCodeEntityDataService>().GetByCodeHashAsync(HashToken(code), Ct);
        Assert.NotNull(row);
        Assert.Equal("sid-c", row!.SessionId);
        Assert.Equal(authTime.AddSeconds(30).UtcDateTime, row.AuthTime);
        Assert.Contains("mfa", row.Amr);
        Assert.Equal("urn:tk:acr:mfa", row.Acr);
        Assert.Equal("nonce-x", row.Nonce);

        var audit = Assert.Single(f.Sink.Entries, e => e.EventType == SecurityLogEventTypes.AuthorizationCodeIssued);
        Assert.Equal("u-9", audit.UserName);
        Assert.Contains("via=login_interaction", audit.Detail!, StringComparison.Ordinal);
        Assert.DoesNotContain(code, audit.Detail!, StringComparison.Ordinal);
    }

    // ── 15. IAuthorizationCodeIssuer 失败语义 ──

    [Fact]
    public async Task IssueAsync_Failures_MapFailureCodes_WithoutIssuingCode()
    {
        var f = await CreateFixtureAsync();
        await f.SeedClientAsync("untrusted", confidential: true, trusted: false, enabled: true);
        await f.SeedClientAsync("disabled", confidential: true, trusted: true, enabled: false);
        await f.SaveSessionAsync("sid-c", "u-9", f.Time.Now, ["pwd"], "urn:tk:acr:password");
        await f.SaveSessionAsync("sid-other", "u-other", f.Time.Now, ["pwd"], "urn:tk:acr:password");

        AuthorizationCodeIssueInput Input(
            string clientId = ClientId, string subject = "u-9", string redirectUri = RedirectUri,
            string? scope = "openid profile", string? challenge = Challenge, string? method = "S256",
            string? sessionId = "sid-c")
            => new(clientId, subject, redirectUri, scope, "nonce-x", challenge, method, sessionId,
                f.Time.Now, ["pwd"], "urn:tk:acr:password", "st-9");

        // client 已停用 / redirect_uri 未注册 / scope 越界 / PKCE 不再满足 / 会话缺失 / Subject 不符 → invalid_request
        var invalidCases = new[]
        {
            Input(clientId: "disabled"),
            Input(redirectUri: "https://other.example.com/cb"),
            Input(scope: "openid admin"),
            Input(challenge: null, method: null),
            Input(sessionId: "sid-missing"),
            Input(subject: "u-other"),
            Input(sessionId: "sid-other"),
        };
        foreach (var input in invalidCases)
        {
            var result = await f.Service.IssueAsync(input, Ct);
            Assert.False(result.Succeeded);
            Assert.Equal(AuthorizationCodeIssuerFailureCodes.InvalidRequest, result.FailureCode);
            Assert.Null(result.RedirectLocation);
        }

        // client 取消 Trusted → unauthorized_client
        var untrusted = await f.Service.IssueAsync(Input(clientId: "untrusted"), Ct);
        Assert.False(untrusted.Succeeded);
        Assert.Equal(AuthorizationCodeIssuerFailureCodes.UnauthorizedClient, untrusted.FailureCode);
        Assert.Null(untrusted.RedirectLocation);

        Assert.Empty(await ListCodesAsync(f.User));
    }

    [Fact]
    public async Task IssueAsync_StoreFailure_ReturnsServerError_AndCancellationPropagates()
    {
        var f = await CreateFixtureAsync(failingCodeStore: true);
        await f.SaveSessionAsync("sid-c", "u-9", f.Time.Now, ["pwd"], "urn:tk:acr:password");
        var input = new AuthorizationCodeIssueInput(
            ClientId, "u-9", RedirectUri, "openid profile", "nonce-x", Challenge, "S256",
            "sid-c", f.Time.Now, ["pwd"], "urn:tk:acr:password", "st-9");

        var failed = await f.Service.IssueAsync(input, Ct);
        Assert.False(failed.Succeeded);
        Assert.Equal(AuthorizationCodeIssuerFailureCodes.ServerError, failed.FailureCode);
        Assert.Null(failed.RedirectLocation);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.IssueAsync(input, cts.Token));
    }

    // ── 16. OidcAcrMatcher 独立用例 ──

    [Theory]
    [InlineData(null, null, null, true)]
    [InlineData("urn:tk:acr:password", "pwd", "urn:tk:acr:password", true)]
    [InlineData("urn:tk:acr:password", "pwd", "urn:tk:acr:mfa", false)]
    [InlineData("urn:tk:acr:password", "pwd mfa", "urn:tk:acr:mfa", true)]
    [InlineData("urn:tk:acr:password", "pwd", "urn:tk:acr:mfa urn:tk:acr:other", false)]
    [InlineData(null, "pwd", "urn:tk:acr:mfa", false)]
    [InlineData(null, null, "urn:tk:acr:mfa", false)]
    [InlineData("custom-acr", "pwd", "other custom-acr", true)]
    public void OidcAcrMatcher_Cases(string? acr, string? amr, string? acrValues, bool expected)
    {
        var amrCollection = amr is null ? null : (IReadOnlyCollection<string>)amr.Split(' ');
        Assert.Equal(expected, OidcAcrMatcher.IsSatisfied(acr, amrCollection, acrValues));
    }

    // ─── Fixture / helpers ───

    private static OAuthAuthorizeHttpRequest BaseRequest() => new(
        ClientId: ClientId,
        RedirectUri: RedirectUri,
        ResponseType: "code",
        Scope: "openid profile",
        State: "st-1",
        Nonce: "n-1",
        CodeChallenge: Challenge,
        CodeChallengeMethod: "S256",
        Prompt: null,
        MaxAge: null,
        AcrValues: null,
        LoginHint: null,
        ResponseMode: null,
        SsoCookieValue: null);

    private static string HashToken(string token)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string? TryQueryParam(string location, string name)
    {
        var query = new Uri(location).Query.TrimStart('?');
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = pair.IndexOf('=');
            var key = index < 0 ? pair : pair[..index];
            if (!string.Equals(Uri.UnescapeDataString(key), name, StringComparison.Ordinal))
                continue;
            return index < 0 ? "" : Uri.UnescapeDataString(pair[(index + 1)..]);
        }
        return null;
    }

    private static string QueryParam(string location, string name)
    {
        var value = TryQueryParam(location, name);
        Assert.NotNull(value);
        return value!;
    }

    private static async Task<List<OAuthAuthorizationCodeEntity>> ListCodesAsync(StubDomainUser user)
        => await user.Use<OAuthAuthorizationCodeEntityDataService>().EntitySelectAsync(null, 0, 100, null, Ct);

    private static async Task<Fixture> CreateFixtureAsync(
        Action<AuthCenterOptions>? configureOptions = null,
        ICredentialProtector? protector = null,
        bool failingCodeStore = false)
    {
        var options = new AuthCenterOptions { Issuer = Issuer, OAuth = new OAuthProtocolOptions() };
        configureOptions?.Invoke(options);

        var time = new MutableTimeProvider(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));
        var keyRingProvider = new AuthCenterSigningKeyRingProvider(Options.Create(options), time);
        var ring = keyRingProvider.Ring;
        var rateLimit = new MemoryRateLimitCheck();
        var actualProtector = protector ?? new AesGcmCredentialProtector();
        var sink = new OAuthClientAdminServiceTests.CapturingSecurityLogSink();
        var coordinator = new FakeLoginInteractionCoordinator();

        var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql, withTransactionManager: true, register: (services, u) =>
        {
            services.AddSingleton<IOptions<AuthCenterOptions>>(Options.Create(options));
            services.AddSingleton<TimeProvider>(time);
            services.AddSingleton<IAuthCenterOAuthClientRegistry>(_ => new OAuthClientRegistryAdapter(u));
            services.AddSingleton<IAuthCenterOAuthAuthorizationCodeStore>(_ =>
                failingCodeStore
                    ? new ThrowingAuthorizationCodeStore(new OAuthAuthorizationCodeStoreAdapter(u, time))
                    : new OAuthAuthorizationCodeStoreAdapter(u, time));
            services.AddSingleton<IAuthCenterOAuthSessionStore>(_ => new OAuthSessionStoreAdapter(u, Options.Create(options), time));
            services.AddSingleton<IAuthCenterOAuthRefreshTokenStore>(_ => new OAuthRefreshTokenStoreAdapter(u, time));
            services.AddSingleton<ISecurityLogSink>(sink);
            services.AddSingleton<ILoginInteractionCoordinator>(coordinator);
        });

        var fixture = new Fixture
        {
            User = user,
            Fsql = fsql,
            Options = options,
            Time = time,
            Ring = ring,
            RateLimit = rateLimit,
            Protector = actualProtector,
            Sink = sink,
            Coordinator = coordinator,
            Service = new AuthCenterOAuthAuthorizeService(
                user,
                Options.Create(options),
                ring,
                rateLimit,
                actualProtector,
                time,
                NullLogger<AuthCenterOAuthAuthorizeService>.Instance),
        };

        await fixture.SeedClientAsync(ClientId, confidential: true, trusted: true, enabled: true);
        return fixture;
    }

    private sealed class Fixture
    {
        public required StubDomainUser User { get; init; }
        public required IFreeSql Fsql { get; init; }
        public required AuthCenterOptions Options { get; init; }
        public required MutableTimeProvider Time { get; init; }
        public required ISigningKeyRing Ring { get; init; }
        public required MemoryRateLimitCheck RateLimit { get; init; }
        public required ICredentialProtector Protector { get; init; }
        public required OAuthClientAdminServiceTests.CapturingSecurityLogSink Sink { get; init; }
        public required FakeLoginInteractionCoordinator Coordinator { get; init; }
        public required AuthCenterOAuthAuthorizeService Service { get; init; }

        public Task SeedClientAsync(string clientId, bool confidential, bool trusted, bool enabled)
            => User.Use<OAuthClientEntityDataService>().EntityCreateAsync(new OAuthClientEntity
            {
                ClientId = clientId,
                ClientType = confidential ? 1 : 2,
                SecretHash = confidential ? OAuthClientSecretHasher.Hash("secret") : null,
                AuthMethods = confidential ? "[\"client_secret_basic\",\"client_secret_post\"]" : "[\"none\"]",
                RedirectUris = "[\"https://client.example.com/cb\"]",
                PostLogoutRedirectUris = "[]",
                GrantTypes = "[\"authorization_code\",\"refresh_token\"]",
                Scopes = "[\"openid\",\"profile\",\"email\"]",
                Audiences = "[]",
                RequirePkce = true,
                Trusted = trusted,
                IsEnabled = enabled,
            }, Ct);

        public Task SeedPublicClientAsync(string clientId) => SeedClientAsync(clientId, confidential: false, trusted: true, enabled: true);

        /// <summary>按指定 RedirectUris/Scopes 建受信任 Public 客户端（用于超长字段守卫可达性用例）。</summary>
        public Task SeedClientRawAsync(string clientId, string[] redirectUris, string[] scopes)
            => User.Use<OAuthClientEntityDataService>().EntityCreateAsync(new OAuthClientEntity
            {
                ClientId = clientId,
                ClientType = 2,
                SecretHash = null,
                AuthMethods = "[\"none\"]",
                RedirectUris = JsonSerializer.Serialize(redirectUris),
                PostLogoutRedirectUris = "[]",
                GrantTypes = "[\"authorization_code\",\"refresh_token\"]",
                Scopes = JsonSerializer.Serialize(scopes),
                Audiences = "[]",
                RequirePkce = true,
                Trusted = true,
                IsEnabled = true,
            }, Ct);

        public Task SaveSessionAsync(string sessionId, string subject, DateTimeOffset authTime, string[] amr, string? acr)
            => User.Use<IAuthCenterOAuthSessionStore>().SaveAsync(
                new OidcSession(sessionId, subject, authTime, amr, acr, authTime), Ct);
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>测试用真实 AES-256-GCM 认证加密实现（篡改/伪造断言需要；对齐框架 AesGcmCredentialProtector 语义）。</summary>
    private sealed class AesGcmCredentialProtector : ICredentialProtector
    {
        private const int NonceSize = 12;
        private const int TagSize = 16;
        private readonly byte[] _key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

        public string Protect(byte[] clientHash)
        {
            ArgumentNullException.ThrowIfNull(clientHash);
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var cipher = new byte[clientHash.Length];
            var tag = new byte[TagSize];
            using (var aes = new AesGcm(_key, TagSize))
                aes.Encrypt(nonce, clientHash, cipher, tag);

            var blob = new byte[NonceSize + cipher.Length + TagSize];
            Buffer.BlockCopy(nonce, 0, blob, 0, NonceSize);
            Buffer.BlockCopy(cipher, 0, blob, NonceSize, cipher.Length);
            Buffer.BlockCopy(tag, 0, blob, NonceSize + cipher.Length, TagSize);
            return Convert.ToBase64String(blob);
        }

        public byte[] Unprotect(string protectedBlob)
        {
            byte[] blob;
            try
            {
                blob = Convert.FromBase64String(protectedBlob);
            }
            catch (FormatException)
            {
                throw new CryptographicException("invalid protected blob");
            }

            if (blob.Length < NonceSize + TagSize)
                throw new CryptographicException("invalid protected blob");

            var plaintext = new byte[blob.Length - NonceSize - TagSize];
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(
                blob.AsSpan(0, NonceSize),
                blob.AsSpan(NonceSize, plaintext.Length),
                blob.AsSpan(NonceSize + plaintext.Length, TagSize),
                plaintext);
            return plaintext;
        }
    }

    private sealed class FakeLoginInteractionCoordinator : ILoginInteractionCoordinator
    {
        public int BeginCalls { get; private set; }
        public LoginInteractionBeginRequest? LastBeginRequest { get; private set; }
        public bool ThrowLoginRequired { get; set; }

        public Task<LoginInteractionBeginResult> BeginAsync(LoginInteractionBeginRequest request, CancellationToken ct = default)
        {
            BeginCalls++;
            LastBeginRequest = request;
            if (ThrowLoginRequired)
                throw new InvalidOperationException("LOGIN_REQUIRED");
            return Task.FromResult(new LoginInteractionBeginResult(
                "handle-1", LoginUiRedirectUrl, BindingCookieHeader, 600));
        }

        public Task<LoginInteractionCompletion> TryCompleteAsync(LoginInteractionCompleteRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class ThrowingAuthorizationCodeStore(IAuthCenterOAuthAuthorizationCodeStore inner) : IAuthCenterOAuthAuthorizationCodeStore
    {
        public Task StoreAsync(AuthorizationCodeRecord record, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException("injected code store failure");
        }

        public Task<AuthorizationCodeRecord?> FindAsync(string codeHash, CancellationToken ct = default)
            => inner.FindAsync(codeHash, ct);

        public Task<AuthorizationCodeConsumption> TryConsumeAsync(string codeHash, CancellationToken ct = default)
            => inner.TryConsumeAsync(codeHash, ct);

        public Task RevokeBySubjectAsync(string subject, string clientId, CancellationToken ct = default)
            => inner.RevokeBySubjectAsync(subject, clientId, ct);
    }
}
