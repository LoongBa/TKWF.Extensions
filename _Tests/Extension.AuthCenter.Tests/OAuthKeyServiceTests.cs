using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.28.0 §4.7 <see cref="IAuthCenterOAuthKeyService"/> 单测——GetKeysAsync 与 ITokenMetadataService 同源 KeyRing；
/// manifest 模式 ReloadKeysAsync 原子换钥（新旧公钥并存）；非法 manifest 保留旧快照；非 manifest 模式 fail-loud；
/// 门面经 <c>User.Use&lt;IAuthCenterOAuthKeyService&gt;()</c> 守卫工厂解析可用。
/// </summary>
public class OAuthKeyServiceTests
{
    /// <summary>构建分层单测宿主：真实 provider（KeyRing 单例）+ StubDomainUser（注册 ITokenMetadataService 委托真实 TokenService 同一 ring）。</summary>
    private static (AuthCenterOAuthKeyService Service, AuthCenterSigningKeyRingProvider Provider, StubDomainUser Stub) CreateService(
        AuthCenterOptions options)
    {
        var provider = new AuthCenterSigningKeyRingProvider(Options.Create(options));
        var ring = provider.Ring;
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var stub = AuthenticationTestHost.CreateStub(fsql, register: (services, user) =>
        {
            services.AddSingleton(provider);
            services.AddSingleton<ITokenMetadataService>(_ => new TokenService(
                user, ring, Options.Create(options),
                new MemoryTokenBlacklistCache(new MemoryCache(new MemoryCacheOptions())),
                NullLogger<TokenService>.Instance));
        });
        return (new AuthCenterOAuthKeyService(stub, provider), provider, stub);
    }

    /// <summary>GetKeysAsync 与 ITokenMetadataService.GetMetadataAsync 返回一致（Issuer + Keys 公开参数），数据源为同一 KeyRing。</summary>
    [Fact]
    public async Task GetKeysAsync_MatchesTokenMetadataService_FromSameKeyRing()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = OAuthTestSupport.NewTempDir();
        var (privatePath, _) = OAuthTestSupport.WriteRsaKey(dir, "k-rsa");
        var options = new AuthCenterOptions
        {
            Issuer = "https://auth.example.com",
            CurrentKid = "k-rsa",
            SigningKeyPath = privatePath,
            SigningKeys = [],
        };

        var (service, provider, stub) = CreateService(options);

        var viaFacade = await service.GetKeysAsync(ct);
        var viaMetadata = await stub.Use<ITokenMetadataService>().GetMetadataAsync(ct);

        Assert.Equal(viaMetadata.Issuer, viaFacade.Issuer);
        Assert.Equal(viaMetadata.Keys.Select(k => k.Kid), viaFacade.Keys.Select(k => k.Kid));
        var expected = Assert.Single(viaMetadata.Keys);
        var actual = Assert.Single(viaFacade.Keys);
        Assert.Equal(expected, actual);   // record 值相等：kty/use/alg/kid/n/e（仅公开参数）
        Assert.Equal("RSA", actual.Kty);
        Assert.Equal("RS256", actual.Alg);
        Assert.NotNull(actual.N);
        Assert.NotNull(actual.E);
        Assert.Same(provider, service.Provider);
    }

    /// <summary>manifest 模式：初始 Active=A → 更新 manifest（B Active / A Passive）→ ReloadKeysAsync 原子换钥（新旧公钥并存）→
    /// 非法 manifest（坏 JSON / 空 entries）抛 SigningKeyRingException 且旧快照保持不变。</summary>
    [Fact]
    public async Task ReloadKeysAsync_ManifestMode_RotatesAtomically_AndInvalidManifestKeepsOldSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = OAuthTestSupport.NewTempDir();
        var (aPrivate, _) = OAuthTestSupport.WriteRsaKey(dir, "k-a");
        var (bPrivate, _) = OAuthTestSupport.WriteRsaKey(dir, "k-b");
        File.Copy(aPrivate, Path.Combine(dir, "k-a.pem"), overwrite: true);
        File.Copy(bPrivate, Path.Combine(dir, "k-b.pem"), overwrite: true);
        var manifestPath = Path.Combine(dir, "keys.json");
        File.WriteAllText(manifestPath,
            "{\"keys\":[{\"kid\":\"k-a\",\"alg\":\"RS256\",\"state\":\"active\",\"pemFile\":\"k-a.pem\"}]}");

        var options = new AuthCenterOptions { Issuer = "https://auth.example.com", CurrentKid = "k-a" };
        options.OAuth.SigningKeyManifestPath = manifestPath;

        var (service, provider, _) = CreateService(options);
        var ring = provider.Ring;

        var initial = await service.GetKeysAsync(ct);
        Assert.Equal("k-a", Assert.Single(initial.Keys).Kid);
        var oldPublicJwk = Assert.Single(await ring.GetVerificationKeysAsync(ct));

        // 原子换钥：k-b 升为 Active、k-a 降为 Passive（私钥/公钥文件保留）→ 新旧公钥并存
        File.WriteAllText(manifestPath,
            "{\"keys\":["
            + "{\"kid\":\"k-a\",\"alg\":\"RS256\",\"state\":\"passive\",\"pemFile\":\"k-a.pem\"},"
            + "{\"kid\":\"k-b\",\"alg\":\"RS256\",\"state\":\"active\",\"pemFile\":\"k-b.pem\"}]}");
        await service.ReloadKeysAsync(ct);

        var rotated = await service.GetKeysAsync(ct);
        Assert.Equal(new[] { "k-a", "k-b" }, rotated.Keys.Select(k => k.Kid).ToArray());
        var verification = await ring.GetVerificationKeysAsync(ct);
        Assert.Equal(2, verification.Count);
        Assert.Contains(verification, k => k.Kid == "k-a");
        Assert.Contains(verification, k => k.Kid == "k-b");
        // 旧公钥验证句柄仍在且公钥不变（新旧并存）
        using (var oldHandle = await ring.GetSigningKeyAsync("k-a", ct))
            Assert.Equal(oldPublicJwk, oldHandle.PublicJwk);
        using (var newHandle = await ring.GetSigningKeyAsync("k-b", ct))
            Assert.Equal("k-b", newHandle.Kid);
        using (var active = await ring.GetActiveSigningKeyAsync("RS256", ct))
            Assert.Equal("k-b", active.Kid);

        // 非法 manifest（坏 JSON）→ 抛 SigningKeyRingException 且旧快照（A+B）保持不变
        File.WriteAllText(manifestPath, "{not-json");
        var badJsonEx = await Assert.ThrowsAsync<SigningKeyRingException>(() => service.ReloadKeysAsync(ct));
        Assert.Equal(SigningKeyRingException.SigningKeyLoadFailed, badJsonEx.ErrorCode);
        Assert.Equal(new[] { "k-a", "k-b" }, (await service.GetKeysAsync(ct)).Keys.Select(k => k.Kid).ToArray());
        Assert.Equal(2, (await ring.GetVerificationKeysAsync(ct)).Count);
        using (var stillActive = await ring.GetActiveSigningKeyAsync("RS256", ct))
            Assert.Equal("k-b", stillActive.Kid);

        // 非法 manifest（空 entries）→ 同样 fail-loud 且保留旧快照
        File.WriteAllText(manifestPath, "{\"keys\":[]}");
        var emptyEx = await Assert.ThrowsAsync<SigningKeyRingException>(() => service.ReloadKeysAsync(ct));
        Assert.Equal(SigningKeyRingException.SigningKeyLoadFailed, emptyEx.ErrorCode);
        Assert.Equal(new[] { "k-a", "k-b" }, (await service.GetKeysAsync(ct)).Keys.Select(k => k.Kid).ToArray());
        using (var stillActiveAfterEmpty = await ring.GetActiveSigningKeyAsync("RS256", ct))
            Assert.Equal("k-b", stillActiveAfterEmpty.Kid);
    }

    /// <summary>非 manifest 模式（仅配置 SigningKeyPath 或 dev）→ ReloadKeysAsync 抛 SigningKeyRingException（signing_key_load_failed）。</summary>
    [Fact]
    public async Task ReloadKeysAsync_NonManifestMode_ThrowsSigningKeyLoadFailed()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = OAuthTestSupport.NewTempDir();
        var (privatePath, _) = OAuthTestSupport.WriteRsaKey(dir, "k-config");

        // 配置模式（仅 SigningKeyPath）
        var configOptions = new AuthCenterOptions
        {
            CurrentKid = "k-config",
            SigningKeyPath = privatePath,
            SigningKeys = [],
        };
        var (configService, _, _) = CreateService(configOptions);
        var configEx = await Assert.ThrowsAsync<SigningKeyRingException>(() => configService.ReloadKeysAsync(ct));
        Assert.Equal(SigningKeyRingException.SigningKeyLoadFailed, configEx.ErrorCode);

        // dev 模式（无密钥配置且非生产）
        var devOptions = new AuthCenterOptions { CurrentKid = "dev-kid", IsProduction = false };
        var (devService, _, _) = CreateService(devOptions);
        var devEx = await Assert.ThrowsAsync<SigningKeyRingException>(() => devService.ReloadKeysAsync(ct));
        Assert.Equal(SigningKeyRingException.SigningKeyLoadFailed, devEx.ErrorCode);
    }

    /// <summary>门面经 <c>User.Use&lt;IAuthCenterOAuthKeyService&gt;()</c>（AddConstructibleService 守卫工厂生产路径）解析可用并读取 KeyRing 元数据。</summary>
    [Fact]
    public async Task Use_IAuthCenterOAuthKeyService_ThroughGuardFactory_ResolvesAndReadsMetadata()
    {
        var ct = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        services.Configure<AuthCenterOptions>(o =>
        {
            o.Issuer = "auth-key-test";
            o.CurrentKid = "dev-kid";
            o.IsProduction = false;
        });

        using var sp = services.BuildServiceProvider();
        DomainUser<TestUserInfo>.BindScope(sp);
        try
        {
            var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-key", "密钥运维") };
            var facade = user.Use<IAuthCenterOAuthKeyService>();
            Assert.IsType<AuthCenterOAuthKeyService>(facade);

            var snapshot = await facade.GetKeysAsync(ct);
            Assert.Equal("auth-key-test", snapshot.Issuer);
            var key = Assert.Single(snapshot.Keys);
            Assert.Equal("dev-kid", key.Kid);
            Assert.Equal("RS256", key.Alg);
            Assert.Equal("RSA", key.Kty);
        }
        finally
        {
            DomainUser<TestUserInfo>.UnBindScope();
        }
    }
}
