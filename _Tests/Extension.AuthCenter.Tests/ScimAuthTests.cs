using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Utility.OAuthServer;
using TKWF.Ext.SecurityLog;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>SCIM 静态 Secret Token 鉴权 / 限流 / ClientId 禁 ':'（v0.27.0 WP-D §6.1「SCIM 鉴权单测」）。</summary>
public class ScimAuthTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string ClientId = "scim-client";
    private const string Secret = "s3cret-value";
    private static string Token => $"{ClientId}:{Secret}";

    private static WpdTestHost CreateHost(Action<ScimOptions>? configureScim = null)
        => WpdTestHost.Create(o =>
        {
            o.Scim.AllowedClientIds = [ClientId];
            configureScim?.Invoke(o.Scim);
        });

    private static async Task SeedClientAsync(
        WpdTestHost host, string clientId = ClientId, string secret = Secret,
        string[]? scopes = null, int clientType = 1, bool isEnabled = true, string? secretHashOverride = null)
    {
        await host.User.Use<OAuthClientEntityDataService>().EntityCreateAsync(new OAuthClientEntity
        {
            ClientId = clientId,
            ClientType = clientType,
            SecretHash = clientType == 1 ? (secretHashOverride ?? OAuthClientSecretHasher.Hash(secret)) : null,
            AuthMethods = clientType == 1 ? "[\"client_secret_post\"]" : "[\"none\"]",
            RedirectUris = "[]",
            PostLogoutRedirectUris = "[]",
            GrantTypes = "[]",
            Scopes = JsonSerializer.Serialize(scopes ?? ["scim"]),
            Audiences = "[]",
            RequirePkce = true,
            Trusted = false,
            IsEnabled = isEnabled,
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, Ct);
    }

    [Fact]
    public async Task MalformedTokens_Return401_WithBearerChallenge_AndNoSecretLeak()
    {
        using var host = CreateHost();
        await SeedClientAsync(host);
        var protocol = host.User.Use<IAuthCenterScimProtocolService>();

        var malformed = new string?[]
        {
            null, "", "   ", "no-colon", ":secret", "scim-client:", "scim-client:bad secret",
            new string('a', 300) + ":secret", new string('c', 65) + ":secret",
        };
        foreach (var token in malformed)
        {
            var result = await protocol.GetServiceProviderConfigAsync(token, "203.0.113.9", Ct);
            Assert.Equal(401, result.StatusCode);
            Assert.StartsWith("Bearer realm=\"authcenter\"", result.WwwAuthenticate);
            Assert.Contains("error=\"invalid_token\"", result.WwwAuthenticate);
            using var doc = JsonDocument.Parse(result.Body!);
            Assert.Equal("401", doc.RootElement.GetProperty("status").GetString());
            Assert.Contains("urn:ietf:params:scim:api:messages:2.0:Error", result.Body!);
        }

        Assert.NotEmpty(host.SecurityLog.Entries);
        Assert.All(host.SecurityLog.Entries, e =>
        {
            Assert.Equal(SecurityLogEventTypes.ClientAuthFailed, e.EventType);
            Assert.Equal(SecurityLogEventTypes.CategoryAuthorization, e.EventCategory);
            Assert.Equal(SecurityLogEventTypes.ResultFailed, e.Result);
            Assert.Contains("surface=scim", e.Detail!);
            Assert.DoesNotContain(Secret, e.Detail!);
            Assert.DoesNotContain("scim-client:", e.Detail!);
        });
    }

    [Fact]
    public async Task Unknown_Disabled_Public_WrongSecret_MalformedHash_Return401_No500()
    {
        using var host = CreateHost();
        await SeedClientAsync(host);
        await SeedClientAsync(host, clientId: "disabled-client", secret: "s", isEnabled: false);
        await SeedClientAsync(host, clientId: "public-client", secret: "s", clientType: 2);
        await SeedClientAsync(host, clientId: "malformed-client", secret: "s", secretHashOverride: "not-a-valid-hash");
        await SeedClientAsync(host, clientId: "a", secret: "s");
        await SeedClientAsync(host, clientId: "a:x", secret: "y");
        var protocol = host.User.Use<IAuthCenterScimProtocolService>();

        var tokens = new[]
        {
            "missing-client:whatever",
            "disabled-client:s",
            "public-client:s",
            $"{ClientId}:wrong-secret",
            "malformed-client:s",
            "a:x:y", // 首冒号切分：client=a, secret=x:y（错）；若错误按末冒号切分会误判 a:x/y
        };
        foreach (var token in tokens)
        {
            var result = await protocol.GetServiceProviderConfigAsync(token, "203.0.113.10", Ct);
            Assert.Equal(401, result.StatusCode);
            Assert.StartsWith("Bearer realm=\"authcenter\"", result.WwwAuthenticate);
            Assert.Contains("error=\"invalid_token\"", result.WwwAuthenticate);
        }

        var entries = host.SecurityLog.Entries.Where(e => e.EventType == SecurityLogEventTypes.ClientAuthFailed).ToList();
        Assert.Contains(entries, e => e.Detail!.Contains("reason=unknown_client") && e.UserName == "missing-client");
        Assert.Contains(entries, e => e.Detail!.Contains("reason=public_client") && e.UserName == "public-client");
        Assert.Contains(entries, e => e.Detail!.Contains("reason=secret_mismatch") && e.UserName == ClientId);
        Assert.Contains(entries, e => e.Detail!.Contains("reason=secret_mismatch") && e.UserName == "malformed-client");
        Assert.All(entries, e => Assert.DoesNotContain(Secret, e.Detail!));
    }

    [Fact]
    public async Task ValidStaticToken_LongerSecretAfterFirstColon_FailsAsExpected()
    {
        using var host = CreateHost(s => s.AllowedClientIds.Add("colon-client"));
        await SeedClientAsync(host, clientId: "colon-client", secret: "sec-without-colon");
        var protocol = host.User.Use<IAuthCenterScimProtocolService>();

        var ok = await protocol.GetServiceProviderConfigAsync("colon-client:sec-without-colon", "203.0.113.11", Ct);
        Assert.Equal(200, ok.StatusCode);

        var bad = await protocol.GetServiceProviderConfigAsync("colon-client:sec:with-colon", "203.0.113.11", Ct);
        Assert.Equal(401, bad.StatusCode);
    }

    [Fact]
    public async Task RateLimits_Auth_Request_Mutate_Return429WithRetryAfter()
    {
        // scim:auth:{ip}（认证前 IP 桶）
        using (var host = CreateHost(s => s.AuthAttemptsPerMinutePerIp = 1))
        {
            await SeedClientAsync(host);
            var protocol = host.User.Use<IAuthCenterScimProtocolService>();
            Assert.Equal(401, (await protocol.GetServiceProviderConfigAsync("missing:x", "203.0.113.20", Ct)).StatusCode);
            var limited = await protocol.GetServiceProviderConfigAsync("missing:x", "203.0.113.20", Ct);
            Assert.Equal(429, limited.StatusCode);
            Assert.True(limited.RetryAfterSeconds is >= 1);
            Assert.Contains("urn:ietf:params:scim:api:messages:2.0:Error", limited.Body!);
        }

        // scim:req:{clientId}
        using (var host = CreateHost(s => s.RequestsPerMinutePerClient = 1))
        {
            await SeedClientAsync(host);
            var protocol = host.User.Use<IAuthCenterScimProtocolService>();
            Assert.Equal(200, (await protocol.GetServiceProviderConfigAsync(Token, "203.0.113.21", Ct)).StatusCode);
            var limited = await protocol.GetServiceProviderConfigAsync(Token, "203.0.113.21", Ct);
            Assert.Equal(429, limited.StatusCode);
            Assert.True(limited.RetryAfterSeconds is >= 1);
        }

        // scim:mutate:{clientId}
        using (var host = CreateHost(s => s.WritesPerMinutePerClient = 1))
        {
            await SeedClientAsync(host);
            var protocol = host.User.Use<IAuthCenterScimProtocolService>();
            Assert.Equal(201, (await protocol.CreateUserAsync(Token,
                """{"userName":"u-mutate-1"}""", "203.0.113.22", Ct)).StatusCode);
            var limited = await protocol.CreateUserAsync(Token,
                """{"userName":"u-mutate-2"}""", "203.0.113.22", Ct);
            Assert.Equal(429, limited.StatusCode);
            Assert.True(limited.RetryAfterSeconds is >= 1);
            // 读请求仍放行（req 桶默认 600）
            Assert.Equal(200, (await protocol.GetServiceProviderConfigAsync(Token, "203.0.113.22", Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task ClientId_ContainingColon_RejectedByAdminService_AndSeedValidation()
    {
        using var host = WpdTestHost.Create();
        host.Permissions.DefaultGrant = true;
        var admin = new OAuthClientAdminService(host.User, NullLogger<OAuthClientAdminService>.Instance);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => admin.CreateAsync(new CreateOAuthClientRequest(
            ClientId: "bad:id",
            ClientType: 1,
            AuthMethods: ["client_secret_post"],
            RedirectUris: [],
            PostLogoutRedirectUris: [],
            GrantTypes: [],
            Scopes: ["scim"],
            Audiences: []), Ct));
        Assert.Contains(":", ex.Message);

        // 合法 ClientId（无 ':'）仍可创建
        var created = await admin.CreateAsync(new CreateOAuthClientRequest(
            ClientId: "good-client",
            ClientType: 1,
            AuthMethods: ["client_secret_post"],
            RedirectUris: [],
            PostLogoutRedirectUris: [],
            GrantTypes: [],
            Scopes: ["scim"],
            Audiences: []), Ct);
        Assert.Equal("good-client", created.Client.ClientId);
        Assert.NotNull(created.Secret);

        // SeedOAuthClients 同规则（启动 seed 含 ':' → fail-loud）
        var seedEx = Assert.Throws<ArgumentException>(() =>
            AuthCenterExtensionInitializer<TestUserInfo>.ValidateSeedClients(
            [
                new OAuthSeedClientOptions
                {
                    ClientId = "bad:seed",
                    ClientType = 1,
                    SecretHash = OAuthClientSecretHasher.Hash("s"),
                    AuthMethods = ["client_secret_post"],
                },
            ]));
        Assert.Contains(":", seedEx.Message);
    }
}
