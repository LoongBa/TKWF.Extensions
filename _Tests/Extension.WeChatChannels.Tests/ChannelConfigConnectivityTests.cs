using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain.Exceptions;
using TKWF.Ext.WeChatChannels;
using TKWF.Federation.WeChat;

namespace TKWF.Ext.WeChatChannels.Tests;

/// <summary>
/// V0.3.0 通道连通性测试——经 <see cref="IChannelConfigService.TestConnectivityAsync"/> 调平台库
/// <see cref="WeChatApiClient.ProbeCredentialsAsync"/>；真实 DB 凭证（AOP 帧内 DB 优先）/错误码映射/
/// 超时/本地节流/停用允许诊断/未装配 fail-closed；结果与消息不泄露 token/secret。
/// </summary>
public class ChannelConfigConnectivityTests : WeChatChannelsTestHost
{
    private sealed class DelegateHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;
        public int Count { get; private set; }
        public string? LastUrl { get; private set; }

        public DelegateHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
            => _handler = handler;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Count++;
            LastUrl = request.RequestUri?.ToString();
            return _handler(request, ct);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static DelegateHttpHandler FixedHandler(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new((_, _) => Task.FromResult(Json(json, status)));

    private static SaveChannelRequest Request(string channelId, string appId, string? appSecret = "db-secret", bool enabled = true) =>
        new(Id: null, ChannelId: channelId, AppId: appId, DisplayName: "连通性测试", IsEnabled: enabled,
            ChannelType: "wechat_event", AppSecret: appSecret);

    [Fact]
    public async Task TestConnectivity_Success_UsesDbCredential_NoTokenLeak_AndDisabledAllowed()
    {
        var handler = FixedHandler("""{"access_token":"secret-access-token-123","expires_in":7200}""");
        HttpHandler = handler;
        UseWeChatPlatform = true;
        using var _ = this;
        var (provider, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        // 停用通道（仍允许诊断）
        var id = await service.SaveChannelAsync(Request("ch-conn-ok", "wx-conn-ok", "s3cr3t-db", enabled: false), ct);

        var result = await RunInFrameAsync(provider, user, () => service.TestConnectivityAsync(id, ct));

        Assert.True(result.Success);
        Assert.Null(result.ErrorCode);
        Assert.Equal("ok", result.Message);
        Assert.Null(result.UpstreamErrCode);
        Assert.Equal(1, handler.Count);
        Assert.Contains("/cgi-bin/token", handler.LastUrl);
        var json = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("secret-access-token-123", json);
        Assert.DoesNotContain("s3cr3t-db", json);
    }

    [Theory]
    [InlineData("""{"errcode":40013,"errmsg":"invalid appid"}""", "WECHAT_CREDENTIAL_INVALID", 40013)]
    [InlineData("""{"errcode":40164,"errmsg":"invalid ip"}""", "WECHAT_IP_NOT_ALLOWED", 40164)]
    [InlineData("""{"errcode":45009,"errmsg":"reach max api daily quota limit"}""", "WECHAT_RATE_LIMITED", 45009)]
    [InlineData("""{"errcode":99999,"errmsg":"unknown"}""", "WECHAT_UPSTREAM_ERROR", 99999)]
    [InlineData("not-json", "WECHAT_UPSTREAM_ERROR", null)]
    public async Task TestConnectivity_MapsUpstreamErrors(string body, string expectedCode, int? expectedErrCode)
    {
        HttpHandler = FixedHandler(body);
        UseWeChatPlatform = true;
        using var _ = this;
        var (provider, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var appId = "wx-conn-err-" + expectedCode + "-" + (expectedErrCode?.ToString() ?? "json");
        var channelId = "ch-conn-err-" + expectedCode + "-" + (expectedErrCode?.ToString() ?? "json");
        var id = await service.SaveChannelAsync(Request(channelId, appId, "db-secret"), ct);

        var result = await RunInFrameAsync(provider, user, () => service.TestConnectivityAsync(id, ct));

        Assert.False(result.Success);
        Assert.Equal(expectedCode, result.ErrorCode);
        Assert.Equal(expectedErrCode, result.UpstreamErrCode);
        Assert.DoesNotContain("db-secret", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task TestConnectivity_ProbeErrorCode_Matches_ChannelErrorCodeConstants()
    {
        HttpHandler = FixedHandler("""{"errcode":40013,"errmsg":"invalid appid"}""");
        UseWeChatPlatform = true;
        using var _ = this;
        var (provider, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var id = await service.SaveChannelAsync(Request("ch-conn-crosscode", "wx-conn-crosscode", "db-secret"), ct);

        var result = await RunInFrameAsync(provider, user, () => service.TestConnectivityAsync(id, ct));

        Assert.Equal(WeChatChannelErrorCodes.WeChatCredentialInvalid, result.ErrorCode);
    }

    [Fact]
    public async Task TestConnectivity_MissingCredential_ReturnsCredentialMissing()
    {
        HttpHandler = FixedHandler("""{"access_token":"unused","expires_in":7200}""");
        UseWeChatPlatform = true;
        // 静态 Options 未提供该 AppId；DB 行也无凭证 → DB 解析空 → WECHAT_CREDENTIAL_MISSING
        using var _ = this;
        var (provider, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var id = await service.SaveChannelAsync(Request("ch-conn-missing", "wx-conn-missing", appSecret: null), ct);

        var result = await RunInFrameAsync(provider, user, () => service.TestConnectivityAsync(id, ct));

        Assert.False(result.Success);
        Assert.Equal("WECHAT_CREDENTIAL_MISSING", result.ErrorCode);
        Assert.Equal(0, HttpHandler is DelegateHttpHandler d ? d.Count : -1);
    }

    [Fact]
    public async Task TestConnectivity_Timeout_MapsTimeout_RespectsOption()
    {
        HttpHandler = new DelegateHttpHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return Json("""{"access_token":"late","expires_in":7200}""");
        });
        UseWeChatPlatform = true;
        ExtraServices = s => s.AddOptions<WeChatChannelsOptions>().Configure(o => o.ConnectivityTestTimeoutSeconds = 1);
        using var _ = this;
        var (provider, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var id = await service.SaveChannelAsync(Request("ch-conn-timeout", "wx-conn-timeout", "db-secret"), ct);

        var result = await RunInFrameAsync(provider, user, () => service.TestConnectivityAsync(id, ct));

        Assert.False(result.Success);
        Assert.Equal("WECHAT_UPSTREAM_TIMEOUT", result.ErrorCode);
    }

    [Fact]
    public async Task TestConnectivity_Http500_AndNetworkException_MapUpstreamError()
    {
        HttpHandler = FixedHandler("server-error", HttpStatusCode.InternalServerError);
        UseWeChatPlatform = true;
        using var _ = this;
        var (provider, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var id = await service.SaveChannelAsync(Request("ch-conn-http500", "wx-conn-http500", "db-secret"), ct);

        var result = await RunInFrameAsync(provider, user, () => service.TestConnectivityAsync(id, ct));

        Assert.False(result.Success);
        Assert.Equal("WECHAT_UPSTREAM_ERROR", result.ErrorCode);
    }

    [Fact]
    public async Task TestConnectivity_NetworkException_MapsUpstreamError()
    {
        HttpHandler = new DelegateHttpHandler((_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("network down")));
        UseWeChatPlatform = true;
        using var _ = this;
        var (provider, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var id = await service.SaveChannelAsync(Request("ch-conn-net", "wx-conn-net", "db-secret"), ct);

        var result = await RunInFrameAsync(provider, user, () => service.TestConnectivityAsync(id, ct));

        Assert.False(result.Success);
        Assert.Equal("WECHAT_UPSTREAM_ERROR", result.ErrorCode);
    }

    [Fact]
    public async Task TestConnectivity_CallerCancelled_Propagates()
    {
        HttpHandler = new DelegateHttpHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return Json("""{"access_token":"late","expires_in":7200}""");
        });
        UseWeChatPlatform = true;
        using var _ = this;
        var (provider, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var id = await service.SaveChannelAsync(Request("ch-conn-cancel", "wx-conn-cancel", "db-secret"), ct);
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromMilliseconds(250));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RunInFrameAsync(provider, user, () => service.TestConnectivityAsync(id, cts.Token)));
    }

    [Fact]
    public async Task TestConnectivity_MinIntervalOption_AndCrossChannelIsolation()
    {
        var handler = FixedHandler("""{"access_token":"tok","expires_in":7200}""");
        HttpHandler = handler;
        UseWeChatPlatform = true;
        ConfigureWeChatOptions = o =>
        {
            o.Channels.Add(new WeChatChannelConfig { ChannelId = "static-a", AppId = "wx-conn-interval-a", AppSecret = "static-secret" });
            o.Channels.Add(new WeChatChannelConfig { ChannelId = "static-b", AppId = "wx-conn-interval-b", AppSecret = "static-secret" });
        };
        ExtraServices = s => s.AddOptions<WeChatChannelsOptions>().Configure(o => o.ConnectivityTestMinIntervalSeconds = 60);
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var a = await service.SaveChannelAsync(Request("ch-conn-interval-a", "wx-conn-interval-a", appSecret: null), ct);
        var b = await service.SaveChannelAsync(Request("ch-conn-interval-b", "wx-conn-interval-b", appSecret: null), ct);

        var firstA = await service.TestConnectivityAsync(a, ct);
        var secondA = await service.TestConnectivityAsync(a, ct);
        var firstB = await service.TestConnectivityAsync(b, ct);

        Assert.True(firstA.Success);
        Assert.False(secondA.Success);
        Assert.Equal("CONNECTIVITY_TEST_RATE_LIMITED", secondA.ErrorCode);
        Assert.True(firstB.Success);   // 跨通道隔离
        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task TestConnectivity_ConcurrentDoubleClick_OnlyOnePasses()
    {
        var handler = new DelegateHttpHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(150), ct);
            return Json("""{"access_token":"tok","expires_in":7200}""");
        });
        HttpHandler = handler;
        UseWeChatPlatform = true;
        ConfigureWeChatOptions = o => o.Channels.Add(new WeChatChannelConfig
        {
            ChannelId = "static",
            AppId = "wx-conn-concurrent",
            AppSecret = "static-secret",
        });
        ExtraServices = s => s.AddOptions<WeChatChannelsOptions>().Configure(o => o.ConnectivityTestMinIntervalSeconds = 60);
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var id = await service.SaveChannelAsync(Request("ch-conn-concurrent", "wx-conn-concurrent", appSecret: null), ct);

        var results = await Task.WhenAll(
            service.TestConnectivityAsync(id, ct),
            service.TestConnectivityAsync(id, ct));

        Assert.Single(results, r => r.Success);
        Assert.Single(results, r => r.ErrorCode == "CONNECTIVITY_TEST_RATE_LIMITED");
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task TestConnectivity_Throttled_SecondCallRateLimited_NoSecondHttp()
    {
        var handler = FixedHandler("""{"access_token":"tok","expires_in":7200}""");
        HttpHandler = handler;
        UseWeChatPlatform = true;
        using var _ = this;
        var (provider, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var id = await service.SaveChannelAsync(Request("ch-conn-throttle", "wx-conn-throttle", "db-secret"), ct);

        var first = await RunInFrameAsync(provider, user, () => service.TestConnectivityAsync(id, ct));
        var second = await RunInFrameAsync(provider, user, () => service.TestConnectivityAsync(id, ct));

        Assert.True(first.Success);
        Assert.False(second.Success);
        Assert.Equal("CONNECTIVITY_TEST_RATE_LIMITED", second.ErrorCode);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task TestConnectivity_NotFound_ThrowsChannelNotFound()
    {
        UseWeChatPlatform = true;
        using var _ = this;
        var (_, user) = BindScope();
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            user.Use<IChannelConfigService>().TestConnectivityAsync(999_999, TestContext.Current.CancellationToken));
        Assert.Equal("CHANNEL_NOT_FOUND", ex.ErrorCode);
    }

    [Fact]
    public async Task TestConnectivity_PlatformClientNotConfigured_ThrowsFailClosed()
    {
        // 默认 UseWeChatPlatform=false：未调用 AddWeChatFederationChannels → User.GetOptionalService<WeChatApiClient>() null
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var id = await service.SaveChannelAsync(Request("ch-conn-noclient", "wx-conn-noclient"), ct);

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.TestConnectivityAsync(id, ct));
        Assert.Equal("WECHAT_CLIENT_NOT_CONFIGURED", ex.ErrorCode);
    }
}
