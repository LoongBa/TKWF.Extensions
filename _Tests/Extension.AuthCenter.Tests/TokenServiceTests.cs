using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Web.Authentication;
using TKW.Framework.Utility.OAuthServer.KeyRing;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// TokenService 测试——D2 签发载荷契约 / D3 验签+exp+kid+黑名单 / D4 Refresh rotation+TokenVersion+重用检测 / D5 密钥层 fail-loud。
/// <para>V4.10.53（领域自治根治后重写）：门面继承 DomainServiceBase，DataService 经基类 User 懒加载（NoAop 路径）——
/// 测试用可配置 StubDomainUser 直构门面（经基类 User 取上下文），桩内 Use&lt;T&gt;() 按生产 NoAop 路径等价
/// （ActivatorUtilities 直建 DataService，IEntityDAC 从 DI 解析）。业务断言语义不变。</para>
/// <para>v0.28.0（方案 §4.7，P11 断代）：TokenService 密钥层统一到框架 <see cref="ISigningKeyRing"/>——
/// 测试按 AuthCenterOptions 映射构造真实 <see cref="SigningKeyRing"/>（等价 AuthCenterSigningKeyRingProvider 配置模式），
/// 删除 DevKeyCache/RsaKeySet 构造；签发/验签/元数据断言语义不变（RSA JWK 形状 + EC 新形状）。</para>
/// </summary>
public class TokenServiceTests
{
    private static (TokenService Service, StubDomainUser Stub) CreateService(AuthCenterOptions options)
        => CreateService(options, CreateRing(options));

    private static (TokenService Service, StubDomainUser Stub) CreateService(AuthCenterOptions options, ISigningKeyRing keyRing)
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var stub = AuthenticationTestHost.CreateStub(fsql, register: AuthenticationTestHost.AddAuthRelationSupport); // 全部 15 实体 DAC + 因素/冻结读取链（V0.11.0：刷新区重算认证强度 + 冻结判定）
        var service = new TokenService(
            stub, keyRing, Options.Create(options),
            new MemoryTokenBlacklistCache(new MemoryCache(new MemoryCacheOptions())), NullLogger<TokenService>.Instance);
        return (service, stub);
    }

    /// <summary>
    /// 按 AuthCenterOptions 映射构造 KeyRing（测试侧等价 AuthCenterSigningKeyRingProvider 配置模式）：
    /// CurrentKid 对应 SigningKeyPath 私钥 = Active；SigningKeys 其余 kid 私钥 = Passive；dev（无密钥且非生产）临时 RSA-2048。
    /// </summary>
    private static SigningKeyRing CreateRing(AuthCenterOptions options)
    {
        var entries = new List<SigningKeyEntry>();
        var currentKid = string.IsNullOrEmpty(options.CurrentKid) ? "rsa-key-1" : options.CurrentKid;
        var signingPem = ReadPem(options.SigningKeyPath);
        if (signingPem is null)
        {
            if (options.IsProduction)
                throw new InvalidOperationException($"AuthCenterOptions.SigningKeyPath 未配置——生产环境必须提供 RSA 私钥 PEM（kid={currentKid}）");
            using var devRsa = RSA.Create(2048);
            entries.Add(new SigningKeyEntry(currentKid, "RS256", devRsa.ExportPkcs8PrivateKeyPem(), SigningKeyState.Active));
        }
        else
        {
            entries.Add(new SigningKeyEntry(currentKid, "RS256", signingPem, SigningKeyState.Active));
        }

        foreach (var cfg in options.SigningKeys)
        {
            if (string.IsNullOrEmpty(cfg.Kid) || string.Equals(cfg.Kid, currentKid, StringComparison.Ordinal))
                continue;
            var pem = ReadPem(cfg.PrivateKeyPath);
            if (pem is null)
                continue;
            entries.Add(new SigningKeyEntry(cfg.Kid, cfg.Alg, pem, SigningKeyState.Passive));
        }

        return new SigningKeyRing(entries);
    }

    private static string? ReadPem(string? path)
        => string.IsNullOrEmpty(path) || !File.Exists(path) ? null : File.ReadAllText(path);

    private static AuthAccountEntity CreateAccount()
        => new()
        {
            UId = AccountIdGenerator.NewUId(),
            TokenVersion = 0
        };

    // ── D2 签发载荷契约 ──────────────────────────────────────────────

    [Fact]
    public async Task IssueToken_Payload_MatchesFrozenContract()
    {
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);

        var parts = result.AccessToken.Split('.');
        Assert.Equal(3, parts.Length);
        // v0.28.0（方案 §4.7）：经 KeyRing 签发 header 形状不变（alg/typ/kid）
        var header = JsonDocument.Parse(Decode(parts[0])).RootElement;
        Assert.Equal("RS256", header.GetProperty("alg").GetString());
        Assert.Equal("JWT", header.GetProperty("typ").GetString());
        Assert.Equal("test-key-1", header.GetProperty("kid").GetString());
        var payload = JsonDocument.Parse(Decode(parts[1])).RootElement;

        Assert.Equal("user:" + account.UId, payload.GetProperty("sub").GetString());
        Assert.Equal(account.UId, payload.GetProperty("userId").GetString());
        Assert.Equal(AuthTypes.Sms, payload.GetProperty("authType").GetString());
        Assert.Equal((int)AuthLevel.Phone, payload.GetProperty("auth_level").GetInt32());
        // V0.9.0（A.4）：teacher_verified claim 移除——令牌不再携带业务声明（教师核实走教育线业务扩展）
        Assert.False(payload.TryGetProperty("teacher_verified", out _));
        Assert.True(payload.TryGetProperty("exp", out _) && payload.TryGetProperty("iat", out _));
        Assert.True(payload.TryGetProperty("jti", out _) && !string.IsNullOrEmpty(payload.GetProperty("jti").GetString()));
        Assert.Equal("test-key-1", payload.GetProperty("kid").GetString());
        // 无业务角色（冻结契约——角色不进令牌）
        Assert.False(payload.TryGetProperty("roles", out _));
        Assert.False(payload.TryGetProperty("role", out _));

        // Refresh 落库（SHA256——DB 无明文）
        var refreshDs = stub.Use<AuthRefreshTokenEntityDataService>();
        var row = await refreshDs.GetByTokenHashAsync(TokenService.Sha256Hex(result.RefreshToken), ct: TestContext.Current.CancellationToken);
        Assert.NotNull(row);
        Assert.Equal(account.UId, row!.UserId);
        Assert.Equal(0, row.TokenVersion);
    }

    // ── v0.20.0 Phase 3 P3-4：ITokenMetadataService/JWKS 公钥导出（signed token 可经导出参数验签） ──

    [Fact]
    public async Task GetMetadata_ExportsPublicJwk_ThatVerifiesIssuedToken_AndOmitsPrivateMaterial()
    {
        var options = AuthenticationTestHost.CreateOptions("https://auth.example.test/api/auth");
        var (service, stub) = CreateService(options);
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);
        var issued = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);

        var metadata = await service.GetMetadataAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal("https://auth.example.test/api/auth", metadata.Issuer);
        var jwk = Assert.Single(metadata.Keys, k => k.Kid == options.CurrentKid);
        Assert.Equal("RSA", jwk.Kty);
        Assert.Equal("sig", jwk.Use);
        Assert.Equal("RS256", jwk.Alg);
        Assert.Null(jwk.Crv);
        var json = JsonSerializer.Serialize(jwk);
        Assert.DoesNotContain("\"d\"", json);
        Assert.DoesNotContain("\"p\"", json);
        Assert.DoesNotContain("\"q\"", json);
        Assert.DoesNotContain("\"crv\"", json);

        var rsa = RSA.Create();
        try
        {
            rsa.ImportParameters(new RSAParameters
            {
                Modulus = TokenService.Base64UrlDecode(jwk.N!),
                Exponent = TokenService.Base64UrlDecode(jwk.E!)
            });
            var parts = issued.AccessToken.Split('.');
            Assert.Equal(3, parts.Length);
            var signed = Encoding.UTF8.GetBytes(parts[0] + "." + parts[1]);
            Assert.True(rsa.VerifyData(signed, TokenService.Base64UrlDecode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        }
        finally
        {
            rsa.Dispose();
        }
    }

    [Fact]
    public async Task GetMetadata_MultipleSigningKeys_IncludesAllInOrdinalKidOrder_CurrentKidSupplemented()
    {
        var options = AuthenticationTestHost.CreateOptions("https://auth.example.test/api/auth");
        var current = AuthenticationTestHost.CreateRsaKeyFiles("rsa-key-1");
        var k2 = AuthenticationTestHost.CreateRsaKeyFiles("rsa-key-2");
        var k10 = AuthenticationTestHost.CreateRsaKeyFiles("rsa-key-10");
        options.SigningKeyPath = current.PrivateKeyPath;
        options.CurrentKid = "rsa-key-1";
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "rsa-key-2", PrivateKeyPath = k2.PrivateKeyPath, PublicKeyPath = k2.PublicKeyPath },
            new SigningKeyConfig { Kid = "rsa-key-10", PrivateKeyPath = k10.PrivateKeyPath, PublicKeyPath = k10.PublicKeyPath }
            // 故意不列 CurrentKid rsa-key-1：KeyRing 以 CurrentKid 对应私钥为 Active 条目（签发密钥即验证密钥）
        ];
        var (service, stub) = CreateService(options);
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);
        var issued = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);

        var metadata = await service.GetMetadataAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(["rsa-key-1", "rsa-key-10", "rsa-key-2"], metadata.Keys.Select(k => k.Kid).ToArray());
        Assert.All(metadata.Keys, k =>
        {
            Assert.Equal("RSA", k.Kty);
            Assert.Equal("sig", k.Use);
            Assert.Equal("RS256", k.Alg);
            Assert.False(string.IsNullOrWhiteSpace(k.N));
            Assert.False(string.IsNullOrWhiteSpace(k.E));
        });
        var currentJwk = metadata.Keys.Single(k => k.Kid == "rsa-key-1");
        using var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            Modulus = TokenService.Base64UrlDecode(currentJwk.N!),
            Exponent = TokenService.Base64UrlDecode(currentJwk.E!)
        });
        var parts = issued.AccessToken.Split('.');
        Assert.True(rsa.VerifyData(Encoding.UTF8.GetBytes(parts[0] + "." + parts[1]), TokenService.Base64UrlDecode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    // ── Iter-6（2026-10-11 v4.10.71 OAuth 资源服务器中间件配套，A1）：aud claim ──────────────────────────

    [Fact]
    public async Task IssueToken_AudienceConfigured_WritesAudClaim()
    {
        var options = AuthenticationTestHost.CreateOptions();
        options.Audience = "dmp-api";                                       // 框架中间件场景须配置（A1）
        var (service, stub) = CreateService(options);
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);

        var parts = result.AccessToken.Split('.');
        Assert.Equal(3, parts.Length);
        var payload = JsonDocument.Parse(Decode(parts[1])).RootElement;
        Assert.Equal("dmp-api", payload.GetProperty("aud").GetString());    // aud = 资源服务器标识
    }

    [Fact]
    public async Task IssueToken_AudienceNotConfigured_NoAudClaim()
    {
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());   // 默认 Audience=null（向后兼容）
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);

        var payload = JsonDocument.Parse(Decode(result.AccessToken.Split('.')[1])).RootElement;
        Assert.False(payload.TryGetProperty("aud", out _));                 // 空配置不写 aud（既有契约零破坏）
    }

    [Fact]
    public async Task IssueToken_RefreshToken_RawNotStoredInDb()
    {
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);

        var refreshDs = stub.Use<AuthRefreshTokenEntityDataService>();
        // 明文 refresh 不应作为 TokenHash 出现
        var rawRow = await refreshDs.GetByTokenHashAsync(TokenService.Sha256Hex(result.RefreshToken), ct: TestContext.Current.CancellationToken);
        Assert.NotNull(rawRow);
        Assert.NotEqual(result.RefreshToken, rawRow!.TokenHash);
    }

    // ── D3 验签 + exp + kid + 黑名单 ─────────────────────────────────

    [Fact]
    public async Task ValidateToken_ValidToken_Passes()
    {
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);
        var validation = await service.ValidateTokenAsync(result.AccessToken, ct: TestContext.Current.CancellationToken);

        Assert.Equal(account.UId, validation.UserId);
        Assert.Equal(AuthTypes.Sms, validation.AuthType);
        Assert.Equal((int)AuthLevel.Phone, validation.AuthLevel);
        // V0.9.0（A.4）：teacher_verified 属性移除——令牌不再携带业务声明
        Assert.True(validation.Claims.ContainsKey("iss"));
    }

    [Fact]
    public async Task ValidateToken_ValidToken_CanonicalClaimKeysMatchTopLevel()
    {
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);
        var validation = await service.ValidateTokenAsync(result.AccessToken, ct: TestContext.Current.CancellationToken);

        Assert.Equal(validation.UserId, validation.Claims[AuthCenterTokenClaimKeys.UserId]);
        Assert.Equal(validation.Jti, validation.Claims[AuthCenterTokenClaimKeys.Jti]);
        Assert.Equal(validation.AuthType, validation.Claims[AuthCenterTokenClaimKeys.AuthType]);
        Assert.Equal(validation.AuthLevel.ToString(), validation.Claims[AuthCenterTokenClaimKeys.AuthLevel]);
        Assert.Equal(new DateTimeOffset(DateTime.SpecifyKind(validation.ExpiresAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds().ToString(),
            validation.Claims[AuthCenterTokenClaimKeys.Exp]);
    }

    [Theory]
    [InlineData(false, true)]   // 缺 authType
    [InlineData(true, false)]   // 缺 auth_level
    public async Task ValidateToken_MissingCanonicalClaims_FailsClosed(bool includeAuthType, bool includeAuthLevel)
    {
        // v0.18.0 Phase 1（v4.10.176 回执 §四.3）：缺规范键 fail-closed TOKEN_CLAIMS_INVALID（禁静默默认 Sms/Phone）
        var options = AuthenticationTestHost.CreateOptions();
        var ring = CreateRing(options);
        var (service, _) = CreateService(options, ring);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var payload = new Dictionary<string, object?>
        {
            ["iss"] = options.Issuer,
            ["sub"] = "user:u-missing",
            ["userId"] = "u-missing",
            ["jti"] = "jti-missing",
            ["iat"] = now,
            ["exp"] = now + 3600,
        };
        if (includeAuthType) payload["authType"] = AuthTypes.Sms;
        if (includeAuthLevel) payload["auth_level"] = (int)AuthLevel.Phone;
        var token = await SignWithRingAsync(ring, JsonSerializer.Serialize(payload), TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<AuthenticationException>(
            () => service.ValidateTokenAsync(token, ct: TestContext.Current.CancellationToken));
        Assert.Equal(AuthCenterTokenClaimKeys.InvalidClaimsCode, ex.Message);
    }

    [Fact]
    public async Task GetCurrentTokenInfo_ReadsCanonicalClaimsFromAmbient()
    {
        var (service, _) = CreateServiceWithAmbient(new FakeTokenVerificationContext("u-500"));

        var info = await service.GetCurrentTokenInfoAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(info.Valid);
        Assert.Equal("u-500", info.UserId);
        Assert.Equal(AuthTypes.Sms, info.AuthType);
        Assert.Equal((int)AuthLevel.Phone, info.AuthLevel);
        Assert.Equal("jti-test", info.Jti);
    }

    [Fact]
    public async Task GetCurrentTokenInfo_MissingCanonicalClaims_FailsClosed()
    {
        var expiresAtUtc = DateTimeOffset.UtcNow.AddHours(2);
        var artifact = TokenVerificationArtifact.From(new BearerTokenVerificationResult(
            "u-500", "jti-test", expiresAtUtc, new Dictionary<string, string>()));
        var (service, _) = CreateServiceWithAmbient(new FixedTokenVerificationContext(artifact));

        var ex = await Assert.ThrowsAsync<AuthenticationException>(
            () => service.GetCurrentTokenInfoAsync(ct: TestContext.Current.CancellationToken));
        Assert.Equal(AuthCenterTokenClaimKeys.InvalidClaimsCode, ex.Message);
    }

    [Fact]
    public async Task ValidateToken_TamperedSignature_Rejected()
    {
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);
        // ⚠️ 篡改末组第一字符（X 位）而非末位字符——末位是 base64url 对的第二字符（Y 位），其低 4 位被解码丢弃，
        //    末位 A↔B 翻转可能落入 padding 位（解码逐字节相同 → 验签合法通过 → 测试 ~25% 概率误报失败）。
        var tampered = result.AccessToken[..^2] + (result.AccessToken[^2] == 'A' ? 'B' : 'A') + result.AccessToken[^1];

        var ex = await Assert.ThrowsAsync<AuthenticationException>(() => service.ValidateTokenAsync(tampered, ct: TestContext.Current.CancellationToken));
        Assert.Equal("INVALID_SIGNATURE", ex.Message);
    }

    [Fact]
    public async Task ValidateToken_AlgNone_Forged_Rejected()
    {
        var (service, _) = CreateService(AuthenticationTestHost.CreateOptions());
        // 构造 alg=none 伪造令牌（header {alg:none} + 空签名）
        var header = TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes("{\"alg\":\"none\",\"typ\":\"JWT\"}"));
        var payload = TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes("{\"sub\":\"user:u-attacker\",\"exp\":9999999999}"));
        var forged = $"{header}.{payload}.";

        var ex = await Assert.ThrowsAsync<AuthenticationException>(() => service.ValidateTokenAsync(forged, ct: TestContext.Current.CancellationToken));
        Assert.Equal("ALG_NOT_ALLOWED", ex.Message);
    }

    // AC-03（B 档）：格式类异常归一——Base64 解码失败 / JSON 结构非法 → TOKEN_MALFORMED（原散乱 FormatException/JsonException 上抛）

    [Fact]
    public async Task ValidateToken_MalformedBase64Header_NormalizedToTokenMalformed()
    {
        var (service, _) = CreateService(AuthenticationTestHost.CreateOptions());
        // '!' 非 base64url 字母表——header 段解码失败（此前散乱 FormatException 上抛）
        var forged = "!!!.e30.QUJD";

        var ex = await Assert.ThrowsAsync<AuthenticationException>(() => service.ValidateTokenAsync(forged, ct: TestContext.Current.CancellationToken));
        Assert.Equal("TOKEN_MALFORMED", ex.Message);
    }

    [Fact]
    public async Task ValidateToken_MalformedJsonHeader_NormalizedToTokenMalformed()
    {
        var (service, _) = CreateService(AuthenticationTestHost.CreateOptions());
        // header 段 Base64 合法但非 JSON——结构非法（此前散乱 JsonException 上抛）
        var header = TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes("not-json"));
        var forged = $"{header}.e30.QUJD";

        var ex = await Assert.ThrowsAsync<AuthenticationException>(() => service.ValidateTokenAsync(forged, ct: TestContext.Current.CancellationToken));
        Assert.Equal("TOKEN_MALFORMED", ex.Message);
    }

    [Fact]
    public async Task ValidateToken_Expired_Rejected()
    {
        var options = AuthenticationTestHost.CreateOptions();
        options.AccessTokenExpirationMinutes = -5; // 已过期
        var (service, stub) = CreateService(options);
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);
        var ex = await Assert.ThrowsAsync<AuthenticationException>(() => service.ValidateTokenAsync(result.AccessToken, ct: TestContext.Current.CancellationToken));
        Assert.Equal("TOKEN_EXPIRED", ex.Message);
    }

    [Fact]
    public async Task ValidateToken_UnknownKid_Rejected()
    {
        var (service, _) = CreateService(AuthenticationTestHost.CreateOptions());
        // 用未知 kid 伪造 header
        var header = TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\",\"kid\":\"attacker-kid\"}"));
        var payload = TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes("{\"sub\":\"user:u-x\",\"exp\":9999999999}"));
        var forged = $"{header}.{payload}.AAAA";

        var ex = await Assert.ThrowsAsync<AuthenticationException>(() => service.ValidateTokenAsync(forged, ct: TestContext.Current.CancellationToken));
        Assert.Equal("KID_UNKNOWN", ex.Message);
    }

    [Fact]
    public async Task ValidateToken_Revoked_Rejected()
    {
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);
        var validation = await service.ValidateTokenAsync(result.AccessToken, ct: TestContext.Current.CancellationToken);

        await service.RevokeTokenAsync(validation.Jti, "logout", validation.UserId, ct: TestContext.Current.CancellationToken);
        var ex = await Assert.ThrowsAsync<AuthenticationException>(() => service.ValidateTokenAsync(result.AccessToken, ct: TestContext.Current.CancellationToken));
        Assert.Equal("TOKEN_REVOKED", ex.Message);
        // AC-11（B 档）：logout 链路传 userId ——黑名单行落真实归属者（审计留痕；此前 UserId 空串）
        var blackRow = await stub.Use<AuthTokenBlacklistEntityDataService>().GetByJtiAsync(validation.Jti, ct: TestContext.Current.CancellationToken);
        Assert.Equal(validation.UserId, blackRow!.UserId);
    }

    // ── D4 Refresh rotation + TokenVersion + 重用检测 ────────────────

    [Fact]
    public async Task RefreshToken_Rotation_OldRevoked_NewPairIssued()
    {
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());
        var account = CreateAccount();
        var accountDs = stub.Use<AuthAccountEntityDataService>();
        await accountDs.CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);
        var oldRefresh = result.RefreshToken;

        var refreshed = await service.RefreshTokenAsync(new RefreshRequest(oldRefresh), ct: TestContext.Current.CancellationToken);
        Assert.NotEqual(oldRefresh, refreshed.RefreshToken);

        // 旧 refresh 已撤销——重用 → 检测泄露（B3b：业务异常转 DomainException 400）
        var ex = await Assert.ThrowsAsync<DomainException>(() => service.RefreshTokenAsync(new RefreshRequest(oldRefresh), ct: TestContext.Current.CancellationToken));
        Assert.Equal("REFRESH_REUSED", ex.ErrorCode);
    }

    [Fact]
    public async Task RefreshToken_TokenVersionMismatch_Rejected()
    {
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());
        var account = CreateAccount();
        var accountDs = stub.Use<AuthAccountEntityDataService>();
        await accountDs.CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);

        // 密码/绑定变更 → TokenVersion++（闭环）
        await accountDs.IncrementTokenVersionAsync(account.UId, ct: TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.RefreshTokenAsync(new RefreshRequest(result.RefreshToken), ct: TestContext.Current.CancellationToken));
        Assert.Equal("REFRESH_STALE", ex.ErrorCode);
    }

    [Fact]
    public async Task RefreshToken_ReuseDetected_RevokesAllForUser()
    {
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());
        var account = CreateAccount();
        var accountDs = stub.Use<AuthAccountEntityDataService>();
        await accountDs.CreateAsync(account, ct: TestContext.Current.CancellationToken);

        // 签发两个 refresh（同账号）
        var r1 = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);
        var r2 = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);

        // 正常刷新 r2（旧 r2 变 revoked）
        await service.RefreshTokenAsync(new RefreshRequest(r2.RefreshToken), ct: TestContext.Current.CancellationToken);
        // 重用旧 r2 → 泄露 → 撤销该用户全部 refresh（含 r1）
        var ex = await Assert.ThrowsAsync<DomainException>(() => service.RefreshTokenAsync(new RefreshRequest(r2.RefreshToken), ct: TestContext.Current.CancellationToken));
        Assert.Equal("REFRESH_REUSED", ex.ErrorCode);

        var refreshDs = stub.Use<AuthRefreshTokenEntityDataService>();
        // r1 也应被撤销（清场）
        var r1Row = await refreshDs.GetByTokenHashAsync(TokenService.Sha256Hex(r1.RefreshToken), ct: TestContext.Current.CancellationToken);
        Assert.NotNull(r1Row);
        Assert.True(r1Row!.IsRevoked);
    }

    // ── D5 密钥层（v0.28.0：统一 KeyRing；生产缺密钥/Issuer 的 fail-fast 归 AuthCenterSigningKeyRingProvider / 启动诊断） ──

    [Fact]
    public async Task IssueToken_KeyRingWithoutRs256Active_FailsLoudNoActiveKey()
    {
        // 旧面签发固定 GetActiveSigningKeyAsync("RS256")——KeyRing 无 RS256 Active（仅 ES256）→ no_active_key fail-loud
        // （启动期 AC-DIAG-011「无 RS256 Active 条目」的前置拦截对象即本语义）
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var ring = new SigningKeyRing(
            [new SigningKeyEntry("ec-only", "ES256", ec.ExportPkcs8PrivateKeyPem(), SigningKeyState.Active)]);
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions(), ring);
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<SigningKeyRingException>(() =>
            service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken));
        Assert.Equal(SigningKeyRingException.NoActiveKey, ex.ErrorCode);
    }

    [Fact]
    public async Task ValidateToken_HeaderAlgMismatchesKidEntryAlgorithm_RejectedAlgNotAllowed()
    {
        // 白名单内 alg（ES256）但与 kid 条目的算法（RS256）不一致 → ALG_NOT_ALLOWED（防算法混淆）
        var (service, _) = CreateService(AuthenticationTestHost.CreateOptions());
        var header = TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes("{\"alg\":\"ES256\",\"typ\":\"JWT\",\"kid\":\"test-key-1\"}"));
        var payload = TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes("{\"sub\":\"user:u-x\",\"exp\":9999999999}"));
        var forged = $"{header}.{payload}.AAAA";

        var ex = await Assert.ThrowsAsync<AuthenticationException>(() => service.ValidateTokenAsync(forged, ct: TestContext.Current.CancellationToken));
        Assert.Equal("ALG_NOT_ALLOWED", ex.Message);
    }

    [Fact]
    public async Task Es256KeyRing_MetadataExportsEcJwk_AndTokenVerifies()
    {
        // v0.28.0：EC 条目元数据 kty=EC/alg=ES256/crv/x/y（n/e 缺省且 JSON 省略）+ KeyRing 公开 JWK ECDsa 验签路径
        var options = AuthenticationTestHost.CreateOptions();
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var ring = new SigningKeyRing(
            [new SigningKeyEntry("ec-key-1", "ES256", ec.ExportPkcs8PrivateKeyPem(), SigningKeyState.Active)]);
        var (service, _) = CreateService(options, ring);

        var metadata = await service.GetMetadataAsync(ct: TestContext.Current.CancellationToken);
        var jwk = Assert.Single(metadata.Keys);
        Assert.Equal("EC", jwk.Kty);
        Assert.Equal("sig", jwk.Use);
        Assert.Equal("ES256", jwk.Alg);
        Assert.Equal("ec-key-1", jwk.Kid);
        Assert.Equal("P-256", jwk.Crv);
        Assert.False(string.IsNullOrWhiteSpace(jwk.X));
        Assert.False(string.IsNullOrWhiteSpace(jwk.Y));
        Assert.Null(jwk.N);
        Assert.Null(jwk.E);
        var json = JsonSerializer.Serialize(jwk);
        Assert.DoesNotContain("\"n\"", json);
        Assert.DoesNotContain("\"e\"", json);
        Assert.DoesNotContain("\"d\"", json);

        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var payload = new Dictionary<string, object?>
        {
            ["iss"] = options.Issuer,
            ["sub"] = "user:u-ec",
            ["userId"] = "u-ec",
            ["authType"] = AuthTypes.Sms,
            ["auth_level"] = (int)AuthLevel.Phone,
            ["jti"] = "jti-ec",
            ["iat"] = now,
            ["exp"] = now + 3600,
        };
        using var signHandle = await ring.GetActiveSigningKeyAsync("ES256", ct);
        var headerB64 = TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes(
            $"{{\"alg\":\"{signHandle.Algorithm}\",\"typ\":\"JWT\",\"kid\":\"{signHandle.Kid}\"}}"));
        var payloadB64 = TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)));
        var signingInput = headerB64 + "." + payloadB64;
        var signature = await signHandle.SignAsync(Encoding.UTF8.GetBytes(signingInput), ct);
        var token = signingInput + "." + TokenService.Base64UrlEncode(signature);

        var validation = await service.ValidateTokenAsync(token, ct: ct);
        Assert.Equal("u-ec", validation.UserId);
        Assert.Equal(AuthTypes.Sms, validation.AuthType);
        Assert.Equal((int)AuthLevel.Phone, validation.AuthLevel);
        Assert.Equal("jti-ec", validation.Jti);
    }

    [Fact]
    public async Task Dev_MissingSigningKey_AutoGeneratesTemporary()
    {
        // dev 分支（无密钥配置且非生产）：临时 RSA 密钥由 KeyRing（生产由 provider 单例首建）提供——CreateRing 等价 dev 条目
        var options = new AuthCenterOptions { IsProduction = false, Issuer = "auth-test" };
        var (service, stub) = CreateService(options);
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);
        Assert.Equal(3, result.AccessToken.Split('.').Length);
    }

    // ── AC-08（V0.13.1）：Long-lived 契约实现 + 黑名单 TTL 适配 ────────

    [Fact]
    public async Task IssueToken_LongLived_ExpAndClaim()
    {
        // IsLongLived: true → exp = LongLivedTokenExpirationDays（≠2h）+ payload long_lived: true + ExpiresIn 长时态秒数
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(
            new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone, IsLongLived: true), ct: TestContext.Current.CancellationToken);

        var payload = JsonDocument.Parse(Decode(result.AccessToken.Split('.')[1])).RootElement;
        var expSeconds = payload.GetProperty("exp").GetInt64();
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(payload.GetProperty("iat").GetInt64());
        var expected = issuedAt.AddDays(7);   // LongLivedTokenExpirationDays 默认 7
        Assert.InRange(DateTimeOffset.FromUnixTimeSeconds(expSeconds), expected.AddSeconds(-30), expected.AddSeconds(30));
        Assert.True(payload.GetProperty("long_lived").GetBoolean());
        Assert.Equal((int)TimeSpan.FromDays(7).TotalSeconds, result.ExpiresIn);
    }

    [Fact]
    public async Task IssueToken_Default_Unchanged()
    {
        // 不传 IsLongLived → exp 恒 AccessTokenExpirationMinutes（2h 基线锁定）+ refresh 生命周期不变（30d）+ long_lived false
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(
            new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);

        var payload = JsonDocument.Parse(Decode(result.AccessToken.Split('.')[1])).RootElement;
        var expSeconds = payload.GetProperty("exp").GetInt64();
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(payload.GetProperty("iat").GetInt64());
        var expected = issuedAt.AddMinutes(120);   // AccessTokenExpirationMinutes 默认 120
        Assert.InRange(DateTimeOffset.FromUnixTimeSeconds(expSeconds), expected.AddSeconds(-30), expected.AddSeconds(30));
        Assert.False(payload.GetProperty("long_lived").GetBoolean());
        Assert.Equal(120 * 60, result.ExpiresIn);

        // refresh 生命周期不变（30d rotation 收权点）
        var refreshRow = await stub.Use<AuthRefreshTokenEntityDataService>()
            .GetByTokenHashAsync(TokenService.Sha256Hex(result.RefreshToken), ct: TestContext.Current.CancellationToken);
        Assert.NotNull(refreshRow);
        Assert.InRange(refreshRow!.ExpiresAt, DateTime.UtcNow.AddDays(29), DateTime.UtcNow.AddDays(31));
    }

    [Fact]
    public async Task ValidateToken_LongLivedClaim_RoundTrip()
    {
        // 长时态 token 验签回读 long_lived claim（Claims 字典 "true"——容缺失键）
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());
        var account = CreateAccount();
        await stub.Use<AuthAccountEntityDataService>().CreateAsync(account, ct: TestContext.Current.CancellationToken);

        var result = await service.IssueTokenAsync(
            new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone, IsLongLived: true), ct: TestContext.Current.CancellationToken);
        var validation = await service.ValidateTokenAsync(result.AccessToken, ct: TestContext.Current.CancellationToken);

        Assert.Equal("true", validation.Claims["long_lived"]);
    }

    [Fact]
    public async Task RevokeToken_LongLived_BlacklistCoversFullLife()
    {
        // 长时态 token 签发后撤销 → 黑名单行 ExpiresAt 覆盖至签发生命周期（传 exp 精准覆盖）；
        // 缺省回退 LongLivedTokenExpirationDays（保守覆盖任何签发形态）；对照 2h 常规 token 传 exp 行生命周期 = 2h
        var (service, stub) = CreateService(AuthenticationTestHost.CreateOptions());
        var account = CreateAccount();
        var accountDs = stub.Use<AuthAccountEntityDataService>();
        await accountDs.CreateAsync(account, ct: TestContext.Current.CancellationToken);

        // 长时态：撤销传 token exp → 黑名单覆盖至 7d 生命末端
        var longLived = await service.IssueTokenAsync(
            new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone, IsLongLived: true), ct: TestContext.Current.CancellationToken);
        var longVal = await service.ValidateTokenAsync(longLived.AccessToken, ct: TestContext.Current.CancellationToken);
        await service.RevokeTokenAsync(longVal.Jti, "revoke", longVal.UserId, longVal.ExpiresAtUtc, ct: TestContext.Current.CancellationToken);
        var longRow = await stub.Use<AuthTokenBlacklistEntityDataService>().GetByJtiAsync(longVal.Jti, ct: TestContext.Current.CancellationToken);
        // SQLite DateTime 本地化 +8h 存取（既有 SmsVerificationServiceTests L88 同款）——用 ±12h 容差
        // （区分 7d 长时态 vs 2h 常规：长时态末端 ±12h 不包含 now+2h，若实现回归为 2h 本断言必红）
        Assert.InRange(longRow!.ExpiresAt, longVal.ExpiresAtUtc.AddHours(-12), longVal.ExpiresAtUtc.AddHours(12));   // 精准覆盖（7d 而非 2h）

        // 2h 常规：撤销传 token exp → 黑名单行 2h 生命周期不变
        var normal = await service.IssueTokenAsync(
            new TokenIssueRequest(account.UId, AuthTypes.Sms, (int)AuthLevel.Phone), ct: TestContext.Current.CancellationToken);
        var normalVal = await service.ValidateTokenAsync(normal.AccessToken, ct: TestContext.Current.CancellationToken);
        await service.RevokeTokenAsync(normalVal.Jti, "revoke", normalVal.UserId, normalVal.ExpiresAtUtc, ct: TestContext.Current.CancellationToken);
        var normalRow = await stub.Use<AuthTokenBlacklistEntityDataService>().GetByJtiAsync(normalVal.Jti, ct: TestContext.Current.CancellationToken);
        Assert.InRange(normalRow!.ExpiresAt, normalVal.ExpiresAtUtc.AddHours(-12), normalVal.ExpiresAtUtc.AddHours(12));   // 2h 生命周期不变

        // 缺省（纯 jti 撤销、无载荷）→ 保守回退 7d（覆盖任何签发形态——多留不早删）
        await service.RevokeTokenAsync("jti-default-fallback", "revoke", null, ct: TestContext.Current.CancellationToken);
        var fallbackRow = await stub.Use<AuthTokenBlacklistEntityDataService>().GetByJtiAsync("jti-default-fallback", ct: TestContext.Current.CancellationToken);
        Assert.InRange(fallbackRow!.ExpiresAt, DateTime.UtcNow.AddDays(6.5), DateTime.UtcNow.AddDays(7.5));
    }

    // ── helpers ───────────────────────────────────────────────────────

    private static (TokenService Service, StubDomainUser Stub) CreateServiceWithAmbient(ITokenVerificationContext context)
    {
        var options = AuthenticationTestHost.CreateOptions();
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        var stub = AuthenticationTestHost.CreateStub(fsql, register: (services, user) =>
        {
            AuthenticationTestHost.AddAuthRelationSupport(services, user);
            services.AddSingleton(context);
        });
        var service = new TokenService(
            stub, CreateRing(options), Options.Create(options),
            new MemoryTokenBlacklistCache(new MemoryCache(new MemoryCacheOptions())), NullLogger<TokenService>.Instance);
        return (service, stub);
    }

    /// <summary>用给定 KeyRing 的 Active 句柄重签自定义 payload（测试缺规范键等边界——与 TokenService 签发同一密钥/path）。</summary>
    private static async Task<string> SignWithRingAsync(ISigningKeyRing keyRing, string payloadJson, CancellationToken ct)
    {
        using var handle = await keyRing.GetActiveSigningKeyAsync("RS256", ct);
        var header = TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes(
            $"{{\"alg\":\"{handle.Algorithm}\",\"typ\":\"JWT\",\"kid\":\"{handle.Kid}\"}}"));
        var payload = TokenService.Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        var signingInput = header + "." + payload;
        var signature = await handle.SignAsync(Encoding.UTF8.GetBytes(signingInput), ct);
        return signingInput + "." + TokenService.Base64UrlEncode(signature);
    }

    private sealed class FixedTokenVerificationContext(TokenVerificationArtifact artifact) : ITokenVerificationContext
    {
        public TokenVerificationArtifact? Current { get; } = artifact;
    }

    private static string Decode(string base64Url)
    {
        var s = base64Url.Replace('-', '+').Replace('_', '/');
        s += new string('=', (4 - s.Length % 4) % 4);
        return Encoding.UTF8.GetString(Convert.FromBase64String(s));
    }
}
