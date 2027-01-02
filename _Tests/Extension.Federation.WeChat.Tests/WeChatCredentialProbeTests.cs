using System;
using System.Collections;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace TKWF.Federation.WeChat.Tests;

/// <summary>
/// V0.22.0 <see cref="WeChatApiClient.ProbeCredentialsAsync"/> 测试——结构化结果/错误码映射/超时不依赖生产缓存/
/// 不写入 token 缓存/不泄露 token；调用方取消原样抛出。
/// </summary>
public class WeChatCredentialProbeTests
{
    private const string AppId = "wx-probe-app";

    private sealed class ProbeHandler : HttpMessageHandler
    {
        private readonly Func<CancellationToken, Task<HttpResponseMessage>> _respond;
        public int Requests { get; private set; }
        public string? LastUrl { get; private set; }

        public ProbeHandler(Func<CancellationToken, Task<HttpResponseMessage>> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            LastUrl = request.RequestUri?.ToString();
            return _respond(ct);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static WeChatApiClient CreateClient(HttpMessageHandler handler, string appId, string? secret = "probe-secret")
    {
        var options = new WeChatOptions();
        if (secret is not null)
        {
            options.Channels = [new WeChatChannelConfig { ChannelId = "mp", AppId = appId, AppSecret = secret }];
        }
        return new WeChatApiClient(
            new HttpClient(handler),
            new OptionsWeChatCredentialResolver(Options.Create(options)),
            NullLogger<WeChatApiClient>.Instance);
    }

    private static int CachedKeyCount(WeChatApiClient client)
    {
        var dict = typeof(WeChatApiClient)
            .GetField("_tokenCache", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(client)!;
        return ((ICollection)dict).Count;
    }

    [Fact]
    public async Task Probe_Success_NoTokenLeak_DoesNotTouchProductionCache()
    {
        var handler = new ProbeHandler(_ => Task.FromResult(Json("""{"access_token":"probe-token-secret","expires_in":7200}""")));
        var client = CreateClient(handler, AppId);

        var result = await client.ProbeCredentialsAsync(AppId, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Null(result.ErrorCode);
        Assert.Null(result.UpstreamErrCode);
        Assert.Equal(1, handler.Requests);
        Assert.Contains("/cgi-bin/token", handler.LastUrl);
        Assert.Equal(0, CachedKeyCount(client));
        var json = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("probe-token-secret", json);
        Assert.DoesNotContain("probe-secret", json);

        // 探测后正常获取 token 仍需真实请求（未被探测缓存短路）
        var token = await client.GetAccessTokenAsync(AppId, "mp", CancellationToken.None);
        Assert.Equal("probe-token-secret", token);
        Assert.Equal(2, handler.Requests);
    }

    [Fact]
    public async Task Probe_MissingCredential_ReturnsMissing_NoHttp()
    {
        var handler = new ProbeHandler(_ => Task.FromResult(Json("""{"access_token":"x","expires_in":7200}""")));
        var client = CreateClient(handler, AppId, secret: null);

        var result = await client.ProbeCredentialsAsync(AppId, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("WECHAT_CREDENTIAL_MISSING", result.ErrorCode);
        Assert.Equal(0, handler.Requests);
    }

    [Theory]
    [InlineData("""{"errcode":40013,"errmsg":"invalid appid"}""", "WECHAT_CREDENTIAL_INVALID", 40013)]
    [InlineData("""{"errcode":40164,"errmsg":"invalid ip"}""", "WECHAT_IP_NOT_ALLOWED", 40164)]
    [InlineData("""{"errcode":45009,"errmsg":"quota"}""", "WECHAT_RATE_LIMITED", 45009)]
    [InlineData("""{"errcode":12345,"errmsg":"other"}""", "WECHAT_UPSTREAM_ERROR", 12345)]
    public async Task Probe_MapsUpstreamErrorCodes(string body, string expectedCode, int expectedErrCode)
    {
        var handler = new ProbeHandler(_ => Task.FromResult(Json(body)));
        var client = CreateClient(handler, AppId);

        var result = await client.ProbeCredentialsAsync(AppId, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(expectedCode, result.ErrorCode);
        Assert.Equal(expectedErrCode, result.UpstreamErrCode);
        Assert.Equal(0, CachedKeyCount(client));
    }

    [Fact]
    public async Task Probe_InvalidJson_ReturnsUpstreamError()
    {
        var handler = new ProbeHandler(_ => Task.FromResult(Json("not-json")));
        var client = CreateClient(handler, AppId);

        var result = await client.ProbeCredentialsAsync(AppId, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("WECHAT_UPSTREAM_ERROR", result.ErrorCode);
    }

    [Fact]
    public async Task Probe_HttpClientTimeout_MapsTimeout()
    {
        var handler = new ProbeHandler(async ct =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return Json("""{"access_token":"late","expires_in":7200}""");
        });
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(100) };
        var client = new WeChatApiClient(
            http,
            new OptionsWeChatCredentialResolver(Options.Create(new WeChatOptions
            {
                Channels = [new WeChatChannelConfig { ChannelId = "mp", AppId = AppId, AppSecret = "secret" }],
            })),
            NullLogger<WeChatApiClient>.Instance);

        var result = await client.ProbeCredentialsAsync(AppId, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("WECHAT_UPSTREAM_TIMEOUT", result.ErrorCode);
    }

    private sealed class ThrowingResolver : IWeChatCredentialResolver
    {
        public Task<WeChatChannelConfig?> ResolveAsync(string appId, CancellationToken ct = default)
            => throw new InvalidOperationException("resolver-down secret=super-secret");
    }

    [Fact]
    public async Task Probe_HttpStatusCodeError_ReturnsUpstreamError()
    {
        var handler = new ProbeHandler(_ => Task.FromResult(Json("error", HttpStatusCode.InternalServerError)));
        var client = CreateClient(handler, AppId);

        var result = await client.ProbeCredentialsAsync(AppId, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("WECHAT_UPSTREAM_ERROR", result.ErrorCode);
    }

    [Fact]
    public async Task Probe_HttpRequestException_ReturnsUpstreamError()
    {
        var handler = new ProbeHandler(_ => Task.FromException<HttpResponseMessage>(new HttpRequestException("network-down")));
        var client = CreateClient(handler, AppId);

        var result = await client.ProbeCredentialsAsync(AppId, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("WECHAT_UPSTREAM_ERROR", result.ErrorCode);
    }

    [Fact]
    public async Task Probe_ResolverThrows_ReturnsCredentialInvalid_NoSecretLeak()
    {
        var client = new WeChatApiClient(
            new HttpClient(new ProbeHandler(_ => Task.FromResult(Json("""{"access_token":"x"}""")))),
            new ThrowingResolver(),
            NullLogger<WeChatApiClient>.Instance);

        var result = await client.ProbeCredentialsAsync(AppId, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("WECHAT_CREDENTIAL_INVALID", result.ErrorCode);
        Assert.DoesNotContain("super-secret", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task Probe_ErrMsgContainsUrlAndSecret_IsSanitized()
    {
        var handler = new ProbeHandler(_ => Task.FromResult(Json(
            """{"errcode":40013,"errmsg":"bad request https://api.weixin.qq.com/cgi-bin/token?secret=probe-secret&access_token=tok123 probe-secret"}""")));
        var client = CreateClient(handler, AppId);

        var result = await client.ProbeCredentialsAsync(AppId, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("WECHAT_CREDENTIAL_INVALID", result.ErrorCode);
        Assert.NotNull(result.Message);
        Assert.DoesNotContain("probe-secret", result.Message);
        Assert.DoesNotContain("tok123", result.Message);
        Assert.DoesNotContain("https://", result.Message);
    }

    private sealed class CaptureLogger : ILogger<WeChatApiClient>
    {
        public List<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    [Fact]
    public async Task Probe_NetworkExceptionWithSecretInMessage_LogAndResultDoNotLeakSecret()
    {
        var logger = new CaptureLogger();
        var handler = new ProbeHandler(_ => Task.FromException<HttpResponseMessage>(
            new HttpRequestException("boom https://api.weixin.qq.com/cgi-bin/token?secret=probe-secret")));
        var client = new WeChatApiClient(
            new HttpClient(handler),
            new OptionsWeChatCredentialResolver(Options.Create(new WeChatOptions
            {
                Channels = [new WeChatChannelConfig { ChannelId = "mp", AppId = AppId, AppSecret = "probe-secret" }],
            })),
            logger);

        var result = await client.ProbeCredentialsAsync(AppId, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("WECHAT_UPSTREAM_ERROR", result.ErrorCode);
        Assert.DoesNotContain("probe-secret", JsonSerializer.Serialize(result));
        Assert.All(logger.Messages, m => Assert.DoesNotContain("probe-secret", m));
        Assert.All(logger.Messages, m => Assert.DoesNotContain("https://", m));
    }

    [Fact]
    public async Task Probe_ErrMsgJsonAndColonSensitiveForms_AreSanitized()
    {
        var handler = new ProbeHandler(_ => Task.FromResult(Json(
            """{"errcode":40013,"errmsg":"{\"access_token\":\"tok-json\",\"secret\":\"probe-secret-2\"} secret: probe-secret-2"}""")));
        var client = CreateClient(handler, AppId);

        var result = await client.ProbeCredentialsAsync(AppId, CancellationToken.None);

        Assert.False(result.Success);
        Assert.NotNull(result.Message);
        Assert.DoesNotContain("tok-json", result.Message);
        Assert.DoesNotContain("probe-secret-2", result.Message);
    }

    [Fact]
    public async Task Probe_CallerCancellation_Propagates()
    {
        var handler = new ProbeHandler(async ct =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return Json("""{"access_token":"late","expires_in":7200}""");
        });
        var client = CreateClient(handler, AppId);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ProbeCredentialsAsync(AppId, cts.Token));
    }
}
