using System;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Utility.RateLimitChecks;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// AC-02（V0.13.1）IP 维度频控用例——密码登录 IP 点检查：
/// <c>login-ip:{ip}</c>（PasswordPerHourPerIp 默认 20/h）与 identifier 桶 <c>pwd:login:{identifier}</c>。
/// <para>v0.19.0 Phase 2c：短信发送/校验/IP 频控统一归 SmsCode 引擎（<c>smscode:ip:</c> 桶）——原
/// <c>sms-ip:</c> 桶及对应 SMS 用例随 AuthCenter 自有 SMS 引擎下线移除（SmsCode 侧测试覆盖其 IP 桶）。</para>
/// </summary>
public class LoginRateLimitIpTests
{
    private sealed class FakeHttpContextAccessor(string? ip) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = Create(ip);

        private static HttpContext? Create(string? ip)
        {
            if (ip is null) return null;
            var ctx = new DefaultHttpContext();
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            return ctx;
        }
    }

    private static readonly FakeHttpContextAccessor Ip10 = new("10.0.0.10");

    private static string NewSalt()
        => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static string ClientHash(string password, byte[] salt)
        => Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(password, salt, 600_000, HashAlgorithmName.SHA256, 32));

    private static PasswordLoginService CreatePasswordLoginService(StubDomainUser stub, AuthCenterOptions options, IRateLimitCheck rateLimit, IHttpContextAccessor? accessor)
        => new(stub,
            [new PasswordAuthenticationProvider(stub, new FakeCredentialProtector(), NullLogger<PasswordAuthenticationProvider>.Instance)],
            Options.Create(options), rateLimit, NullLogger<PasswordLoginService>.Instance, accessor);

    private static StubDomainUser CreateStub()
        => AuthenticationTestHost.CreateStub(AuthenticationTestHost.CreateInMemoryFreeSql());

    [Fact]
    public async Task PasswordLogin_IpBurst_429()
    {
        var stub = CreateStub();
        var options = AuthenticationTestHost.CreateOptions();
        options.LoginProtection.PasswordPerHourPerIp = 3;
        var rateLimit = new MemoryRateLimitCheck();
        var service = CreatePasswordLoginService(stub, options, rateLimit, Ip10);

        var salt = NewSalt();
        for (var i = 0; i < 3; i++)
        {
            await Assert.ThrowsAsync<DomainException>(() =>
                service.LoginAsync(new PasswordLoginRequest($"u-ip-burst-{i}", ClientHash("x", Convert.FromHexString(salt)), salt), ct: TestContext.Current.CancellationToken));
        }

        var ex = await Assert.ThrowsAsync<RateLimitedException>(() =>
            service.LoginAsync(new PasswordLoginRequest("u-ip-burst-3", ClientHash("x", Convert.FromHexString(salt)), salt), ct: TestContext.Current.CancellationToken));
        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.InRange(ex.RetryAfterSeconds, 1, 3600);   // IP 桶窗口 1h
        Assert.Equal("login-ip:10.0.0.10", ex.Scope);
    }

    [Fact]
    public async Task IpKey_Unknown_Fallback()
    {
        var stub = CreateStub();
        var options = AuthenticationTestHost.CreateOptions();
        options.LoginProtection.PasswordPerHourPerIp = 2;
        var rateLimit = new MemoryRateLimitCheck();
        var service = CreatePasswordLoginService(stub, options, rateLimit, accessor: null);

        var salt = NewSalt();
        for (var i = 0; i < 2; i++)
            await Assert.ThrowsAsync<DomainException>(() =>
                service.LoginAsync(new PasswordLoginRequest($"u-unknown-{i}", ClientHash("x", Convert.FromHexString(salt)), salt), ct: TestContext.Current.CancellationToken));

        var ex = await Assert.ThrowsAsync<RateLimitedException>(() =>
            service.LoginAsync(new PasswordLoginRequest("u-unknown-2", ClientHash("x", Convert.FromHexString(salt)), salt), ct: TestContext.Current.CancellationToken));
        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.InRange(ex.RetryAfterSeconds, 1, 3600);   // IP 桶窗口 1h
        Assert.Equal("login-ip:unknown", ex.Scope);
    }

    [Fact]
    public async Task IdentifierRateLimit_StillEffective()
    {
        var stub = CreateStub();
        var options = AuthenticationTestHost.CreateOptions();
        options.LoginProtection.PasswordPerHourPerIp = 20;
        var rateLimit = new MemoryRateLimitCheck();
        var service = CreatePasswordLoginService(stub, options, rateLimit, Ip10);

        var salt = NewSalt();
        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAsync<DomainException>(() =>
                service.LoginAsync(new PasswordLoginRequest("u-id-rate", ClientHash("x", Convert.FromHexString(salt)), salt), ct: TestContext.Current.CancellationToken));
        }

        var ex = await Assert.ThrowsAsync<RateLimitedException>(() =>
            service.LoginAsync(new PasswordLoginRequest("u-id-rate", ClientHash("x", Convert.FromHexString(salt)), salt), ct: TestContext.Current.CancellationToken));
        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.InRange(ex.RetryAfterSeconds, 1, 600);   // pwd:login 窗口 10min
        Assert.Equal("pwd:login:u-id-rate", ex.Scope);
    }
}
