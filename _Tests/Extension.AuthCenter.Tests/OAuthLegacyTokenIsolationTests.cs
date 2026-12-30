using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Utility.OAuthClient;
using TKW.Framework.Utility.OAuthServer;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.28.0 §7.2 旧私有 token 隔离（code-reviewer 建议空洞①/②）——真实 <see cref="AuthCenterOAuthProtocolService"/> +
/// 真实框架处理器（UserInfo/Introspection/Revocation/EndSession）+ 真实存储适配器（SQLite）：
/// 旧私有 token（<c>typ="JWT"</c>、<c>sub=user:{UId}</c>、无 <c>client_id</c>）在标准面四端点均不产生有效结果：
/// userinfo 401 <c>invalid_token</c>；introspect <c>{"active":false}</c>；revoke 200 空体且不写黑名单；
/// end_session 400 且不删会话。
/// </summary>
public class OAuthLegacyTokenIsolationTests
{
    private const string Issuer = "https://auth.example.com/auth";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class IsolatedProtocolHost
    {
        public required StubDomainUser User { get; init; }
        public required IFreeSql Fsql { get; init; }
        public required AuthCenterOAuthProtocolService Service { get; init; }
        public required ISigningKeyRing Ring { get; init; }
        public required IAuthCenterOAuthSessionStore Sessions { get; init; }
        public required CapturingSink Sink { get; init; }
        public required AuthCenterOptions Options { get; init; }
    }

    private sealed class CapturingSink : ISecurityLogSink
    {
        public List<SecurityLogEntry> Entries { get; } = [];
        public Task SaveAsync(SecurityLogEntry entry, CancellationToken ct = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private static IsolatedProtocolHost CreateHost()
    {
        var options = AuthenticationTestHost.CreateOptions(issuer: Issuer);
        var provider = new AuthCenterSigningKeyRingProvider(Options.Create(options));
        var ring = provider.Ring;

        var fsql = OAuthStoreTestHost.CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<AuthRefreshTokenEntity>();

        var sessions = default(IAuthCenterOAuthSessionStore);
        var refresh = default(IAuthCenterOAuthRefreshTokenStore);
        var sink = new CapturingSink();
        var user = OAuthStoreTestHost.CreateStub(fsql, register: (services, u) =>
        {
            services.AddSingleton<IEntityDAC<AuthRefreshTokenEntity>, FreeSqlEntityDAC<AuthRefreshTokenEntity>>();
            services.AddSingleton<IAuthCenterOAuthRefreshTokenStore>(_ => refresh = new OAuthRefreshTokenStoreAdapter(u));
            services.AddSingleton<IAuthCenterOAuthSessionStore>(_ => sessions = new OAuthSessionStoreAdapter(u, Options.Create(options)));
            services.AddSingleton<IAuthCenterOAuthTokenStateInspector>(_ => new OAuthTokenStateAdapter(u));
            services.AddSingleton<IAuthCenterOAuthClientRegistry>(_ => new SingleClientRegistry());
            services.AddSingleton<IAuthCenterOAuthUserClaimsProvider>(_ => new EmptyClaimsProvider());
            services.AddSingleton<ISecurityLogSink>(sink);
        });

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
        var service = new AuthCenterOAuthProtocolService(
            user,
            Options.Create(options),
            ring,
            new MemoryRateLimitCheck(),
            endpointOptions: Options.Create(endpointOptions),
            logger: NullLogger<AuthCenterOAuthProtocolService>.Instance);

        var sessionsStore = user.ServiceProvider!.GetRequiredService<IAuthCenterOAuthSessionStore>();
        var refreshStore = user.ServiceProvider!.GetRequiredService<IAuthCenterOAuthRefreshTokenStore>();
        Assert.NotNull(sessionsStore);
        Assert.NotNull(refreshStore);
        return new IsolatedProtocolHost
        {
            User = user, Fsql = fsql, Service = service, Ring = ring, Sessions = sessionsStore, Sink = sink, Options = options,
        };
    }

    private static async Task<string> SignLegacyPrivateTokenAsync(ISigningKeyRing ring)
    {
        using var handle = await ring.GetActiveSigningKeyAsync("RS256", Ct);
        using var headerDoc = JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["alg"] = "RS256",
            ["typ"] = "JWT",
            ["kid"] = handle.Kid,
        }));
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var payloadJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["iss"] = Issuer,
            ["sub"] = "user:u-legacy-1",
            ["userId"] = "u-legacy-1",
            ["authType"] = AuthTypes.Sms,
            ["auth_level"] = 1,
            ["iat"] = now,
            ["nbf"] = now,
            ["exp"] = now + 600,
            ["jti"] = "legacy-jti-" + Guid.NewGuid().ToString("N"),
            ["kid"] = handle.Kid,
        });
        var signingInput = TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes(headerDoc.RootElement.GetRawText()))
            + "." + TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        var signature = await handle.SignAsync(Encoding.ASCII.GetBytes(signingInput), Ct);
        return signingInput + "." + TokenService.Base64UrlEncode(signature);
    }

    [Fact]
    public async Task LegacyPrivateToken_IssuedByRealTokenService_IsAlsoIsolated()
    {
        var host = CreateHost();
        using var fsqlScope = host.Fsql;
        var ct = Ct;

        // P2-D：经真实 TokenService.IssueTokenAsync 签发（而非手拼 JWT），验证形态与隔离语义同源
        var tokenService = new TokenService(
            host.User,
            host.Ring,
            Options.Create(host.Options),
            new MemoryTokenBlacklistCache(new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TokenService>.Instance);
        await host.User.Use<AuthAccountEntityDataService>().CreateAsync(
            new AuthAccountEntity { UId = "u-real-legacy", IsEnabled = true, TokenVersion = 0 }, ct);
        var issued = await tokenService.IssueTokenAsync(
            new TokenIssueRequest("u-real-legacy", AuthTypes.Sms, (int)AuthLevel.Phone), ct);
        var legacyToken = issued.AccessToken;

        // 真实旧 token：header typ=JWT、payload sub=user:{UId}、无 client_id
        var payloadPart = legacyToken.Split('.')[1];
        using (var payloadDoc = JsonDocument.Parse(Base64UrlDecode(payloadPart)))
        {
            Assert.Equal("user:u-real-legacy", payloadDoc.RootElement.GetProperty("sub").GetString());
            Assert.False(payloadDoc.RootElement.TryGetProperty("client_id", out _));
        }

        var userInfo = await host.Service.GetUserInfoAsync(legacyToken, "203.0.113.11", ct);
        Assert.Equal(401, userInfo.StatusCode);
        var introspect = await host.Service.IntrospectAsync(
            ClientAuthenticationRequest.Basic("c1", "secret"), legacyToken, "access_token", "203.0.113.11", ct);
        Assert.Equal(200, introspect.StatusCode);
        using (var doc = JsonDocument.Parse(introspect.Body!))
            Assert.False(doc.RootElement.GetProperty("active").GetBoolean());
        var blacklistBefore = (await host.User.Use<AuthTokenBlacklistEntityDataService>()
            .EntitySelectAsync(r => r.Jti != null, ct: ct)).Count;
        var revoke = await host.Service.RevokeAsync(
            ClientAuthenticationRequest.Basic("c1", "secret"), legacyToken, "access_token", "203.0.113.11", ct);
        Assert.Equal(200, revoke.StatusCode);
        var blacklistAfter = (await host.User.Use<AuthTokenBlacklistEntityDataService>()
            .EntitySelectAsync(r => r.Jti != null, ct: ct)).Count;
        Assert.Equal(blacklistBefore, blacklistAfter);
        var endSession = await host.Service.EndSessionAsync(
            legacyToken, "https://client.example.com/logout", "s", "203.0.113.11", ct);
        Assert.Equal(400, endSession.StatusCode);
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var s = value.Replace('-', '+').Replace('_', '/');
        s += (s.Length % 4) switch { 2 => "==", 3 => "=", _ => string.Empty };
        return Convert.FromBase64String(s);
    }

    [Fact]
    public async Task LegacyPrivateToken_IsolatedAcrossAllStandardEndpoints()
    {
        var host = CreateHost();
        using var _ = host.Fsql;
        var legacyToken = await SignLegacyPrivateTokenAsync(host.Ring);

        // 预置标准会话（证明 end_session 不会误删）
        await host.Sessions.SaveAsync(
            new OidcSession("sid-legacy", "user:u-legacy-1", DateTimeOffset.UtcNow, new[] { "pwd" }, "1", DateTimeOffset.UtcNow),
            Ct);

        var clientAuth = ClientAuthenticationRequest.Basic("c1", "secret");

        // ① /userinfo → 401 invalid_token
        var userInfo = await host.Service.GetUserInfoAsync(legacyToken, "203.0.113.10", Ct);
        Assert.Equal(401, userInfo.StatusCode);
        using (var doc = JsonDocument.Parse(userInfo.Body!))
            Assert.Equal("invalid_token", doc.RootElement.GetProperty("error").GetString());

        // ② /introspect → 200 {"active":false}
        var introspect = await host.Service.IntrospectAsync(clientAuth, legacyToken, "access_token", "203.0.113.10", Ct);
        Assert.Equal(200, introspect.StatusCode);
        using (var doc = JsonDocument.Parse(introspect.Body!))
            Assert.False(doc.RootElement.GetProperty("active").GetBoolean());

        // ③ /revoke → 200 空体且不写黑名单
        var revoke = await host.Service.RevokeAsync(clientAuth, legacyToken, "access_token", "203.0.113.10", Ct);
        Assert.Equal(200, revoke.StatusCode);
        Assert.Null(revoke.Body);
        var blacklistRows = await host.User.Use<AuthTokenBlacklistEntityDataService>().EntitySelectAsync(r => r.Jti != null, ct: Ct);
        Assert.Empty(blacklistRows);

        // ④ /end_session → 400 且不删标准会话
        var endSession = await host.Service.EndSessionAsync(legacyToken, "https://client.example.com/logout", "s", "203.0.113.10", Ct);
        Assert.Equal(400, endSession.StatusCode);
        Assert.NotNull(await host.Sessions.FindAsync("sid-legacy", Ct));
    }

    // ── 最小测试桩（仅本用例需要） ──

    private sealed class SingleClientRegistry : IAuthCenterOAuthClientRegistry
    {
        private static readonly IOAuthClient Client = new SingleClient();
        public Task<IOAuthClient?> FindAsync(string clientId, CancellationToken ct = default)
            => Task.FromResult<IOAuthClient?>(string.Equals(clientId, "c1", StringComparison.Ordinal) ? Client : null);
    }

    private sealed class SingleClient : IOAuthClient
    {
        public string ClientId => "c1";
        public OAuthClientType ClientType => OAuthClientType.Confidential;
        public OAuthClientCredential Credential { get; } = new(
            new[] { OAuthClientAuthMethod.ClientSecretBasic, OAuthClientAuthMethod.ClientSecretPost },
            OAuthClientSecretHasher.Hash("secret"));
        public IReadOnlyCollection<Uri> RedirectUris { get; } = new[] { new Uri("https://client.example.com/cb") };
        public IReadOnlyCollection<Uri> PostLogoutRedirectUris { get; } = new[] { new Uri("https://client.example.com/logout") };
        public IReadOnlyCollection<string> GrantTypes { get; } = new[] { "authorization_code", "refresh_token" };
        public IReadOnlyCollection<string> Scopes { get; } = new[] { "openid", "profile", "email" };
        public IReadOnlyCollection<string> Audiences { get; } = Array.Empty<string>();
        public bool RequirePkce => true;
        public bool IsEnabled => true;
        public bool Trusted => true;
    }

    private sealed class EmptyClaimsProvider : IAuthCenterOAuthUserClaimsProvider
    {
        public Task<IReadOnlyDictionary<string, object?>> GetIdTokenClaimsAsync(
            string subject, IReadOnlyCollection<string> grantedScopes, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?>());
        public Task<IReadOnlyDictionary<string, object?>> GetUserInfoClaimsAsync(
            string subject, IReadOnlyCollection<string> grantedScopes, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?>());
        public IReadOnlyDictionary<string, IReadOnlyCollection<string>> GetScopeClaimMapping()
            => new Dictionary<string, IReadOnlyCollection<string>>();
    }
}
