using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.Testing.Shared;
using Xunit;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.25.0 WP-F 启动期配置诊断（<see cref="AuthCenterStartupDiagnostics"/>）测试——逐条规则 AC-DIAG-001~006
/// 命中/不命中、日志级别与启动 fail-fast 路径（<c>AuthCenterExtensionInitializer.InitializeAsync</c> 在
/// KeyRing 预检 <c>AuthCenterSigningKeyRingProvider.EnsureLoaded()</c> 之前调用同一 <see cref="AuthCenterStartupDiagnostics.LogAndThrowIfErrors"/> 入口）。
/// <para>v0.28.0 扩展：AC-DIAG-010（标准协议面 Issuer）/ AC-DIAG-011（KeyRing 配置静态检查与失败映射）/ AC-DIAG-013（CORS）
/// 及 OAuth 同批配置校验（不新增诊断码，<see cref="AuthCenterStartupDiagnostics.ValidateOAuthConfiguration"/>）。</para>
/// <para>规则明细单源：<c>docs/AuthCenter/部署形态与接入方式-使用指南.md</c>「启动期诊断」。</para>
/// </summary>
public class AuthCenterStartupDiagnosticsTests
{
    // ── AC-DIAG-001（生产 Issuer 非绝对 http/https URL → Warning） ──

    [Fact]
    public void Collect_ProductionValidConfig_ReturnsNoDiagnostics()
    {
        var diagnostics = AuthCenterStartupDiagnostics.Collect(ProductionOptions(), isMemoryRateLimit: false);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Collect_DevelopmentMinimalConfig_ReturnsNoDiagnostics()
    {
        // 开发模式不报 001/002/005/006（仅 003/004 全模式生效）；默认空 SigningKeys 也不报 004
        var options = DevelopmentOptions();
        options.RedirectUriWhitelist = [];

        var diagnostics = AuthCenterStartupDiagnostics.Collect(options, isMemoryRateLimit: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Collect_Production_NonUrlIssuer_ReportsAcDiag001Warning()
    {
        var options = ProductionOptions();
        options.Issuer = "auth-instance-1";

        var diag = Assert.Single(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.IssuerNotAbsoluteUrlCode);
        Assert.Equal(LogLevel.Warning, diag.Severity);
        Assert.Contains("AuthCenterOptions.Issuer", diag.Message, StringComparison.Ordinal);
        Assert.Contains("https://<host>/<path>", diag.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/auth")]
    [InlineData("ftp://auth.example.com/auth")]
    [InlineData("auth.example.com/auth")]
    public void Collect_Production_IssuerNotAbsoluteHttpUrl_ReportsAcDiag001(string issuer)
    {
        var options = ProductionOptions();
        options.Issuer = issuer;

        Assert.Contains(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.IssuerNotAbsoluteUrlCode);
    }

    [Fact]
    public void Collect_Production_ValidHttpIssuer_DoesNotReportAcDiag001()
    {
        var options = ProductionOptions();
        options.Issuer = "http://auth.example.com/auth";   // http/https 均接受（IsAbsoluteHttpUrl）

        Assert.DoesNotContain(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.IssuerNotAbsoluteUrlCode);
    }

    [Fact]
    public void Collect_Production_BlankIssuer_DoesNotReportAcDiag001()
    {
        // 空白 Issuer 由 TokenService.LoadKeysCore 既有 fail-fast 处理——诊断不重复报
        var options = ProductionOptions();
        options.Issuer = "   ";

        Assert.DoesNotContain(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.IssuerNotAbsoluteUrlCode);
    }

    [Fact]
    public void Collect_Development_NonUrlIssuer_DoesNotReportAcDiag001()
    {
        var options = DevelopmentOptions();
        options.Issuer = "auth-instance-1";

        Assert.DoesNotContain(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.IssuerNotAbsoluteUrlCode);
    }

    // ── AC-DIAG-002（生产 Audience 空白 → Warning） ──

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Collect_Production_MissingAudience_ReportsAcDiag002Warning(string? audience)
    {
        var options = ProductionOptions();
        options.Audience = audience;

        var diag = Assert.Single(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.AudienceMissingCode);
        Assert.Equal(LogLevel.Warning, diag.Severity);
        Assert.Contains("AuthCenterOptions.Audience", diag.Message, StringComparison.Ordinal);
        Assert.Contains("missing_aud", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Collect_Production_WithAudience_DoesNotReportAcDiag002()
    {
        var options = ProductionOptions();
        options.Audience = "my-api";

        Assert.DoesNotContain(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.AudienceMissingCode);
    }

    [Fact]
    public void Collect_Development_MissingAudience_DoesNotReportAcDiag002()
    {
        var options = DevelopmentOptions();
        options.Audience = null;

        Assert.DoesNotContain(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.AudienceMissingCode);
    }

    // ── AC-DIAG-003（重复非空 Kid → Error，全模式生效） ──

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Collect_DuplicateKid_ReportsAcDiag003Error(bool isProduction)
    {
        var options = isProduction ? ProductionOptions() : DevelopmentOptions();
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "dup-key", PrivateKeyPath = "/keys/k1.pem" },
            new SigningKeyConfig { Kid = "dup-key", PrivateKeyPath = "/keys/k2.pem" }
        ];

        var diag = Assert.Single(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.DuplicateKidCode);
        Assert.Equal(LogLevel.Error, diag.Severity);
        Assert.Contains("AC-DIAG-003", diag.Message, StringComparison.Ordinal);
        Assert.Contains("dup-key", diag.Message, StringComparison.Ordinal);
        Assert.Contains("SigningKeys", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Collect_DuplicateKid_MultipleDuplicates_AllListedInDeterministicOrder()
    {
        var options = DevelopmentOptions();
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "b-key" },
            new SigningKeyConfig { Kid = "a-key" },
            new SigningKeyConfig { Kid = "b-key" },
            new SigningKeyConfig { Kid = "a-key" },
            new SigningKeyConfig { Kid = "a-key" }
        ];

        var diag = Assert.Single(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.DuplicateKidCode);
        Assert.Contains("a-key, b-key", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Collect_KidComparison_IsOrdinalCaseSensitive()
    {
        var options = DevelopmentOptions();
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "Key" },
            new SigningKeyConfig { Kid = "key" }
        ];

        Assert.DoesNotContain(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.DuplicateKidCode);
    }

    [Fact]
    public void Collect_UniqueKids_DoesNotReportAcDiag003()
    {
        var options = ProductionOptions();
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "rsa-key-1", PrivateKeyPath = "/keys/k1.pem" },
            new SigningKeyConfig { Kid = "rsa-key-2", PrivateKeyPath = "/keys/k2.pem" }
        ];

        Assert.Empty(Collect(options));
    }

    // ── AC-DIAG-004（空白 Kid 条目 → Warning，全模式生效） ──

    [Fact]
    public void Collect_BlankKid_ReportsAcDiag004Warning()
    {
        var options = ProductionOptions();
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "rsa-key-1", PrivateKeyPath = "/keys/k1.pem" },
            new SigningKeyConfig { Kid = "", PrivateKeyPath = "/keys/k2.pem" },
            new SigningKeyConfig { Kid = "   ", PrivateKeyPath = "/keys/k3.pem" }
        ];

        var diag = Assert.Single(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.BlankKidCode);
        Assert.Equal(LogLevel.Warning, diag.Severity);
        Assert.Contains("2", diag.Message, StringComparison.Ordinal);   // 空白 Kid 条目计数
        Assert.DoesNotContain(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.DuplicateKidCode);
    }

    [Fact]
    public void Collect_BlankKidEntries_AreNotTreatedAsDuplicates()
    {
        var options = DevelopmentOptions();
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "" },
            new SigningKeyConfig { Kid = " " }   // 与 "" 不同字面但不参与重复判定（两者均空白）
        ];

        Assert.DoesNotContain(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.DuplicateKidCode);
        Assert.Contains(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.BlankKidCode);
    }

    [Fact]
    public void Collect_DuplicateKid_AndBlankKid_ReportsBothDiagnostics()
    {
        var options = DevelopmentOptions();
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "dup-key" },
            new SigningKeyConfig { Kid = "dup-key" },
            new SigningKeyConfig { Kid = "" }
        ];

        var codes = Collect(options).Select(d => d.Code).ToList();
        Assert.Contains(AuthCenterStartupDiagnostics.DuplicateKidCode, codes);
        Assert.Contains(AuthCenterStartupDiagnostics.BlankKidCode, codes);
    }

    // ── AC-DIAG-005（生产 + 进程内 MemoryRateLimitCheck → Warning） ──

    [Fact]
    public void Collect_Production_MemoryRateLimit_ReportsAcDiag005Warning()
    {
        var diag = Assert.Single(Collect(ProductionOptions(), isMemoryRateLimit: true),
            d => d.Code == AuthCenterStartupDiagnostics.MemoryRateLimitInProductionCode);
        Assert.Equal(LogLevel.Warning, diag.Severity);
        Assert.Contains("MemoryRateLimitCheck", diag.Message, StringComparison.Ordinal);
        Assert.Contains("SqlCountRateLimitCheck", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Collect_Production_NonMemoryRateLimit_DoesNotReportAcDiag005()
    {
        Assert.DoesNotContain(Collect(ProductionOptions(), isMemoryRateLimit: false),
            d => d.Code == AuthCenterStartupDiagnostics.MemoryRateLimitInProductionCode);
    }

    [Fact]
    public void Collect_Development_MemoryRateLimit_DoesNotReportAcDiag005()
    {
        Assert.DoesNotContain(Collect(DevelopmentOptions(), isMemoryRateLimit: true),
            d => d.Code == AuthCenterStartupDiagnostics.MemoryRateLimitInProductionCode);
    }

    // ── AC-DIAG-006（生产 RedirectUriWhitelist 空/null → Warning） ──

    [Fact]
    public void Collect_Production_EmptyRedirectUriWhitelist_ReportsAcDiag006Warning()
    {
        var options = ProductionOptions();
        options.RedirectUriWhitelist = [];

        var diag = Assert.Single(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.RedirectUriWhitelistEmptyCode);
        Assert.Equal(LogLevel.Warning, diag.Severity);
        Assert.Contains("RedirectUriWhitelist", diag.Message, StringComparison.Ordinal);
        Assert.Contains("TICKET_REDIRECT_URI_NOT_ALLOWED", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Collect_Production_NullRedirectUriWhitelist_ReportsAcDiag006Warning()
    {
        var options = ProductionOptions();
        options.RedirectUriWhitelist = null!;

        Assert.Contains(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.RedirectUriWhitelistEmptyCode);
    }

    [Fact]
    public void Collect_Production_WithRedirectUriWhitelist_DoesNotReportAcDiag006()
    {
        Assert.DoesNotContain(Collect(ProductionOptions()),
            d => d.Code == AuthCenterStartupDiagnostics.RedirectUriWhitelistEmptyCode);
    }

    [Fact]
    public void Collect_Development_EmptyRedirectUriWhitelist_DoesNotReportAcDiag006()
    {
        var options = DevelopmentOptions();
        options.RedirectUriWhitelist = [];

        Assert.DoesNotContain(Collect(options, isMemoryRateLimit: false),
            d => d.Code == AuthCenterStartupDiagnostics.RedirectUriWhitelistEmptyCode);
    }

    // ── 边界：CurrentKid 不在 SigningKeys（既有合法补充行为）不报错 ──

    [Fact]
    public void Collect_CurrentKidNotInSigningKeys_DoesNotReportError()
    {
        var options = ProductionOptions();
        options.CurrentKid = "rsa-key-2";   // SigningKeyPath 签发密钥会自动补入验证集（留钥轮换合法形态）
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "rsa-key-1", PrivateKeyPath = "/keys/k1.pem" }
        ];

        var diagnostics = AuthCenterStartupDiagnostics.Collect(options, isMemoryRateLimit: false);

        Assert.Empty(diagnostics);
        Assert.DoesNotContain(diagnostics, d => d.Severity == LogLevel.Error);
    }

    // ── AC-DIAG-010（标准协议面 master 开启 + Issuer 非法 → Error） ──

    private static AuthCenterEndpointOptions OAuthMasterOn() => new() { OAuthProtocolEndpointsEnabled = true };

    [Fact]
    public void Collect_OAuthMasterOn_ValidHttpsIssuer_DoesNotReportAcDiag010()
    {
        Assert.DoesNotContain(
            Collect(ProductionOptions(), endpointOptions: OAuthMasterOn()),
            d => d.Code == AuthCenterStartupDiagnostics.OAuthIssuerInvalidCode);
    }

    [Fact]
    public void Collect_OAuthMasterOn_IssuerWithPathPrefix_DoesNotReportAcDiag010()
    {
        var options = ProductionOptions();
        options.Issuer = "https://auth.example.com/tenant/auth";

        Assert.DoesNotContain(
            Collect(options, endpointOptions: OAuthMasterOn()),
            d => d.Code == AuthCenterStartupDiagnostics.OAuthIssuerInvalidCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("auth-instance-1")]
    [InlineData("http://auth.example.com/auth")]
    [InlineData("https://auth.example.com/oauth")]
    [InlineData("https://auth.example.com/")]
    [InlineData("https://auth.example.com/authx")]
    [InlineData("https://auth.example.com/auth?x=1")]
    [InlineData("https://auth.example.com/auth#frag")]
    [InlineData(" https://auth.example.com/auth")]
    public void Collect_OAuthMasterOn_InvalidIssuer_ReportsAcDiag010Error(string issuer)
    {
        var options = ProductionOptions();
        options.Issuer = issuer;

        var diag = Assert.Single(Collect(options, endpointOptions: OAuthMasterOn()),
            d => d.Code == AuthCenterStartupDiagnostics.OAuthIssuerInvalidCode);
        Assert.Equal(LogLevel.Error, diag.Severity);
        Assert.Contains("AC-DIAG-010", diag.Message, StringComparison.Ordinal);
        Assert.Contains("/auth", diag.Message, StringComparison.Ordinal);
        Assert.Contains("OAuthProtocolEndpointsEnabled", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Collect_OAuthMasterOff_NonUrlIssuer_DoesNotReportAcDiag010()
    {
        var options = ProductionOptions();
        options.Issuer = "auth-instance-1";

        Assert.DoesNotContain(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.OAuthIssuerInvalidCode);
        Assert.DoesNotContain(Collect(options, endpointOptions: new AuthCenterEndpointOptions()),
            d => d.Code == AuthCenterStartupDiagnostics.OAuthIssuerInvalidCode);
    }

    [Fact]
    public void LogAndThrowIfErrors_OAuthMasterOn_InvalidIssuer_LogsErrorAndThrowsAcDiag010()
    {
        var options = ProductionOptions();
        options.Issuer = "http://auth.example.com/auth";
        var logger = new CapturingLogger();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            AuthCenterStartupDiagnostics.LogAndThrowIfErrors(logger, options, isMemoryRateLimit: false, endpointOptions: OAuthMasterOn()));

        Assert.Contains("AC-DIAG-010", ex.Message, StringComparison.Ordinal);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("AC-DIAG-010", StringComparison.Ordinal));
    }

    // ── AC-DIAG-011（KeyRing 配置静态检查 + 失败映射 → Error） ──

    [Fact]
    public void Collect_SigningKeyAlgNotWhitelisted_ReportsAcDiag011Error()
    {
        var options = ProductionOptions();
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "rsa-key-1", PrivateKeyPath = "/keys/k1.pem" },
            new SigningKeyConfig { Kid = "old-key", PrivateKeyPath = "/keys/k2.pem", Alg = "HS256" }
        ];

        var diag = Assert.Single(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.KeyRingInvalidCode);
        Assert.Equal(LogLevel.Error, diag.Severity);
        Assert.Contains("HS256", diag.Message, StringComparison.Ordinal);
        Assert.Contains("old-key", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Collect_CurrentKidIsEs256_NoRs256Active_ReportsAcDiag011Error()
    {
        var options = ProductionOptions();
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "rsa-key-1", PrivateKeyPath = "/keys/k1.pem", Alg = "ES256" }
        ];

        var diag = Assert.Single(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.KeyRingInvalidCode);
        Assert.Equal(LogLevel.Error, diag.Severity);
        Assert.Contains("RS256", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Collect_PassiveEs256Entry_WithRs256Active_DoesNotReportAcDiag011()
    {
        var options = ProductionOptions();
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "rsa-key-1", PrivateKeyPath = "/keys/k1.pem" },
            new SigningKeyConfig { Kid = "ec-key-2", PrivateKeyPath = "/keys/k2.pem", Alg = "ES256" }
        ];

        Assert.DoesNotContain(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.KeyRingInvalidCode);
    }

    [Fact]
    public void Collect_PublicOnlySigningKeyEntry_ReportsAcDiag011Error()
    {
        var options = ProductionOptions();
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "rsa-key-1", PrivateKeyPath = "/keys/k1.pem" },
            new SigningKeyConfig { Kid = "old-key", PublicKeyPath = "/keys/old.pub.pem" }
        ];

        var diag = Assert.Single(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.KeyRingInvalidCode);
        Assert.Equal(LogLevel.Error, diag.Severity);
        Assert.Contains("old-key", diag.Message, StringComparison.Ordinal);
        Assert.Contains("公钥", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Collect_ManifestMode_SkipsSigningKeysStaticCheck()
    {
        var options = ProductionOptions();
        options.OAuth.SigningKeyManifestPath = "/keys/manifest.json";
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "k1", Alg = "HS256" }
        ];

        Assert.DoesNotContain(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.KeyRingInvalidCode);
    }

    /// <summary>
    /// P2-6：manifest 模式（<c>OAuth.SigningKeyManifestPath</c> 非空）下 <c>SigningKeys</c> 不再作为密钥源——
    /// AC-DIAG-003（重复 kid）/ AC-DIAG-004（空 kid）为配置模式（非 manifest）专属，残留配置不得阻断启动或误导告警。
    /// </summary>
    [Fact]
    public void Collect_ManifestMode_SkipsDuplicateAndBlankKidDiagnostics()
    {
        var options = ProductionOptions();
        options.OAuth.SigningKeyManifestPath = "/keys/manifest.json";
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "dup-key" },
            new SigningKeyConfig { Kid = "dup-key" },
            new SigningKeyConfig { Kid = "" }
        ];

        var diagnostics = Collect(options);

        Assert.DoesNotContain(diagnostics, d => d.Code == AuthCenterStartupDiagnostics.DuplicateKidCode);
        Assert.DoesNotContain(diagnostics, d => d.Code == AuthCenterStartupDiagnostics.BlankKidCode);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Collect_NonManifestMode_StillReportsDuplicateAndBlankKidDiagnostics()
    {
        var options = DevelopmentOptions();
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "dup-key" },
            new SigningKeyConfig { Kid = "dup-key" },
            new SigningKeyConfig { Kid = "" }
        ];

        var codes = Collect(options).Select(d => d.Code).ToList();

        Assert.Contains(AuthCenterStartupDiagnostics.DuplicateKidCode, codes);
        Assert.Contains(AuthCenterStartupDiagnostics.BlankKidCode, codes);
    }

    [Fact]
    public void BuildKeyRingFailureException_ConfigMode_MapsToAcDiag011WithErrorCode()
    {
        var cause = new SigningKeyRingException(SigningKeyRingException.NoActiveKey, "no active key");

        var ex = AuthCenterStartupDiagnostics.BuildKeyRingFailureException(manifestMode: false, cause);

        Assert.Contains("AC-DIAG-011", ex.Message, StringComparison.Ordinal);
        Assert.Contains(SigningKeyRingException.NoActiveKey, ex.Message, StringComparison.Ordinal);
        Assert.Same(cause, ex.InnerException);
    }

    [Fact]
    public void BuildKeyRingFailureException_ManifestMode_MapsToAcDiag012()
    {
        var cause = new SigningKeyRingException(SigningKeyRingException.SigningKeyLoadFailed, "manifest unreadable");

        var ex = AuthCenterStartupDiagnostics.BuildKeyRingFailureException(manifestMode: true, cause);

        Assert.Contains("AC-DIAG-012", ex.Message, StringComparison.Ordinal);
        Assert.Contains(SigningKeyRingException.SigningKeyLoadFailed, ex.Message, StringComparison.Ordinal);
        Assert.Same(cause, ex.InnerException);
    }

    [Fact]
    public void BuildKeyRingFailureException_ManifestMode_ScopeMentionsMissingRs256Active()
    {
        var ex = AuthCenterStartupDiagnostics.BuildKeyRingFailureException(
            manifestMode: true, new InvalidOperationException("manifest 缺少 RS256 Active 条目"));

        Assert.Contains("缺少 RS256 Active 条目", ex.Message, StringComparison.Ordinal);
    }

    // ── EnsureKeyRingLoadedAsync（启动预检：manifest 模式 RS256 Active fail-fast → AC-DIAG-012；P1-2） ──

    /// <summary>
    /// P1-2：manifest 模式仅 ES256 Active（无 RS256 Active）→ 预检 fail-fast（AC-DIAG-012），
    /// 消息含无 RS256 Active 要点、cause 含 RS256（旧 TokenService 私有面签发需要 RS256 Active）。
    /// </summary>
    [Fact]
    public async Task EnsureKeyRingLoadedAsync_ManifestMode_Es256ActiveOnly_ThrowsAcDiag012WithRs256Cause()
    {
        var dir = OAuthTestSupport.NewTempDir();
        OAuthTestSupport.WriteEcKey(dir, "ec-only");
        var manifestPath = Path.Combine(dir, "keys.json");
        File.WriteAllText(manifestPath,
            "{\"keys\":[{\"kid\":\"ec-only\",\"alg\":\"ES256\",\"state\":\"active\",\"pemFile\":\"ec-only-private.pem\"}]}");
        var options = new AuthCenterOptions { CurrentKid = "ec-only" };
        options.OAuth.SigningKeyManifestPath = manifestPath;
        using var sp = CreateKeyRingServiceProvider(options);
        var logger = new CapturingLogger();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => AuthCenterStartupDiagnostics.EnsureKeyRingLoadedAsync(sp, options, logger));

        Assert.Contains("AC-DIAG-012", ex.Message, StringComparison.Ordinal);
        Assert.Contains("RS256", ex.Message, StringComparison.Ordinal);
        var cause = Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("RS256", cause.Message, StringComparison.Ordinal);
        Assert.Contains("ES256", cause.Message, StringComparison.Ordinal);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("AC-DIAG-012", StringComparison.Ordinal));
    }

    /// <summary>P1-2：manifest 有 RS256 但仅 Passive（Active 仍为 ES256）→ 同样 fail-fast（须 RS256 <b>Active</b>）。</summary>
    [Fact]
    public async Task EnsureKeyRingLoadedAsync_ManifestMode_Rs256PassiveOnly_ThrowsAcDiag012()
    {
        var dir = OAuthTestSupport.NewTempDir();
        OAuthTestSupport.WriteRsaKey(dir, "rsa-old");
        OAuthTestSupport.WriteEcKey(dir, "ec-active");
        var manifestPath = Path.Combine(dir, "keys.json");
        File.WriteAllText(manifestPath,
            "{\"keys\":["
            + "{\"kid\":\"rsa-old\",\"alg\":\"RS256\",\"state\":\"passive\",\"pemFile\":\"rsa-old-private.pem\"},"
            + "{\"kid\":\"ec-active\",\"alg\":\"ES256\",\"state\":\"active\",\"pemFile\":\"ec-active-private.pem\"}]}");
        var options = new AuthCenterOptions { CurrentKid = "ec-active" };
        options.OAuth.SigningKeyManifestPath = manifestPath;
        using var sp = CreateKeyRingServiceProvider(options);
        var logger = new CapturingLogger();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => AuthCenterStartupDiagnostics.EnsureKeyRingLoadedAsync(sp, options, logger));

        Assert.Contains("AC-DIAG-012", ex.Message, StringComparison.Ordinal);
        var cause = Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("RS256", cause.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnsureKeyRingLoadedAsync_ManifestMode_Rs256Active_Passes()
    {
        var dir = OAuthTestSupport.NewTempDir();
        OAuthTestSupport.WriteRsaKey(dir, "rsa-1");
        var manifestPath = Path.Combine(dir, "keys.json");
        File.WriteAllText(manifestPath,
            "{\"keys\":[{\"kid\":\"rsa-1\",\"alg\":\"RS256\",\"state\":\"active\",\"pemFile\":\"rsa-1-private.pem\"}]}");
        var options = new AuthCenterOptions { CurrentKid = "rsa-1" };
        options.OAuth.SigningKeyManifestPath = manifestPath;
        using var sp = CreateKeyRingServiceProvider(options);
        var logger = new CapturingLogger();

        await AuthCenterStartupDiagnostics.EnsureKeyRingLoadedAsync(sp, options, logger);

        Assert.Empty(logger.Entries);
    }

    // ── AC-DIAG-013（CORS 白名单含 * / 生产非 https / 非法源 → Error） ──

    [Fact]
    public void Collect_CorsWildcard_ReportsAcDiag013Error()
    {
        var options = ProductionOptions();
        options.OAuth.CorsAllowedOrigins = ["*"];

        var diag = Assert.Single(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.CorsOriginInvalidCode);
        Assert.Equal(LogLevel.Error, diag.Severity);
        Assert.Contains("*", diag.Message, StringComparison.Ordinal);
        Assert.Contains("CorsAllowedOrigins", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Collect_CorsSubdomainWildcard_ReportsAcDiag013Error()
    {
        var options = ProductionOptions();
        options.OAuth.CorsAllowedOrigins = ["https://*.example.com"];

        Assert.Contains(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.CorsOriginInvalidCode);
    }

    [Fact]
    public void Collect_ProductionCorsHttpOrigin_ReportsAcDiag013Error()
    {
        var options = ProductionOptions();
        options.OAuth.CorsAllowedOrigins = ["http://app.example.com"];

        Assert.Contains(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.CorsOriginInvalidCode);
    }

    [Fact]
    public void Collect_ProductionCorsHttpsOrigin_DoesNotReportAcDiag013()
    {
        var options = ProductionOptions();
        options.OAuth.CorsAllowedOrigins = ["https://app.example.com"];

        Assert.DoesNotContain(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.CorsOriginInvalidCode);
    }

    [Fact]
    public void Collect_DevelopmentCorsHttpLocalhost_DoesNotReportAcDiag013()
    {
        var options = DevelopmentOptions();
        options.OAuth.CorsAllowedOrigins = ["http://localhost:3000"];

        Assert.DoesNotContain(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.CorsOriginInvalidCode);
    }

    [Theory]
    [InlineData("app.example.com")]
    [InlineData("https://app.example.com/path")]
    [InlineData("https://app.example.com?x=1")]
    [InlineData("")]
    [InlineData("ftp://app.example.com")]
    public void Collect_DevelopmentCorsInvalidOrigin_ReportsAcDiag013Error(string origin)
    {
        var options = DevelopmentOptions();
        options.OAuth.CorsAllowedOrigins = [origin];

        Assert.Contains(Collect(options), d => d.Code == AuthCenterStartupDiagnostics.CorsOriginInvalidCode);
    }

    // ── OAuth 同批配置校验（不新增诊断码，fail-fast 抛异常） ──

    [Fact]
    public void ValidateOAuthConfiguration_DefaultOptions_DoesNotThrow()
    {
        AuthCenterStartupDiagnostics.ValidateOAuthConfiguration(ProductionOptions());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ValidateOAuthConfiguration_NonPositiveSessionIdleTimeout_Throws(int minutes)
    {
        var options = ProductionOptions();
        options.OAuth.SessionIdleTimeoutMinutes = minutes;

        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => AuthCenterStartupDiagnostics.ValidateOAuthConfiguration(options));
        Assert.Contains("SessionIdleTimeoutMinutes", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateOAuthConfiguration_BlankCleanupCron_WhenEnabled_ThrowsArgumentException()
    {
        var options = ProductionOptions();
        options.OAuth.Cleanup.Cron = " ";

        var ex = Assert.Throws<ArgumentException>(
            () => AuthCenterStartupDiagnostics.ValidateOAuthConfiguration(options));
        Assert.Contains("OAuth.Cleanup.Cron", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateOAuthConfiguration_BlankCleanupCron_WhenDisabled_DoesNotThrow()
    {
        var options = ProductionOptions();
        options.OAuth.Cleanup.Enabled = false;
        options.OAuth.Cleanup.Cron = " ";
        options.OAuth.Cleanup.BatchSize = 0;

        AuthCenterStartupDiagnostics.ValidateOAuthConfiguration(options);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(500, 0)]
    public void ValidateOAuthConfiguration_InvalidCleanupBatchParameters_Throws(int batchSize, int maxRounds)
    {
        var options = ProductionOptions();
        options.OAuth.Cleanup.BatchSize = batchSize;
        options.OAuth.Cleanup.MaxRounds = maxRounds;

        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => AuthCenterStartupDiagnostics.ValidateOAuthConfiguration(options));
        Assert.Contains("BatchSize/MaxRounds", ex.Message, StringComparison.Ordinal);
    }

    // ── 日志与 fail-fast（Initializer 调用入口：AuthCenterStartupDiagnostics.LogAndThrowIfErrors） ──

    [Fact]
    public void LogAndThrowIfErrors_NormalConfig_DoesNotThrow_AndLogsNothing()
    {
        var logger = new CapturingLogger();

        AuthCenterStartupDiagnostics.LogAndThrowIfErrors(logger, ProductionOptions(), isMemoryRateLimit: false);

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public void LogAndThrowIfErrors_WarningsOnly_LogsWarnings_AndDoesNotThrow()
    {
        // 四个 Warning 同时命中（生产非 URL Issuer + 缺 Audience + 内存频控 + 空白名单）——不阻断启动
        var options = ProductionOptions();
        options.Issuer = "auth-instance-1";
        options.Audience = null;
        options.RedirectUriWhitelist = [];
        var logger = new CapturingLogger();

        AuthCenterStartupDiagnostics.LogAndThrowIfErrors(logger, options, isMemoryRateLimit: true);

        Assert.Equal(4, logger.Entries.Count);
        Assert.All(logger.Entries, e => Assert.Equal(LogLevel.Warning, e.Level));
        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains(logger.Entries, e => e.Message.Contains("AC-DIAG-001", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Message.Contains("AC-DIAG-002", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Message.Contains("AC-DIAG-005", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Message.Contains("AC-DIAG-006", StringComparison.Ordinal));
    }

    /// <summary>
    /// 启动 fail-fast 路径（<c>AuthCenterExtensionInitializer.InitializeAsync</c> 在 <c>EnsureKeysLoaded()</c> 前
    /// 调用本入口）：重复 Kid → 先记 Error 日志，再抛 <see cref="InvalidOperationException"/> 且消息含 <c>AC-DIAG-003</c>。
    /// </summary>
    [Fact]
    public void LogAndThrowIfErrors_DuplicateKid_LogsErrorAndThrows_MessageContainsAcDiag003()
    {
        var options = DevelopmentOptions();
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "dup-key", PrivateKeyPath = "/keys/k1.pem" },
            new SigningKeyConfig { Kid = "dup-key", PrivateKeyPath = "/keys/k2.pem" }
        ];
        var logger = new CapturingLogger();

        var ex = Assert.Throws<InvalidOperationException>(
            () => AuthCenterStartupDiagnostics.LogAndThrowIfErrors(logger, options, isMemoryRateLimit: true));

        Assert.Contains("AC-DIAG-003", ex.Message, StringComparison.Ordinal);
        Assert.Contains("dup-key", ex.Message, StringComparison.Ordinal);
        Assert.Contains("fail-fast", ex.Message, StringComparison.Ordinal);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("AC-DIAG-003", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LogAndThrowIfErrors_MultipleDuplicateKids_MessageContainsAllDuplicates_AndWarningsStillLogged()
    {
        var options = ProductionOptions();
        options.Issuer = "auth-instance-1";   // 额外 Warning——Error 抛出前仍须记录
        options.SigningKeys =
        [
            new SigningKeyConfig { Kid = "b-key" },
            new SigningKeyConfig { Kid = "b-key" },
            new SigningKeyConfig { Kid = "a-key" },
            new SigningKeyConfig { Kid = "a-key" }
        ];
        var logger = new CapturingLogger();

        var ex = Assert.Throws<InvalidOperationException>(
            () => AuthCenterStartupDiagnostics.LogAndThrowIfErrors(logger, options, isMemoryRateLimit: false));

        Assert.Contains("a-key", ex.Message, StringComparison.Ordinal);
        Assert.Contains("b-key", ex.Message, StringComparison.Ordinal);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("AC-DIAG-001", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("AC-DIAG-003", StringComparison.Ordinal));
    }

    // ── IRateLimitCheck 是否为默认 MemoryRateLimitCheck 的判定（AC-DIAG-005 输入） ──

    [Fact]
    public void ResolveIsMemoryRateLimit_DefaultFallback_ReturnsTrue()
    {
        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        using var sp = services.BuildServiceProvider();

        Assert.True(AuthCenterStartupDiagnostics.ResolveIsMemoryRateLimit(sp));
    }

    [Fact]
    public void ResolveIsMemoryRateLimit_CustomSingletonOverride_ReturnsFalse()
    {
        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        services.AddSingleton<IRateLimitCheck>(new StubRateLimitCheck());
        using var sp = services.BuildServiceProvider();

        Assert.False(AuthCenterStartupDiagnostics.ResolveIsMemoryRateLimit(sp));
    }

    [Fact]
    public void ResolveIsMemoryRateLimit_GuardThrowingProvider_ReturnsFalseWithoutThrowing()
    {
        // 模拟 SqlCountRateLimitCheck：构造期在领域帧内解析守卫工厂门面——启动期裸解析抛 DomainGuardException
        var services = new ServiceCollection();
        services.AddSingleton<IRateLimitCheck>(_ => throw new DomainGuardException("领域架构守卫：启动期裸解析"));
        using var sp = services.BuildServiceProvider();

        Assert.False(AuthCenterStartupDiagnostics.ResolveIsMemoryRateLimit(sp));
    }

    [Fact]
    public void ResolveIsMemoryRateLimit_NotRegistered_ReturnsFalse()
    {
        using var sp = new ServiceCollection().BuildServiceProvider();

        Assert.False(AuthCenterStartupDiagnostics.ResolveIsMemoryRateLimit(sp));
    }

    // ── helpers ──

    /// <summary>只注册 <see cref="AuthCenterSigningKeyRingProvider"/> 单例的服务容器（EnsureKeyRingLoadedAsync 预检入口用）。</summary>
    private static ServiceProvider CreateKeyRingServiceProvider(AuthCenterOptions options)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new AuthCenterSigningKeyRingProvider(Options.Create(options)));
        return services.BuildServiceProvider();
    }

    private static IReadOnlyList<AuthCenterStartupDiagnostic> Collect(
        AuthCenterOptions options,
        bool isMemoryRateLimit = false,
        AuthCenterEndpointOptions? endpointOptions = null)
        => AuthCenterStartupDiagnostics.Collect(options, isMemoryRateLimit, endpointOptions);

    /// <summary>生产模式正常配置（合法 URL Issuer + Audience + 唯一 kid + 非空白名单）——不触发任何诊断。</summary>
    private static AuthCenterOptions ProductionOptions() => new()
    {
        IsProduction = true,
        Issuer = "https://auth.example.com/auth",
        Audience = "my-api",
        SigningKeyPath = "/keys/rsa-private.pem",
        CurrentKid = "rsa-key-1",
        SigningKeys =
        [
            new SigningKeyConfig { Kid = "rsa-key-1", PrivateKeyPath = "/keys/rsa-private.pem" }
        ],
        RedirectUriWhitelist = ["https://app.example.com/callback"]
    };

    /// <summary>开发模式配置（非 URL Issuer、无 Audience、空白名单、唯一 kid）——除 003/004 外不报诊断。</summary>
    private static AuthCenterOptions DevelopmentOptions() => new()
    {
        IsProduction = false,
        Issuer = "auth-instance-1",
        CurrentKid = "rsa-key-1",
        SigningKeys =
        [
            new SigningKeyConfig { Kid = "rsa-key-1", PrivateKeyPath = "/keys/rsa-private.pem" }
        ]
    };

    /// <summary>捕获全部级别日志的测试日志器（<see cref="ILogger"/> 非泛型——对齐 LogAndThrowIfErrors 的入参）。</summary>
    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    /// <summary>自定义非内存频控实现（替代默认 MemoryRateLimitCheck 的解析结果——AC-DIAG-005 不命中）。</summary>
    private sealed class StubRateLimitCheck : IRateLimitCheck
    {
        public bool TryAcquire(string key, int maxAttempts, TimeSpan window, out int remaining)
        {
            remaining = 0;
            return true;
        }

        public TimeSpan GetRetryAfter(string key, TimeSpan window) => TimeSpan.Zero;

        public int GetRemaining(string key, int maxAttempts, TimeSpan window) => maxAttempts;
    }
}
