using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using TKW.Framework.Utility.OAuthServer.KeyRing;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>v0.28.0 §4.7 AuthCenterSigningKeyRingProvider 单测（配置/manifest/dev 映射、Active/Passive、fail-loud、原子重载）。</summary>
public class AuthCenterSigningKeyRingProviderTests
{
    private static AuthCenterSigningKeyRingProvider Provider(AuthCenterOptions options)
        => new(Options.Create(options));

    [Fact]
    public async Task ConfigMode_UsesSigningKeyPathFallbackForCurrentKid_AndActiveOnly()
    {
        var dir = OAuthTestSupport.NewTempDir();
        var (privatePath, _) = OAuthTestSupport.WriteRsaKey(dir, "k1");
        var options = new AuthCenterOptions
        {
            CurrentKid = "k1",
            SigningKeyPath = privatePath,
            SigningKeys = [],
        };

        var provider = Provider(options);
        var ring = provider.Ring;

        var keys = await ring.GetKeysAsync(TestContext.Current.CancellationToken);
        var key = Assert.Single(keys);
        Assert.Equal("k1", key.Kid);
        Assert.Equal("RS256", key.Algorithm);
        Assert.Equal(SigningKeyState.Active, key.State);

        using var handle = await ring.GetActiveSigningKeyAsync("RS256", TestContext.Current.CancellationToken);
        Assert.Equal("k1", handle.Kid);
        var signature = await handle.SignAsync(new byte[] { 1, 2, 3 }, TestContext.Current.CancellationToken);
        Assert.NotEmpty(signature);
    }

    [Fact]
    public async Task ConfigMode_MapsCurrentKidActive_OthersPassive_AndSupportsEs256()
    {
        var dir = OAuthTestSupport.NewTempDir();
        var (currentPath, _) = OAuthTestSupport.WriteRsaKey(dir, "k-current");
        var (ecPath, _) = OAuthTestSupport.WriteEcKey(dir, "k-ec");
        var options = new AuthCenterOptions
        {
            CurrentKid = "k-current",
            SigningKeyPath = currentPath,
            SigningKeys =
            [
                new SigningKeyConfig { Kid = "k-current", PrivateKeyPath = currentPath, Alg = "RS256" },
                new SigningKeyConfig { Kid = "k-ec", PrivateKeyPath = ecPath, Alg = "ES256" },
            ],
        };

        var ring = Provider(options).Ring;
        var keys = (await ring.GetKeysAsync(TestContext.Current.CancellationToken)).ToDictionary(k => k.Kid);

        Assert.Equal(SigningKeyState.Active, keys["k-current"].State);
        Assert.Equal("RS256", keys["k-current"].Algorithm);
        Assert.Equal(SigningKeyState.Passive, keys["k-ec"].State);
        Assert.Equal("ES256", keys["k-ec"].Algorithm);

        var verification = await ring.GetVerificationKeysAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, verification.Count);
        Assert.Contains(verification, k => k.Kid == "k-current" && k.Kty == "RSA");
        Assert.Contains(verification, k => k.Kid == "k-ec" && k.Kty == "EC" && k.Crv == "P-256");

        // 仅 Active 可签：Passive 句柄签名 fail-loud
        using var passive = await ring.GetSigningKeyAsync("k-ec", TestContext.Current.CancellationToken);
        var ex = await Assert.ThrowsAsync<SigningKeyRingException>(async () =>
        {
            await passive.SignAsync(new byte[] { 1 }, TestContext.Current.CancellationToken);
        });
        Assert.Equal(SigningKeyRingException.SigningKeyNotActive, ex.ErrorCode);
    }

    [Fact]
    public async Task ConfigMode_CurrentKidInSigningKeys_UsesItsPrivateKeyPath()
    {
        var dir = OAuthTestSupport.NewTempDir();
        var (currentPath, _) = OAuthTestSupport.WriteRsaKey(dir, "k-in-list");
        var options = new AuthCenterOptions
        {
            CurrentKid = "k-in-list",
            SigningKeyPath = Path.Combine(dir, "does-not-exist.pem"), // 含 CurrentKid 条目时以条目路径为准
            SigningKeys =
            [
                new SigningKeyConfig { Kid = "k-in-list", PrivateKeyPath = currentPath },
            ],
        };

        var ring = Provider(options).Ring;
        using var handle = await ring.GetActiveSigningKeyAsync(null, TestContext.Current.CancellationToken);
        Assert.Equal("k-in-list", handle.Kid);
    }

    [Fact]
    public async Task DevMode_NoKeyConfig_GeneratesSharedTemporaryKeyPerProvider()
    {
        var options = new AuthCenterOptions { CurrentKid = "dev-kid", IsProduction = false };
        var provider = Provider(options);
        var ring1 = provider.Ring;
        var ring2 = provider.Ring;

        Assert.Same(ring1, ring2);
        var keys = await ring1.GetKeysAsync(TestContext.Current.CancellationToken);
        var key = Assert.Single(keys);
        Assert.Equal("dev-kid", key.Kid);
        Assert.Equal("RS256", key.Algorithm);
        Assert.Equal(SigningKeyState.Active, key.State);

        using var handle1 = await ring1.GetActiveSigningKeyAsync("RS256", TestContext.Current.CancellationToken);
        using var handle2 = await ring2.GetActiveSigningKeyAsync("RS256", TestContext.Current.CancellationToken);
        Assert.Equal(handle1.PublicJwk, handle2.PublicJwk);
    }

    [Fact]
    public void ProductionMode_NoKeyConfig_FailLoud()
    {
        var options = new AuthCenterOptions { CurrentKid = "k1", IsProduction = true };
        var ex = Assert.Throws<SigningKeyRingException>(() => Provider(options).EnsureLoaded());
        Assert.Equal(SigningKeyRingException.NoActiveKey, ex.ErrorCode);
    }

    [Fact]
    public async Task ManifestMode_IsAuthoritative_IgnoresSigningKeys_AndReloadIsAtomic()
    {
        var dir = OAuthTestSupport.NewTempDir();
        var (oldPrivatePath, _) = OAuthTestSupport.WriteRsaKey(dir, "k-old");
        var (newPrivatePath, _) = OAuthTestSupport.WriteRsaKey(dir, "k-new");
        File.Copy(oldPrivatePath, Path.Combine(dir, "k-old.pem"), overwrite: true);
        File.Copy(newPrivatePath, Path.Combine(dir, "k-new.pem"), overwrite: true);
        var manifestPath = Path.Combine(dir, "keys.json");
        File.WriteAllText(manifestPath,
            "{\"keys\":[{\"kid\":\"k-old\",\"alg\":\"RS256\",\"state\":\"active\",\"pemFile\":\"k-old.pem\"}]}");

        var options = new AuthCenterOptions
        {
            CurrentKid = "k-old",
            SigningKeyPath = "not-used.pem",
            // manifest 模式忽略 SigningKeys（此处故意放非法 Alg，证明不作为密钥源）
            SigningKeys = [new SigningKeyConfig { Kid = "ignored", PrivateKeyPath = "missing.pem", Alg = "HS256" }],
        };
        options.OAuth.SigningKeyManifestPath = manifestPath;

        var provider = Provider(options);
        var ring = provider.Ring;
        Assert.Equal("k-old", Assert.Single(await ring.GetKeysAsync(TestContext.Current.CancellationToken)).Kid);

        // 原子重载：旧钥 Passive + 新钥 Active 共存 JWKS
        File.WriteAllText(manifestPath,
            "{\"keys\":["
            + "{\"kid\":\"k-old\",\"alg\":\"RS256\",\"state\":\"passive\",\"pemFile\":\"k-old.pem\"},"
            + "{\"kid\":\"k-new\",\"alg\":\"RS256\",\"state\":\"active\",\"pemFile\":\"k-new.pem\"}]}");
        provider.ReloadFromManifest();

        var keys = (await ring.GetKeysAsync(TestContext.Current.CancellationToken)).ToDictionary(k => k.Kid);
        Assert.Equal(SigningKeyState.Passive, keys["k-old"].State);
        Assert.Equal(SigningKeyState.Active, keys["k-new"].State);
        var verification = await ring.GetVerificationKeysAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, verification.Count);
        Assert.Contains(verification, k => k.Kid == "k-old");
        Assert.Contains(verification, k => k.Kid == "k-new");
        using (var active = await ring.GetActiveSigningKeyAsync("RS256", TestContext.Current.CancellationToken))
            Assert.Equal("k-new", active.Kid);

        // 失败保留旧快照并抛 SigningKeyRingException（未知字段 fail-loud）
        File.WriteAllText(manifestPath, "{\"keys\":[],\"unknown\":1}");
        var reloadEx = Assert.Throws<SigningKeyRingException>(() => provider.ReloadFromManifest());
        Assert.Equal(SigningKeyRingException.SigningKeyLoadFailed, reloadEx.ErrorCode);
        using var stillActive = await ring.GetActiveSigningKeyAsync("RS256", TestContext.Current.CancellationToken);
        Assert.Equal("k-new", stillActive.Kid);
    }

    [Fact]
    public void ManifestMode_MissingManifest_AndReloadWithoutManifest_FailLoud()
    {
        var dir = OAuthTestSupport.NewTempDir();
        var options = new AuthCenterOptions { CurrentKid = "k1" };
        options.OAuth.SigningKeyManifestPath = Path.Combine(dir, "missing.json");
        var ex = Assert.Throws<SigningKeyRingException>(() => Provider(options).EnsureLoaded());
        Assert.Equal(SigningKeyRingException.SigningKeyLoadFailed, ex.ErrorCode);

        var noManifestOptions = new AuthCenterOptions { CurrentKid = "k1" };
        var (privatePath, _) = OAuthTestSupport.WriteRsaKey(dir, "k1");
        noManifestOptions.SigningKeyPath = privatePath;
        var reloadEx = Assert.Throws<SigningKeyRingException>(() => Provider(noManifestOptions).ReloadFromManifest());
        Assert.Equal(SigningKeyRingException.SigningKeyLoadFailed, reloadEx.ErrorCode);
    }

    [Fact]
    public void ConfigMode_InvalidDefinitions_FailLoud()
    {
        var dir = OAuthTestSupport.NewTempDir();
        var (rsaPath, rsaPublicPath) = OAuthTestSupport.WriteRsaKey(dir, "k1");
        var (rsa2Path, _) = OAuthTestSupport.WriteRsaKey(dir, "k2");
        var (ecPath, _) = OAuthTestSupport.WriteEcKey(dir, "k-ec");

        // 空 kid
        var blankKid = new AuthCenterOptions
        {
            CurrentKid = "k1",
            SigningKeyPath = rsaPath,
            SigningKeys = [new SigningKeyConfig { Kid = " ", PrivateKeyPath = rsaPath }],
        };
        Assert.Equal(SigningKeyRingException.InvalidKeyDefinition,
            Assert.Throws<SigningKeyRingException>(() => Provider(blankKid).EnsureLoaded()).ErrorCode);

        // 重复 kid
        var duplicate = new AuthCenterOptions
        {
            CurrentKid = "k1",
            SigningKeyPath = rsaPath,
            SigningKeys =
            [
                new SigningKeyConfig { Kid = "k2", PrivateKeyPath = rsa2Path },
                new SigningKeyConfig { Kid = "k2", PrivateKeyPath = rsa2Path },
            ],
        };
        Assert.Equal(SigningKeyRingException.DuplicateKid,
            Assert.Throws<SigningKeyRingException>(() => Provider(duplicate).EnsureLoaded()).ErrorCode);

        // 非法 Alg
        var badAlg = new AuthCenterOptions
        {
            CurrentKid = "k1",
            SigningKeyPath = rsaPath,
            SigningKeys = [new SigningKeyConfig { Kid = "k-ec", PrivateKeyPath = ecPath, Alg = "HS256" }],
        };
        Assert.Equal(SigningKeyRingException.InvalidKeyDefinition,
            Assert.Throws<SigningKeyRingException>(() => Provider(badAlg).EnsureLoaded()).ErrorCode);

        // 仅公钥条目（无 PrivateKeyPath）fail-loud
        var publicOnly = new AuthCenterOptions
        {
            CurrentKid = "k1",
            SigningKeyPath = rsaPath,
            SigningKeys = [new SigningKeyConfig { Kid = "k-pub", PrivateKeyPath = null, PublicKeyPath = rsaPublicPath }],
        };
        Assert.Equal(SigningKeyRingException.InvalidKeyDefinition,
            Assert.Throws<SigningKeyRingException>(() => Provider(publicOnly).EnsureLoaded()).ErrorCode);

        // CurrentKid 空
        var emptyCurrentKid = new AuthCenterOptions
        {
            CurrentKid = "",
            SigningKeyPath = rsaPath,
        };
        Assert.Equal(SigningKeyRingException.InvalidKeyDefinition,
            Assert.Throws<SigningKeyRingException>(() => Provider(emptyCurrentKid).EnsureLoaded()).ErrorCode);

        // CurrentKid 不在 SigningKeys 且 SigningKeyPath 空
        var noCurrentMaterial = new AuthCenterOptions
        {
            CurrentKid = "k-missing",
            SigningKeyPath = null,
            SigningKeys = [new SigningKeyConfig { Kid = "k1", PrivateKeyPath = rsaPath }],
        };
        Assert.Equal(SigningKeyRingException.InvalidKeyDefinition,
            Assert.Throws<SigningKeyRingException>(() => Provider(noCurrentMaterial).EnsureLoaded()).ErrorCode);

        // 私钥文件缺失
        var missingFile = new AuthCenterOptions
        {
            CurrentKid = "k1",
            SigningKeyPath = Path.Combine(dir, "missing.pem"),
        };
        Assert.Equal(SigningKeyRingException.SigningKeyLoadFailed,
            Assert.Throws<SigningKeyRingException>(() => Provider(missingFile).EnsureLoaded()).ErrorCode);

        // 非法材料
        var badPemPath = OAuthTestSupport.WriteText(dir, "bad.pem", "not a private key");
        var invalidMaterial = new AuthCenterOptions { CurrentKid = "k1", SigningKeyPath = badPemPath };
        Assert.Equal(SigningKeyRingException.InvalidKeyMaterial,
            Assert.Throws<SigningKeyRingException>(() => Provider(invalidMaterial).EnsureLoaded()).ErrorCode);
    }
}
