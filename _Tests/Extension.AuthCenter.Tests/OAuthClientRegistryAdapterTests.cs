using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthServer;
using TKW.Framework.Utility.OAuthServer.Spi;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>v0.28.0 OAuth 测试共享宿主（OAuth 4 表 + DAC 注册；不修改既有 AuthenticationTestHost）。</summary>
internal static class OAuthTestSupport
{
    public static (IFreeSql Fsql, StubDomainUser Stub) CreateHost(Action<IServiceCollection, StubDomainUser>? register = null)
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<OAuthClientEntity>();
        fsql.CodeFirst.SyncStructure<OAuthAuthorizationCodeEntity>();
        fsql.CodeFirst.SyncStructure<OAuthRefreshTokenEntity>();
        fsql.CodeFirst.SyncStructure<OAuthSessionEntity>();

        var stub = AuthenticationTestHost.CreateStub(fsql, register: (services, user) =>
        {
            services.AddSingleton(typeof(IEntityDAC<OAuthClientEntity>), typeof(FreeSqlEntityDAC<OAuthClientEntity>));
            services.AddSingleton(typeof(IEntityDAC<OAuthAuthorizationCodeEntity>), typeof(FreeSqlEntityDAC<OAuthAuthorizationCodeEntity>));
            services.AddSingleton(typeof(IEntityDAC<OAuthRefreshTokenEntity>), typeof(FreeSqlEntityDAC<OAuthRefreshTokenEntity>));
            services.AddSingleton(typeof(IEntityDAC<OAuthSessionEntity>), typeof(FreeSqlEntityDAC<OAuthSessionEntity>));
            register?.Invoke(services, user);
        });
        return (fsql, stub);
    }

    public static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tkwf-oauth-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string WriteText(string dir, string fileName, string content)
    {
        var path = Path.Combine(dir, fileName);
        File.WriteAllText(path, content);
        return path;
    }

    public static (string PrivatePath, string PublicPath) WriteRsaKey(string dir, string kid)
    {
        using var rsa = RSA.Create(2048);
        var privatePath = WriteText(dir, kid + "-private.pem", rsa.ExportPkcs8PrivateKeyPem());
        var publicPath = WriteText(dir, kid + "-public.pem", rsa.ExportSubjectPublicKeyInfoPem());
        return (privatePath, publicPath);
    }

    public static (string PrivatePath, string PublicPath) WriteEcKey(string dir, string kid)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var privatePath = WriteText(dir, kid + "-private.pem", ecdsa.ExportPkcs8PrivateKeyPem());
        var publicPath = WriteText(dir, kid + "-public.pem", ecdsa.ExportSubjectPublicKeyInfoPem());
        return (privatePath, publicPath);
    }
}

/// <summary>v0.28.0 §4.1 OAuthClientRegistryAdapter 单测（映射/停用→null/ClientType 1·2/JSON/非法 URI fail-loud）。</summary>
public class OAuthClientRegistryAdapterTests
{
    private static async Task<OAuthClientEntityDataService> SeedAsync(StubDomainUser stub, OAuthClientEntity entity)
    {
        var ds = stub.Use<OAuthClientEntityDataService>();
        await ds.EntityCreateAsync(entity, TestContext.Current.CancellationToken);
        return ds;
    }

    [Fact]
    public async Task FindAsync_ConfidentialEnabled_MapsAllFields()
    {
        var (_, stub) = OAuthTestSupport.CreateHost();
        var secretHash = OAuthClientSecretHasher.Hash("s3cr3t");
        await SeedAsync(stub, new OAuthClientEntity
        {
            ClientId = "c-conf",
            ClientType = 1,
            SecretHash = secretHash,
            AuthMethods = "[\"client_secret_basic\",\"client_secret_post\"]",
            RedirectUris = "[\"https://app.example.com/cb\"]",
            PostLogoutRedirectUris = "[\"https://app.example.com/logout\"]",
            GrantTypes = "[\"authorization_code\",\"refresh_token\"]",
            Scopes = "[\"openid\",\"profile\"]",
            Audiences = "[\"api-1\"]",
            RequirePkce = true,
            Trusted = true,
            IsEnabled = true,
        });

        var adapter = new OAuthClientRegistryAdapter(stub);
        var client = await adapter.FindAsync("c-conf", TestContext.Current.CancellationToken);

        Assert.NotNull(client);
        Assert.Equal("c-conf", client!.ClientId);
        Assert.Equal(OAuthClientType.Confidential, client.ClientType);
        Assert.Equal(secretHash, client.Credential.SecretHash);
        Assert.Contains(OAuthClientAuthMethod.ClientSecretBasic, client.Credential.Methods);
        Assert.Contains(OAuthClientAuthMethod.ClientSecretPost, client.Credential.Methods);
        Assert.Equal("https://app.example.com/cb", client.RedirectUris.Single().AbsoluteUri);
        Assert.Equal("https://app.example.com/logout", client.PostLogoutRedirectUris.Single().AbsoluteUri);
        Assert.Equal(new[] { "authorization_code", "refresh_token" }, client.GrantTypes);
        Assert.Equal(new[] { "openid", "profile" }, client.Scopes);
        Assert.Equal(new[] { "api-1" }, client.Audiences);
        Assert.True(client.RequirePkce);
        Assert.True(client.Trusted);
        Assert.True(client.IsEnabled);
    }

    [Fact]
    public async Task FindAsync_PublicClient_MapsNoneMethodAndNullSecret()
    {
        var (_, stub) = OAuthTestSupport.CreateHost();
        await SeedAsync(stub, new OAuthClientEntity
        {
            ClientId = "c-pub",
            ClientType = 2,
            SecretHash = null,
            AuthMethods = "[\"none\"]",
            IsEnabled = true,
        });

        var client = await new OAuthClientRegistryAdapter(stub).FindAsync("c-pub", TestContext.Current.CancellationToken);

        Assert.NotNull(client);
        Assert.Equal(OAuthClientType.Public, client!.ClientType);
        Assert.Null(client.Credential.SecretHash);
        Assert.Equal(new[] { OAuthClientAuthMethod.None }, client.Credential.Methods);
    }

    [Fact]
    public async Task FindAsync_DisabledOrUnknownOrBlank_ReturnsNull()
    {
        var (_, stub) = OAuthTestSupport.CreateHost();
        await SeedAsync(stub, new OAuthClientEntity
        {
            ClientId = "c-off",
            ClientType = 1,
            AuthMethods = "[\"client_secret_post\"]",
            RedirectUris = "[]",
            PostLogoutRedirectUris = "[]",
            GrantTypes = "[]",
            Scopes = "[]",
            Audiences = "[]",
            IsEnabled = false,
        });

        var adapter = new OAuthClientRegistryAdapter(stub);
        Assert.Null(await adapter.FindAsync("c-off", TestContext.Current.CancellationToken));
        Assert.Null(await adapter.FindAsync("missing", TestContext.Current.CancellationToken));
        Assert.Null(await adapter.FindAsync(" ", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FindAsync_InvalidClientType_FailLoud()
    {
        var (_, stub) = OAuthTestSupport.CreateHost();
        await SeedAsync(stub, new OAuthClientEntity
        {
            ClientId = "c-bad-type",
            ClientType = 3,
            AuthMethods = "[\"client_secret_post\"]",
            RedirectUris = "[]",
            PostLogoutRedirectUris = "[]",
            GrantTypes = "[]",
            Scopes = "[]",
            Audiences = "[]",
            IsEnabled = true,
        });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new OAuthClientRegistryAdapter(stub).FindAsync("c-bad-type", TestContext.Current.CancellationToken));
        Assert.Contains("ClientType", ex.Message);
    }

    [Fact]
    public async Task FindAsync_InvalidJsonOrUnknownMethodOrInvalidUri_FailLoud()
    {
        var (_, stub) = OAuthTestSupport.CreateHost();
        var adapter = new OAuthClientRegistryAdapter(stub);

        await SeedAsync(stub, new OAuthClientEntity
        {
            ClientId = "c-bad-json",
            ClientType = 1,
            SecretHash = OAuthClientSecretHasher.Hash("x"),
            AuthMethods = "not-json",
            RedirectUris = "[]",
            PostLogoutRedirectUris = "[]",
            GrantTypes = "[]",
            Scopes = "[]",
            Audiences = "[]",
            IsEnabled = true,
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.FindAsync("c-bad-json", TestContext.Current.CancellationToken));

        await SeedAsync(stub, new OAuthClientEntity
        {
            ClientId = "c-bad-method",
            ClientType = 1,
            SecretHash = OAuthClientSecretHasher.Hash("x"),
            AuthMethods = "[\"private_key_jwt\"]",
            RedirectUris = "[]",
            PostLogoutRedirectUris = "[]",
            GrantTypes = "[]",
            Scopes = "[]",
            Audiences = "[]",
            IsEnabled = true,
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.FindAsync("c-bad-method", TestContext.Current.CancellationToken));

        await SeedAsync(stub, new OAuthClientEntity
        {
            ClientId = "c-bad-uri",
            ClientType = 1,
            SecretHash = OAuthClientSecretHasher.Hash("x"),
            AuthMethods = "[\"client_secret_post\"]",
            RedirectUris = "[\"not-a-uri\"]",
            PostLogoutRedirectUris = "[]",
            GrantTypes = "[]",
            Scopes = "[]",
            Audiences = "[]",
            IsEnabled = true,
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.FindAsync("c-bad-uri", TestContext.Current.CancellationToken));

        await SeedAsync(stub, new OAuthClientEntity
        {
            ClientId = "c-empty-json",
            ClientType = 1,
            SecretHash = OAuthClientSecretHasher.Hash("x"),
            AuthMethods = "[]",
            RedirectUris = "",
            PostLogoutRedirectUris = "[]",
            GrantTypes = "[]",
            Scopes = "[]",
            Audiences = "[]",
            IsEnabled = true,
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.FindAsync("c-empty-json", TestContext.Current.CancellationToken));
    }
}
