using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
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
using TKW.Framework.Domain.Exceptions;
using Xunit;

namespace TKWF.Federation.WeChat.Tests;

/// <summary>
/// 模板消息出站 API 测试（V0.19.0——<c>WeChatApiClient.SendTemplateMessageAsync</c> + <c>WeChatTemplateMessage</c>）。
/// <para>覆盖方案 §四 16 项：请求形态/无 URL 省略/40001·42001 清缓存重试一次/其它 errcode 不重试/
/// 重试后失败/网络异常/协议异常/已配置 token 失败 502/参数预检/调用方取消/凭证未配置 503/
/// 重试期 token 失败无第三次/缓存复用/HTTP 非 2xx 显式落型/token 不泄露。</para>
/// </summary>
public class WeChatTemplateMessageApiTests
{
    private const string AppId = "wx-template-app";
    private const string AppSecret = "template-secret";

    // ── 测试桩 ──

    /// <summary>脚本化微信 API 桩——按路径路由 token 与模板消息，记录模板请求明细。</summary>
    private sealed class ScriptedWeChatHandler : HttpMessageHandler
    {
        private readonly Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? _token;
        private readonly Func<int, HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>>? _template;

        public ScriptedWeChatHandler(
            Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? token = null,
            Func<int, HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>>? template = null)
        {
            _token = token;
            _template = template;
        }

        public int TokenRequestCount { get; private set; }
        public int TemplateRequestCount { get; private set; }
        public List<string> TemplateTokens { get; } = new();
        public List<string> TemplateBodies { get; } = new();
        public List<HttpMethod> TemplateMethods { get; } = new();
        public List<string> TemplatePaths { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.EndsWith("/cgi-bin/token", StringComparison.Ordinal))
            {
                var n = TokenRequestCount++;
                return _token is not null
                    ? await _token(n, request, ct)
                    : Json($"{{\"access_token\":\"tok-{n + 1}\",\"expires_in\":7200}}");
            }

            if (path.EndsWith("/cgi-bin/message/template/send", StringComparison.Ordinal))
            {
                var n = TemplateRequestCount++;
                var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
                TemplateTokens.Add(QueryParam(request.RequestUri?.Query, "access_token"));
                TemplateBodies.Add(body);
                TemplateMethods.Add(request.Method);
                TemplatePaths.Add(path);
                return _template is not null
                    ? await _template(n, request, body, ct)
                    : Json("{\"errcode\":0,\"errmsg\":\"ok\",\"msgid\":1}");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
            => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private static Task<HttpResponseMessage> JsonOk(string json, HttpStatusCode status = HttpStatusCode.OK)
        => Task.FromResult(ScriptedWeChatHandler.Json(json, status));

    private static string QueryParam(string? query, string name)
    {
        if (string.IsNullOrEmpty(query)) return string.Empty;
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            var key = idx >= 0 ? pair[..idx] : pair;
            if (key == name)
                return idx >= 0 ? Uri.UnescapeDataString(pair[(idx + 1)..]) : string.Empty;
        }
        return string.Empty;
    }

    private static WeChatApiClient CreateClient(
        HttpMessageHandler handler,
        bool configureApp = true,
        IWeChatCredentialResolver? resolver = null,
        ILogger<WeChatApiClient>? logger = null,
        TimeSpan? timeout = null)
    {
        var channels = configureApp
            ? new List<WeChatChannelConfig> { new() { ChannelId = "mp", AppId = AppId, AppSecret = AppSecret } }
            : new List<WeChatChannelConfig>();
        var http = new HttpClient(handler);
        if (timeout is not null)
            http.Timeout = timeout.Value;
        return new WeChatApiClient(
            http,
            resolver ?? new OptionsWeChatCredentialResolver(Options.Create(new WeChatOptions { Channels = channels })),
            logger ?? NullLogger<WeChatApiClient>.Instance);
    }

    /// <summary>解析器在失败路径复查时自身抛异常（覆盖「复查异常 → 502 兜底」分支）。</summary>
    private sealed class ThrowingCredentialResolver : IWeChatCredentialResolver
    {
        public Task<WeChatChannelConfig?> ResolveAsync(string appId, CancellationToken ct = default)
            => throw new InvalidOperationException("resolver unavailable");
    }

    /// <summary>捕获日志文本（验证响应片段脱敏与截断只进日志）。</summary>
    private sealed class CapturingLogger : ILogger<WeChatApiClient>
    {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    private static WeChatTemplateMessage SampleMessage(string? url = "https://example.com/mfa")
        => new("oa_openid_1", "tpl_mfa_code", new Dictionary<string, string>
        {
            ["code"] = "123456",
            ["expiresInMinutes"] = "5",
        }, url);

    private static int CachedKeyCount(WeChatApiClient client)
    {
        var dict = typeof(WeChatApiClient)
            .GetField("_tokenCache", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(client)!;
        return ((ICollection)dict).Count;
    }

    // ── 1. 成功路径（URL/方法/query/body JSON 语义） ──

    [Fact]
    public async Task SendTemplateMessage_Success_PostsExpectedUrlAndBody()
    {
        var handler = new ScriptedWeChatHandler();
        var client = CreateClient(handler);

        await client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken);

        Assert.Equal(1, handler.TemplateRequestCount);
        Assert.Equal(HttpMethod.Post, handler.TemplateMethods[0]);
        Assert.Equal("/cgi-bin/message/template/send", handler.TemplatePaths[0]);
        Assert.Equal("tok-1", handler.TemplateTokens[0]);

        using var doc = JsonDocument.Parse(handler.TemplateBodies[0]);
        var root = doc.RootElement;
        Assert.Equal("oa_openid_1", root.GetProperty("touser").GetString());
        Assert.Equal("tpl_mfa_code", root.GetProperty("template_id").GetString());
        Assert.Equal("https://example.com/mfa", root.GetProperty("url").GetString());
        var data = root.GetProperty("data");
        Assert.Equal("123456", data.GetProperty("code").GetProperty("value").GetString());
        Assert.Equal("5", data.GetProperty("expiresInMinutes").GetProperty("value").GetString());
    }

    // ── 2. Url 为 null/空白 → 省略 url 字段 ──

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task SendTemplateMessage_WithoutUrl_OmitsUrlField(string? url)
    {
        var handler = new ScriptedWeChatHandler();
        var client = CreateClient(handler);

        await client.SendTemplateMessageAsync(AppId, SampleMessage(url), TestContext.Current.CancellationToken);

        using var doc = JsonDocument.Parse(handler.TemplateBodies[0]);
        Assert.False(doc.RootElement.TryGetProperty("url", out _));
        Assert.Equal("oa_openid_1", doc.RootElement.GetProperty("touser").GetString());
    }

    // ── 3. 40001 清缓存并重试一次 → 成功 ──

    [Fact]
    public async Task SendTemplateMessage_40001_ClearsCacheAndRetriesOnce_Success()
    {
        var handler = new ScriptedWeChatHandler(
            token: (n, _, _) => JsonOk($"{{\"access_token\":\"tok-{n + 1}\",\"expires_in\":7200}}"),
            template: (n, _, _, _) => n == 0
                ? JsonOk("{\"errcode\":40001,\"errmsg\":\"invalid credential\"}")
                : JsonOk("{\"errcode\":0,\"errmsg\":\"ok\"}"));
        var client = CreateClient(handler);

        await client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.TemplateRequestCount);
        Assert.Equal(2, handler.TokenRequestCount);
        Assert.Equal("tok-1", handler.TemplateTokens[0]);
        Assert.Equal("tok-2", handler.TemplateTokens[1]);   // 缓存已清并重取
    }

    // ── 4. 42001 重试一次仍失败 → UpstreamServiceException（仅 2 次模板请求、缓存清空、无 token 泄露） ──

    [Fact]
    public async Task SendTemplateMessage_42001_RetriesOnce_StillFails_ThrowsUpstream()
    {
        var handler = new ScriptedWeChatHandler(
            template: (_, _, _, _) => JsonOk("{\"errcode\":42001,\"errmsg\":\"access_token expired\"}"));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken));

        Assert.Equal("wechat:template", ex.UpstreamName);
        Assert.Equal(42001, ex.UpstreamStatusCode);
        Assert.Contains("42001", ex.Message);
        Assert.Contains("access_token expired", ex.Message);
        Assert.DoesNotContain("tok-1", ex.Message);
        Assert.DoesNotContain("tok-2", ex.Message);
        Assert.DoesNotContain(AppSecret, ex.Message);
        Assert.Equal(2, handler.TemplateRequestCount);   // 只重试一次
        Assert.Equal(0, CachedKeyCount(client));          // 失败后缓存已清
    }

    // ── 5. 其它 errcode → 不重试直接 502 ──

    [Fact]
    public async Task SendTemplateMessage_OtherErrcode_NoRetry_ThrowsUpstream()
    {
        var handler = new ScriptedWeChatHandler(
            template: (_, _, _, _) => JsonOk("{\"errcode\":40003,\"errmsg\":\"invalid openid\"}"));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken));

        Assert.Equal(40003, ex.UpstreamStatusCode);
        Assert.Contains("40003", ex.Message);
        Assert.Contains("invalid openid", ex.Message);
        Assert.DoesNotContain("tok-1", ex.Message);
        Assert.DoesNotContain(AppSecret, ex.Message);
        Assert.Equal(1, handler.TemplateRequestCount);   // 不重试
    }

    // ── 6. 重试返回其它 errcode → 抛第二次 errcode ──

    [Fact]
    public async Task SendTemplateMessage_RetryReturnsOtherErrcode_ThrowsSecondErrcode()
    {
        var handler = new ScriptedWeChatHandler(
            template: (n, _, _, _) => n == 0
                ? JsonOk("{\"errcode\":40001,\"errmsg\":\"invalid credential\"}")
                : JsonOk("{\"errcode\":43004,\"errmsg\":\"require subscribe\"}"));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken));

        Assert.Equal(43004, ex.UpstreamStatusCode);
        Assert.Equal(2, handler.TemplateRequestCount);

        // 重试返回非 token 失效 errcode → 保留刚重取的新 token（不清缓存）；下次调用复用 tok-2
        Assert.Equal(1, CachedKeyCount(client));
        var ex2 = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken));
        Assert.Equal(43004, ex2.UpstreamStatusCode);
        Assert.Equal(2, handler.TokenRequestCount);
        Assert.Equal(3, handler.TemplateRequestCount);
        Assert.Equal("tok-2", handler.TemplateTokens[2]);
    }

    // ── 7. 网络异常 → UpstreamServiceException（inner=HttpRequestException） ──

    [Fact]
    public async Task SendTemplateMessage_NetworkError_ThrowsUpstream()
    {
        var handler = new ScriptedWeChatHandler(
            template: (_, _, _, _) => throw new HttpRequestException("connection refused"));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken));

        Assert.Equal("wechat:template", ex.UpstreamName);
        Assert.Null(ex.UpstreamStatusCode);
        Assert.IsType<HttpRequestException>(ex.InnerException);
    }

    // ── 8. 协议异常（非 JSON / 空对象 / 非对象 / errcode 非整数）→ UpstreamServiceException（status=null） ──

    [Theory]
    [InlineData("")]
    [InlineData("not-json")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"errcode\":\"abc\"}")]
    [InlineData("{\"errcode\":1.5}")]
    public async Task SendTemplateMessage_MalformedJson_OrMissingErrcode_ThrowsUpstream(string responseJson)
    {
        var handler = new ScriptedWeChatHandler(
            template: (_, _, _, _) => JsonOk(responseJson));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken));

        Assert.Equal("wechat:template", ex.UpstreamName);
        Assert.Null(ex.UpstreamStatusCode);
        Assert.Equal(1, handler.TemplateRequestCount);
    }

    // ── 9. 已配置凭证但 token 端点失败 → UpstreamServiceException（502；模板请求 0 次） ──

    [Fact]
    public async Task SendTemplateMessage_TokenFetchFails_ThrowsUpstream()
    {
        var handler = new ScriptedWeChatHandler(
            token: (_, _, _) => JsonOk("{\"errcode\":40013,\"errmsg\":\"invalid appid\"}"));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken));

        Assert.Equal("wechat:template", ex.UpstreamName);
        Assert.Null(ex.UpstreamStatusCode);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("40013", ex.InnerException!.Message);
        Assert.Equal(0, handler.TemplateRequestCount);
    }

    // ── 10. 参数预检（无 HTTP 调用） ──

    [Theory]
    [InlineData("blank-appid")]
    [InlineData("null-message")]
    [InlineData("blank-touser")]
    [InlineData("blank-template")]
    [InlineData("null-data")]
    [InlineData("blank-key")]
    [InlineData("null-value")]
    public async Task SendTemplateMessage_Validation_ThrowsArgument(string kind)
    {
        var handler = new ScriptedWeChatHandler();
        var client = CreateClient(handler);

        Task Invoke() => kind switch
        {
            "blank-appid" => client.SendTemplateMessageAsync("  ", SampleMessage(), TestContext.Current.CancellationToken),
            "null-message" => client.SendTemplateMessageAsync(AppId, null!, TestContext.Current.CancellationToken),
            "blank-touser" => client.SendTemplateMessageAsync(AppId, SampleMessage() with { ToUserOpenId = "  " }, TestContext.Current.CancellationToken),
            "blank-template" => client.SendTemplateMessageAsync(AppId, SampleMessage() with { TemplateId = "  " }, TestContext.Current.CancellationToken),
            "null-data" => client.SendTemplateMessageAsync(AppId, new WeChatTemplateMessage("oa", "tpl", null!), TestContext.Current.CancellationToken),
            "blank-key" => client.SendTemplateMessageAsync(AppId, new WeChatTemplateMessage("oa", "tpl", new Dictionary<string, string> { ["  "] = "v" }), TestContext.Current.CancellationToken),
            "null-value" => client.SendTemplateMessageAsync(AppId, new WeChatTemplateMessage("oa", "tpl", new Dictionary<string, string> { ["code"] = null! }), TestContext.Current.CancellationToken),
            _ => throw new NotSupportedException(kind),
        };

        await Assert.ThrowsAnyAsync<ArgumentException>(Invoke);
        Assert.Equal(0, handler.TokenRequestCount);
        Assert.Equal(0, handler.TemplateRequestCount);
    }

    // ── 11. 调用方取消 → OperationCanceledException 原样传播 ──

    [Fact]
    public async Task SendTemplateMessage_CallerCancellation_Propagates()
    {
        var handler = new ScriptedWeChatHandler(
            template: async (_, _, _, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return ScriptedWeChatHandler.Json("{\"errcode\":0}");
            });
        var client = CreateClient(handler);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), cts.Token));

        Assert.IsNotType<UpstreamServiceException>(ex);
    }

    // ── 12. 本地凭证未配置 → ServiceNotConfiguredException（503；无 HTTP 调用） ──

    [Fact]
    public async Task SendTemplateMessage_CredentialMissing_ThrowsServiceNotConfigured()
    {
        var handler = new ScriptedWeChatHandler();
        var client = CreateClient(handler, configureApp: false);

        var ex = await Assert.ThrowsAsync<ServiceNotConfiguredException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken));

        Assert.Equal("wechat:template", ex.ServiceName);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("微信凭证未配置", ex.InnerException!.Message);
        Assert.Equal(0, handler.TokenRequestCount);
        Assert.Equal(0, handler.TemplateRequestCount);
    }

    // ── 14. 重试期 token 获取失败 → 502（非 503）且无第三次模板请求 ──

    [Fact]
    public async Task SendTemplateMessage_RetryTokenFetchFails_ThrowsUpstream_NoThirdCall()
    {
        var handler = new ScriptedWeChatHandler(
            token: (n, _, _) => n == 0
                ? JsonOk("{\"access_token\":\"tok-1\",\"expires_in\":7200}")
                : JsonOk("{\"errcode\":40013,\"errmsg\":\"invalid appid\"}"),
            template: (_, _, _, _) => JsonOk("{\"errcode\":40001,\"errmsg\":\"invalid credential\"}"));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken));

        Assert.Equal("wechat:template", ex.UpstreamName);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("40013", ex.InnerException!.Message);
        Assert.Equal(1, handler.TemplateRequestCount);   // 不再发第二次模板请求
        Assert.Equal(2, handler.TokenRequestCount);
    }

    // ── 15. 同一客户端连续发送 → token L1 缓存复用 ──

    [Fact]
    public async Task SendTemplateMessage_TokenCacheReused_AcrossCalls()
    {
        var handler = new ScriptedWeChatHandler();
        var client = CreateClient(handler);

        await client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken);
        await client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken);

        Assert.Equal(1, handler.TokenRequestCount);
        Assert.Equal(2, handler.TemplateRequestCount);
    }

    // ── 16. HTTP 非 2xx → UpstreamServiceException（UpstreamStatusCode=HTTP 状态码；消息不含响应体/token，片段脱敏只进日志） ──

    [Fact]
    public async Task SendTemplateMessage_HttpNon2xx_ThrowsUpstreamWithHttpStatus_AndSanitizesBody()
    {
        const string body = "<html>502 for https://api.weixin.qq.com/cgi-bin/message/template/send?access_token=tok-1&secret=" + AppSecret + "</html>";
        var handler = new ScriptedWeChatHandler(
            template: (_, _, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/html"),
            }));
        var logger = new CapturingLogger();
        var client = CreateClient(handler, logger: logger);

        var ex = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken));

        Assert.Equal("wechat:template", ex.UpstreamName);
        Assert.Equal(502, ex.UpstreamStatusCode);
        Assert.Contains("502", ex.Message);
        // 异常消息不含响应体/请求 URL/token/AppSecret（仅 HTTP 状态码）
        Assert.DoesNotContain("<html>", ex.Message);
        Assert.DoesNotContain("tok-1", ex.Message);
        Assert.DoesNotContain("api.weixin.qq.com", ex.Message);
        Assert.DoesNotContain(AppSecret, ex.Message);

        // 脱敏片段仅进日志：access_token/secret 值被遮蔽，原始 token/AppSecret 不落日志
        var log = Assert.Single(logger.Messages, m => m.Contains("HTTP 502"));
        Assert.Contains("access_token=***", log);
        Assert.Contains("secret=***", log);
        Assert.DoesNotContain("tok-1", log);
        Assert.DoesNotContain(AppSecret, log);
    }

    // ── 16b. 日志脱敏覆盖：引号/JSON/URL 编码形态 + 模板 value 回显 ──

    [Theory]
    [InlineData("{\"errcode\":500,\"url\":\"https://api.weixin.qq.com/x?access_token=tok-1\"}")]
    [InlineData("<html>access_token=\"tok-1\"&amp;secret=\"template-secret\"</html>")]
    [InlineData("<html>access_token%3Dtok-1</html>")]
    [InlineData("{\"data\":{\"code\":{\"value\":\"123456\"}}}")]
    public async Task SendTemplateMessage_HttpNon2xx_LogSanitizesQuotedJsonAndEncodedForms(string body)
    {
        var handler = new ScriptedWeChatHandler(
            template: (_, _, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/html"),
            }));
        var logger = new CapturingLogger();
        var client = CreateClient(handler, logger: logger);

        await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken));

        var log = Assert.Single(logger.Messages, m => m.Contains("HTTP 502"));
        Assert.DoesNotContain("tok-1", log);
        Assert.DoesNotContain(AppSecret, log);
        Assert.DoesNotContain("123456", log);
        Assert.Contains("***", log);
    }

    // ── 17. HttpClient 超时（非调用方取消）→ UpstreamServiceException（502） ──

    [Fact]
    public async Task SendTemplateMessage_HttpTimeout_ThrowsUpstream()
    {
        var handler = new ScriptedWeChatHandler(
            template: async (_, _, _, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return ScriptedWeChatHandler.Json("{\"errcode\":0}");
            });
        var client = CreateClient(handler, timeout: TimeSpan.FromMilliseconds(50));

        var ex = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken));

        Assert.Equal("wechat:template", ex.UpstreamName);
        Assert.Null(ex.UpstreamStatusCode);
        Assert.IsType<TaskCanceledException>(ex.InnerException);
    }

    // ── 18. token 失败路径复查 ResolveAsync 自身抛异常 → 502 兜底（非 503） ──

    [Fact]
    public async Task SendTemplateMessage_ResolverThrowsDuringRecheck_ThrowsUpstream()
    {
        var handler = new ScriptedWeChatHandler(
            token: (_, _, _) => JsonOk("{\"errcode\":40013,\"errmsg\":\"invalid appid\"}"));
        var client = CreateClient(handler, resolver: new ThrowingCredentialResolver());

        var ex = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.SendTemplateMessageAsync(AppId, SampleMessage(), TestContext.Current.CancellationToken));

        Assert.Equal("wechat:template", ex.UpstreamName);
        Assert.Null(ex.UpstreamStatusCode);
        Assert.Contains("复查异常", ex.Message);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Equal(0, handler.TemplateRequestCount);
    }

    // ── 19. 空 Data（合法）→ 成功发送 data={} ──

    [Fact]
    public async Task SendTemplateMessage_EmptyData_Succeeds()
    {
        var handler = new ScriptedWeChatHandler();
        var client = CreateClient(handler);

        await client.SendTemplateMessageAsync(
            AppId, new WeChatTemplateMessage("oa_openid_1", "tpl_mfa_code", new Dictionary<string, string>()),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, handler.TemplateRequestCount);
        using var doc = JsonDocument.Parse(handler.TemplateBodies[0]);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.GetProperty("data").ValueKind);
        Assert.Empty(doc.RootElement.GetProperty("data").EnumerateObject());
    }

    // ── 20. ToString 遮蔽 Data 值（模板字段可能含口令/验证码） ──

    [Fact]
    public void WeChatTemplateMessage_ToString_MasksDataValues()
    {
        var message = new WeChatTemplateMessage(
            "oa_openid_1",
            "tpl_mfa_code",
            new Dictionary<string, string> { ["code"] = "123456" },
            "https://example.test/mfa");

        var text = message.ToString();

        Assert.DoesNotContain("123456", text);
        Assert.Contains("code", text);
        Assert.Contains("tpl_mfa_code", text);
        Assert.Contains("https://example.test/mfa", text);
    }
}
