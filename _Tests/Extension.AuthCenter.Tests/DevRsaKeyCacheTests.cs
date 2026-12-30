using System;
using System.Linq;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using Xunit;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.28.0（方案 §4.7，P11 断代）——开发模式临时密钥一致性（原 <c>DevKeyCache&lt;TokenService.RsaKeySet&gt;</c> 语义迁移到 KeyRing）回归测试。
/// <para>旧实现经 DI 单例 <c>DevKeyCache&lt;RsaKeySet&gt;</c> 共享 dev 临时 RSA 密钥集（文件名/类名保留以维持引用稳定）；
/// 现由 <c>AuthCenterSigningKeyRingProvider</c> 单例持有唯一 <see cref="SigningKeyRing"/>（dev 临时条目缓存于该单例）
/// 并注册 <c>ISigningKeyRing</c> 注入各 <see cref="TokenService"/> 实例——本类直接构造 <see cref="SigningKeyRing"/> 锁定同一语义：</para>
/// <para>T1：两个 TokenService 实例共享同一 KeyRing → 签发实例 A / 验签实例 B 成功（跨实例密钥一致性——缺陷消除唯一证明）；
/// T2：独立 KeyRing（另一份临时密钥）实例拒旧 token（隔离有效）；T3：共享 KeyRing 两实例签发/元数据 kid 与公钥一致；
/// T4：重复 kid 条目 → KeyRing fail-loud <c>duplicate_kid</c>（替代旧 dev Warning；启动诊断 AC-DIAG-003 另锁）；
/// T5：原子轮换（UpdateKeys）→ 旧 token 仍可验签（旧 kid 转 Passive 保留）、新签发用新 Active kid、JWKS 新旧并存。</para>
/// </summary>
public class DevRsaKeyCacheTests
{
    private static string NewRsaPem()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportPkcs8PrivateKeyPem();
    }

    private static SigningKeyRing CreateDevRing(string kid = "rsa-key-1")
        => new([new SigningKeyEntry(kid, "RS256", NewRsaPem(), SigningKeyState.Active)]);

    [Fact]
    public async Task DevMode_TwoInstances_IssueThenVerify_Succeeds()
    {
        // 缺陷复现场景：两个独立 scoped 实例（各持 TokenService，构造注入同一 ISigningKeyRing 单例）→
        // 签发/验签密钥一致性（修前两实例各持独立密钥集时 A 签发、B 验签必 INVALID_SIGNATURE）
        var options = new AuthCenterOptions { IsProduction = false, Issuer = "auth-test" };
        using var ring = CreateDevRing();
        var (issuer, issuerStub) = CreateService(options, ring);
        var (verifier, verifierStub) = CreateService(options, ring);

        var account = CreateAccount();
        await issuerStub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var issued = await issuer.IssueTokenAsync(
            new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);

        // 核心断言：跨实例验签成功（同一 KeyRing——缺陷消除的唯一证明）
        var validation = await verifier.ValidateTokenAsync(issued.AccessToken, ct: TestContext.Current.CancellationToken);
        Assert.Equal(account.UId, validation.UserId);
        Assert.Equal(AuthTypes.Sms, validation.AuthType);
    }

    [Fact]
    public async Task SeparateRing_NewInstanceRejectsOldToken()
    {
        // 先经实例 A（KeyRing I）签发 token
        var options = new AuthCenterOptions { IsProduction = false, Issuer = "auth-test" };
        using var ring = CreateDevRing();
        var (issuer, issuerStub) = CreateService(options, ring);
        var account = CreateAccount();
        await issuerStub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);
        var issued = await issuer.IssueTokenAsync(
            new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);

        // 隔离：新实例使用独立 KeyRing（另一份临时密钥材料——同 kid 但不同密钥对）——验签旧 token 必须失败
        using var freshRing = CreateDevRing();
        var (freshVerifier, _) = CreateService(options, freshRing);
        var ex = await Assert.ThrowsAsync<AuthenticationException>(
            () => freshVerifier.ValidateTokenAsync(issued.AccessToken, ct: TestContext.Current.CancellationToken));
        Assert.Contains("INVALID_SIGNATURE", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SharedRing_TwoInstances_IssueWithSameKidAndPublicJwk()
    {
        // 共享同一 KeyRing（等价 provider 单例缓存 dev 临时条目）：两实例签发 header kid 与导出公钥 JWK 完全一致
        var options = new AuthCenterOptions { IsProduction = false, Issuer = "auth-test" };
        using var ring = CreateDevRing();
        var (first, firstStub) = CreateService(options, ring);
        var (second, _) = CreateService(options, ring);
        var account = CreateAccount();
        await firstStub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var tokenA = await first.IssueTokenAsync(
            new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);
        var tokenB = await second.IssueTokenAsync(
            new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);

        Assert.Equal("rsa-key-1", ReadKid(tokenA.AccessToken));
        Assert.Equal("rsa-key-1", ReadKid(tokenB.AccessToken));

        var metaA = await first.GetMetadataAsync(ct: TestContext.Current.CancellationToken);
        var metaB = await second.GetMetadataAsync(ct: TestContext.Current.CancellationToken);
        var jwkA = Assert.Single(metaA.Keys);
        var jwkB = Assert.Single(metaB.Keys);
        Assert.Equal(jwkA.Kid, jwkB.Kid);
        Assert.Equal(jwkA.N, jwkB.N);
        Assert.Equal(jwkA.E, jwkB.E);
    }

    // AC-18（B 档）旧 dev 分支：SigningKeys 撞 kid → Warning 后配置覆盖先；
    // v0.28.0（方案 §4.7）：密钥单源 KeyRing 对该配置 fail-loud（duplicate_kid，AC-DIAG-011）——
    // 启动诊断侧 AC-DIAG-003（Error，全模式 fail-fast）另锁（见下用例）。

    [Fact]
    public void DuplicateKid_KeyRingConstruction_FailsLoudDuplicateKid()
    {
        var ex = Assert.Throws<SigningKeyRingException>(() => new SigningKeyRing(
        [
            new SigningKeyEntry("dup-key", "RS256", NewRsaPem(), SigningKeyState.Active),
            new SigningKeyEntry("dup-key", "RS256", NewRsaPem(), SigningKeyState.Passive)
        ]));
        Assert.Equal(SigningKeyRingException.DuplicateKid, ex.ErrorCode);
    }

    /// <summary>v0.25.0 WP-F：同一重复 kid 配置在启动诊断（<see cref="AuthCenterStartupDiagnostics"/>）中报
    /// <c>AC-DIAG-003</c> <see cref="LogLevel.Error"/>（全模式生效——启动期 fail-fast）。</summary>
    [Fact]
    public void DuplicateKid_SameConfiguration_StartupDiagnosticsReportsAcDiag003Error()
    {
        var options = new AuthCenterOptions
        {
            IsProduction = false,
            Issuer = "auth-test",
            SigningKeys =
            [
                new SigningKeyConfig { Kid = "dup-key", PrivateKeyPath = "k1.pem" },
                new SigningKeyConfig { Kid = "dup-key", PrivateKeyPath = "k2.pem" }
            ]
        };

        var diagnostics = AuthCenterStartupDiagnostics.Collect(options, isMemoryRateLimit: false);

        var diag = Assert.Single(diagnostics, d => d.Code == AuthCenterStartupDiagnostics.DuplicateKidCode);
        Assert.Equal(LogLevel.Error, diag.Severity);
        Assert.Contains("dup-key", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RotatedRing_OldTokenStillVerifies_NewIssueUsesNewActiveKid()
    {
        // 原子轮换（SigningKeyRing.UpdateKeys）：新 Active（rsa-key-2）+ 旧 Passive（rsa-key-1）
        var options = new AuthCenterOptions { IsProduction = false, Issuer = "auth-test" };
        var oldPem = NewRsaPem();
        using var ring = new SigningKeyRing([new SigningKeyEntry("rsa-key-1", "RS256", oldPem, SigningKeyState.Active)]);
        var (service, stub) = CreateService(options, ring);
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var oldToken = await service.IssueTokenAsync(
            new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);
        Assert.Equal("rsa-key-1", ReadKid(oldToken.AccessToken));

        ring.UpdateKeys(
        [
            new SigningKeyEntry("rsa-key-2", "RS256", NewRsaPem(), SigningKeyState.Active),
            new SigningKeyEntry("rsa-key-1", "RS256", oldPem, SigningKeyState.Passive)
        ]);

        // 旧 token（kid=rsa-key-1，Passive 仍在 KeyRing）验签仍成功
        var oldValidation = await service.ValidateTokenAsync(oldToken.AccessToken, ct: TestContext.Current.CancellationToken);
        Assert.Equal(account.UId, oldValidation.UserId);

        // 新签发切到新 Active kid
        var newToken = await service.IssueTokenAsync(
            new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);
        Assert.Equal("rsa-key-2", ReadKid(newToken.AccessToken));

        // JWKS/元数据同刻生效：新旧公钥并存（按 kid 排序）
        var metadata = await service.GetMetadataAsync(ct: TestContext.Current.CancellationToken);
        Assert.Equal(["rsa-key-1", "rsa-key-2"], metadata.Keys.Select(k => k.Kid).ToArray());
    }

    // ── helpers（独立实例直构 TokenService + 显式传入 KeyRing） ──

    private static (TokenService Service, StubDomainUser Stub) CreateService(AuthCenterOptions options, ISigningKeyRing keyRing)
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var stub = AuthenticationTestHost.CreateStub(fsql);
        var service = new TokenService(
            stub, keyRing,
            Options.Create(options),
            new MemoryTokenBlacklistCache(new MemoryCache(new MemoryCacheOptions())), NullLogger<TokenService>.Instance);
        return (service, stub);
    }

    private static string ReadKid(string accessToken)
    {
        var header = accessToken.Split('.')[0].Replace('-', '+').Replace('_', '/');
        header += new string('=', (4 - header.Length % 4) % 4);
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(header)));
        return doc.RootElement.GetProperty("kid").GetString()!;
    }

    private static AuthAccountEntity CreateAccount()
        => new()
        {
            UId = AccountIdGenerator.NewUId(),
            TokenVersion = 0
        };
}
