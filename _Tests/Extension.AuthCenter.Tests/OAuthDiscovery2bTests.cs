using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.Utility.OAuthClient;
using TKW.Framework.Utility.OAuthServer;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.29.0 2b Discovery 2b 字段派生（§4.1 / §5.2-D）+ <c>/end_session</c> 补全（§3.5：标准 refresh 吊销 +
/// 清 SSO cookie）+ <c>RevokeBySessionAsync</c> 条件更新语义。SQLite 内存库 + 真实存储适配器。
/// </summary>
public class OAuthDiscovery2bTests
{
    private const string Issuer = "https://auth.example.com/auth";
    private const string RedirectUri = "https://client.example.com/cb";
    private const string LogoutUri = "https://client.example.com/logout";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ── D1. 两开关开 → 全部 2b 字段 + iss 参数声明 + Active 算法列表 ──

    [Fact]
    public async Task Discovery_BothEndpointsEnabled_EmitsAll2bFields_AndIssParameterSupported()
    {
        var f = await CreateFixtureAsync(
            configureEndpoints: e =>
            {
                e.AuthorizeEndpointEnabled = true;
                e.TokenEndpointEnabled = true;
            },
            ring: CreateRing("RS256", "ES256"));

        var result = await f.Service.GetDiscoveryAsync("1.2.3.4", Ct);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        var root = doc.RootElement;
        Assert.Equal(Issuer, root.GetProperty("issuer").GetString());
        Assert.Equal(Issuer + "/authorize", root.GetProperty("authorization_endpoint").GetString());
        Assert.Equal(Issuer + "/token", root.GetProperty("token_endpoint").GetString());
        Assert.Equal(new[] { "code" }, Strings(root.GetProperty("response_types_supported")));
        Assert.Equal(new[] { "query" }, Strings(root.GetProperty("response_modes_supported")));
        Assert.Equal(new[] { "S256" }, Strings(root.GetProperty("code_challenge_methods_supported")));
        Assert.Equal(
            new[] { "authorization_code", "refresh_token", "client_credentials" },
            Strings(root.GetProperty("grant_types_supported")));
        Assert.Equal(
            new[] { "client_secret_basic", "client_secret_post", "none" },
            Strings(root.GetProperty("token_endpoint_auth_methods_supported")));
        Assert.Equal(new[] { "RS256", "ES256" }, Strings(root.GetProperty("id_token_signing_alg_values_supported")));
        Assert.True(root.GetProperty("authorization_response_iss_parameter_supported").GetBoolean());
    }

    // ── D2. 仅 TokenEndpointEnabled → grant_types 仅 client_credentials，无授权端点相关字段 ──

    [Fact]
    public async Task Discovery_TokenOnly_EmitsClientCredentialsGrant_AndOmitsAuthorizeFields()
    {
        var f = await CreateFixtureAsync(configureEndpoints: e =>
        {
            e.AuthorizeEndpointEnabled = false;
            e.TokenEndpointEnabled = true;
        });

        var result = await f.Service.GetDiscoveryAsync("1.2.3.4", Ct);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        var root = doc.RootElement;
        Assert.Equal(Issuer + "/token", root.GetProperty("token_endpoint").GetString());
        Assert.Equal(new[] { "client_credentials" }, Strings(root.GetProperty("grant_types_supported")));
        Assert.Equal(
            new[] { "client_secret_basic", "client_secret_post", "none" },
            Strings(root.GetProperty("token_endpoint_auth_methods_supported")));

        foreach (var absent in new[]
                 {
                     "authorization_endpoint", "response_types_supported", "response_modes_supported",
                     "code_challenge_methods_supported", "id_token_signing_alg_values_supported",
                     "authorization_response_iss_parameter_supported",
                 })
        {
            Assert.False(root.TryGetProperty(absent, out _), $"仅 token 开启时不应输出 {absent}");
        }
    }

    // ── D3. 两开关全关 → 与 2a 现状一致（不伪造 2b 字段） ──

    [Fact]
    public async Task Discovery_BothDisabled_Matches2aShape()
    {
        var f = await CreateFixtureAsync();
        var result = await f.Service.GetDiscoveryAsync("1.2.3.4", Ct);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        var root = doc.RootElement;
        Assert.Equal(Issuer, root.GetProperty("issuer").GetString());
        Assert.Equal(Issuer + "/jwks", root.GetProperty("jwks_uri").GetString());
        Assert.Equal(Issuer + "/userinfo", root.GetProperty("userinfo_endpoint").GetString());
        Assert.Equal(Issuer + "/introspect", root.GetProperty("introspection_endpoint").GetString());
        Assert.Equal(Issuer + "/revoke", root.GetProperty("revocation_endpoint").GetString());
        Assert.Equal(Issuer + "/end_session", root.GetProperty("end_session_endpoint").GetString());
        foreach (var absent in new[]
                 {
                     "authorization_endpoint", "token_endpoint", "response_types_supported", "response_modes_supported",
                     "grant_types_supported", "code_challenge_methods_supported",
                     "token_endpoint_auth_methods_supported", "id_token_signing_alg_values_supported",
                     "authorization_response_iss_parameter_supported",
                 })
        {
            Assert.False(root.TryGetProperty(absent, out _), $"2b 开关全关时不应输出 {absent}");
        }
    }

    // ── D4. /end_session 有 sid：删会话 + 吊销该 sid refresh（SessionTerminated）+ 清 SSO cookie + 302 ──

    [Fact]
    public async Task EndSession_WithSid_RevokesSessionRefresh_ClearsSsoCookie_AndRedirects()
    {
        var f = await CreateFixtureAsync();
        var now = f.Time.Now;
        await f.User.Use<IAuthCenterOAuthSessionStore>().SaveAsync(
            new OidcSession("sid-1", "u-1", now, ["pwd"], "urn:tk:acr:password", now), Ct);
        await f.SeedRefreshAsync("hash-sid-1", "u-1", "sid-1");
        await f.SeedRefreshAsync("hash-sid-2", "u-1", "sid-2");

        var idToken = await SignIdTokenAsync(f.Ring, Issuer, "u-1", "c1", sid: "sid-1");
        var result = await f.Service.EndSessionAsync(idToken, LogoutUri, "st-1", "9.9.9.9", Ct);

        Assert.Equal(302, result.StatusCode);
        Assert.Null(result.Body);
        Assert.Equal(LogoutUri + "?state=st-1", result.Headers!["Location"]);
        Assert.Equal(OAuthSessionCookie.BuildClearCookieHeader(), result.Headers!["Set-Cookie"]);
        Assert.Contains("__Secure-ac-sess=; Max-Age=0; Path=/auth/; HttpOnly; Secure; SameSite=Lax", result.Headers!["Set-Cookie"], StringComparison.Ordinal);
        Assert.False(result.Headers!.ContainsKey("Access-Control-Allow-Origin"));

        Assert.Null(await f.User.Use<IAuthCenterOAuthSessionStore>().FindAsync("sid-1", Ct));
        var revoked = await f.RefreshStore.FindAsync("hash-sid-1", Ct);
        Assert.NotNull(revoked);
        Assert.NotNull(revoked!.RevokedAt);
        Assert.Equal(RefreshTokenRevokedReason.SessionTerminated, revoked.RevokedReason);
        Assert.Null((await f.RefreshStore.FindAsync("hash-sid-2", Ct))!.RevokedAt);
        Assert.Contains(f.Sink.Entries, e => e.EventType == SecurityLogEventTypes.SessionTerminated);
    }

    // ── D5. /end_session 无 sid：按 subject 吊销 + 200 logged_out 也清 SSO cookie ──

    [Fact]
    public async Task EndSession_WithoutSid_RevokesBySubject_AndClearsCookieOn200()
    {
        var f = await CreateFixtureAsync();
        await f.SeedRefreshAsync("hash-sub-1", "u-2", sessionId: null);
        await f.SeedRefreshAsync("hash-keep", "u-keep", sessionId: null);

        var idToken = await SignIdTokenAsync(f.Ring, Issuer, "u-2", "c1", sid: null);
        var result = await f.Service.EndSessionAsync(idToken, null, null, "9.9.9.9", Ct);

        Assert.Equal(200, result.StatusCode);
        Assert.Equal("{\"logged_out\":true}", result.Body);
        Assert.Equal(OAuthSessionCookie.BuildClearCookieHeader(), result.Headers!["Set-Cookie"]);

        var revoked = await f.RefreshStore.FindAsync("hash-sub-1", Ct);
        Assert.NotNull(revoked!.RevokedAt);
        Assert.Equal(RefreshTokenRevokedReason.SessionTerminated, revoked.RevokedReason);
        Assert.Null((await f.RefreshStore.FindAsync("hash-keep", Ct))!.RevokedAt);
    }

    // ── D6. RevokeBySessionAsync 条件更新语义（仅 SessionId == sid && RevokedAt == null；幂等） ──

    [Fact]
    public async Task RefreshStore_RevokeBySession_UpdatesOnlyUnrevokedRowsOfSession_Idempotent()
    {
        var f = await CreateFixtureAsync();
        var now = f.Time.Now;
        await f.SeedRefreshAsync("hash-a1", "u-1", "sid-a");
        await f.SeedRefreshAsync("hash-a2", "u-1", "sid-a", revokedAt: now, reason: RefreshTokenRevokedReason.RevokedByClient);
        await f.SeedRefreshAsync("hash-b", "u-1", "sid-b");

        await f.RefreshStore.RevokeBySessionAsync("sid-a", RefreshTokenRevokedReason.SessionTerminated, Ct);
        await f.RefreshStore.RevokeBySessionAsync("sid-a", RefreshTokenRevokedReason.SessionTerminated, Ct);

        var a1 = await f.RefreshStore.FindAsync("hash-a1", Ct);
        Assert.NotNull(a1!.RevokedAt);
        Assert.Equal(RefreshTokenRevokedReason.SessionTerminated, a1.RevokedReason);
        // 已吊销行不被覆盖（条件 RevokedAt == null）
        var a2 = await f.RefreshStore.FindAsync("hash-a2", Ct);
        Assert.Equal(RefreshTokenRevokedReason.RevokedByClient, a2!.RevokedReason);
        // 其它会话不受影响
        Assert.Null((await f.RefreshStore.FindAsync("hash-b", Ct))!.RevokedAt);
    }

    // ─── Fixture / helpers ───

    private static string[] Strings(JsonElement array)
        => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    private static ISigningKeyRing CreateRing(params string[] algorithms)
    {
        var entries = new List<SigningKeyEntry>();
        foreach (var algorithm in algorithms)
        {
            if (string.Equals(algorithm, "RS256", StringComparison.Ordinal))
            {
                using var rsa = RSA.Create(2048);
                entries.Add(new SigningKeyEntry("k-rsa", "RS256", rsa.ExportPkcs8PrivateKeyPem(), SigningKeyState.Active));
            }
            else
            {
                using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                entries.Add(new SigningKeyEntry("k-ec", "ES256", ecdsa.ExportPkcs8PrivateKeyPem(), SigningKeyState.Active));
            }
        }
        return new SigningKeyRing(entries);
    }

    private static async Task<string> SignIdTokenAsync(
        ISigningKeyRing ring, string issuer, string subject, string clientId, string? sid)
    {
        using var handle = await ring.GetActiveSigningKeyAsync("RS256", Ct);
        var header = $"{{\"alg\":\"{handle.Algorithm}\",\"typ\":\"JWT\",\"kid\":\"{handle.Kid}\"}}";
        var payload = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(payload))
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            writer.WriteStartObject();
            writer.WriteString("iss", issuer);
            writer.WriteString("sub", subject);
            writer.WriteStartArray("aud");
            writer.WriteStringValue(clientId);
            writer.WriteEndArray();
            writer.WriteNumber("exp", now + 600);
            writer.WriteNumber("iat", now);
            writer.WriteNumber("auth_time", now);
            if (sid is not null)
                writer.WriteString("sid", sid);
            writer.WriteEndObject();
        }
        var headerPayload = Base64Url.Encode(Encoding.UTF8.GetBytes(header))
            + "." + Base64Url.Encode(payload.WrittenSpan.ToArray());
        var signature = await handle.SignAsync(Encoding.ASCII.GetBytes(headerPayload), Ct);
        return headerPayload + "." + Base64Url.Encode(signature);
    }

    private static async Task<Fixture> CreateFixtureAsync(
        Action<AuthCenterEndpointOptions>? configureEndpoints = null,
        ISigningKeyRing? ring = null)
    {
        var options = new AuthCenterOptions { Issuer = Issuer, OAuth = new OAuthProtocolOptions() };
        var time = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var keyRingProvider = new AuthCenterSigningKeyRingProvider(Options.Create(options), time);
        var actualRing = ring ?? keyRingProvider.Ring;
        var rateLimit = new MemoryRateLimitCheck();
        var sink = new OAuthClientAdminServiceTests.CapturingSecurityLogSink();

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

        var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        var user = OAuthStoreTestHost.CreateStub(fsql, withTransactionManager: true, register: (services, u) =>
        {
            services.AddSingleton<IOptions<AuthCenterOptions>>(Options.Create(options));
            services.AddSingleton<TimeProvider>(time);
            services.AddSingleton<IAuthCenterOAuthClientRegistry>(_ => new OAuthClientRegistryAdapter(u));
            services.AddSingleton<IAuthCenterOAuthAuthorizationCodeStore>(_ => new OAuthAuthorizationCodeStoreAdapter(u, time));
            services.AddSingleton<IAuthCenterOAuthSessionStore>(_ => new OAuthSessionStoreAdapter(u, Options.Create(options), time));
            services.AddSingleton<IAuthCenterOAuthRefreshTokenStore>(_ => new OAuthRefreshTokenStoreAdapter(u, time));
            services.AddSingleton<IAuthCenterOAuthUserClaimsProvider>(new FakeClaimsProvider());
            services.AddSingleton<ISecurityLogSink>(sink);
        });

        await user.Use<OAuthClientEntityDataService>().EntityCreateAsync(new OAuthClientEntity
        {
            ClientId = "c1",
            ClientType = 1,
            SecretHash = OAuthClientSecretHasher.Hash("secret"),
            AuthMethods = "[\"client_secret_basic\",\"client_secret_post\"]",
            RedirectUris = "[\"https://client.example.com/cb\"]",
            PostLogoutRedirectUris = "[\"https://client.example.com/logout\"]",
            GrantTypes = "[\"authorization_code\",\"refresh_token\"]",
            Scopes = "[\"openid\",\"profile\",\"email\"]",
            Audiences = "[]",
            RequirePkce = true,
            Trusted = true,
            IsEnabled = true,
        }, Ct);

        var fixture = new Fixture
        {
            User = user,
            Fsql = fsql,
            Time = time,
            Ring = actualRing,
            Sink = sink,
            Service = new AuthCenterOAuthProtocolService(
                user,
                Options.Create(options),
                actualRing,
                rateLimit,
                endpointOptions: Options.Create(endpointOptions),
                timeProvider: time,
                logger: Microsoft.Extensions.Logging.Abstractions.NullLogger<AuthCenterOAuthProtocolService>.Instance),
        };
        fixture.RefreshStore = user.ServiceProvider!.GetRequiredService<IAuthCenterOAuthRefreshTokenStore>();
        return fixture;
    }

    private sealed class Fixture
    {
        public required StubDomainUser User { get; init; }
        public required IFreeSql Fsql { get; init; }
        public required MutableTimeProvider Time { get; init; }
        public required ISigningKeyRing Ring { get; init; }
        public required OAuthClientAdminServiceTests.CapturingSecurityLogSink Sink { get; init; }
        public required AuthCenterOAuthProtocolService Service { get; init; }
        public IAuthCenterOAuthRefreshTokenStore RefreshStore { get; set; } = null!;

        public Task SeedRefreshAsync(
            string tokenHash, string subject, string? sessionId,
            DateTimeOffset? revokedAt = null, RefreshTokenRevokedReason? reason = null)
        {
            var now = Time.Now;
            return RefreshStore.StoreAsync(new RefreshTokenRecord(
                TokenHash: tokenHash,
                FamilyId: "fam-" + tokenHash,
                ClientId: "c1",
                Subject: subject,
                Scope: "openid profile",
                SessionId: sessionId,
                IssuedAt: now,
                ExpiresAt: now.AddDays(1),
                ConsumedAt: null,
                ReplacedByHash: null,
                RevokedAt: revokedAt,
                RevokedReason: reason,
                FamilyExpiresAt: now.AddDays(30)), Ct);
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
            => new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal)
            {
                ["profile"] = ["name", "picture"],
                ["email"] = ["email", "email_verified"],
            };
    }
}
