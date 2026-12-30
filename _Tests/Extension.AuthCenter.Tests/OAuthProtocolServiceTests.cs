using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Utility.OAuthClient;
using TKW.Framework.Utility.OAuthServer;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>v0.28.0 §4.8/§5 OAuth 协议门面单测（Discovery/JWKS/UserInfo/Introspect/Revoke/EndSession、限流、公共客户端拒绝、错误映射）。</summary>
public class OAuthProtocolServiceTests
{
    private const string Issuer = "https://auth.example.com/auth";

    // ── Discovery ──

    [Fact]
    public async Task Discovery_All2aEndpointsEnabled_EmitsOnly2aFields_WithIssuerBasedUrls()
    {
        var f = CreateFixture();
        var result = await f.Service.GetDiscoveryAsync("1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        var root = doc.RootElement;
        Assert.Equal(Issuer, root.GetProperty("issuer").GetString());
        Assert.Equal(Issuer + "/jwks", root.GetProperty("jwks_uri").GetString());
        Assert.Equal(Issuer + "/userinfo", root.GetProperty("userinfo_endpoint").GetString());
        Assert.Equal(Issuer + "/introspect", root.GetProperty("introspection_endpoint").GetString());
        Assert.Equal(Issuer + "/revoke", root.GetProperty("revocation_endpoint").GetString());
        Assert.Equal(Issuer + "/end_session", root.GetProperty("end_session_endpoint").GetString());
        Assert.Equal(new[] { "public" }, Strings(root.GetProperty("subject_types_supported")));

        var scopes = Strings(root.GetProperty("scopes_supported"));
        Assert.Contains("openid", scopes);
        Assert.Contains("profile", scopes);
        Assert.Contains("email", scopes);
        var claims = Strings(root.GetProperty("claims_supported"));
        Assert.Contains("sub", claims);
        Assert.Contains("name", claims);
        Assert.Contains("picture", claims);
        Assert.Contains("email", claims);
        Assert.Contains("email_verified", claims);

        // 2a 不输出 2b 字段（不伪造端点/能力）
        foreach (var absent in new[]
                 {
                     "authorization_endpoint", "token_endpoint", "response_types_supported", "grant_types_supported",
                     "code_challenge_methods_supported", "token_endpoint_auth_methods_supported",
                     "id_token_signing_alg_values_supported", "response_modes_supported"
                 })
        {
            Assert.False(root.TryGetProperty(absent, out _), $"Discovery 不应输出 2b 字段 {absent}");
        }
    }

    [Fact]
    public async Task Discovery_DisabledEndpointSwitches_OmitCorrespondingFields()
    {
        var f = CreateFixture(configureEndpoints: e =>
        {
            e.JwksEndpointEnabled = false;
            e.UserInfoEndpointEnabled = false;
            e.IntrospectEndpointEnabled = false;
            e.RevokeEndpointEnabled = false;
            e.EndSessionEndpointEnabled = false;
        });

        var result = await f.Service.GetDiscoveryAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        var root = doc.RootElement;
        Assert.Equal(Issuer, root.GetProperty("issuer").GetString());
        foreach (var absent in new[] { "jwks_uri", "userinfo_endpoint", "introspection_endpoint", "revocation_endpoint", "end_session_endpoint" })
            Assert.False(root.TryGetProperty(absent, out _), absent);
        Assert.True(root.TryGetProperty("subject_types_supported", out _));
    }

    [Fact]
    public async Task Discovery_RateLimited_Returns429_TemporarilyUnavailable_WithRetryAfter()
    {
        var f = CreateFixture(configureOptions: o => o.OAuth.RateLimits.DiscoveryPerMinutePerIp = 1);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(200, (await f.Service.GetDiscoveryAsync("1.2.3.4", ct)).StatusCode);
        var limited = await f.Service.GetDiscoveryAsync("1.2.3.4", ct);

        Assert.Equal(429, limited.StatusCode);
        Assert.True(limited.RetryAfterSeconds.HasValue);
        Assert.True(limited.RetryAfterSeconds is >= 1);
        using var doc = JsonDocument.Parse(limited.Body!);
        Assert.Equal("temporarily_unavailable", doc.RootElement.GetProperty("error").GetString());
        Assert.Equal("rate limit exceeded", doc.RootElement.GetProperty("error_description").GetString());
    }

    [Fact]
    public async Task Discovery_InvalidIssuer_ConvergesTo500ServerError()
    {
        var f = CreateFixture(configureOptions: o => o.Issuer = "http://auth.example.com/auth");

        var result = await f.Service.GetDiscoveryAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(500, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        Assert.Equal("server_error", doc.RootElement.GetProperty("error").GetString());
        Assert.False(doc.RootElement.TryGetProperty("error_description", out _));
    }

    // ── JWKS ──

    [Fact]
    public async Task Jwks_ReturnsActiveAndPassivePublicKeys_NoPrivateParameters()
    {
        var dir = OAuthTestSupport.NewTempDir();
        var (ecPath, _) = OAuthTestSupport.WriteEcKey(dir, "es-key");
        var f = CreateFixture(configureOptions: o => o.SigningKeys.Add(
            new SigningKeyConfig { Kid = "es-key", PrivateKeyPath = ecPath, Alg = "ES256" }));
        var ct = TestContext.Current.CancellationToken;

        var result = await f.Service.GetJwksAsync(null, ct);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        var keys = doc.RootElement.GetProperty("keys").EnumerateArray().ToArray();
        Assert.Equal(2, keys.Length);
        var rsa = keys.Single(k => k.GetProperty("kid").GetString() == "test-key-1");
        Assert.Equal("RSA", rsa.GetProperty("kty").GetString());
        Assert.Equal("RS256", rsa.GetProperty("alg").GetString());
        Assert.Equal("sig", rsa.GetProperty("use").GetString());
        Assert.False(string.IsNullOrEmpty(rsa.GetProperty("n").GetString()));
        Assert.False(string.IsNullOrEmpty(rsa.GetProperty("e").GetString()));
        Assert.False(rsa.TryGetProperty("d", out _));
        var ec = keys.Single(k => k.GetProperty("kid").GetString() == "es-key");
        Assert.Equal("EC", ec.GetProperty("kty").GetString());
        Assert.Equal("P-256", ec.GetProperty("crv").GetString());
        Assert.Equal("ES256", ec.GetProperty("alg").GetString());
        Assert.False(string.IsNullOrEmpty(ec.GetProperty("x").GetString()));
        Assert.False(string.IsNullOrEmpty(ec.GetProperty("y").GetString()));
        Assert.False(ec.TryGetProperty("d", out _));
    }

    [Fact]
    public async Task Jwks_RateLimited_Returns429()
    {
        var f = CreateFixture(configureOptions: o => o.OAuth.RateLimits.JwksPerMinutePerIp = 1);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(200, (await f.Service.GetJwksAsync("1.2.3.4", ct)).StatusCode);
        var limited = await f.Service.GetJwksAsync("1.2.3.4", ct);
        Assert.Equal(429, limited.StatusCode);
        Assert.True(limited.RetryAfterSeconds.HasValue);
    }

    // ── UserInfo ──

    [Fact]
    public async Task UserInfo_MissingToken_Returns400InvalidRequest_WithWwwAuthenticate()
    {
        var f = CreateFixture();

        var result = await f.Service.GetUserInfoAsync(null, null, TestContext.Current.CancellationToken);

        Assert.Equal(400, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        Assert.Equal("invalid_request", doc.RootElement.GetProperty("error").GetString());
        Assert.NotNull(result.WwwAuthenticate);
        Assert.StartsWith("Bearer ", result.WwwAuthenticate);
        Assert.Contains("invalid_request", result.WwwAuthenticate);
    }

    [Fact]
    public async Task UserInfo_InvalidToken_Returns401InvalidToken_WithWwwAuthenticate()
    {
        var f = CreateFixture();

        var result = await f.Service.GetUserInfoAsync("not-a-jwt", null, TestContext.Current.CancellationToken);

        Assert.Equal(401, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        Assert.Equal("invalid_token", doc.RootElement.GetProperty("error").GetString());
        Assert.NotNull(result.WwwAuthenticate);
        Assert.Contains("invalid_token", result.WwwAuthenticate);
    }

    [Fact]
    public async Task UserInfo_ValidToken_Returns200Claims_WithSubFromAccessToken()
    {
        var f = CreateFixture();
        var token = await SignAccessTokenAsync(f.Ring, Issuer, "u-1", "openid profile");

        var result = await f.Service.GetUserInfoAsync(token, null, TestContext.Current.CancellationToken);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        var root = doc.RootElement;
        Assert.Equal("u-1", root.GetProperty("sub").GetString());
        Assert.Equal("Alice", root.GetProperty("name").GetString());
        Assert.Equal("u-1", f.Claims.LastSubject);
        Assert.Contains("openid", f.Claims.LastScopes!);
        Assert.Contains("profile", f.Claims.LastScopes!);
    }

    [Fact]
    public async Task UserInfo_MissingOpenIdScope_Returns403InsufficientScope()
    {
        var f = CreateFixture();
        var token = await SignAccessTokenAsync(f.Ring, Issuer, "u-1", "profile");

        var result = await f.Service.GetUserInfoAsync(token, null, TestContext.Current.CancellationToken);

        Assert.Equal(403, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        Assert.Equal("insufficient_scope", doc.RootElement.GetProperty("error").GetString());
        Assert.Contains("insufficient_scope", result.WwwAuthenticate);
        Assert.Null(f.Claims.LastSubject);
    }

    [Fact]
    public async Task UserInfo_InactiveToken_Returns401InvalidToken()
    {
        var f = CreateFixture();
        f.Inspector.Active = false;
        var token = await SignAccessTokenAsync(f.Ring, Issuer, "u-1", "openid");

        var result = await f.Service.GetUserInfoAsync(token, null, TestContext.Current.CancellationToken);

        Assert.Equal(401, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        Assert.Equal("invalid_token", doc.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task UserInfo_RateLimitedByIp_Returns429()
    {
        var accessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext { Connection = { RemoteIpAddress = IPAddress.Parse("203.0.113.9") } },
        };
        var f = CreateFixture(
            configureOptions: o => o.OAuth.RateLimits.UserInfoPerMinutePerIp = 1,
            httpContextAccessor: accessor);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(400, (await f.Service.GetUserInfoAsync(null, null, ct)).StatusCode);
        var limited = await f.Service.GetUserInfoAsync(null, null, ct);

        Assert.Equal(429, limited.StatusCode);
        Assert.True(limited.RetryAfterSeconds.HasValue);
        using var doc = JsonDocument.Parse(limited.Body!);
        Assert.Equal("temporarily_unavailable", doc.RootElement.GetProperty("error").GetString());
        Assert.Equal("rate limit exceeded", doc.RootElement.GetProperty("error_description").GetString());
    }

    [Fact]
    public async Task UserInfo_ProviderFault_ConvergesTo500ServerError()
    {
        var f = CreateFixture();
        f.Claims.Throw = new OAuthProtocolException("reserved_claim_override", "sensitive detail");
        var token = await SignAccessTokenAsync(f.Ring, Issuer, "u-1", "openid profile");

        var result = await f.Service.GetUserInfoAsync(token, null, TestContext.Current.CancellationToken);

        Assert.Equal(500, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        Assert.Equal("server_error", doc.RootElement.GetProperty("error").GetString());
        Assert.DoesNotContain("sensitive detail", result.Body!);
    }

    // ── Introspect ──

    [Fact]
    public async Task Introspect_ActiveAccessToken_ReturnsActiveTrueFields()
    {
        var f = CreateFixture();
        var token = await SignAccessTokenAsync(f.Ring, Issuer, "u-1", "openid profile");

        var result = await f.Service.IntrospectAsync(
            ClientAuthenticationRequest.Basic("c1", "secret"), token, "access_token", "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        var root = doc.RootElement;
        Assert.True(root.GetProperty("active").GetBoolean());
        Assert.Equal("c1", root.GetProperty("client_id").GetString());
        Assert.Equal("u-1", root.GetProperty("sub").GetString());
        Assert.Equal(Issuer, root.GetProperty("iss").GetString());
        Assert.Equal("openid profile", root.GetProperty("scope").GetString());
        Assert.Equal("Bearer", root.GetProperty("token_type").GetString());
        Assert.Equal(new[] { "c1" }, Strings(root.GetProperty("aud")));
        Assert.True(root.GetProperty("exp").GetInt64() > 0);
        Assert.True(root.GetProperty("iat").GetInt64() > 0);
        Assert.False(string.IsNullOrEmpty(root.GetProperty("jti").GetString()));
    }

    [Fact]
    public async Task Introspect_InactiveOpaqueToken_ReturnsOnlyActiveFalse()
    {
        var f = CreateFixture();

        var result = await f.Service.IntrospectAsync(
            ClientAuthenticationRequest.Post("c1", "secret"), "unknown-opaque-token", null, "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(200, result.StatusCode);
        Assert.Equal("{\"active\":false}", result.Body);
    }

    [Fact]
    public async Task Introspect_ClientAuthFailure_Returns401InvalidClient_BasicChallenge_AndAuditsWithoutSecret()
    {
        var f = CreateFixture();

        var result = await f.Service.IntrospectAsync(
            ClientAuthenticationRequest.Basic("c1", "wrong-secret"), "any", null, "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(401, result.StatusCode);
        Assert.Equal("{\"error\":\"invalid_client\"}", result.Body);
        Assert.Equal("Basic realm=\"authcenter\"", result.WwwAuthenticate);
        var log = Assert.Single(f.Sink.Entries);
        Assert.Equal(SecurityLogEventTypes.ClientAuthFailed, log.EventType);
        Assert.Equal("Failed", log.Result);
        Assert.Equal("1.2.3.4", log.IpAddress);
        Assert.DoesNotContain("wrong-secret", log.Detail ?? "");
        Assert.DoesNotContain("wrong-secret", log.Detail ?? "x");
    }

    [Fact]
    public async Task Introspect_PublicClient_Rejected401_WithoutCallingHandler()
    {
        var f = CreateFixture();

        var result = await f.Service.IntrospectAsync(
            ClientAuthenticationRequest.Post("pub"), "any-token", null, "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(401, result.StatusCode);
        Assert.Equal("{\"error\":\"invalid_client\"}", result.Body);
        Assert.Equal("Basic realm=\"authcenter\"", result.WwwAuthenticate);
        Assert.Equal(0, f.Inspector.InspectCalls);
        Assert.Contains(f.Sink.Entries, e => e.EventType == SecurityLogEventTypes.ClientAuthFailed && e.UserName == "pub");
    }

    [Fact]
    public async Task Introspect_MissingToken_Returns400InvalidRequest()
    {
        var f = CreateFixture();

        var result = await f.Service.IntrospectAsync(
            ClientAuthenticationRequest.Post("c1", "secret"), null, null, "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(400, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        Assert.Equal("invalid_request", doc.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Introspect_RateLimitedByClientId_Returns429()
    {
        var f = CreateFixture(configureOptions: o => o.OAuth.RateLimits.IntrospectPerMinutePerClient = 1);
        var ct = TestContext.Current.CancellationToken;
        var auth = ClientAuthenticationRequest.Basic("c1", "secret");

        Assert.Equal(200, (await f.Service.IntrospectAsync(auth, "unknown", null, "1.2.3.4", ct)).StatusCode);
        var limited = await f.Service.IntrospectAsync(auth, "unknown", null, "1.2.3.4", ct);
        Assert.Equal(429, limited.StatusCode);
        Assert.True(limited.RetryAfterSeconds.HasValue);
        using var doc = JsonDocument.Parse(limited.Body!);
        Assert.Equal("temporarily_unavailable", doc.RootElement.GetProperty("error").GetString());
    }

    // ── Revoke ──

    [Fact]
    public async Task Revoke_UnknownToken_Returns200EmptyBody_AndAuditsTokenRevoked()
    {
        var f = CreateFixture();

        var result = await f.Service.RevokeAsync(
            ClientAuthenticationRequest.Basic("c1", "secret"), "unknown-opaque", null, "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(200, result.StatusCode);
        Assert.Null(result.Body);
        var log = Assert.Single(f.Sink.Entries);
        Assert.Equal(SecurityLogEventTypes.TokenRevoked, log.EventType);
        Assert.Equal("c1", log.UserName);
        Assert.Equal("Success", log.Result);
        Assert.DoesNotContain("unknown-opaque", log.Detail ?? "");
    }

    [Fact]
    public async Task Revoke_AccessTokenOfClient_RevokesJtiViaInspector()
    {
        var f = CreateFixture();
        var token = await SignAccessTokenAsync(f.Ring, Issuer, "u-1", "openid", "c1");

        var result = await f.Service.RevokeAsync(
            ClientAuthenticationRequest.Post("c1", "secret"), token, "access_token", "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(200, result.StatusCode);
        var revoked = Assert.Single(f.Inspector.Revoked);
        Assert.Equal("revoked_by_client", revoked.Reason);
        Assert.False(string.IsNullOrEmpty(revoked.Jti));
        Assert.True(revoked.ExpiresAt > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Revoke_RefreshTokenOfClient_RevokesWholeFamily()
    {
        var f = CreateFixture();
        var refreshToken = "refresh-token-1";
        f.RefreshTokens.Seed(refreshToken, new RefreshTokenRecord(
            TokenHash: HashToken(refreshToken),
            FamilyId: "fam-1",
            ClientId: "c1",
            Subject: "u-1",
            Scope: "openid",
            SessionId: null,
            IssuedAt: DateTimeOffset.UtcNow,
            ExpiresAt: DateTimeOffset.UtcNow.AddDays(7),
            ConsumedAt: null,
            ReplacedByHash: null));

        var result = await f.Service.RevokeAsync(
            ClientAuthenticationRequest.Post("c1", "secret"), refreshToken, "refresh_token", "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(200, result.StatusCode);
        var revoked = Assert.Single(f.RefreshTokens.RevokedFamilies);
        Assert.Equal("fam-1", revoked.FamilyId);
        Assert.Equal(RefreshTokenRevokedReason.RevokedByClient, revoked.Reason);
    }

    [Fact]
    public async Task Revoke_PublicClient_Rejected401_WithoutRevoking()
    {
        var f = CreateFixture();

        var result = await f.Service.RevokeAsync(
            ClientAuthenticationRequest.Post("pub"), "unknown", null, "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(401, result.StatusCode);
        Assert.Equal("{\"error\":\"invalid_client\"}", result.Body);
        Assert.Equal("Basic realm=\"authcenter\"", result.WwwAuthenticate);
        Assert.Empty(f.Inspector.Revoked);
        Assert.Empty(f.RefreshTokens.RevokedFamilies);
        Assert.Contains(f.Sink.Entries, e => e.EventType == SecurityLogEventTypes.ClientAuthFailed && e.UserName == "pub");
    }

    [Fact]
    public async Task Revoke_MissingToken_Returns400InvalidRequest()
    {
        var f = CreateFixture();

        var result = await f.Service.RevokeAsync(
            ClientAuthenticationRequest.Post("c1", "secret"), " ", null, "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(400, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        Assert.Equal("invalid_request", doc.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Revoke_RateLimitedByClientId_Returns429()
    {
        var f = CreateFixture(configureOptions: o => o.OAuth.RateLimits.RevokePerMinutePerClient = 1);
        var ct = TestContext.Current.CancellationToken;
        var auth = ClientAuthenticationRequest.Basic("c1", "secret");

        Assert.Equal(200, (await f.Service.RevokeAsync(auth, "unknown", null, "1.2.3.4", ct)).StatusCode);
        var limited = await f.Service.RevokeAsync(auth, "unknown", null, "1.2.3.4", ct);
        Assert.Equal(429, limited.StatusCode);
        Assert.True(limited.RetryAfterSeconds.HasValue);
    }

    // ── EndSession ──

    [Fact]
    public async Task EndSession_ValidHintWithWhitelistedRedirect_Returns302WithLocationAndState_DeletesSession()
    {
        var f = CreateFixture();
        var idToken = await SignIdTokenAsync(f.Ring, Issuer, "u-1", "c1", sid: "sid-1", expired: true);

        var result = await f.Service.EndSessionAsync(
            idToken, "https://client.example.com/logout", "abc123", "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(302, result.StatusCode);
        Assert.Null(result.Body);
        Assert.NotNull(result.Headers);
        Assert.Equal("https://client.example.com/logout?state=abc123", result.Headers!["Location"]);
        Assert.Contains("sid-1", f.Sessions.DeletedSessionIds);
    }

    [Fact]
    public async Task EndSession_PreservesExistingQueryString_AndDeletesBySubjectWhenNoSid()
    {
        var f = CreateFixture();
        var idToken = await SignIdTokenAsync(f.Ring, Issuer, "u-2", "c1", sid: null);

        var result = await f.Service.EndSessionAsync(
            idToken, "https://client.example.com/logout?foo=1", "s t", "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(302, result.StatusCode);
        Assert.Equal("https://client.example.com/logout?foo=1&state=s%20t", result.Headers!["Location"]);
        Assert.Contains("u-2", f.Sessions.DeletedSubjects);
    }

    [Fact]
    public async Task UserInfo_RateLimit_PartitionsByExplicitRemoteIp_WithoutAccessor()
    {
        var f = CreateFixture(configureOptions: o => o.OAuth.RateLimits.UserInfoPerMinutePerIp = 1);
        var ct = TestContext.Current.CancellationToken;

        // P2-3：remoteIp 由 Web 层显式传入（无 IHttpContextAccessor 也可正确分区）
        Assert.Equal(400, (await f.Service.GetUserInfoAsync(null, "203.0.113.1", ct)).StatusCode);
        var limited = await f.Service.GetUserInfoAsync(null, "203.0.113.1", ct);
        Assert.Equal(429, limited.StatusCode);
        // 另一 IP 不受影响
        Assert.Equal(400, (await f.Service.GetUserInfoAsync(null, "203.0.113.2", ct)).StatusCode);
    }

    [Fact]
    public async Task RejectClientAuthentication_AppliesIpRateLimit_AndAuditsClientAuthFailed()
    {
        var f = CreateFixture(configureOptions: o => o.OAuth.RateLimits.AuthFailurePerMinutePerIp = 1);
        var ct = TestContext.Current.CancellationToken;

        var first = await f.Service.RejectClientAuthenticationAsync("introspect", "198.51.100.7", ct: ct);
        Assert.Equal(401, first.StatusCode);
        Assert.Equal("{\"error\":\"invalid_client\"}", first.Body);
        Assert.Equal("Basic realm=\"authcenter\"", first.WwwAuthenticate);
        Assert.Contains(f.Sink.Entries, e =>
            e.EventType == SecurityLogEventTypes.ClientAuthFailed
            && e.Detail != null && e.Detail.Contains("reason=invalid_basic", StringComparison.Ordinal)
            && e.Detail.Contains("endpoint=introspect", StringComparison.Ordinal));

        var second = await f.Service.RejectClientAuthenticationAsync("introspect", "198.51.100.7", ct: ct);
        Assert.Equal(429, second.StatusCode);
        Assert.True(second.RetryAfterSeconds.HasValue);
        Assert.Contains(f.Sink.Entries, e =>
            e.EventType == SecurityLogEventTypes.ClientAuthFailed
            && e.Detail != null && e.Detail.Contains("reason=rate_limited", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EndSession_NoPostLogoutRedirect_Returns200LoggedOutBody_DeletesSession_AndAuditsSessionTerminated()
    {
        var f = CreateFixture();
        var idToken = await SignIdTokenAsync(f.Ring, Issuer, "u-3", "c1", sid: "sid-3");

        var result = await f.Service.EndSessionAsync(idToken, null, null, "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(200, result.StatusCode);
        Assert.Equal("{\"logged_out\":true}", result.Body);
        Assert.Contains("sid-3", f.Sessions.DeletedSessionIds);
        // P2-1：登出删除会话后写 SessionTerminated 审计（不记 token 原文）
        Assert.Contains(f.Sink.Entries, e =>
            e.EventType == SecurityLogEventTypes.SessionTerminated
            && e.Detail != null && e.Detail.Contains("sid=sid-3", StringComparison.Ordinal)
            && e.Detail.Contains("client_id=c1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EndSession_MissingOrInvalidHint_Returns400_WithoutDeletingSession()
    {
        var f = CreateFixture();
        var ct = TestContext.Current.CancellationToken;

        var missing = await f.Service.EndSessionAsync(null, null, null, "1.2.3.4", ct);
        Assert.Equal(400, missing.StatusCode);
        using (var doc = JsonDocument.Parse(missing.Body!))
            Assert.Equal("invalid_request", doc.RootElement.GetProperty("error").GetString());

        var garbage = await f.Service.EndSessionAsync("not-a-jwt", "https://client.example.com/logout", "s", "1.2.3.4", ct);
        Assert.Equal(400, garbage.StatusCode);
        Assert.Null(garbage.Headers);
        Assert.Empty(f.Sessions.DeletedSessionIds);
        Assert.Empty(f.Sessions.DeletedSubjects);
    }

    [Fact]
    public async Task EndSession_UnregisteredRedirect_Returns400_WithoutDeletingSession()
    {
        var f = CreateFixture();
        var idToken = await SignIdTokenAsync(f.Ring, Issuer, "u-4", "c1", sid: "sid-4");

        var result = await f.Service.EndSessionAsync(
            idToken, "https://evil.example.com/logout", "s", "1.2.3.4", TestContext.Current.CancellationToken);

        Assert.Equal(400, result.StatusCode);
        Assert.Null(result.Headers);
        Assert.Empty(f.Sessions.DeletedSessionIds);
    }

    [Fact]
    public async Task EndSession_RateLimitedByIp_Returns429()
    {
        var f = CreateFixture(configureOptions: o => o.OAuth.RateLimits.EndSessionPerMinutePerIp = 1);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(400, (await f.Service.EndSessionAsync(null, null, null, "1.2.3.4", ct)).StatusCode);
        var limited = await f.Service.EndSessionAsync(null, null, null, "1.2.3.4", ct);
        Assert.Equal(429, limited.StatusCode);
        Assert.True(limited.RetryAfterSeconds.HasValue);
        using var doc = JsonDocument.Parse(limited.Body!);
        Assert.Equal("temporarily_unavailable", doc.RootElement.GetProperty("error").GetString());
    }

    // ── BuildServerOptions mapping ──

    [Fact]
    public void BuildServerOptions_MapsLifetimesAndDerivesAlgorithms()
    {
        var options = new AuthCenterOptions { Issuer = Issuer };
        options.OAuth.ClockSkewSeconds = 45;
        options.OAuth.AuthorizationCodeLifetimeSeconds = 90;
        options.OAuth.AccessTokenLifetimeSeconds = 600;
        options.OAuth.IdTokenLifetimeSeconds = 700;
        options.OAuth.RefreshTokenLifetimeDays = 10;
        options.OAuth.RefreshTokenFamilyLifetimeDays = 20;

        var server = AuthCenterOAuthProtocolService.BuildServerOptions(options, new[] { "ES256", "RS256", "RS256", "HS256" });

        Assert.Equal(Issuer, server.Issuer.AbsoluteUri);
        Assert.Equal(TimeSpan.FromSeconds(45), server.ClockSkew);
        Assert.Equal(TimeSpan.FromSeconds(90), server.AuthorizationCodeLifetime);
        Assert.Equal(TimeSpan.FromSeconds(600), server.AccessTokenLifetime);
        Assert.Equal(TimeSpan.FromSeconds(700), server.IdTokenLifetime);
        Assert.Equal(TimeSpan.FromDays(10), server.RefreshTokenLifetime);
        Assert.Equal(TimeSpan.FromDays(20), server.RefreshTokenFamilyLifetime);
        Assert.Equal(new[] { "ES256", "RS256" }, server.SigningAlgorithms);
    }

    // ── Fixture / helpers ──

    private static string[] Strings(JsonElement array)
        => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    private static string HashToken(string token)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static async Task<string> SignJwtAsync(ISigningKeyRing ring, string typ, Action<Utf8JsonWriter> writeClaims)
    {
        using var handle = await ring.GetActiveSigningKeyAsync("RS256", TestContext.Current.CancellationToken);
        var header = $"{{\"alg\":\"{handle.Algorithm}\",\"typ\":\"{typ}\",\"kid\":\"{handle.Kid}\"}}";
        var payload = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(payload))
        {
            writer.WriteStartObject();
            writeClaims(writer);
            writer.WriteEndObject();
        }
        var headerPayload = TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes(header))
            + "." + TokenService.Base64UrlEncode(payload.WrittenSpan.ToArray());
        var signature = await handle.SignAsync(Encoding.ASCII.GetBytes(headerPayload), TestContext.Current.CancellationToken);
        return headerPayload + "." + TokenService.Base64UrlEncode(signature);
    }

    private static Task<string> SignAccessTokenAsync(
        ISigningKeyRing ring, string issuer, string subject, string? scope, string clientId = "c1", string? sid = null)
        => SignJwtAsync(ring, "at+jwt", writer =>
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            writer.WriteString("iss", issuer);
            writer.WriteStartArray("aud");
            writer.WriteStringValue(clientId);
            writer.WriteEndArray();
            writer.WriteString("sub", subject);
            writer.WriteNumber("iat", now);
            writer.WriteNumber("nbf", now);
            writer.WriteNumber("exp", now + 600);
            writer.WriteString("jti", "jti-" + Guid.NewGuid().ToString("N"));
            if (scope is not null)
                writer.WriteString("scope", scope);
            writer.WriteString("client_id", clientId);
            if (sid is not null)
                writer.WriteString("sid", sid);
        });

    private static Task<string> SignIdTokenAsync(
        ISigningKeyRing ring, string issuer, string subject, string clientId, string? sid = null, bool expired = false)
        => SignJwtAsync(ring, "JWT", writer =>
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            writer.WriteString("iss", issuer);
            writer.WriteString("sub", subject);
            writer.WriteStartArray("aud");
            writer.WriteStringValue(clientId);
            writer.WriteEndArray();
            writer.WriteNumber("exp", expired ? now - 3600 : now + 600);
            writer.WriteNumber("iat", expired ? now - 7200 : now);
            writer.WriteNumber("auth_time", expired ? now - 7200 : now);
            if (sid is not null)
                writer.WriteString("sid", sid);
        });

    private static ProtocolFixture CreateFixture(
        Action<AuthCenterOptions>? configureOptions = null,
        Action<AuthCenterEndpointOptions>? configureEndpoints = null,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        var options = AuthenticationTestHost.CreateOptions(issuer: Issuer);
        configureOptions?.Invoke(options);
        var provider = new AuthCenterSigningKeyRingProvider(Options.Create(options));
        var ring = provider.Ring;

        var endpointOptions = new AuthCenterEndpointOptions
        {
            OAuthProtocolEndpointsEnabled = true,
            DiscoveryEndpointEnabled = true,
            JwksEndpointEnabled = true,
            UserInfoEndpointEnabled = true,
            IntrospectEndpointEnabled = true,
            RevokeEndpointEnabled = true,
            EndSessionEndpointEnabled = true,
        };
        configureEndpoints?.Invoke(endpointOptions);

        var registry = new FakeClientRegistry();
        registry.Add(new TestOAuthClient());
        registry.Add(new TestOAuthClient
        {
            ClientId = "pub",
            ClientType = OAuthClientType.Public,
            Credential = new OAuthClientCredential(new[] { OAuthClientAuthMethod.None }, null),
        });

        var claims = new FakeClaimsProvider();
        var refreshTokens = new FakeRefreshTokenStore();
        var sessions = new FakeSessionStore();
        var inspector = new FakeTokenStateInspector();
        var sink = new OAuthClientAdminServiceTests.CapturingSecurityLogSink();
        var (_, stub) = OAuthTestSupport.CreateHost((services, _) =>
        {
            services.AddSingleton<IAuthCenterOAuthClientRegistry>(registry);
            services.AddSingleton<IAuthCenterOAuthUserClaimsProvider>(claims);
            services.AddSingleton<IAuthCenterOAuthRefreshTokenStore>(refreshTokens);
            services.AddSingleton<IAuthCenterOAuthSessionStore>(sessions);
            services.AddSingleton<IAuthCenterOAuthTokenStateInspector>(inspector);
            services.AddSingleton<ISecurityLogSink>(sink);
        });

        var rateLimit = new MemoryRateLimitCheck();
        var service = new AuthCenterOAuthProtocolService(
            stub,
            Options.Create(options),
            ring,
            rateLimit,
            endpointOptions: Options.Create(endpointOptions),
            httpContextAccessor: httpContextAccessor,
            logger: NullLogger<AuthCenterOAuthProtocolService>.Instance);

        return new ProtocolFixture
        {
            Options = options,
            EndpointOptions = endpointOptions,
            Provider = provider,
            Registry = registry,
            Claims = claims,
            RefreshTokens = refreshTokens,
            Sessions = sessions,
            Inspector = inspector,
            Sink = sink,
            RateLimit = rateLimit,
            Stub = stub,
            Service = service,
        };
    }

    private sealed class ProtocolFixture
    {
        public AuthCenterOptions Options { get; init; } = null!;
        public AuthCenterEndpointOptions EndpointOptions { get; init; } = null!;
        public AuthCenterSigningKeyRingProvider Provider { get; init; } = null!;
        public ISigningKeyRing Ring => Provider.Ring;
        public FakeClientRegistry Registry { get; init; } = null!;
        public FakeClaimsProvider Claims { get; init; } = null!;
        public FakeRefreshTokenStore RefreshTokens { get; init; } = null!;
        public FakeSessionStore Sessions { get; init; } = null!;
        public FakeTokenStateInspector Inspector { get; init; } = null!;
        public OAuthClientAdminServiceTests.CapturingSecurityLogSink Sink { get; init; } = null!;
        public MemoryRateLimitCheck RateLimit { get; init; } = null!;
        public StubDomainUser Stub { get; init; } = null!;
        public AuthCenterOAuthProtocolService Service { get; init; } = null!;
    }

    // ── Fakes ──

    private sealed class TestOAuthClient : IOAuthClient
    {
        public string ClientId { get; init; } = "c1";
        public OAuthClientType ClientType { get; init; } = OAuthClientType.Confidential;

        public OAuthClientCredential Credential { get; init; } =
            new(new[] { OAuthClientAuthMethod.ClientSecretBasic, OAuthClientAuthMethod.ClientSecretPost }, OAuthClientSecretHasher.Hash("secret"));

        public IReadOnlyCollection<Uri> RedirectUris { get; init; } = new[] { new Uri("https://client.example.com/cb") };

        public IReadOnlyCollection<Uri> PostLogoutRedirectUris { get; init; } =
            new[] { new Uri("https://client.example.com/logout"), new Uri("https://client.example.com/logout?foo=1") };

        public IReadOnlyCollection<string> GrantTypes { get; init; } = new[] { "authorization_code", "refresh_token" };
        public IReadOnlyCollection<string> Scopes { get; init; } = new[] { "openid", "profile", "email" };
        public IReadOnlyCollection<string> Audiences { get; init; } = Array.Empty<string>();
        public bool RequirePkce { get; init; } = true;
        public bool IsEnabled { get; init; } = true;
        public bool Trusted { get; init; } = true;
    }

    private sealed class FakeClientRegistry : IAuthCenterOAuthClientRegistry
    {
        private readonly Dictionary<string, IOAuthClient> _clients = new(StringComparer.Ordinal);

        public void Add(IOAuthClient client) => _clients[client.ClientId] = client;

        public Task<IOAuthClient?> FindAsync(string clientId, CancellationToken ct = default)
            => Task.FromResult(_clients.TryGetValue(clientId, out var client) ? client : null);
    }

    private sealed class FakeClaimsProvider : IAuthCenterOAuthUserClaimsProvider
    {
        public Dictionary<string, object?> Claims { get; } = new(StringComparer.Ordinal) { ["name"] = "Alice" };

        public Dictionary<string, IReadOnlyCollection<string>> Mapping { get; } = new(StringComparer.Ordinal)
        {
            ["profile"] = new[] { "name", "picture", "birthdate", "gender" },
            ["email"] = new[] { "email", "email_verified" },
        };

        public Exception? Throw { get; set; }
        public string? LastSubject { get; private set; }
        public IReadOnlyCollection<string>? LastScopes { get; private set; }

        public Task<IReadOnlyDictionary<string, object?>> GetIdTokenClaimsAsync(
            string subject, IReadOnlyCollection<string> grantedScopes, CancellationToken ct = default)
            => GetUserInfoClaimsAsync(subject, grantedScopes, ct);

        public Task<IReadOnlyDictionary<string, object?>> GetUserInfoClaimsAsync(
            string subject, IReadOnlyCollection<string> grantedScopes, CancellationToken ct = default)
        {
            LastSubject = subject;
            LastScopes = grantedScopes;
            if (Throw is not null)
                throw Throw;
            return Task.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(Claims, StringComparer.Ordinal));
        }

        public IReadOnlyDictionary<string, IReadOnlyCollection<string>> GetScopeClaimMapping() => Mapping;
    }

    private sealed class FakeRefreshTokenStore : IAuthCenterOAuthRefreshTokenStore
    {
        private readonly Dictionary<string, RefreshTokenRecord> _byHash = new(StringComparer.Ordinal);
        public List<(string FamilyId, RefreshTokenRevokedReason Reason)> RevokedFamilies { get; } = [];
        public List<(string Subject, string? ClientId)> RevokedSubjects { get; } = [];
        public List<(string SessionId, RefreshTokenRevokedReason Reason)> RevokedSessions { get; } = [];

        public void Seed(string token, RefreshTokenRecord record) => _byHash[HashToken(token)] = record;

        public Task StoreAsync(RefreshTokenRecord record, CancellationToken ct = default)
        {
            _byHash[record.TokenHash] = record;
            return Task.CompletedTask;
        }

        public Task<RefreshTokenRecord?> FindAsync(string tokenHash, CancellationToken ct = default)
            => Task.FromResult(_byHash.TryGetValue(tokenHash, out var record) ? record : null);

        public Task<RefreshTokenRotationOutcome> TryRotateAsync(
            RefreshTokenRecord consumed, RefreshTokenRecord replacement, CancellationToken ct = default)
            => Task.FromResult(new RefreshTokenRotationOutcome(false, null, RefreshTokenRotationConflict.NotFound));

        public Task RevokeFamilyAsync(string familyId, RefreshTokenRevokedReason reason, CancellationToken ct = default)
        {
            RevokedFamilies.Add((familyId, reason));
            return Task.CompletedTask;
        }

        public Task RevokeBySubjectAsync(string subject, string? clientId, CancellationToken ct = default)
        {
            RevokedSubjects.Add((subject, clientId));
            return Task.CompletedTask;
        }

        public Task RevokeBySubjectAsync(string subject, string? clientId, RefreshTokenRevokedReason reason, CancellationToken ct = default)
        {
            RevokedSubjects.Add((subject, clientId));
            return Task.CompletedTask;
        }

        public Task RevokeBySessionAsync(string sessionId, RefreshTokenRevokedReason reason, CancellationToken ct = default)
        {
            RevokedSessions.Add((sessionId, reason));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSessionStore : IAuthCenterOAuthSessionStore
    {
        private readonly Dictionary<string, OidcSession> _sessions = new(StringComparer.Ordinal);
        public List<string> DeletedSessionIds { get; } = [];
        public List<string> DeletedSubjects { get; } = [];

        public Task<OidcSession?> FindAsync(string sessionId, CancellationToken ct = default)
            => Task.FromResult(_sessions.TryGetValue(sessionId, out var session) ? session : null);

        public Task SaveAsync(OidcSession session, CancellationToken ct = default)
        {
            _sessions[session.SessionId] = session;
            return Task.CompletedTask;
        }

        public Task TouchAsync(string sessionId, DateTimeOffset lastSeenUtc, CancellationToken ct = default)
        {
            if (_sessions.TryGetValue(sessionId, out var session))
                _sessions[sessionId] = session with { LastSeenUtc = lastSeenUtc };
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string sessionId, CancellationToken ct = default)
        {
            DeletedSessionIds.Add(sessionId);
            _sessions.Remove(sessionId);
            return Task.CompletedTask;
        }

        public Task DeleteBySubjectAsync(string subject, CancellationToken ct = default)
        {
            DeletedSubjects.Add(subject);
            foreach (var key in _sessions.Where(p => p.Value.Subject == subject).Select(p => p.Key).ToList())
                _sessions.Remove(key);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTokenStateInspector : IAuthCenterOAuthTokenStateInspector
    {
        public bool Active { get; set; } = true;
        public int InspectCalls { get; private set; }
        public List<(string Jti, DateTimeOffset ExpiresAt, string? Reason)> Revoked { get; } = [];

        public Task<TokenInspectionResult> InspectAsync(TokenInspectionQuery query, CancellationToken ct = default)
        {
            InspectCalls++;
            return Task.FromResult(new TokenInspectionResult(
                Active,
                Active ? Array.Empty<string>() : new[] { TokenInactiveReasons.Revoked }));
        }

        public Task RevokeAsync(string jti, DateTimeOffset expiresAt, string? reason = null, CancellationToken ct = default)
        {
            Revoked.Add((jti, expiresAt, reason));
            return Task.CompletedTask;
        }
    }
}
