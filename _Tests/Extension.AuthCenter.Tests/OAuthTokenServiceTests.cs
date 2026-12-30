using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.AspNetCore.Http;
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
/// v0.29.0 2b §5.2-B：<c>/token</c> 领域编排（<see cref="AuthCenterOAuthTokenService"/>）单测 +
/// HTTP 绑定 CORS/查询解析补充断言。SQLite 内存库 + 真实存储适配器 + 真实框架处理器
/// （<c>OAuthClientAuthenticator</c>/<c>AuthorizationCodeHandler</c>/<c>TokenIssuer</c>）。
/// </summary>
public class OAuthTokenServiceTests
{
    private const string Issuer = "https://auth.example.com/auth";
    private const string RedirectUri = "https://client.example.com/cb";
    private const string ClientId = "c1";
    private const string Verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
    private const string Challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ── 1. authorization_code：Confidential（Post / Basic） ──

    [Fact]
    public async Task AuthorizationCode_Confidential_Post_ReturnsFullResponse_AndAuditsWithoutSecrets()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-1", "u-1");
        var code = await f.IssueCodeAsync();

        var result = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code, RedirectUri, Verifier, null, null),
            "9.9.9.9", Ct);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        var root = doc.RootElement;
        var accessToken = root.GetProperty("access_token").GetString()!;
        var refreshToken = root.GetProperty("refresh_token").GetString()!;
        var idToken = root.GetProperty("id_token").GetString()!;
        Assert.False(string.IsNullOrEmpty(accessToken));
        Assert.Equal("Bearer", root.GetProperty("token_type").GetString());
        Assert.Equal(900, root.GetProperty("expires_in").GetInt32());
        Assert.False(string.IsNullOrEmpty(refreshToken));
        Assert.False(string.IsNullOrEmpty(idToken));
        Assert.Equal("openid profile", root.GetProperty("scope").GetString());

        // ID Token 恢复 nonce/sub/sid
        var idPayload = DecodeJwtPayload(idToken);
        Assert.Equal("nonce-1", idPayload.GetProperty("nonce").GetString());
        Assert.Equal("u-1", idPayload.GetProperty("sub").GetString());
        Assert.Equal("sid-1", idPayload.GetProperty("sid").GetString());

        // 审计 TokenIssued：Detail 不含任何 token 值
        var audit = Assert.Single(f.Sink.Entries, e => e.EventType == SecurityLogEventTypes.TokenIssued);
        Assert.Equal(ClientId, audit.UserName);
        Assert.Equal(SecurityLogEventTypes.ResultSuccess, audit.Result);
        Assert.Contains("grant_type=authorization_code", audit.Detail!, StringComparison.Ordinal);
        Assert.Contains("client_id=c1", audit.Detail!, StringComparison.Ordinal);
        Assert.Contains("refresh=yes", audit.Detail!, StringComparison.Ordinal);
        Assert.Contains("id_token=yes", audit.Detail!, StringComparison.Ordinal);
        Assert.DoesNotContain(accessToken, audit.Detail!, StringComparison.Ordinal);
        Assert.DoesNotContain(refreshToken, audit.Detail!, StringComparison.Ordinal);
        Assert.DoesNotContain(idToken, audit.Detail!, StringComparison.Ordinal);
        Assert.DoesNotContain(code, audit.Detail!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AuthorizationCode_Confidential_Basic_Works()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-1", "u-1");
        var code = await f.IssueCodeAsync();

        var result = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Basic(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code, RedirectUri, Verifier, null, null),
            "9.9.9.9", Ct);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        Assert.Equal("Bearer", doc.RootElement.GetProperty("token_type").GetString());
    }

    // ── 1/2/6. Public client（none + PKCE） ──

    [Fact]
    public async Task AuthorizationCode_Public_WithPkce_Returns200_WithoutRefreshToken()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-pub", "u-2");
        var code = await f.IssueCodeAsync(clientId: "pub", subject: "u-2", scope: "openid", sessionId: "sid-pub");

        var result = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post("pub", null),
            new OAuthTokenHttpRequest("authorization_code", code, RedirectUri, Verifier, null, null),
            "9.9.9.9", Ct);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        var root = doc.RootElement;
        Assert.False(string.IsNullOrEmpty(root.GetProperty("access_token").GetString()));
        Assert.False(string.IsNullOrEmpty(root.GetProperty("id_token").GetString()));
        Assert.False(root.TryGetProperty("refresh_token", out _));
        Assert.Equal("openid", root.GetProperty("scope").GetString());
    }

    // ── 2. PKCE 失败 → 400 invalid_grant ──

    [Fact]
    public async Task AuthorizationCode_WrongOrMissingVerifier_Returns400InvalidGrant()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-1", "u-1");
        var code = await f.IssueCodeAsync();

        var wrong = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code, RedirectUri, new string('a', 43), null, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, wrong.StatusCode);
        Assert.Equal("invalid_grant", JsonError(wrong));

        var missing = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code, RedirectUri, null, null, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, missing.StatusCode);
        Assert.Equal("invalid_grant", JsonError(missing));

        // 绑定失配不烧码：正确 verifier 仍可兑换
        var ok = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code, RedirectUri, Verifier, null, null),
            "9.9.9.9", Ct);
        Assert.Equal(200, ok.StatusCode);
    }

    // ── 3. 授权码绑定/一次性/过期 ──

    [Fact]
    public async Task AuthorizationCode_BindingAndOneTimeSemantics()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-1", "u-1");
        var code = await f.IssueCodeAsync();

        // 缺 redirect_uri → 400 invalid_request
        var missingRedirect = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code, null, Verifier, null, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, missingRedirect.StatusCode);
        Assert.Equal("invalid_request", JsonError(missingRedirect));

        // 他 client → invalid_grant 且原码对正当 client 仍可用
        var otherClient = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post("pub", null),
            new OAuthTokenHttpRequest("authorization_code", code, RedirectUri, Verifier, null, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, otherClient.StatusCode);
        Assert.Equal("invalid_grant", JsonError(otherClient));

        // 错 redirect_uri → invalid_grant 且码未烧
        var wrongRedirect = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code, "https://client.example.com/other", Verifier, null, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, wrongRedirect.StatusCode);
        Assert.Equal("invalid_grant", JsonError(wrongRedirect));

        var ok = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code, RedirectUri, Verifier, null, null),
            "9.9.9.9", Ct);
        Assert.Equal(200, ok.StatusCode);

        // 重复兑换 → invalid_grant
        var replay = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code, RedirectUri, Verifier, null, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, replay.StatusCode);
        Assert.Equal("invalid_grant", JsonError(replay));

        // 过期码 → invalid_grant
        var expiredCode = await f.IssueCodeAsync(nonce: "nonce-exp");
        f.Time.Now = f.Time.Now.AddSeconds(121);
        var expired = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", expiredCode, RedirectUri, Verifier, null, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, expired.StatusCode);
        Assert.Equal("invalid_grant", JsonError(expired));
    }

    // ── 4. grants 错误映射 ──

    [Fact]
    public async Task Grants_ErrorMapping()
    {
        var f = await CreateFixtureAsync();

        var missingGrant = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest(null, null, null, null, null, null), "9.9.9.9", Ct);
        Assert.Equal(400, missingGrant.StatusCode);
        Assert.Equal("invalid_request", JsonError(missingGrant));

        var unsupported = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("password", null, null, null, null, null), "9.9.9.9", Ct);
        Assert.Equal(400, unsupported.StatusCode);
        Assert.Equal("unsupported_grant_type", JsonError(unsupported));

        // client 不含该 grant → unauthorized_client
        var notAllowed = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post("pub", null),
            new OAuthTokenHttpRequest("client_credentials", null, null, null, null, null), "9.9.9.9", Ct);
        Assert.Equal(400, notAllowed.StatusCode);
        Assert.Equal("unauthorized_client", JsonError(notAllowed));

        // Public client 允许 client_credentials grant 但类型为 Public → unauthorized_client（框架拒）
        var publicCc = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post("pub-cc", null),
            new OAuthTokenHttpRequest("client_credentials", null, null, null, null, null), "9.9.9.9", Ct);
        Assert.Equal(400, publicCc.StatusCode);
        Assert.Equal("unauthorized_client", JsonError(publicCc));
    }

    // ── 5. refresh rotation + reuse（整族吊销 + 审计 + 新 refresh 失效） ──

    [Fact]
    public async Task RefreshToken_Rotation_ThenReuse_RevokesFamily_AndAudits()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-1", "u-1");
        var code = await f.IssueCodeAsync();
        var first = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code, RedirectUri, Verifier, null, null),
            "9.9.9.9", Ct);
        Assert.Equal(200, first.StatusCode);
        var refresh1 = JsonDocument.Parse(first.Body!).RootElement.GetProperty("refresh_token").GetString()!;

        // 轮换成功：新 refresh ≠ 旧；sid 保留；id_token 无 nonce
        var rotated = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("refresh_token", null, null, null, refresh1, null),
            "9.9.9.9", Ct);
        Assert.Equal(200, rotated.StatusCode);
        using var rotatedDoc = JsonDocument.Parse(rotated.Body!);
        var refresh2 = rotatedDoc.RootElement.GetProperty("refresh_token").GetString()!;
        Assert.NotEqual(refresh1, refresh2);
        var idToken = rotatedDoc.RootElement.GetProperty("id_token").GetString()!;
        var idPayload = DecodeJwtPayload(idToken);
        Assert.False(idPayload.TryGetProperty("nonce", out var nonceEl) && nonceEl.ValueKind == JsonValueKind.String);
        Assert.Equal("sid-1", idPayload.GetProperty("sid").GetString());

        var record2 = await f.RefreshStore.FindAsync(HashToken(refresh2), Ct);
        Assert.NotNull(record2);
        Assert.Equal("sid-1", record2!.SessionId);

        // 旧 refresh 重放 → 400 invalid_grant + 整族吊销 ReuseDetected + 审计 RefreshTokenReuseDetected
        var reuse = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("refresh_token", null, null, null, refresh1, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, reuse.StatusCode);
        Assert.Equal("invalid_grant", JsonError(reuse));

        var rows = await f.User.Use<OAuthRefreshTokenEntityDataService>()
            .EntitySelectAsync(r => r.ClientId == ClientId, 0, 100, null, Ct);
        Assert.NotEmpty(rows);
        Assert.All(rows, r =>
        {
            Assert.NotNull(r.RevokedAt);
            Assert.Equal("ReuseDetected", r.RevokedReason);
        });

        var reuseAudit = Assert.Single(f.Sink.Entries, e => e.EventType == SecurityLogEventTypes.RefreshTokenReuseDetected);
        Assert.Equal(ClientId, reuseAudit.UserName);
        Assert.Equal(SecurityLogEventTypes.ResultFailed, reuseAudit.Result);
        Assert.Contains("family_revoked=yes", reuseAudit.Detail!, StringComparison.Ordinal);
        Assert.DoesNotContain(refresh1, reuseAudit.Detail!, StringComparison.Ordinal);

        // 新 refresh 亦失效
        var afterRevoke = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("refresh_token", null, null, null, refresh2, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, afterRevoke.StatusCode);
        Assert.Equal("invalid_grant", JsonError(afterRevoke));
    }

    [Fact]
    public async Task RefreshToken_ScopeNarrowing_Widening_Missing_Revoked_SessionTerminated()
    {
        var f = await CreateFixtureAsync();
        await f.SaveSessionAsync("sid-1", "u-1");
        var code = await f.IssueCodeAsync();
        var first = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code, RedirectUri, Verifier, null, null),
            "9.9.9.9", Ct);
        var refresh1 = JsonDocument.Parse(first.Body!).RootElement.GetProperty("refresh_token").GetString()!;

        // 扩大 scope → invalid_scope
        var widening = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("refresh_token", null, null, null, refresh1, "openid profile api"),
            "9.9.9.9", Ct);
        Assert.Equal(400, widening.StatusCode);
        Assert.Equal("invalid_scope", JsonError(widening));

        // 收窄 scope → 200（scope 回显收窄值）
        var narrowing = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("refresh_token", null, null, null, refresh1, "openid"),
            "9.9.9.9", Ct);
        Assert.Equal(200, narrowing.StatusCode);
        using var narrowDoc = JsonDocument.Parse(narrowing.Body!);
        Assert.Equal("openid", narrowDoc.RootElement.GetProperty("scope").GetString());
        var refresh2 = narrowDoc.RootElement.GetProperty("refresh_token").GetString()!;

        // 缺 refresh_token → invalid_request
        var missing = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("refresh_token", null, null, null, null, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, missing.StatusCode);
        Assert.Equal("invalid_request", JsonError(missing));

        // 已 revoke → invalid_grant
        var record2 = (await f.RefreshStore.FindAsync(HashToken(refresh2), Ct))!;
        await f.RefreshStore.RevokeFamilyAsync(record2.FamilyId, RefreshTokenRevokedReason.RevokedByClient, Ct);
        var revoked = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("refresh_token", null, null, null, refresh2, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, revoked.StatusCode);
        Assert.Equal("invalid_grant", JsonError(revoked));

        // 会话终止 → invalid_grant
        var code2 = await f.IssueCodeAsync();
        var second = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code2, RedirectUri, Verifier, null, null),
            "9.9.9.9", Ct);
        var refresh3 = JsonDocument.Parse(second.Body!).RootElement.GetProperty("refresh_token").GetString()!;
        await f.User.Use<IAuthCenterOAuthSessionStore>().DeleteAsync("sid-1", Ct);
        var sessionTerminated = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("refresh_token", null, null, null, refresh3, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, sessionTerminated.StatusCode);
        Assert.Equal("invalid_grant", JsonError(sessionTerminated));
    }

    [Fact]
    public async Task RefreshToken_SingleExpiry_And_FamilyExpiry_ReturnInvalidGrant()
    {
        // 无会话绑定（sessionId null）以隔离过期判定
        var f = await CreateFixtureAsync();
        var code = await f.IssueCodeAsync(sessionId: null);
        var first = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code, RedirectUri, Verifier, null, null),
            "9.9.9.9", Ct);
        Assert.Equal(200, first.StatusCode);
        var refresh1 = JsonDocument.Parse(first.Body!).RootElement.GetProperty("refresh_token").GetString()!;

        // 单枚到期（14 天）但族（30 天）未到期 → invalid_grant
        f.Time.Now = f.Time.Now.AddDays(15);
        var expired = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("refresh_token", null, null, null, refresh1, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, expired.StatusCode);
        Assert.Equal("invalid_grant", JsonError(expired));

        // 族到期 → invalid_grant
        var f2 = await CreateFixtureAsync();
        var code2 = await f2.IssueCodeAsync(sessionId: null);
        var second = await f2.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("authorization_code", code2, RedirectUri, Verifier, null, null),
            "9.9.9.9", Ct);
        var refreshA = JsonDocument.Parse(second.Body!).RootElement.GetProperty("refresh_token").GetString()!;
        f2.Time.Now = f2.Time.Now.AddDays(31);
        var familyExpired = await f2.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("refresh_token", null, null, null, refreshA, null),
            "9.9.9.9", Ct);
        Assert.Equal(400, familyExpired.StatusCode);
        Assert.Equal("invalid_grant", JsonError(familyExpired));
    }

    // ── 6. client_credentials ──

    [Fact]
    public async Task ClientCredentials_ReturnsAccessJwt_WithAudiences_NoRefreshNoIdToken()
    {
        var f = await CreateFixtureAsync();

        var result = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Basic(ClientId, "secret"),
            new OAuthTokenHttpRequest("client_credentials", null, null, null, null, null),
            "9.9.9.9", Ct);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        var root = doc.RootElement;
        var accessToken = root.GetProperty("access_token").GetString()!;
        Assert.Equal("Bearer", root.GetProperty("token_type").GetString());
        Assert.False(root.TryGetProperty("refresh_token", out _));
        Assert.False(root.TryGetProperty("id_token", out _));
        Assert.Equal("openid profile api", root.GetProperty("scope").GetString());

        var header = DecodeJwtHeader(accessToken);
        Assert.Equal("at+jwt", header.GetProperty("typ").GetString());
        var payload = DecodeJwtPayload(accessToken);
        Assert.Equal(ClientId, payload.GetProperty("sub").GetString());
        var audiences = payload.GetProperty("aud").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Equal(new[] { "api-1" }, audiences);
        Assert.False(payload.TryGetProperty("sid", out _));

        // 显式 scope 回显 + 越界 → invalid_scope
        var scoped = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("client_credentials", null, null, null, null, "api"),
            "9.9.9.9", Ct);
        Assert.Equal(200, scoped.StatusCode);
        using (var scopedDoc = JsonDocument.Parse(scoped.Body!))
            Assert.Equal("api", scopedDoc.RootElement.GetProperty("scope").GetString());

        var invalidScope = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest("client_credentials", null, null, null, null, "admin"),
            "9.9.9.9", Ct);
        Assert.Equal(400, invalidScope.StatusCode);
        Assert.Equal("invalid_scope", JsonError(invalidScope));
    }

    // ── 7. 客户端认证失败统一 401 + Basic 质询 + ClientAuthFailed 审计；invalid_client_configuration → 500 ──

    [Fact]
    public async Task ClientAuthenticationFailures_Return401WithChallenge_AndAudit()
    {
        var f = await CreateFixtureAsync();
        var cases = new ClientAuthenticationRequest[]
        {
            ClientAuthenticationRequest.Post(ClientId, "wrong-secret"),
            ClientAuthenticationRequest.Post(ClientId, null),
            ClientAuthenticationRequest.Post("pub", "unexpected-secret"),
            new(ClientId, "secret", ClientId, "secret"),
            ClientAuthenticationRequest.Post("basic-only", "secret"),
            ClientAuthenticationRequest.Post("no-such-client", "x"),
            ClientAuthenticationRequest.Post("disabled", "secret"),
        };

        foreach (var auth in cases)
        {
            var result = await f.Service.TokenAsync(
                auth,
                new OAuthTokenHttpRequest("authorization_code", "irrelevant", RedirectUri, Verifier, null, null),
                "9.9.9.9", Ct);
            Assert.Equal(401, result.StatusCode);
            Assert.Equal("Basic realm=\"authcenter\"", result.WwwAuthenticate);
            Assert.Equal("invalid_client", JsonError(result));
        }

        var authFailed = f.Sink.Entries.Where(e => e.EventType == SecurityLogEventTypes.ClientAuthFailed).ToList();
        Assert.Equal(cases.Length, authFailed.Count);
        Assert.All(authFailed, e =>
        {
            Assert.Equal(SecurityLogEventTypes.ResultFailed, e.Result);
            Assert.Contains("endpoint=token", e.Detail!, StringComparison.Ordinal);
            Assert.Contains("reason=invalid_client", e.Detail!, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task ClientAuthentication_InvalidClientConfiguration_Returns500ServerError()
    {
        var f = await CreateFixtureAsync();

        var publicWithSecret = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post("pub-bogus", null),
            new OAuthTokenHttpRequest("authorization_code", "code", RedirectUri, null, null, null),
            "9.9.9.9", Ct);
        Assert.Equal(500, publicWithSecret.StatusCode);
        Assert.Equal("server_error", JsonError(publicWithSecret));

        var confidentialWithoutSecret = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post("conf-nosecret", "x"),
            new OAuthTokenHttpRequest("authorization_code", "code", RedirectUri, null, null, null),
            "9.9.9.9", Ct);
        Assert.Equal(500, confidentialWithoutSecret.StatusCode);
        Assert.Equal("server_error", JsonError(confidentialWithoutSecret));
    }

    // ── 8. 限流：oauth:token:{clientId} 与 oauth:auth:{ip} ──

    [Fact]
    public async Task RateLimit_TokenPerClient_Returns429WithRetryAfter()
    {
        var f = await CreateFixtureAsync(configureOptions: o => o.OAuth.RateLimits.TokenPerMinutePerClient = 1);

        var first = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest(null, null, null, null, null, null), "9.9.9.9", Ct);
        Assert.Equal(400, first.StatusCode);

        var limited = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "secret"),
            new OAuthTokenHttpRequest(null, null, null, null, null, null), "9.9.9.9", Ct);
        Assert.Equal(429, limited.StatusCode);
        Assert.True(limited.RetryAfterSeconds.HasValue && limited.RetryAfterSeconds.Value > 0);
        Assert.Equal("temporarily_unavailable", JsonError(limited));
    }

    [Fact]
    public async Task RateLimit_ClientAuthFailuresPerIp_Returns429OnSecondFailure()
    {
        var f = await CreateFixtureAsync(configureOptions: o => o.OAuth.RateLimits.AuthFailurePerMinutePerIp = 1);

        var first = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "wrong"),
            new OAuthTokenHttpRequest("authorization_code", "c", RedirectUri, null, null, null), "9.9.9.9", Ct);
        Assert.Equal(401, first.StatusCode);

        var limited = await f.Service.TokenAsync(
            ClientAuthenticationRequest.Post(ClientId, "wrong"),
            new OAuthTokenHttpRequest("authorization_code", "c", RedirectUri, null, null, null), "9.9.9.9", Ct);
        Assert.Equal(429, limited.StatusCode);
        Assert.True(limited.RetryAfterSeconds.HasValue);
        Assert.Equal("temporarily_unavailable", JsonError(limited));
        Assert.Contains(f.Sink.Entries, e =>
            e.EventType == SecurityLogEventTypes.ClientAuthFailed
            && e.Detail != null && e.Detail.Contains("reason=rate_limited", StringComparison.Ordinal));
    }

    // ── 9. HTTP 绑定补充：/token CORS 预检 + 全响应保留 + ContentType + 查询单值规则 ──

    [Fact]
    public async Task HttpBinding_TokenCorsPreflight_And_ResultHeaders()
    {
        const string origin = "https://spa.example.com";
        var options = new AuthCenterOptions
        {
            Issuer = Issuer,
            OAuth = new OAuthProtocolOptions { CorsAllowedOrigins = [origin] },
        };
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<AuthCenterOptions>>(Options.Create(options));
        var provider = services.BuildServiceProvider();

        // 命中预检：204 + 预检头 + 无 Allow-Credentials
        var matched = NewContext(provider, origin);
        await AuthCenterOAuthHttpBinding.WriteTokenPreflightAsync(matched);
        Assert.Equal(204, matched.Response.StatusCode);
        Assert.Equal(origin, matched.Response.Headers["Access-Control-Allow-Origin"].ToString());
        Assert.Equal("Origin", matched.Response.Headers["Vary"].ToString());
        Assert.Equal("POST, OPTIONS", matched.Response.Headers["Access-Control-Allow-Methods"].ToString());
        Assert.Equal("Authorization, Content-Type", matched.Response.Headers["Access-Control-Allow-Headers"].ToString());
        Assert.Equal("600", matched.Response.Headers["Access-Control-Max-Age"].ToString());
        Assert.False(matched.Response.Headers.ContainsKey("Access-Control-Allow-Credentials"));

        // 未命中：204 且无任何 CORS 头
        var unmatched = NewContext(provider, "https://evil.example.com");
        await AuthCenterOAuthHttpBinding.WriteTokenPreflightAsync(unmatched);
        Assert.Equal(204, unmatched.Response.StatusCode);
        Assert.False(unmatched.Response.Headers.ContainsKey("Access-Control-Allow-Origin"));
        Assert.False(unmatched.Response.Headers.ContainsKey("Vary"));

        // 入口预置 CORS → 错误响应经 WriteResultAsync 保留 ACAO + no-store + Pragma，无 Allow-Credentials
        var errorCtx = NewContext(provider, origin);
        Assert.True(AuthCenterOAuthHttpBinding.ApplyCorsHeaders(errorCtx));
        await AuthCenterOAuthHttpBinding.WriteResultAsync(
            errorCtx,
            new OAuthEndpointResult(400, AuthCenterOAuthHttpBinding.BuildErrorJson("invalid_request")),
            OAuthHttpCachePolicy.NoStore);
        Assert.Equal(400, errorCtx.Response.StatusCode);
        Assert.Equal(origin, errorCtx.Response.Headers["Access-Control-Allow-Origin"].ToString());
        Assert.False(errorCtx.Response.Headers.ContainsKey("Access-Control-Allow-Credentials"));
        Assert.Equal("no-store", errorCtx.Response.Headers["Cache-Control"].ToString());
        Assert.Equal("no-cache", errorCtx.Response.Headers["Pragma"].ToString());
        Assert.Equal(AuthCenterOAuthHttpBinding.JsonContentType, errorCtx.Response.ContentType);

        // HTML 错误页 ContentType 覆盖
        var htmlCtx = NewContext(provider, origin: null);
        await AuthCenterOAuthHttpBinding.WriteResultAsync(
            htmlCtx, OAuthAuthorizeErrorPage.BadRequest("invalid_request"), OAuthHttpCachePolicy.NoStore);
        Assert.Equal(400, htmlCtx.Response.StatusCode);
        Assert.Equal(OAuthAuthorizeErrorPage.HtmlContentType, htmlCtx.Response.ContentType);
        Assert.Equal("no-store", htmlCtx.Response.Headers["Cache-Control"].ToString());
        Assert.Equal("default-src 'none'", htmlCtx.Response.Headers["Content-Security-Policy"].ToString());
        Assert.Equal("nosniff", htmlCtx.Response.Headers["X-Content-Type-Options"].ToString());
    }

    [Fact]
    public void HttpBinding_ReadQuery_DuplicateSingleValueKeys()
    {
        // /authorize 关键参数重复（含 state/redirect_uri/code_challenge）→ InvalidRequest
        var authorizeCtx = NewContext(provider: null, origin: null);
        authorizeCtx.Request.QueryString = new QueryString("?redirect_uri=a&redirect_uri=b");
        var dup = AuthCenterOAuthHttpBinding.ReadQuery(authorizeCtx, AuthCenterOAuthHttpBinding.AuthorizeSingleValueKeys);
        Assert.Equal(OAuthFormReadStatus.InvalidRequest, dup.Status);

        var stateCtx = NewContext(provider: null, origin: null);
        stateCtx.Request.QueryString = new QueryString("?state=a&state=b");
        Assert.Equal(OAuthFormReadStatus.Ok, AuthCenterOAuthHttpBinding.ReadQuery(stateCtx).Status);
        Assert.Equal(
            OAuthFormReadStatus.InvalidRequest,
            AuthCenterOAuthHttpBinding.ReadQuery(stateCtx, AuthCenterOAuthHttpBinding.AuthorizeSingleValueKeys).Status);

        // /token 单值键（grant_type/code 等）重复 → InvalidRequest
        var tokenCtx = NewContext(provider: null, origin: null);
        tokenCtx.Request.QueryString = new QueryString("?grant_type=authorization_code&grant_type=refresh_token");
        Assert.Equal(OAuthFormReadStatus.InvalidRequest, AuthCenterOAuthHttpBinding.ReadQuery(tokenCtx).Status);

        // 非单值键重复按首值（忽略未识别参数语义由领域承担）
        var ignoredCtx = NewContext(provider: null, origin: null);
        ignoredCtx.Request.QueryString = new QueryString("?foo=a&foo=b");
        var ok = AuthCenterOAuthHttpBinding.ReadQuery(ignoredCtx);
        Assert.Equal(OAuthFormReadStatus.Ok, ok.Status);
        Assert.Equal("a", AuthCenterOAuthHttpBinding.GetValue(ok.Values, "foo"));
    }

    // ─── Fixture / helpers ───

    private static JsonElement DecodeJwtHeader(string jwt) => DecodeJwtPart(jwt, 0);

    private static JsonElement DecodeJwtPayload(string jwt) => DecodeJwtPart(jwt, 1);

    private static JsonElement DecodeJwtPart(string jwt, int index)
    {
        var parts = jwt.Split('.');
        Assert.Equal(3, parts.Length);
        using var doc = JsonDocument.Parse(Base64Url.Decode(parts[index]));
        return doc.RootElement.Clone();
    }

    private static string JsonError(OAuthEndpointResult result)
    {
        using var doc = JsonDocument.Parse(result.Body!);
        return doc.RootElement.GetProperty("error").GetString()!;
    }

    private static string HashToken(string token)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static DefaultHttpContext NewContext(IServiceProvider? provider, string? origin)
    {
        var ctx = new DefaultHttpContext();
        if (provider is not null)
            ctx.RequestServices = provider;
        ctx.Response.Body = new MemoryStream();
        if (origin is not null)
            ctx.Request.Headers["Origin"] = origin;
        return ctx;
    }

    private static async Task<Fixture> CreateFixtureAsync(Action<AuthCenterOptions>? configureOptions = null)
    {
        var options = new AuthCenterOptions { Issuer = Issuer, OAuth = new OAuthProtocolOptions() };
        configureOptions?.Invoke(options);

        var time = new MutableTimeProvider(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));
        var keyRingProvider = new AuthCenterSigningKeyRingProvider(Options.Create(options), time);
        var ring = keyRingProvider.Ring;
        var rateLimit = new MemoryRateLimitCheck();
        var sink = new OAuthClientAdminServiceTests.CapturingSecurityLogSink();

        var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql, withTransactionManager: true, register: (services, u) =>
        {
            services.AddSingleton<IOptions<AuthCenterOptions>>(Options.Create(options));
            services.AddSingleton<TimeProvider>(time);
            services.AddSingleton<IAuthCenterOAuthClientRegistry>(_ => new OAuthClientRegistryAdapter(u));
            services.AddSingleton<IAuthCenterOAuthAuthorizationCodeStore>(_ => new OAuthAuthorizationCodeStoreAdapter(u, time));
            services.AddSingleton<IAuthCenterOAuthSessionStore>(_ => new OAuthSessionStoreAdapter(u, Options.Create(options), time));
            services.AddSingleton<IAuthCenterOAuthRefreshTokenStore>(_ => new OAuthRefreshTokenStoreAdapter(u, time));
            services.AddSingleton<IAuthCenterOAuthUserClaimsProvider>(_ => new FakeClaimsProvider());
            services.AddSingleton<ISecurityLogSink>(sink);
        });

        var fixture = new Fixture
        {
            User = user,
            Fsql = fsql,
            Options = options,
            Time = time,
            Ring = ring,
            RateLimit = rateLimit,
            Sink = sink,
            Service = new AuthCenterOAuthTokenService(
                user,
                Options.Create(options),
                ring,
                rateLimit,
                time,
                NullLogger<AuthCenterOAuthTokenService>.Instance),
        };
        fixture.RefreshStore = user.ServiceProvider!.GetRequiredService<IAuthCenterOAuthRefreshTokenStore>();

        await fixture.SeedClientAsync("c1", confidential: true, secret: "secret",
            methods: "[\"client_secret_basic\",\"client_secret_post\"]",
            grants: "[\"authorization_code\",\"refresh_token\",\"client_credentials\"]",
            scopes: "[\"openid\",\"profile\",\"api\"]", audiences: "[\"api-1\"]");
        await fixture.SeedClientAsync("pub", confidential: false, secret: null,
            methods: "[\"none\"]",
            grants: "[\"authorization_code\"]",
            scopes: "[\"openid\",\"profile\"]", audiences: "[]");
        await fixture.SeedClientAsync("pub-cc", confidential: false, secret: null,
            methods: "[\"none\"]",
            grants: "[\"client_credentials\"]",
            scopes: "[\"openid\"]", audiences: "[\"api-1\"]");
        await fixture.SeedClientAsync("basic-only", confidential: true, secret: "secret",
            methods: "[\"client_secret_basic\"]",
            grants: "[\"authorization_code\"]",
            scopes: "[\"openid\"]", audiences: "[]");
        await fixture.SeedClientAsync("disabled", confidential: true, secret: "secret",
            methods: "[\"client_secret_basic\",\"client_secret_post\"]",
            grants: "[\"authorization_code\"]",
            scopes: "[\"openid\"]", audiences: "[]", enabled: false);
        // invalid_client_configuration：Public 配 SecretHash / Confidential 缺 SecretHash（直接写库绕过写路径校验）
        await fixture.SeedClientAsync("pub-bogus", confidential: false, secret: "x",
            methods: "[\"none\"]", grants: "[\"authorization_code\"]",
            scopes: "[\"openid\"]", audiences: "[]");
        await fixture.SeedClientAsync("conf-nosecret", confidential: true, secret: null,
            methods: "[\"client_secret_post\"]", grants: "[\"authorization_code\"]",
            scopes: "[\"openid\"]", audiences: "[]");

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
        public required OAuthClientAdminServiceTests.CapturingSecurityLogSink Sink { get; init; }
        public required AuthCenterOAuthTokenService Service { get; init; }
        public IAuthCenterOAuthRefreshTokenStore RefreshStore { get; set; } = null!;

        public Task SeedClientAsync(
            string clientId, bool confidential, string? secret, string methods, string grants,
            string scopes, string audiences, bool enabled = true)
            => User.Use<OAuthClientEntityDataService>().EntityCreateAsync(new OAuthClientEntity
            {
                ClientId = clientId,
                ClientType = confidential ? 1 : 2,
                SecretHash = secret is null ? null : OAuthClientSecretHasher.Hash(secret),
                AuthMethods = methods,
                RedirectUris = "[\"https://client.example.com/cb\"]",
                PostLogoutRedirectUris = "[]",
                GrantTypes = grants,
                Scopes = scopes,
                Audiences = audiences,
                RequirePkce = true,
                Trusted = true,
                IsEnabled = enabled,
            }, Ct);

        public Task SaveSessionAsync(string sessionId, string subject)
            => User.Use<IAuthCenterOAuthSessionStore>().SaveAsync(
                new OidcSession(sessionId, subject, Time.Now, ["pwd"], "urn:tk:acr:password", Time.Now), Ct);

        public async Task<string> IssueCodeAsync(
            string clientId = ClientId,
            string subject = "u-1",
            string? scope = "openid profile",
            string? nonce = "nonce-1",
            string? sessionId = "sid-1")
        {
            var keys = await Ring.GetKeysAsync(Ct);
            var serverOptions = AuthCenterOAuthProtocolService.BuildServerOptions(
                Options, keys.Select(k => k.Algorithm).ToArray());
            var handler = new AuthorizationCodeHandler(
                User.Use<IAuthCenterOAuthAuthorizationCodeStore>(), serverOptions, Time);
            var issued = await handler.IssueAsync(new AuthorizationCodeIssueRequest(
                ClientId: clientId,
                Subject: subject,
                RedirectUri: RedirectUri,
                Scope: scope,
                Nonce: nonce,
                CodeChallenge: Challenge,
                CodeChallengeMethod: "S256",
                SessionId: sessionId,
                AuthTime: Time.Now,
                Amr: ["pwd"],
                Acr: "urn:tk:acr:password"), Ct);
            return issued.Code;
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeClaimsProvider : IAuthCenterOAuthUserClaimsProvider
    {
        public Task<IReadOnlyDictionary<string, object?>> GetIdTokenClaimsAsync(
            string subject, IReadOnlyCollection<string> grantedScopes, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?>());

        public Task<IReadOnlyDictionary<string, object?>> GetUserInfoClaimsAsync(
            string subject, IReadOnlyCollection<string> grantedScopes, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?>());

        public IReadOnlyDictionary<string, IReadOnlyCollection<string>> GetScopeClaimMapping()
            => new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
    }
}
