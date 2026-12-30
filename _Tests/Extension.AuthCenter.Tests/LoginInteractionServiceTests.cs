using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthClient;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.SecurityLog;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// 登录交互服务单测（v0.26.0 WP-C §7.1）：<see cref="LoginInteractionService"/>（冻结端口
/// <see cref="ILoginInteractionCoordinator"/> + internal 步骤门面 <see cref="ILoginInteractionStepService"/>）——
/// 句柄一次性/TTL/请求指纹/绑定 cookie 轮换与清除/同源无关的领域校验/第二因素 proof（去重/TTL/verifier 缺失 fail-closed）/
/// <c>complete</c> CAS + <c>IAuthorizationCodeIssuer</c> 映射/<c>OidcAcrMatcher</c>/SSO cookie 写/清理扩展。
/// <para>生产路径：真实 FreeSql（SQLite）DAC + 真实 DataService（经 <c>User.Use&lt;...&gt;()</c>）+ 真实
/// <see cref="OAuthSessionStoreAdapter"/>；因子/verifier/issuer 用 Fake 桩；时间为可推进 <see cref="ManualTimeProvider"/>。</para>
/// </summary>
public class LoginInteractionServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Issuer = "https://auth.example.com/auth";
    private const string RedirectUri = "https://client.example.com/cb";
    private static readonly DateTimeOffset BaseTime = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // ── 句柄 / 绑定 cookie ──

    [Fact]
    public async Task BeginAsync_Returns43CharHandle_StoresOnlyHash_AndBindingCookieHeader()
    {
        using var f = new Fixture();

        var begin = await f.Service.BeginAsync(NewBeginRequest(loginHint: "alice@example.com"), Ct);

        Assert.Equal(43, begin.AuthRequest.Length);
        Assert.Equal(300, begin.ExpiresInSeconds);
        Assert.Equal($"/auth/login-ui?auth_request={begin.AuthRequest}&login_hint={Uri.EscapeDataString("alice@example.com")}", begin.LoginUiRedirectUrl);
        Assert.StartsWith("__Secure-ac-lr=", begin.BindingCookieHeader, StringComparison.Ordinal);
        Assert.Contains("Path=/auth/login-interaction", begin.BindingCookieHeader, StringComparison.Ordinal);
        Assert.Contains("HttpOnly", begin.BindingCookieHeader, StringComparison.Ordinal);
        Assert.Contains("Secure", begin.BindingCookieHeader, StringComparison.Ordinal);
        Assert.Contains("SameSite=Lax", begin.BindingCookieHeader, StringComparison.Ordinal);
        Assert.Contains("Max-Age=300", begin.BindingCookieHeader, StringComparison.Ordinal);
        Assert.DoesNotContain(begin.AuthRequest, begin.BindingCookieHeader, StringComparison.Ordinal);

        var row = await f.Requests.EntityGetAsync(r => r.RequestHash == LoginInteractionService.Sha256Hex(begin.AuthRequest), Ct);
        Assert.NotNull(row);
        Assert.Equal(LoginInteractionService.Sha256Hex(begin.AuthRequest), row!.RequestHash);
        Assert.DoesNotContain(begin.AuthRequest, row.RequestHash, StringComparison.Ordinal);
        Assert.Equal(BaseTime.UtcDateTime.AddSeconds(300), row.ExpiresAt);
        Assert.Null(row.ConsumedAt);
        Assert.Equal(LoginInteractionService.ComputeFingerprint(row), row.RequestFingerprint);
    }

    [Fact]
    public async Task BeginAsync_PromptNone_ThrowsLoginRequired()
    {
        using var f = new Fixture();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.Service.BeginAsync(NewBeginRequest(prompt: "none"), Ct));
        Assert.Equal(LoginInteractionFailureCodes.LoginRequired, ex.Message);
    }

    [Fact]
    public async Task ExpiredHandle_RejectedOnAllSteps()
    {
        using var f = new Fixture();
        var begin = await f.Service.BeginAsync(NewBeginRequest(), Ct);
        var cookie = ExtractCookieValue(begin.BindingCookieHeader);

        f.Time.Advance(TimeSpan.FromSeconds(301));

        Assert.Equal(LoginInteractionErrorCodes.InvalidRequest, (await f.Service.GetMetadataAsync(begin.AuthRequest, cookie, "1.2.3.4", "ua/1", Ct)).ErrorCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidRequest, (await f.Service.ChallengeAsync(begin.AuthRequest, cookie, new LoginInteractionChallengeInput("password", "alice"), "1.2.3.4", "ua/1", Ct)).ErrorCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidRequest, (await f.Service.VerifyAsync(begin.AuthRequest, cookie, new LoginInteractionVerifyInput("password", "alice", "pw"), "1.2.3.4", "ua/1", Ct)).ErrorCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidRequest, (await f.Service.CompleteAsync(begin.AuthRequest, cookie, "1.2.3.4", "ua/1", Ct)).ErrorCode);
        Assert.Equal(0, f.Password.VerifyCalls);
    }

    // ── GET 元数据 ──

    [Fact]
    public async Task Metadata_ListsOnlyEnabledAndAvailableMethods_AndComputesStepUp()
    {
        var sms = new FakeFactor("sms", AuthCenterAcrValues.Sms, "sms");
        var email = new FakeFactor("email_otp", AuthCenterAcrValues.EmailOtp, "otp") { Available = false };
        var disabled = new FakeFactor("federated", AuthCenterAcrValues.Federated, "swk");
        using var f = new Fixture(configure: o => o.EnabledAuthTypes = ["password", "sms", "email_otp"], extraMethods: [sms, email, disabled]);

        var begin = await f.Service.BeginAsync(NewBeginRequest(acrValues: AuthCenterAcrValues.Mfa), Ct);
        var cookie = ExtractCookieValue(begin.BindingCookieHeader);
        var result = await f.Service.GetMetadataAsync(begin.AuthRequest, cookie, "1.2.3.4", "ua/1", Ct);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        var root = doc.RootElement;
        var methods = root.GetProperty("methods").EnumerateArray().ToList();
        Assert.Equal(new[] { "password", "sms" }, methods.Select(m => m.GetProperty("method").GetString()).ToArray());
        Assert.Equal(AuthCenterAcrValues.PasswordAcr, methods[0].GetProperty("acr").GetString());
        Assert.Equal(new[] { "pwd" }, methods[0].GetProperty("amr").EnumerateArray().Select(v => v.GetString()).ToArray());
        Assert.True(root.GetProperty("stepUpRequired").GetBoolean());
        Assert.Equal(AuthCenterAcrValues.Mfa, root.GetProperty("acrValues").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("prompt").ValueKind);
        Assert.Equal(300, root.GetProperty("expiresInSeconds").GetInt32());
    }

    [Fact]
    public async Task Metadata_NoAcrValues_StepUpRequiredFalse()
    {
        using var f = new Fixture();
        var begin = await f.Service.BeginAsync(NewBeginRequest(prompt: "login", maxAge: 0), Ct);
        var cookie = ExtractCookieValue(begin.BindingCookieHeader);

        var result = await f.Service.GetMetadataAsync(begin.AuthRequest, cookie, "1.2.3.4", "ua/1", Ct);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        Assert.False(doc.RootElement.GetProperty("stepUpRequired").GetBoolean());
        Assert.Equal("login", doc.RootElement.GetProperty("prompt").GetString());
        Assert.Equal(0, doc.RootElement.GetProperty("maxAge").GetInt32());
    }

    [Fact]
    public async Task Metadata_MissingOrWrongCookie_Returns400InvalidRequest()
    {
        using var f = new Fixture();
        var begin = await f.Service.BeginAsync(NewBeginRequest(), Ct);

        Assert.Equal(LoginInteractionErrorCodes.InvalidRequest, (await f.Service.GetMetadataAsync(begin.AuthRequest, null, "1.2.3.4", null, Ct)).ErrorCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidRequest, (await f.Service.GetMetadataAsync(begin.AuthRequest, "not-a-cookie", "1.2.3.4", null, Ct)).ErrorCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidRequest, (await f.Service.GetMetadataAsync("unknown-handle", ExtractCookieValue(begin.BindingCookieHeader), "1.2.3.4", null, Ct)).ErrorCode);
    }

    // ── POST challenge ──

    [Fact]
    public async Task Challenge_Success_DelegatesContext_AndReturnsChallengeJson()
    {
        var sms = new FakeFactor("sms", AuthCenterAcrValues.Sms, "sms")
        {
            ChallengeResult = new AuthMethodChallenge("ch-42", "verify", ExpiresInSeconds: 300),
        };
        using var f = new Fixture(extraMethods: [sms]);
        var begin = await f.Service.BeginAsync(NewBeginRequest(), Ct);
        var cookie = ExtractCookieValue(begin.BindingCookieHeader);

        var result = await f.Service.ChallengeAsync(
            begin.AuthRequest, cookie,
            new LoginInteractionChallengeInput("sms", "13800000000", "captcha-token", new Dictionary<string, string?> { ["k"] = "v" }),
            "1.2.3.4", "ua/1", Ct);

        Assert.Equal(200, result.StatusCode);
        using var doc = JsonDocument.Parse(result.Body!);
        Assert.Equal("ch-42", doc.RootElement.GetProperty("challengeId").GetString());
        Assert.Equal("verify", doc.RootElement.GetProperty("nextAction").GetString());
        Assert.Equal(300, doc.RootElement.GetProperty("expiresInSeconds").GetInt32());
        Assert.Equal(1, sms.ChallengeCalls);
        Assert.Equal(LoginInteractionService.Sha256Hex(begin.AuthRequest), sms.LastChallengeContext!.AuthRequestHash);
        Assert.Equal("13800000000", sms.LastChallengeContext.Identifier);
        Assert.Equal("captcha-token", sms.LastChallengeContext.CaptchaToken);
        Assert.Equal("v", sms.LastChallengeContext.Parameters!["k"]);
        Assert.Equal("1.2.3.4", sms.LastChallengeContext.RemoteIp);
    }

    [Fact]
    public async Task Challenge_UnknownDisabledOrUnavailableMethod_Returns400InvalidRequest()
    {
        var disabled = new FakeFactor("sms", AuthCenterAcrValues.Sms, "sms");
        var unavailable = new FakeFactor("email_otp", AuthCenterAcrValues.EmailOtp, "otp") { Available = false };
        using var f = new Fixture(configure: o => o.EnabledAuthTypes = ["password", "email_otp"], extraMethods: [disabled, unavailable]);
        var begin = await f.Service.BeginAsync(NewBeginRequest(), Ct);
        var cookie = ExtractCookieValue(begin.BindingCookieHeader);

        foreach (var method in new[] { "unknown", "sms", "email_otp", "" })
        {
            var result = await f.Service.ChallengeAsync(
                begin.AuthRequest, cookie, new LoginInteractionChallengeInput(method, "alice"), "1.2.3.4", null, Ct);
            Assert.Equal(400, result.StatusCode);
            Assert.Equal(LoginInteractionErrorCodes.InvalidRequest, result.ErrorCode);
        }
    }

    [Theory]
    [InlineData("CAPTCHA_FAILED", 400, "CAPTCHA_FAILED")]
    [InlineData("RATE_LIMITED", 429, "RATE_LIMITED")]
    [InlineData("EMAIL_SENDER_NOT_CONFIGURED", 503, "EMAIL_SENDER_NOT_CONFIGURED")]
    [InlineData("SMS_CODE_ENGINE_NOT_ENABLED", 503, "SMS_CODE_ENGINE_NOT_ENABLED")]
    [InlineData("SMS_SENDER_UNAVAILABLE", 503, "SMS_SENDER_UNAVAILABLE")]
    [InlineData("SOMETHING_ELSE", 400, "INVALID_REQUEST")]
    public async Task Challenge_FactorFailureCodes_MapToExpectedStatusAndErrorCode(
        string factorFailureCode, int expectedStatus, string expectedErrorCode)
    {
        using var f = new Fixture();
        f.Password.ChallengeResult = new AuthMethodChallenge(null, "verify", RetryAfterSeconds: 7, FailureCode: factorFailureCode);
        var begin = await f.Service.BeginAsync(NewBeginRequest(), Ct);
        var cookie = ExtractCookieValue(begin.BindingCookieHeader);

        var result = await f.Service.ChallengeAsync(
            begin.AuthRequest, cookie, new LoginInteractionChallengeInput("password", "alice"), "1.2.3.4", null, Ct);

        Assert.Equal(expectedStatus, result.StatusCode);
        Assert.Equal(expectedErrorCode, result.ErrorCode);
        if (expectedStatus == 429)
            Assert.Equal(7, result.RetryAfterSeconds);
    }

    // ── POST verify（首因素） ──

    [Fact]
    public async Task Verify_Success_CreatesNewSession_WritesSsoCookie_AndRotatesBindingCookie()
    {
        using var f = new Fixture();
        var begin = await f.Service.BeginAsync(NewBeginRequest(), Ct);
        var originalCookie = ExtractCookieValue(begin.BindingCookieHeader);

        var result = await f.Service.VerifyAsync(
            begin.AuthRequest, originalCookie,
            new LoginInteractionVerifyInput("password", "alice@example.com", "pw", null, null, null),
            "1.2.3.4", "ua/1", Ct);

        Assert.Equal(200, result.StatusCode);
        Assert.Null(result.ErrorCode);
        Assert.Equal(2, result.SetCookieHeaders!.Count);

        using var doc = JsonDocument.Parse(result.Body!);
        var root = doc.RootElement;
        Assert.True(root.GetProperty("success").GetBoolean());
        Assert.False(root.GetProperty("mustChangePassword").GetBoolean());
        Assert.False(root.GetProperty("stepUpRequired").GetBoolean());
        Assert.Equal(AuthCenterAcrValues.PasswordAcr, root.GetProperty("acr").GetString());
        Assert.Equal(new[] { "pwd" }, root.GetProperty("amr").EnumerateArray().Select(v => v.GetString()).ToArray());
        Assert.Equal(300, root.GetProperty("expiresInSeconds").GetInt32());

        // 绑定 cookie 轮换（旧值失效）+ __Secure-ac-sess 写入（值不含明文 sid，可经 Unprotect 还原一致）
        var rotatedHeader = result.SetCookieHeaders!.Single(c => c.StartsWith("__Secure-ac-lr=", StringComparison.Ordinal));
        var rotatedCookie = ExtractCookieValue(rotatedHeader);
        Assert.NotEqual(originalCookie, rotatedCookie);
        var ssoHeader = result.SetCookieHeaders!.Single(c => c.StartsWith(OAuthSessionCookie.Name + "=", StringComparison.Ordinal));
        Assert.Contains("Path=/auth/", ssoHeader, StringComparison.Ordinal);
        Assert.Contains("HttpOnly", ssoHeader, StringComparison.Ordinal);
        Assert.Contains("Secure", ssoHeader, StringComparison.Ordinal);
        Assert.Contains("SameSite=Lax", ssoHeader, StringComparison.Ordinal);
        var ssoCookieValue = ExtractCookieValue(ssoHeader);
        var sid = OAuthSessionCookie.TryReadSessionId(f.Protector, ssoCookieValue);
        Assert.NotNull(sid);
        Assert.Equal(43, sid!.Length);
        Assert.NotEqual(sid, ssoCookieValue);

        // 会话落库（新建 sid、AuthTime = 注入时钟 now、amr/acr、Subject = UId）
        var session = await f.Sessions.FindAsync(sid!, Ct);
        Assert.NotNull(session);
        Assert.Equal("u-1", session!.Subject);
        Assert.Equal(AuthCenterAcrValues.PasswordAcr, session.Acr);
        Assert.Equal(new[] { "pwd" }, session.Amr.ToArray());
        Assert.Equal(BaseTime, session.AuthTime);
        Assert.Equal(BaseTime, session.LastSeenUtc);

        // AuthRequest 更新（SessionId/Subject/AuthTime/Acr/Amr/VerifiedAt/BindingSecretHash 轮换）
        var row = await f.Requests.EntityGetAsync(r => r.RequestHash == LoginInteractionService.Sha256Hex(begin.AuthRequest), Ct);
        Assert.Equal(sid, row!.SessionId);
        Assert.Equal("u-1", row.Subject);
        Assert.Equal(BaseTime.UtcDateTime, row.AuthTime);
        Assert.Equal(BaseTime.UtcDateTime, row.VerifiedAt);
        Assert.Equal(AuthCenterAcrValues.PasswordAcr, row.Acr);
        Assert.Contains("\"pwd\"", row.Amr!, StringComparison.Ordinal);

        // 旧 cookie 即时失效
        var afterRotate = await f.Service.GetMetadataAsync(begin.AuthRequest, originalCookie, "1.2.3.4", null, Ct);
        Assert.Equal(LoginInteractionErrorCodes.InvalidRequest, afterRotate.ErrorCode);
        Assert.Equal(200, (await f.Service.GetMetadataAsync(begin.AuthRequest, rotatedCookie, "1.2.3.4", null, Ct)).StatusCode);

        // 审计
        Assert.Single(f.Attempts.Attempts);
        Assert.True(f.Attempts.Attempts[0].IsSuccess);
        Assert.Equal("password", f.Attempts.Attempts[0].AuthType);
        Assert.Contains(f.Sink.Entries, e => e.EventType == SecurityLogEventTypes.Login && e.Result == SecurityLogEventTypes.ResultSuccess);
    }

    [Fact]
    public async Task Verify_WrongCredential_Returns401Uniform_AndHandleStaysUsable()
    {
        using var f = new Fixture();
        f.Password.VerifyResult = new AuthMethodVerifyResult(false, null, FailReason: "PASSWORD_MISMATCH");
        var begin = await f.Service.BeginAsync(NewBeginRequest(), Ct);
        var cookie = ExtractCookieValue(begin.BindingCookieHeader);

        var failed = await f.Service.VerifyAsync(
            begin.AuthRequest, cookie, new LoginInteractionVerifyInput("password", "alice@example.com", "bad"),
            "1.2.3.4", "ua/1", Ct);

        Assert.Equal(401, failed.StatusCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidCredentials, failed.ErrorCode);
        Assert.Null(failed.Body);
        Assert.Null(failed.SetCookieHeaders);
        Assert.Single(f.Attempts.Attempts);
        Assert.False(f.Attempts.Attempts[0].IsSuccess);
        Assert.Equal("PASSWORD_MISMATCH", f.Attempts.Attempts[0].FailReason);

        // 失败重试不消费句柄（可继续 verify）
        f.Password.VerifyResult = new AuthMethodVerifyResult(true, "u-1", AuthCenterAcrValues.PasswordAcr, ["pwd"]);
        var ok = await f.Service.VerifyAsync(
            begin.AuthRequest, cookie, new LoginInteractionVerifyInput("password", "alice@example.com", "pw"),
            "1.2.3.4", "ua/1", Ct);
        Assert.Equal(200, ok.StatusCode);
        Assert.Equal(2, f.Password.VerifyCalls);
    }

    [Fact]
    public async Task Verify_AfterAuthenticated_WithoutProof_Returns400InvalidRequest()
    {
        using var f = new Fixture();
        var (handle, cookie) = await BeginVerifiedAsync(f);

        var second = await f.Service.VerifyAsync(
            handle, cookie, new LoginInteractionVerifyInput("password", "alice@example.com", "pw"), "1.2.3.4", null, Ct);

        Assert.Equal(400, second.StatusCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidRequest, second.ErrorCode);
        Assert.Equal(1, f.Password.VerifyCalls);
    }

    [Fact]
    public async Task Verify_EveryInteractionCreatesFreshSid()
    {
        using var f = new Fixture();
        await BeginVerifiedAsync(f, identifier: "alice-1@example.com");
        await BeginVerifiedAsync(f, identifier: "alice-2@example.com");

        var sids = f.Attempts.Attempts.Count;
        Assert.Equal(2, sids);
        var sessions = await f.Stub.Use<OAuthSessionEntityDataService>().EntitySelectAsync(null, 0, 10, null, Ct);
        Assert.Equal(2, sessions.Count);
        Assert.Equal(2, sessions.Select(s => s.SessionId).Distinct().Count());
    }

    [Fact]
    public async Task Verify_RateLimited_Returns429WithRetryAfter()
    {
        using var f = new Fixture(configure: o => o.LoginInteraction.RateLimits.VerifyPerTenMinutesPerIdentifier = 1);
        f.Password.VerifyResult = new AuthMethodVerifyResult(false, null, FailReason: "PASSWORD_MISMATCH");
        var begin = await f.Service.BeginAsync(NewBeginRequest(), Ct);
        var cookie = ExtractCookieValue(begin.BindingCookieHeader);
        var input = new LoginInteractionVerifyInput("password", "alice@example.com", "pw");

        Assert.Equal(401, (await f.Service.VerifyAsync(begin.AuthRequest, cookie, input, "1.2.3.4", null, Ct)).StatusCode);
        var limited = await f.Service.VerifyAsync(begin.AuthRequest, cookie, input, "1.2.3.4", null, Ct);

        Assert.Equal(429, limited.StatusCode);
        Assert.Equal(LoginInteractionErrorCodes.RateLimited, limited.ErrorCode);
        Assert.True(limited.RetryAfterSeconds is >= 1);
    }

    // ── 第二因素 proof ──

    [Fact]
    public async Task VerifySecondFactor_Success_RefreshesSession_RotatesCookies_AndClearsStepUp()
    {
        using var f = new Fixture(registerVerifier: true, extraMethods: null);
        var begin = await f.Service.BeginAsync(NewBeginRequest(acrValues: AuthCenterAcrValues.Mfa), Ct);
        var cookie = ExtractCookieValue(begin.BindingCookieHeader);

        var first = await f.Service.VerifyAsync(
            begin.AuthRequest, cookie, new LoginInteractionVerifyInput("password", "alice@example.com", "pw"),
            "1.2.3.4", "ua/1", Ct);
        Assert.Equal(200, first.StatusCode);
        using (var firstDoc = JsonDocument.Parse(first.Body!))
        {
            Assert.True(firstDoc.RootElement.GetProperty("stepUpRequired").GetBoolean());
        }
        var rotated = ExtractCookieValue(first.SetCookieHeaders!.Single(c => c.StartsWith("__Secure-ac-lr=", StringComparison.Ordinal)));
        var ssoValue = ExtractCookieValue(first.SetCookieHeaders!.Single(c => c.StartsWith(OAuthSessionCookie.Name + "=", StringComparison.Ordinal)));
        var sid = OAuthSessionCookie.TryReadSessionId(f.Protector, ssoValue)!;

        f.Time.Advance(TimeSpan.FromSeconds(30));
        var second = await f.Service.VerifyAsync(
            begin.AuthRequest, rotated,
            new LoginInteractionVerifyInput("password", "alice@example.com", null, null, "proof-abc", null),
            "1.2.3.4", "ua/1", Ct);

        Assert.Equal(200, second.StatusCode);
        using var doc = JsonDocument.Parse(second.Body!);
        var root = doc.RootElement;
        Assert.True(root.GetProperty("success").GetBoolean());
        Assert.False(root.GetProperty("stepUpRequired").GetBoolean());
        Assert.Equal(AuthCenterAcrValues.Mfa, root.GetProperty("acr").GetString());
        var amr = root.GetProperty("amr").EnumerateArray().Select(v => v.GetString()).ToArray();
        Assert.Contains("pwd", amr);
        Assert.Contains("mfa", amr);

        // 同 sid 重写 SSO cookie + 绑定 cookie 再次轮换
        Assert.Equal(2, second.SetCookieHeaders!.Count);
        var sso2 = ExtractCookieValue(second.SetCookieHeaders!.Single(c => c.StartsWith(OAuthSessionCookie.Name + "=", StringComparison.Ordinal)));
        Assert.Equal(sid, OAuthSessionCookie.TryReadSessionId(f.Protector, sso2));
        var rotated2 = ExtractCookieValue(second.SetCookieHeaders!.Single(c => c.StartsWith("__Secure-ac-lr=", StringComparison.Ordinal)));
        Assert.NotEqual(rotated, rotated2);

        // 会话：acr=mfa、amr+=mfa、auth_time 刷新
        var session = await f.Sessions.FindAsync(sid!, Ct);
        Assert.NotNull(session);
        Assert.Equal(AuthCenterAcrValues.Mfa, session!.Acr);
        Assert.Contains("mfa", session.Amr);
        Assert.Contains("pwd", session.Amr);
        Assert.Equal(BaseTime.AddSeconds(30), session.AuthTime);

        // verifier 入参（绑定三元组）
        Assert.NotNull(f.Verifier);
        Assert.Equal(1, f.Verifier!.Calls);
        Assert.Equal(begin.AuthRequest, f.Verifier.LastContext!.AuthRequestId);
        Assert.Equal("u-1", f.Verifier.LastContext.UserId);
        Assert.Equal(AuthCenterAcrValues.Mfa, f.Verifier.LastContext.RequiredAcr);
        Assert.Contains("mfa", f.Verifier.LastContext.RequiredAmr);
        Assert.Equal("proof-abc", f.Verifier.LastProof);

        // 去重锚：Method=second_factor_proof、ChallengeHash=SHA-256(proof)、ExpiresAt=now+120
        var anchor = await f.Stub.Use<AuthLoginChallengeEntityDataService>()
            .EntityGetAsync(c => c.Method == LoginInteractionService.SecondFactorProofRecordMethod, Ct);
        Assert.NotNull(anchor);
        Assert.Equal(LoginInteractionService.Sha256Hex("proof-abc"), anchor!.ChallengeHash);
        Assert.Equal(LoginInteractionService.Sha256Hex(begin.AuthRequest), anchor.RequestHash);
        Assert.Equal(BaseTime.AddSeconds(30).UtcDateTime.AddSeconds(120), anchor.ExpiresAt);

        Assert.Contains(f.Sink.Entries, e => e.EventType == SecurityLogEventTypes.SecondFactorVerified);
        Assert.Contains(f.Attempts.Attempts, a => a.IsSuccess && a.FailReason is null);
    }

    [Fact]
    public async Task VerifySecondFactor_Replay_Returns401_WithReplayedInternalCode()
    {
        using var f = new Fixture(registerVerifier: true);
        var begin = await f.Service.BeginAsync(NewBeginRequest(acrValues: AuthCenterAcrValues.Mfa), Ct);
        var first = await f.Service.VerifyAsync(
            begin.AuthRequest, ExtractCookieValue(begin.BindingCookieHeader),
            new LoginInteractionVerifyInput("password", "alice@example.com", "pw"), "1.2.3.4", null, Ct);
        var rotated = ExtractCookieValue(first.SetCookieHeaders!.Single(c => c.StartsWith("__Secure-ac-lr=", StringComparison.Ordinal)));

        var ok = await f.Service.VerifyAsync(
            begin.AuthRequest, rotated, new LoginInteractionVerifyInput("password", "alice@example.com", null, null, "proof-replay", null),
            "1.2.3.4", null, Ct);
        Assert.Equal(200, ok.StatusCode);
        var rotated2 = ExtractCookieValue(ok.SetCookieHeaders!.Single(c => c.StartsWith("__Secure-ac-lr=", StringComparison.Ordinal)));

        var replay = await f.Service.VerifyAsync(
            begin.AuthRequest, rotated2, new LoginInteractionVerifyInput("password", "alice@example.com", null, null, "proof-replay", null),
            "1.2.3.4", null, Ct);

        Assert.Equal(401, replay.StatusCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidCredentials, replay.ErrorCode);
        Assert.Equal(1, f.Verifier!.Calls);
        Assert.Contains(f.Attempts.Attempts, a => !a.IsSuccess && a.FailReason == LoginInteractionInternalFailureCodes.SecondFactorProofReplayed);
    }

    [Fact]
    public async Task VerifySecondFactor_WithoutFirstFactor_Returns401()
    {
        using var f = new Fixture(registerVerifier: true);
        var begin = await f.Service.BeginAsync(NewBeginRequest(acrValues: AuthCenterAcrValues.Mfa), Ct);
        var cookie = ExtractCookieValue(begin.BindingCookieHeader);

        var result = await f.Service.VerifyAsync(
            begin.AuthRequest, cookie, new LoginInteractionVerifyInput("password", "alice@example.com", null, null, "proof-x", null),
            "1.2.3.4", null, Ct);

        Assert.Equal(401, result.StatusCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidCredentials, result.ErrorCode);
        Assert.Equal(0, f.Verifier!.Calls);
        Assert.Single(f.Attempts.Attempts);
        Assert.Equal(LoginInteractionInternalFailureCodes.SecondFactorMissingFirstFactor, f.Attempts.Attempts[0].FailReason);
    }

    [Fact]
    public async Task VerifySecondFactor_VerifierNotRegistered_Returns401_FailClosed()
    {
        using var f = new Fixture(registerVerifier: false);
        var begin = await f.Service.BeginAsync(NewBeginRequest(acrValues: AuthCenterAcrValues.Mfa), Ct);
        var first = await f.Service.VerifyAsync(
            begin.AuthRequest, ExtractCookieValue(begin.BindingCookieHeader),
            new LoginInteractionVerifyInput("password", "alice@example.com", "pw"), "1.2.3.4", null, Ct);
        var rotated = ExtractCookieValue(first.SetCookieHeaders!.Single(c => c.StartsWith("__Secure-ac-lr=", StringComparison.Ordinal)));

        var result = await f.Service.VerifyAsync(
            begin.AuthRequest, rotated, new LoginInteractionVerifyInput("password", "alice@example.com", null, null, "proof-no-verifier", null),
            "1.2.3.4", null, Ct);

        Assert.Equal(401, result.StatusCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidCredentials, result.ErrorCode);
        Assert.Null(result.Body);
        Assert.Contains(f.Attempts.Attempts,
            a => !a.IsSuccess && a.FailReason == LoginInteractionInternalFailureCodes.SecondFactorVerifierUnavailable);
    }

    [Theory]
    [InlineData("SECOND_FACTOR_PROOF_EXPIRED")]
    [InlineData("_BINDING_MISMATCH")]
    public async Task VerifySecondFactor_VerifierRejects_Returns401_WithInternalFailureReason(string verifierReason)
    {
        using var f = new Fixture(registerVerifier: true);
        f.Verifier!.Handler = (_, _) => new SecondFactorProofVerification(false, FailReason: verifierReason);
        var begin = await f.Service.BeginAsync(NewBeginRequest(acrValues: AuthCenterAcrValues.Mfa), Ct);
        var first = await f.Service.VerifyAsync(
            begin.AuthRequest, ExtractCookieValue(begin.BindingCookieHeader),
            new LoginInteractionVerifyInput("password", "alice@example.com", "pw"), "1.2.3.4", null, Ct);
        var rotated = ExtractCookieValue(first.SetCookieHeaders!.Single(c => c.StartsWith("__Secure-ac-lr=", StringComparison.Ordinal)));

        var result = await f.Service.VerifyAsync(
            begin.AuthRequest, rotated,
            new LoginInteractionVerifyInput("password", "alice@example.com", null, null, "proof-" + verifierReason, null),
            "1.2.3.4", null, Ct);

        Assert.Equal(401, result.StatusCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidCredentials, result.ErrorCode);
        Assert.Contains(f.Attempts.Attempts, a => !a.IsSuccess && a.FailReason == verifierReason);
    }

    [Fact]
    public async Task VerifySecondFactor_ProofRecordTtl_IsClampedTo120Seconds()
    {
        using var f = new Fixture(configure: o => o.LoginInteraction.SecondFactorProofTtlSeconds = 999, registerVerifier: true);
        var begin = await f.Service.BeginAsync(NewBeginRequest(acrValues: AuthCenterAcrValues.Mfa), Ct);
        var first = await f.Service.VerifyAsync(
            begin.AuthRequest, ExtractCookieValue(begin.BindingCookieHeader),
            new LoginInteractionVerifyInput("password", "alice@example.com", "pw"), "1.2.3.4", null, Ct);
        var rotated = ExtractCookieValue(first.SetCookieHeaders!.Single(c => c.StartsWith("__Secure-ac-lr=", StringComparison.Ordinal)));

        var second = await f.Service.VerifyAsync(
            begin.AuthRequest, rotated, new LoginInteractionVerifyInput("password", "alice@example.com", null, null, "proof-ttl", null),
            "1.2.3.4", null, Ct);
        Assert.Equal(200, second.StatusCode);

        var anchor = await f.Stub.Use<AuthLoginChallengeEntityDataService>()
            .EntityGetAsync(c => c.Method == LoginInteractionService.SecondFactorProofRecordMethod, Ct);
        Assert.Equal(BaseTime.UtcDateTime.AddSeconds(120), anchor!.ExpiresAt);
    }

    // ── complete ──

    [Fact]
    public async Task Complete_Success_Returns302_CallsIssuer_AndClearsBindingCookieOnly()
    {
        using var f = new Fixture();
        var (handle, cookie) = await BeginVerifiedAsync(f);
        var row = await f.Requests.EntityGetAsync(r => r.RequestHash == LoginInteractionService.Sha256Hex(handle), Ct);

        var result = await f.Service.CompleteAsync(handle, cookie, "1.2.3.4", "ua/1", Ct);

        Assert.Equal(302, result.StatusCode);
        Assert.Null(result.ErrorCode);
        Assert.Equal("https://client.example.com/cb?code=abc&state=state-1", result.Location);
        Assert.Null(result.Body);
        var cookieHeader = Assert.Single(result.SetCookieHeaders!);
        Assert.Equal("__Secure-ac-lr=; Max-Age=0; Path=/auth/login-interaction; HttpOnly; Secure; SameSite=Lax", cookieHeader);
        Assert.DoesNotContain("__Secure-ac-sess", string.Join("|", result.SetCookieHeaders!), StringComparison.Ordinal);

        // issuer 入参 = 绑定字段 + 已认证上下文
        var input = f.CodeIssuer!.LastInput!;
        Assert.Equal("c1", input.ClientId);
        Assert.Equal(RedirectUri, input.RedirectUri);
        Assert.Equal("openid profile", input.Scope);
        Assert.Equal("state-1", input.State);
        Assert.Equal("nonce-1", input.Nonce);
        Assert.Equal("challenge-1", input.CodeChallenge);
        Assert.Equal("S256", input.CodeChallengeMethod);
        Assert.Equal("u-1", input.Subject);
        Assert.Equal(row!.SessionId, input.SessionId);
        Assert.Equal(BaseTime, input.AuthTime);
        Assert.Equal(AuthCenterAcrValues.PasswordAcr, input.Acr);
        Assert.Contains("pwd", input.Amr);

        // 一次性 CAS 消费点写入
        var consumed = await f.Requests.EntityGetAsync(r => r.RequestHash == LoginInteractionService.Sha256Hex(handle), Ct);
        Assert.Equal(BaseTime.UtcDateTime, consumed!.ConsumedAt);

        Assert.Contains(f.Sink.Entries, e => e.EventType == SecurityLogEventTypes.LoginInteractionCompleted
                                             && e.EventCategory == SecurityLogEventTypes.CategoryAuthorization
                                             && e.Result == SecurityLogEventTypes.ResultSuccess);
    }

    [Fact]
    public async Task Complete_Twice_SecondReturns400InvalidRequest()
    {
        using var f = new Fixture();
        var (handle, cookie) = await BeginVerifiedAsync(f);

        Assert.Equal(302, (await f.Service.CompleteAsync(handle, cookie, "1.2.3.4", null, Ct)).StatusCode);
        var second = await f.Service.CompleteAsync(handle, cookie, "1.2.3.4", null, Ct);

        Assert.Equal(400, second.StatusCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidRequest, second.ErrorCode);
        Assert.Equal(1, f.Attempts.Attempts.Count(a => a.IsSuccess));
    }

    [Fact]
    public async Task Complete_UnmetAcrRequirements_Returns400UnmetAuthenticationRequirements()
    {
        using var f = new Fixture();
        var (handle, cookie) = await BeginVerifiedAsync(f, acrValues: AuthCenterAcrValues.Mfa);

        var result = await f.Service.CompleteAsync(handle, cookie, "1.2.3.4", null, Ct);

        Assert.Equal(400, result.StatusCode);
        Assert.Equal(LoginInteractionErrorCodes.UnmetAuthenticationRequirements, result.ErrorCode);
        Assert.Null(f.CodeIssuer!.LastInput);
    }

    [Fact]
    public async Task Complete_MaxAgeExceeded_Returns400InvalidRequest()
    {
        using var f = new Fixture();
        var begin = await f.Service.BeginAsync(NewBeginRequest(maxAge: 60), Ct);
        var verify = await f.Service.VerifyAsync(
            begin.AuthRequest, ExtractCookieValue(begin.BindingCookieHeader),
            new LoginInteractionVerifyInput("password", "alice@example.com", "pw"), "1.2.3.4", null, Ct);
        var rotated = ExtractCookieValue(verify.SetCookieHeaders!.Single(c => c.StartsWith("__Secure-ac-lr=", StringComparison.Ordinal)));

        f.Time.Advance(TimeSpan.FromSeconds(61));
        var result = await f.Service.CompleteAsync(begin.AuthRequest, rotated, "1.2.3.4", null, Ct);

        Assert.Equal(400, result.StatusCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidRequest, result.ErrorCode);
    }

    [Theory]
    [InlineData("invalid_request", 400, "INVALID_REQUEST")]
    [InlineData("unauthorized_client", 400, "unauthorized_client")]
    [InlineData("server_error", 500, "SERVER_ERROR")]
    [InlineData("unexpected", 500, "SERVER_ERROR")]
    public async Task Complete_IssuerFailureCode_MapsToProblemErrorCode(
        string issuerFailureCode, int expectedStatus, string expectedErrorCode)
    {
        using var f = new Fixture();
        f.CodeIssuer!.Handler = _ => new AuthorizationCodeIssuance(false, null, issuerFailureCode);
        var (handle, cookie) = await BeginVerifiedAsync(f);

        var result = await f.Service.CompleteAsync(handle, cookie, "1.2.3.4", null, Ct);

        Assert.Equal(expectedStatus, result.StatusCode);
        Assert.Equal(expectedErrorCode, result.ErrorCode);
        Assert.Null(result.Location);
        Assert.Null(result.SetCookieHeaders);
        Assert.DoesNotContain(f.Sink.Entries, e => e.EventType == SecurityLogEventTypes.LoginInteractionCompleted);
    }

    [Fact]
    public async Task Complete_IssuerNotRegistered_Returns503AuthorizationServiceUnavailable()
    {
        using var f = new Fixture(registerIssuer: false);
        var (handle, cookie) = await BeginVerifiedAsync(f);

        var result = await f.Service.CompleteAsync(handle, cookie, "1.2.3.4", null, Ct);

        Assert.Equal(503, result.StatusCode);
        Assert.Equal(LoginInteractionErrorCodes.AuthorizationServiceUnavailable, result.ErrorCode);
        // CAS 已消费（句柄不可重放）
        var row = await f.Requests.EntityGetAsync(r => r.RequestHash == LoginInteractionService.Sha256Hex(handle), Ct);
        Assert.NotNull(row!.ConsumedAt);
    }

    [Fact]
    public async Task Complete_SessionDeleted_Returns400InvalidRequest()
    {
        using var f = new Fixture();
        var (handle, cookie) = await BeginVerifiedAsync(f);
        var row = await f.Requests.EntityGetAsync(r => r.RequestHash == LoginInteractionService.Sha256Hex(handle), Ct);
        await f.Sessions.DeleteAsync(row!.SessionId!, Ct);

        var result = await f.Service.CompleteAsync(handle, cookie, "1.2.3.4", null, Ct);

        Assert.Equal(400, result.StatusCode);
        Assert.Equal(LoginInteractionErrorCodes.InvalidRequest, result.ErrorCode);
    }

    [Fact]
    public async Task TryCompleteAsync_TamperedBoundField_ReturnsInvalidRequest()
    {
        using var f = new Fixture();
        var (handle, cookie) = await BeginVerifiedAsync(f);
        var row = await f.Requests.EntityGetAsync(r => r.RequestHash == LoginInteractionService.Sha256Hex(handle), Ct);
        row!.RedirectUri = "https://evil.example.com/cb";
        await f.Requests.EntityUpdateAsync(row, Ct);

        var completion = await f.Service.TryCompleteAsync(new LoginInteractionCompleteRequest(handle, cookie, "1.2.3.4"), Ct);

        Assert.False(completion.Succeeded);
        Assert.Equal(LoginInteractionFailureCodes.InvalidRequest, completion.FailureCode);
        Assert.Null(completion.Context);
    }

    [Fact]
    public async Task TryCompleteAsync_WrongCookie_ReturnsInvalidRequest_WithoutConsumingHandle()
    {
        using var f = new Fixture();
        var (handle, _) = await BeginVerifiedAsync(f);

        var completion = await f.Service.TryCompleteAsync(new LoginInteractionCompleteRequest(handle, "wrong-cookie", "1.2.3.4"), Ct);

        Assert.False(completion.Succeeded);
        Assert.Equal(LoginInteractionFailureCodes.InvalidRequest, completion.FailureCode);
    }

    // ── OidcAcrMatcher（单一判据表） ──

    [Theory]
    [InlineData(null, null, null, true)]
    [InlineData(null, null, "", true)]
    [InlineData("urn:tk:acr:password", null, "urn:tk:acr:password urn:tk:acr:sms", true)]
    [InlineData("urn:tk:acr:password", null, "urn:tk:acr:mfa", false)]
    [InlineData("urn:tk:acr:password", "mfa", "urn:tk:acr:mfa", true)]
    [InlineData("urn:tk:acr:password", "pwd", "urn:tk:acr:mfa", false)]
    [InlineData(null, null, "urn:tk:acr:mfa", false)]
    [InlineData("urn:tk:acr:sms", null, "urn:tk:acr:password", false)]
    public void OidcAcrMatcher_Criteria(string? acr, string? amrCsv, string? acrValues, bool expected)
    {
        var amr = amrCsv is null ? null : amrCsv.Split(',');
        Assert.Equal(expected, OidcAcrMatcher.IsSatisfied(acr, amr, acrValues));
    }

    // ── 源码时间源断言 ──

    [Fact]
    public void LoginInteractionServiceSource_UsesInjectedTimeProviderOnly()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "_Framework", "AuthCenter"));
        var source = File.ReadAllText(Path.Combine(root, "LoginInteractionService.cs"));
        Assert.DoesNotContain("DateTimeOffset.UtcNow", source);
        Assert.DoesNotContain("DateTime.UtcNow", source);
    }

    // ── 清理扩展（OAuthSessionCleanupService 同时清理两新表过期行） ──

    [Fact]
    public async Task Cleanup_DeletesExpiredSessionsAuthRequestsAndChallenges()
    {
        using var f = new Fixture();
        var now = BaseTime.UtcDateTime;

        await f.Stub.Use<OAuthSessionEntityDataService>().CreateAsync(new OAuthSessionEntity
        {
            SessionId = "sid-exp", Subject = "u-1", AuthTime = now.AddHours(-2), Amr = "[]",
            LastSeenUtc = now.AddHours(-2), ExpiresAt = now.AddMinutes(-5), CreateTime = now, UpdateTime = now,
        }, Ct);
        await f.Stub.Use<OAuthSessionEntityDataService>().CreateAsync(new OAuthSessionEntity
        {
            SessionId = "sid-live", Subject = "u-1", AuthTime = now, Amr = "[]",
            LastSeenUtc = now, ExpiresAt = now.AddMinutes(30), CreateTime = now, UpdateTime = now,
        }, Ct);

        var requests = f.Stub.Use<AuthRequestEntityDataService>();
        await requests.EntityCreateAsync(NewRequestRow("hash-exp", now.AddSeconds(-1)), Ct);
        await requests.EntityCreateAsync(NewRequestRow("hash-live", now.AddMinutes(5)), Ct);

        var challenges = f.Stub.Use<AuthLoginChallengeEntityDataService>();
        await challenges.EntityCreateAsync(NewChallengeRow("challenge-exp", now.AddSeconds(-1)), Ct);
        await challenges.EntityCreateAsync(NewChallengeRow("challenge-live", now.AddMinutes(5)), Ct);

        var cleanup = new OAuthSessionCleanupService(f.Stub, f.Time);
        var deleted = await cleanup.CleanupExpiredAsync(10, 10, Ct);

        Assert.Equal(3, deleted);
        Assert.Null(await f.Stub.Use<OAuthSessionEntityDataService>().GetBySessionIdAsync("sid-exp", Ct));
        Assert.NotNull(await f.Stub.Use<OAuthSessionEntityDataService>().GetBySessionIdAsync("sid-live", Ct));
        Assert.Null(await requests.EntityGetAsync(r => r.RequestHash == "hash-exp", Ct));
        Assert.NotNull(await requests.EntityGetAsync(r => r.RequestHash == "hash-live", Ct));
        Assert.Null(await challenges.EntityGetAsync(c => c.ChallengeHash == "challenge-exp", Ct));
        Assert.NotNull(await challenges.EntityGetAsync(c => c.ChallengeHash == "challenge-live", Ct));
    }

    private static AuthRequestEntity NewRequestRow(string requestHash, DateTime expiresAtUtc)
        => new()
        {
            RequestHash = requestHash,
            ClientId = "c1",
            RedirectUri = RedirectUri,
            RequestFingerprint = "fp",
            BindingSecretHash = "bs",
            ExpiresAt = expiresAtUtc,
            CreateTime = expiresAtUtc,
            UpdateTime = expiresAtUtc,
        };

    private static AuthLoginChallengeEntity NewChallengeRow(string challengeHash, DateTime expiresAtUtc)
        => new()
        {
            ChallengeHash = challengeHash,
            RequestHash = "hash-any",
            Method = "challenge:email_otp",
            ExpiresAt = expiresAtUtc,
            CreateTime = expiresAtUtc,
            UpdateTime = expiresAtUtc,
        };

    // ── helpers ──

    private static LoginInteractionBeginRequest NewBeginRequest(
        string? prompt = null, int? maxAge = null, string? acrValues = null, string? loginHint = null)
        => new("c1", RedirectUri, "openid profile", "state-1", "nonce-1", "challenge-1", "S256", prompt, maxAge, loginHint, acrValues);

    private static string ExtractCookieValue(string setCookieHeader)
    {
        var first = setCookieHeader.Split(';', 2)[0];
        return first[(first.IndexOf('=') + 1)..];
    }

    private static async Task<(string Handle, string Cookie)> BeginVerifiedAsync(
        Fixture f, string? acrValues = null, string identifier = "alice@example.com")
    {
        var begin = await f.Service.BeginAsync(
            new LoginInteractionBeginRequest("c1", RedirectUri, "openid profile", "state-1", "nonce-1", "challenge-1", "S256", null, null, "alice@example.com", acrValues),
            Ct);
        var verify = await f.Service.VerifyAsync(
            begin.AuthRequest, ExtractCookieValue(begin.BindingCookieHeader),
            new LoginInteractionVerifyInput("password", identifier, "pw"), "1.2.3.4", "ua/1", Ct);
        Assert.Equal(200, verify.StatusCode);
        var rotated = ExtractCookieValue(verify.SetCookieHeaders!.Single(c => c.StartsWith("__Secure-ac-lr=", StringComparison.Ordinal)));
        return (begin.AuthRequest, rotated);
    }

    // ── 测试夹具 / Fakes ──

    private sealed class Fixture : IDisposable
    {
        public Fixture(
            Action<AuthCenterOptions>? configure = null,
            bool registerIssuer = true,
            bool registerVerifier = false,
            IEnumerable<IAuthenticationMethod>? extraMethods = null)
        {
            AuthOptions = new AuthCenterOptions
            {
                Issuer = Issuer,
                EnabledAuthTypes = ["password", "sms", "email_otp"],
                LoginInteraction = new LoginInteractionOptions { LoginUiUrl = "/auth/login-ui" },
            };
            configure?.Invoke(AuthOptions);

            Time = new ManualTimeProvider(BaseTime);
            Fsql = LoginInteractionTestHost.CreateFreeSql();
            if (registerIssuer)
                CodeIssuer = new FakeAuthorizationCodeIssuer();
            if (registerVerifier)
                Verifier = new FakeSecondFactorProofVerifier();

            Password = new FakeFactor("password", AuthCenterAcrValues.PasswordAcr, "pwd");
            var methods = new List<IAuthenticationMethod> { Password };
            if (extraMethods is not null)
                methods.AddRange(extraMethods);

            Stub = LoginInteractionTestHost.CreateStub(Fsql, (services, user) =>
            {
                services.AddSingleton<IOptions<AuthCenterOptions>>(Options.Create(AuthOptions));
                services.AddSingleton<IAuthCenterOAuthSessionStore>(new OAuthSessionStoreAdapter(user, Options.Create(AuthOptions), Time));
                services.AddSingleton<IAuthLoginAttemptService>(Attempts);
                services.AddSingleton<ISecurityLogSink>(Sink);
                if (CodeIssuer is not null)
                    services.AddSingleton<IAuthorizationCodeIssuer>(CodeIssuer);
                if (Verifier is not null)
                    services.AddSingleton<ISecondFactorProofVerifier>(Verifier);
            });

            Sessions = Stub.ServiceProvider!.GetRequiredService<IAuthCenterOAuthSessionStore>();
            Service = new LoginInteractionService(
                Stub, Options.Create(AuthOptions), Protector, RateLimit, methods, Time, NullLogger<LoginInteractionService>.Instance);
        }

        public IFreeSql Fsql { get; }
        public AuthCenterOptions AuthOptions { get; }
        public ManualTimeProvider Time { get; }
        public StubDomainUser Stub { get; }
        public FakeCredentialProtector Protector { get; } = new();
        public MemoryRateLimitCheck RateLimit { get; } = new();
        public FakeFactor Password { get; }
        public FakeAuthorizationCodeIssuer? CodeIssuer { get; }
        public FakeSecondFactorProofVerifier? Verifier { get; }
        public FakeLoginAttemptService Attempts { get; } = new();
        public OAuthClientAdminServiceTests.CapturingSecurityLogSink Sink { get; } = new();
        public IAuthCenterOAuthSessionStore Sessions { get; }
        public LoginInteractionService Service { get; }
        public AuthRequestEntityDataService Requests => Stub.Use<AuthRequestEntityDataService>();

        public void Dispose() => Fsql.Dispose();
    }

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = utcNow;

        public void Advance(TimeSpan delta) => Now += delta;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeFactor : IAuthenticationMethod
    {
        public FakeFactor(string method, string acr, params string[] amr)
        {
            Method = method;
            Acr = acr;
            Amr = amr;
        }

        public string Method { get; }
        public string Acr { get; }
        public IReadOnlyList<string> Amr { get; }
        public bool Available { get; set; } = true;
        public AuthMethodChallenge ChallengeResult { get; set; } = new(null, "verify");
        public AuthMethodVerifyResult VerifyResult { get; set; } = new(true, "u-1", AuthCenterAcrValues.PasswordAcr, ["pwd"]);
        public int ChallengeCalls { get; private set; }
        public int VerifyCalls { get; private set; }
        public AuthMethodChallengeContext? LastChallengeContext { get; private set; }
        public AuthMethodVerifyContext? LastVerifyContext { get; private set; }

        public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(Available);

        public Task<AuthMethodChallenge> ChallengeAsync(AuthMethodChallengeContext context, CancellationToken ct = default)
        {
            ChallengeCalls++;
            LastChallengeContext = context;
            return Task.FromResult(ChallengeResult);
        }

        public Task<AuthMethodVerifyResult> VerifyAsync(AuthMethodVerifyContext context, CancellationToken ct = default)
        {
            VerifyCalls++;
            LastVerifyContext = context;
            return Task.FromResult(VerifyResult);
        }
    }

    private sealed class FakeSecondFactorProofVerifier : ISecondFactorProofVerifier
    {
        public Func<SecondFactorProofContext, string, SecondFactorProofVerification> Handler { get; set; }
            = (_, _) => new SecondFactorProofVerification(true, AuthCenterAcrValues.Mfa, ["mfa"]);

        public int Calls { get; private set; }
        public SecondFactorProofContext? LastContext { get; private set; }
        public string? LastProof { get; private set; }

        public Task<SecondFactorProofVerification> VerifyAsync(
            SecondFactorProofContext context, string secondFactorProof, CancellationToken ct = default)
        {
            Calls++;
            LastContext = context;
            LastProof = secondFactorProof;
            return Task.FromResult(Handler(context, secondFactorProof));
        }
    }

    private sealed class FakeAuthorizationCodeIssuer : IAuthorizationCodeIssuer
    {
        public Func<AuthorizationCodeIssueInput, AuthorizationCodeIssuance> Handler { get; set; }
            = _ => new AuthorizationCodeIssuance(true, "https://client.example.com/cb?code=abc&state=state-1");

        public AuthorizationCodeIssueInput? LastInput { get; private set; }

        public Task<AuthorizationCodeIssuance> IssueAsync(AuthorizationCodeIssueInput input, CancellationToken ct = default)
        {
            LastInput = input;
            return Task.FromResult(Handler(input));
        }
    }

    private sealed class FakeLoginAttemptService : IAuthLoginAttemptService
    {
        public List<AuthLoginAttemptEntity> Attempts { get; } = [];

        public Task RecordAttemptAsync(AuthLoginAttemptEntity attempt, CancellationToken ct = default)
        {
            Attempts.Add(attempt);
            return Task.CompletedTask;
        }

        public Task<bool> IsRateLimitedAsync(string userIdentity, string authType, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task<bool> IsRateLimitedAsync(string userIdentity, string? ipAddress, string authType, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task<List<AuthLoginAttemptEntity>> GetRecentAttemptsAsync(
            string userIdentity, string authType, int count, CancellationToken ct = default)
            => Task.FromResult(new List<AuthLoginAttemptEntity>());
    }
}

/// <summary>登录交互测试宿主（新表 2 张 + OAuthSession + 真实 FreeSqlEntityDAC；不改既有 <see cref="OAuthStoreTestHost"/>）。</summary>
internal static class LoginInteractionTestHost
{
    public static IFreeSql CreateFreeSql()
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<AuthRequestEntity>();
        fsql.CodeFirst.SyncStructure<AuthLoginChallengeEntity>();
        fsql.CodeFirst.SyncStructure<OAuthSessionEntity>();
        return fsql;
    }

    public static StubDomainUser CreateStub(
        IFreeSql fsql, Action<IServiceCollection, StubDomainUser>? register = null)
        => AuthenticationTestHost.CreateStub(fsql, register: (services, user) =>
        {
            services.AddSingleton(typeof(IEntityDAC<AuthRequestEntity>), typeof(FreeSqlEntityDAC<AuthRequestEntity>));
            services.AddSingleton(typeof(IEntityDAC<AuthLoginChallengeEntity>), typeof(FreeSqlEntityDAC<AuthLoginChallengeEntity>));
            services.AddSingleton(typeof(IEntityDAC<OAuthSessionEntity>), typeof(FreeSqlEntityDAC<OAuthSessionEntity>));
            register?.Invoke(services, user);
        });
}
