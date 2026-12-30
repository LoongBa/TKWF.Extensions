using System.Net;
using System.Text;
using System.Text.Json;

namespace TKWF.Ext.AuthCenter.Client.Tests;

/// <summary>
/// AuthCenterTicketClient 契约测试（TestHandler 驱动，零真实网络）：
/// 成功路径（POST/URI 组合/ticket JSON 形状/11 字段 + extensions 反序列化）、错误契约
/// （RFC 9457 errorCode → 类型化异常 / Retry-After 整数秒与 HTTP-date / 未知或缺失码 HTTP_{status} 兜底 /
/// 非 JSON 错误体 RawBody 截断 / 畸形 2xx → MALFORMED_RESPONSE）、网络与超时归并、调用方取消透传、配置 fail-fast。
/// </summary>
public sealed class AuthCenterTicketClientTests
{
    private const string BaseUrl = "https://auth.example.com";

    private static AuthCenterClientOptions CreateOptions(
        string baseAddress = BaseUrl,
        string? path = null,
        TimeSpan? timeout = null)
        => new()
        {
            BaseAddress = new Uri(baseAddress),
            TicketRedeemPath = path ?? AuthCenterClientOptions.DefaultTicketRedeemPath,
            Timeout = timeout ?? TimeSpan.FromSeconds(15),
        };

    private static AuthCenterTicketClient CreateClient(AuthCenterClientTestHandler handler, AuthCenterClientOptions options)
        => new(new HttpClient(handler), Options.Create(options));

    // ═══════════════════════════ 成功路径 ═══════════════════════════

    [Fact]
    public async Task RedeemTicketAsync_Success_PostsTicketJsonToDefaultPath_AndReturnsAllPayloadFields()
    {
        string? capturedContentType = null;
        var handler = new AuthCenterClientTestHandler((req, _) =>
        {
            capturedContentType = req.Content?.Headers.ContentType?.MediaType;
            return Task.FromResult(AuthCenterClientTestHandler.Json(TestPayloads.PayloadJson));
        });
        var client = CreateClient(handler, CreateOptions());

        var payload = await client.RedeemTicketAsync("ticket-abc-123", TestContext.Current.CancellationToken);

        // 方法与 URI（BaseAddress 无路径前缀 + 默认 TicketRedeemPath）
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal(new Uri("https://auth.example.com/api/auth/login/ticket/redeem"), handler.LastRequest.RequestUri);
        Assert.Equal("application/json", capturedContentType);

        // 请求体 JSON 形状：单键 {"ticket":"..."}
        var body = Assert.IsType<string>(handler.LastRequestBodyText);
        using (var doc = JsonDocument.Parse(body))
        {
            var root = doc.RootElement;
            Assert.Equal("ticket-abc-123", root.GetProperty("ticket").GetString());
            Assert.Single(root.EnumerateObject());
        }

        // 11 字段 + 第 12 键 extensions
        Assert.Equal("wechat", payload.Provider);
        Assert.Equal("mp_service", payload.ChannelType);
        Assert.Equal("gh_1234567890", payload.ChannelId);
        Assert.Equal("main-channel", payload.ChannelAlias);
        Assert.Equal("openid-001", payload.ExternalUserId);
        Assert.Equal("union-001", payload.UnionId);
        Assert.Equal("u-1001", payload.PlatformUid);
        Assert.Equal("base", payload.Assurance);
        Assert.Equal(1767139200L, payload.Iat);
        Assert.Equal(1767139500L, payload.Exp);
        Assert.Equal("jti-abcdef0123456789", payload.Jti);
        Assert.Equal("wechat_oauth", payload.Extensions["protocol_type"]);
        Assert.Equal("1", payload.Extensions["is_test"]);
        Assert.Equal(2, payload.Extensions.Count);
    }

    [Fact]
    public async Task RedeemTicketAsync_NullablePayloadFieldsAbsent_DeserializesAsNull()
    {
        const string json = """
            {
              "provider": "wechat",
              "channelType": "mini_program",
              "channelId": "gh_1",
              "channelAlias": null,
              "externalUserId": "openid-2",
              "unionId": null,
              "platformUid": null,
              "assurance": "event",
              "iat": 1,
              "exp": 2,
              "jti": "jti-2"
            }
            """;
        var handler = new AuthCenterClientTestHandler(_ => AuthCenterClientTestHandler.Json(json));
        var client = CreateClient(handler, CreateOptions());

        var payload = await client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken);

        Assert.Null(payload.ChannelAlias);
        Assert.Null(payload.UnionId);
        Assert.Null(payload.PlatformUid);
        Assert.Empty(payload.Extensions);
    }

    [Theory]
    [InlineData("https://auth.example.com/authcenter")]
    [InlineData("https://auth.example.com/authcenter/")]
    public async Task RedeemTicketAsync_BaseAddressWithPathPrefix_PreservesPrefix(string baseAddress)
    {
        var handler = new AuthCenterClientTestHandler(_ => AuthCenterClientTestHandler.Json(TestPayloads.PayloadJson));
        var client = CreateClient(handler, CreateOptions(baseAddress));

        await client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken);

        Assert.Equal(
            new Uri("https://auth.example.com/authcenter/api/auth/login/ticket/redeem"),
            handler.LastRequest!.RequestUri);
    }

    [Fact]
    public async Task RedeemTicketAsync_CustomTicketRedeemPath_UsedInRequestUri()
    {
        var handler = new AuthCenterClientTestHandler(_ => AuthCenterClientTestHandler.Json(TestPayloads.PayloadJson));
        var client = CreateClient(handler, CreateOptions(path: "/custom/auth/ticket/redeem"));

        await client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken);

        Assert.Equal(new Uri("https://auth.example.com/custom/auth/ticket/redeem"), handler.LastRequest!.RequestUri);
    }

    // ═══════════════════════════ 入参校验 ═══════════════════════════

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public async Task RedeemTicketAsync_BlankTicket_ThrowsArgumentExceptionWithoutSendingRequest(string ticket)
    {
        var handler = new AuthCenterClientTestHandler(_ => AuthCenterClientTestHandler.Json(TestPayloads.PayloadJson));
        var client = CreateClient(handler, CreateOptions());

        await Assert.ThrowsAsync<ArgumentException>(
            () => client.RedeemTicketAsync(ticket, TestContext.Current.CancellationToken));

        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task RedeemTicketAsync_NullTicket_ThrowsArgumentException()
    {
        var handler = new AuthCenterClientTestHandler(_ => AuthCenterClientTestHandler.Json(TestPayloads.PayloadJson));
        var client = CreateClient(handler, CreateOptions());

        await Assert.ThrowsAsync<ArgumentException>(
            () => client.RedeemTicketAsync(null!, TestContext.Current.CancellationToken));

        Assert.Equal(0, handler.RequestCount);
    }

    // ═══════════════════════════ 错误契约（ProblemDetails） ═══════════════════════════

    [Fact]
    public async Task RedeemTicketAsync_400ProblemDetails_ThrowsTypedExceptionWithErrorCode()
    {
        const string body = """
            {
              "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
              "title": "票据无效",
              "status": 400,
              "detail": "ticket is invalid or expired",
              "instance": "/api/auth/login/ticket/redeem",
              "errorCode": "TICKET_INVALID"
            }
            """;
        var handler = new AuthCenterClientTestHandler(_ => AuthCenterClientTestHandler.Json(body, HttpStatusCode.BadRequest));
        var client = CreateClient(handler, CreateOptions());

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-bad", TestContext.Current.CancellationToken));

        Assert.Equal(AuthCenterClientErrorCodes.TicketInvalid, ex.ErrorCode);
        Assert.Equal("TICKET_INVALID", ex.ErrorCode);
        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("票据无效", ex.Title);
        Assert.Equal("ticket is invalid or expired", ex.Detail);
        Assert.Null(ex.RetryAfterSeconds);
        Assert.NotNull(ex.RawBody);
        Assert.Contains("TICKET_INVALID", ex.RawBody);
        Assert.Null(ex.InnerException);
        Assert.DoesNotContain("ticket-bad", ex.Message);
    }

    [Fact]
    public async Task RedeemTicketAsync_429WithRetryAfterSeconds_ThrowsRateLimitedWithRetryAfter()
    {
        var handler = new AuthCenterClientTestHandler(_ =>
        {
            var response = AuthCenterClientTestHandler.Json(
                """{"title":"Too Many Requests","status":429,"detail":"rate limited","errorCode":"RATE_LIMITED"}""",
                HttpStatusCode.TooManyRequests);
            response.Headers.TryAddWithoutValidation("Retry-After", "7");
            return response;
        });
        var client = CreateClient(handler, CreateOptions());

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        Assert.Equal(AuthCenterClientErrorCodes.RateLimited, ex.ErrorCode);
        Assert.Equal("RATE_LIMITED", ex.ErrorCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, ex.StatusCode);
        Assert.Equal(7, ex.RetryAfterSeconds);
    }

    [Fact]
    public async Task RedeemTicketAsync_RetryAfterHttpDate_IsConvertedToSeconds()
    {
        var retryAt = DateTimeOffset.UtcNow.AddSeconds(30);
        var handler = new AuthCenterClientTestHandler(_ =>
        {
            var response = AuthCenterClientTestHandler.Json(
                """{"title":"Too Many Requests","status":429,"errorCode":"RATE_LIMITED"}""",
                HttpStatusCode.TooManyRequests);
            response.Headers.TryAddWithoutValidation("Retry-After", retryAt.ToString("R"));
            return response;
        });
        var client = CreateClient(handler, CreateOptions());

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        Assert.Equal(AuthCenterClientErrorCodes.RateLimited, ex.ErrorCode);
        Assert.NotNull(ex.RetryAfterSeconds);
        Assert.InRange(ex.RetryAfterSeconds!.Value, 20, 31);
    }

    [Fact]
    public async Task RedeemTicketAsync_InvalidRetryAfterHeader_IsIgnored()
    {
        var handler = new AuthCenterClientTestHandler(_ =>
        {
            var response = AuthCenterClientTestHandler.Json(
                """{"title":"Too Many Requests","status":429,"errorCode":"RATE_LIMITED"}""",
                HttpStatusCode.TooManyRequests);
            response.Headers.TryAddWithoutValidation("Retry-After", "soon-ish");
            return response;
        });
        var client = CreateClient(handler, CreateOptions());

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        Assert.Equal(AuthCenterClientErrorCodes.RateLimited, ex.ErrorCode);
        Assert.Null(ex.RetryAfterSeconds);
    }

    [Fact]
    public async Task RedeemTicketAsync_PascalCaseProblemDetailsWithPascalCaseErrorCode_Tolerated()
    {
        const string body = """
            {
              "Type": "https://example.org/problems/frozen",
              "Title": "Account Frozen",
              "Status": 400,
              "Detail": "account is frozen",
              "Instance": "/api/auth/login/ticket/redeem",
              "ErrorCode": "ACCOUNT_FROZEN"
            }
            """;
        var handler = new AuthCenterClientTestHandler(_ => AuthCenterClientTestHandler.Json(body, HttpStatusCode.BadRequest));
        var client = CreateClient(handler, CreateOptions());

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        Assert.Equal(AuthCenterClientErrorCodes.AccountFrozen, ex.ErrorCode);
        Assert.Equal("Account Frozen", ex.Title);
        Assert.Equal("account is frozen", ex.Detail);
        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [Fact]
    public async Task RedeemTicketAsync_ErrorWithoutErrorCode_FallsBackToHttpStatusCode()
    {
        const string body = """{"title":"Service Unavailable","status":503,"detail":"upstream down"}""";
        var handler = new AuthCenterClientTestHandler(_ =>
            AuthCenterClientTestHandler.Json(body, HttpStatusCode.ServiceUnavailable));
        var client = CreateClient(handler, CreateOptions());

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        Assert.Equal("HTTP_503", ex.ErrorCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
        Assert.Equal("Service Unavailable", ex.Title);
        Assert.Equal("upstream down", ex.Detail);
        Assert.Null(ex.RetryAfterSeconds);
    }

    [Fact]
    public async Task RedeemTicketAsync_UnknownErrorCode_IsPassedThroughVerbatim()
    {
        const string body = """{"title":"Conflict","status":409,"errorCode":"ACCOUNT_ALREADY_BOUND"}""";
        var handler = new AuthCenterClientTestHandler(_ =>
            AuthCenterClientTestHandler.Json(body, HttpStatusCode.Conflict));
        var client = CreateClient(handler, CreateOptions());

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        Assert.Equal("ACCOUNT_ALREADY_BOUND", ex.ErrorCode);
        Assert.Equal(HttpStatusCode.Conflict, ex.StatusCode);
    }

    [Fact]
    public async Task RedeemTicketAsync_NonJsonErrorBody_FallsBackToHttpStatusAndTruncatesRawBody()
    {
        var html = "<html><body>" + new string('x', 5000) + "</body></html>";
        var handler = new AuthCenterClientTestHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html"),
        });
        var client = CreateClient(handler, CreateOptions());

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        Assert.Equal("HTTP_502", ex.ErrorCode);
        Assert.Equal(HttpStatusCode.BadGateway, ex.StatusCode);
        Assert.Null(ex.Title);
        Assert.Null(ex.Detail);
        Assert.NotNull(ex.RawBody);
        Assert.Equal(2048, ex.RawBody!.Length);
        Assert.EndsWith("…", ex.RawBody);
        Assert.StartsWith("<html><body>", ex.RawBody);
    }

    [Fact]
    public async Task RedeemTicketAsync_EmptyErrorBody_StillProducesTypedException()
    {
        var handler = new AuthCenterClientTestHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent(string.Empty),
        });
        var client = CreateClient(handler, CreateOptions());

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        Assert.Equal("HTTP_500", ex.ErrorCode);
        Assert.Equal(HttpStatusCode.InternalServerError, ex.StatusCode);
        Assert.Null(ex.Title);
        Assert.Null(ex.RawBody);
    }

    // ═══════════════════════════ 畸形 2xx ═══════════════════════════

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"provider":"wechat"}""")]
    [InlineData("""{"provider":"wechat","channelType":"mp_service","channelId":"","externalUserId":"openid","jti":"jti"}""")]
    [InlineData("""{"provider":"wechat","channelId":"gh_1","externalUserId":"openid","assurance":"base","jti":"jti"}""")]
    [InlineData("""{"provider":"wechat","channelType":"mp_service","channelId":"gh_1","externalUserId":"openid","jti":"jti"}""")]
    public async Task RedeemTicketAsync_MalformedSuccessBody_ThrowsMalformedResponse(string body)
    {
        var handler = new AuthCenterClientTestHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        });
        var client = CreateClient(handler, CreateOptions());

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        Assert.Equal(AuthCenterClientErrorCodes.MalformedResponse, ex.ErrorCode);
        Assert.Null(ex.StatusCode);
        Assert.Null(ex.RetryAfterSeconds);
    }

    [Fact]
    public async Task RedeemTicketAsync_TruncatedJson_ThrowsMalformedResponseWithJsonExceptionInner()
    {
        var handler = new AuthCenterClientTestHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"provider\":", Encoding.UTF8, "application/json"),
        });
        var client = CreateClient(handler, CreateOptions());

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        Assert.Equal(AuthCenterClientErrorCodes.MalformedResponse, ex.ErrorCode);
        Assert.IsType<JsonException>(ex.InnerException);
        Assert.NotNull(ex.RawBody);
    }

    // ═══════════════════════════ 网络 / 超时 / 取消 ═══════════════════════════

    [Fact]
    public async Task RedeemTicketAsync_HttpRequestException_ThrowsUnavailableWithInner()
    {
        var handler = new AuthCenterClientTestHandler((_, _) => throw new HttpRequestException("connection refused"));
        var client = CreateClient(handler, CreateOptions());

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        Assert.Equal(AuthCenterClientErrorCodes.Unavailable, ex.ErrorCode);
        Assert.Equal("AUTH_CENTER_UNAVAILABLE", ex.ErrorCode);
        Assert.Null(ex.StatusCode);
        Assert.IsType<HttpRequestException>(ex.InnerException);
        Assert.DoesNotContain("ticket-1", ex.Message);
    }

    [Fact]
    public async Task RedeemTicketAsync_TaskCanceledWithoutCallerCancellation_ThrowsUnavailable()
    {
        var handler = new AuthCenterClientTestHandler(
            (_, _) => throw new TaskCanceledException("simulated http client timeout"));
        var client = CreateClient(handler, CreateOptions());

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        Assert.Equal(AuthCenterClientErrorCodes.Unavailable, ex.ErrorCode);
        Assert.Null(ex.StatusCode);
        Assert.IsAssignableFrom<OperationCanceledException>(ex.InnerException);
    }

    [Fact]
    public async Task RedeemTicketAsync_HttpClientTimeout_ThrowsUnavailable()
    {
        var handler = new AuthCenterClientTestHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var client = CreateClient(handler, CreateOptions(timeout: TimeSpan.FromMilliseconds(100)));

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        Assert.Equal(AuthCenterClientErrorCodes.Unavailable, ex.ErrorCode);
        Assert.Null(ex.StatusCode);
        Assert.IsAssignableFrom<OperationCanceledException>(ex.InnerException);
    }

    [Fact]
    public async Task RedeemTicketAsync_CallerCancelled_PropagatesOperationCanceledException()
    {
        var handler = new AuthCenterClientTestHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var client = CreateClient(handler, CreateOptions());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.RedeemTicketAsync("ticket-1", cts.Token));
    }

    [Fact]
    public async Task RedeemTicketAsync_NoAutomaticRetry_OnTransientError()
    {
        var handler = new AuthCenterClientTestHandler(_ =>
            AuthCenterClientTestHandler.Json("""{"title":"Too Many Requests","status":429,"errorCode":"RATE_LIMITED"}""", HttpStatusCode.TooManyRequests));
        var client = CreateClient(handler, CreateOptions());

        await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-1", TestContext.Current.CancellationToken));

        // 单次消费票据：不自动重试（只发一次请求）
        Assert.Equal(1, handler.RequestCount);
    }

    // ═══════════════════════════ 构造 / 配置 fail-fast ═══════════════════════════

    [Fact]
    public void Constructor_ConfiguresHttpClientFromOptions()
    {
        var http = new HttpClient();
        var client = new AuthCenterTicketClient(http, Options.Create(CreateOptions(timeout: TimeSpan.FromSeconds(5))));

        Assert.NotNull(client);
        Assert.Equal(new Uri(BaseUrl), http.BaseAddress);
        Assert.Equal(TimeSpan.FromSeconds(5), http.Timeout);
    }

    [Fact]
    public void Constructor_NullArguments_ThrowArgumentNullException()
    {
        var options = Options.Create(CreateOptions());

        Assert.Throws<ArgumentNullException>(() => new AuthCenterTicketClient(null!, options));
        Assert.Throws<ArgumentNullException>(() => new AuthCenterTicketClient(new HttpClient(), null!));
    }

    [Fact]
    public void Constructor_MissingBaseAddress_ThrowsInvalidOperationWithClearMessage()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            new AuthCenterTicketClient(new HttpClient(), Options.Create(new AuthCenterClientOptions())));

        Assert.Contains("BaseAddress", ex.Message);
    }

    [Fact]
    public void Constructor_RelativeBaseAddress_ThrowsInvalidOperationWithClearMessage()
    {
        var options = new AuthCenterClientOptions { BaseAddress = new Uri("/relative", UriKind.Relative) };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            new AuthCenterTicketClient(new HttpClient(), Options.Create(options)));

        Assert.Contains("BaseAddress", ex.Message);
    }

    [Fact]
    public void Constructor_NonHttpBaseAddressScheme_ThrowsInvalidOperationWithClearMessage()
    {
        var options = new AuthCenterClientOptions { BaseAddress = new Uri("ftp://auth.example.com") };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            new AuthCenterTicketClient(new HttpClient(), Options.Create(options)));

        Assert.Contains("BaseAddress", ex.Message);
    }

    [Fact]
    public void Constructor_BaseAddressWithQuery_ThrowsInvalidOperationWithClearMessage()
    {
        var options = new AuthCenterClientOptions { BaseAddress = new Uri("https://auth.example.com/?x=1") };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            new AuthCenterTicketClient(new HttpClient(), Options.Create(options)));

        Assert.Contains("BaseAddress", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://evil.example.com/api/auth/login/ticket/redeem")]
    [InlineData("//evil.example.com/api/auth/login/ticket/redeem")]
    public void Constructor_InvalidTicketRedeemPath_ThrowsInvalidOperationWithClearMessage(string path)
    {
        var options = CreateOptions();
        options.TicketRedeemPath = path;

        var ex = Assert.Throws<InvalidOperationException>(() =>
            new AuthCenterTicketClient(new HttpClient(), Options.Create(options)));

        Assert.Contains("TicketRedeemPath", ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_NonPositiveTimeout_ThrowsInvalidOperationWithClearMessage(int seconds)
    {
        var options = CreateOptions(timeout: TimeSpan.FromSeconds(seconds));

        var ex = Assert.Throws<InvalidOperationException>(() =>
            new AuthCenterTicketClient(new HttpClient(), Options.Create(options)));

        Assert.Contains("Timeout", ex.Message);
    }

    // ═══════════════════════════ 异常类型 ═══════════════════════════

    [Fact]
    public void Exception_BlankErrorCode_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new AuthCenterClientException(" ", "message"));
    }

    [Fact]
    public void Exception_BlankMessage_FallsBackToErrorCode()
    {
        var ex = new AuthCenterClientException("TICKET_INVALID", " ");

        Assert.Equal("TICKET_INVALID", ex.Message);
        Assert.Equal("TICKET_INVALID", ex.ErrorCode);
    }
}
