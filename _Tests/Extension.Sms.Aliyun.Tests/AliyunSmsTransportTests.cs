using System.Net;
using System.Net.Http;
using TKWF.Sms.Aliyun.Tests;

namespace TKWF.Sms.Aliyun.Tests;

public sealed class AliyunSmsTransportTests
{
    private static readonly DateTimeOffset FixedNow = DateTimeOffset.Parse("2023-10-26T10:22:32Z");

    private static AliyunSmsOptions ValidOptions() => new()
    {
        AccessKeyId = "LTAI-TEST",
        AccessKeySecret = "test-secret",
        SignName = "测试",
        RegionId = "cn-hangzhou",
        TemplateCode = "SMS_123",
        TimeoutSeconds = 5
    };

    private static SmsDispatchRequest Request(string scene = "login") => new(
        PhoneNumber: "13800138000",
        TemplateKey: scene,
        Parameters: new Dictionary<string, string>
        {
            [SmsDispatchKeys.Code] = "123456"
        },
        FallbackText: "您的验证码是 123456");

    private static HttpResponseMessage SuccessResponse() => StubHttpHandler.Json(
        "{\"Code\":\"OK\",\"Message\":\"OK\",\"BizId\":\"biz-1\",\"RequestId\":\"req-1\"}");

    [Fact]
    public async Task SendAsync_Success_BuildsSignedQueryAndReturnsReceipt()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(SuccessResponse()));
        var transport = new AliyunSmsTransport(new HttpClient(handler), ValidOptions(), new FixedTimeProvider(FixedNow));

        var receipt = await transport.SendAsync(Request());

        Assert.Equal(SmsProviderKind.Aliyun, transport.Provider);
        Assert.Equal("aliyun", receipt.Provider);
        Assert.Equal("biz-1", receipt.MessageId);
        Assert.Equal("req-1", receipt.RequestId);

        var request = Assert.IsType<HttpRequestMessage>(handler.LastRequest);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("dysmsapi.aliyuncs.com", request.Headers.Host);
        Assert.Equal("SendSms", Assert.Single(request.Headers.GetValues("x-acs-action")));
        Assert.Equal("2017-05-25", Assert.Single(request.Headers.GetValues("x-acs-version")));
        Assert.Equal("2023-10-26T10:22:32Z", Assert.Single(request.Headers.GetValues("x-acs-date")));

        var authorization = Assert.Single(request.Headers.GetValues("Authorization"));
        Assert.StartsWith(
            "ACS3-HMAC-SHA256 Credential=LTAI-TEST,SignedHeaders=host;x-acs-action;x-acs-content-sha256;x-acs-date;x-acs-signature-nonce;x-acs-version,Signature=",
            authorization);

        var query = request.RequestUri!.Query;
        Assert.Contains("Action=SendSms", query);
        Assert.Contains("PhoneNumbers=%2B8613800138000", query);
        Assert.Contains("RegionId=cn-hangzhou", query);
        Assert.Contains("SignName=%E6%B5%8B%E8%AF%95", query);
        Assert.Contains("TemplateCode=SMS_123", query);
        Assert.Contains("TemplateParam=%7B%22code%22%3A%22123456%22%7D", query);
        Assert.Contains("Version=2017-05-25", query);
    }

    [Fact]
    public async Task SendAsync_TemplateOverrideWithParameterNames_MapsCanonicalKeys()
    {
        var options = ValidOptions();
        options.Templates["reset"] = new AliyunSmsTemplate
        {
            TemplateCode = "SMS_999",
            ParameterNames = new Dictionary<string, string> { [SmsDispatchKeys.Code] = "code1" }
        };
        var handler = new StubHttpHandler((_, _) => Task.FromResult(SuccessResponse()));
        var transport = new AliyunSmsTransport(new HttpClient(handler), options, new FixedTimeProvider(FixedNow));

        await transport.SendAsync(Request("reset"));

        var query = Assert.IsType<HttpRequestMessage>(handler.LastRequest).RequestUri!.Query;
        Assert.Contains("TemplateCode=SMS_999", query);
        Assert.Contains("TemplateParam=%7B%22code1%22%3A%22123456%22%7D", query);
    }

    [Fact]
    public async Task SendAsync_DefaultTemplate_SendsOnlyCode_WhenMinutesProvided()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(SuccessResponse()));
        var transport = new AliyunSmsTransport(new HttpClient(handler), ValidOptions(), new FixedTimeProvider(FixedNow));

        var request = new SmsDispatchRequest("13800138000", "login", new Dictionary<string, string>
        {
            [SmsDispatchKeys.Code] = "123456",
            [SmsDispatchKeys.Minutes] = "5"
        });

        await transport.SendAsync(request);

        var query = Assert.IsType<HttpRequestMessage>(handler.LastRequest).RequestUri!.Query;
        Assert.Contains("TemplateParam=%7B%22code%22%3A%22123456%22%7D", query);
        Assert.DoesNotContain("minutes", query);
    }

    [Fact]
    public async Task SendAsync_ExplicitParameterNames_SendsOnlyMappedVariables()
    {
        var options = ValidOptions();
        options.ParameterNames = new Dictionary<string, string>
        {
            [SmsDispatchKeys.Code] = "code",
            [SmsDispatchKeys.Minutes] = "minutes"
        };
        var handler = new StubHttpHandler((_, _) => Task.FromResult(SuccessResponse()));
        var transport = new AliyunSmsTransport(new HttpClient(handler), options, new FixedTimeProvider(FixedNow));

        var request = new SmsDispatchRequest("13800138000", "login", new Dictionary<string, string>
        {
            [SmsDispatchKeys.Code] = "123456",
            [SmsDispatchKeys.Minutes] = "5"
        });

        await transport.SendAsync(request);

        var query = Assert.IsType<HttpRequestMessage>(handler.LastRequest).RequestUri!.Query;
        Assert.Contains("TemplateParam=%7B%22code%22%3A%22123456%22%2C%22minutes%22%3A%225%22%7D", query);
    }

    [Fact]
    public async Task SendAsync_MappedVariableMissing_ThrowsConfigurationException()
    {
        var options = ValidOptions();
        options.ParameterNames = new Dictionary<string, string>
        {
            [SmsDispatchKeys.Code] = "code",
            [SmsDispatchKeys.Minutes] = "minutes"
        };
        var transport = new AliyunSmsTransport(
            new HttpClient(new StubHttpHandler((_, _) => Task.FromResult(SuccessResponse()))), options, new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsConfigurationException>(() => transport.SendAsync(Request()));
        Assert.Contains(SmsDispatchKeys.Minutes, ex.Message);
    }

    [Fact]
    public async Task SendAsync_BlankMappedName_ThrowsConfigurationException()
    {
        var options = ValidOptions();
        options.ParameterNames = new Dictionary<string, string>
        {
            [SmsDispatchKeys.Code] = "code",
            [SmsDispatchKeys.Minutes] = " "
        };
        var transport = new AliyunSmsTransport(
            new HttpClient(new StubHttpHandler((_, _) => Task.FromResult(SuccessResponse()))), options, new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsConfigurationException>(() => transport.SendAsync(Request()));
        Assert.Contains(SmsDispatchKeys.Minutes, ex.Message);
    }

    [Fact]
    public async Task SendAsync_InvalidJsonResponse_ThrowsDeliveryException()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(StubHttpHandler.Json("<html>bad gateway</html>", HttpStatusCode.BadGateway)));
        var transport = new AliyunSmsTransport(new HttpClient(handler), ValidOptions(), new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsDeliveryException>(() => transport.SendAsync(Request()));
        Assert.Equal("http_502", ex.ErrorCode);
        Assert.DoesNotContain("bad gateway", ex.Message);
    }

    [Fact]
    public async Task SendAsync_BusinessError_ThrowsDeliveryException()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(StubHttpHandler.Json(
            "{\"Code\":\"isv.SMS_TEMPLATE_ILLEGAL\",\"Message\":\"template illegal\",\"RequestId\":\"req-2\"}")));
        var transport = new AliyunSmsTransport(new HttpClient(handler), ValidOptions(), new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsDeliveryException>(() => transport.SendAsync(Request()));

        Assert.Equal("isv.SMS_TEMPLATE_ILLEGAL", ex.ErrorCode);
        Assert.Equal("req-2", ex.ProviderRequestId);
        Assert.Equal("aliyun", ex.Provider);
    }

    [Fact]
    public async Task SendAsync_HttpErrorWithJson_PreservesProviderCodeAndStatus()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(StubHttpHandler.Json(
            "{\"Code\":\"SignatureDoesNotMatch\",\"Message\":\"bad signature\",\"RequestId\":\"req-3\"}", HttpStatusCode.BadRequest)));
        var transport = new AliyunSmsTransport(new HttpClient(handler), ValidOptions(), new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsDeliveryException>(() => transport.SendAsync(Request()));

        Assert.Equal("SignatureDoesNotMatch", ex.ErrorCode);
        Assert.Equal(400, ex.HttpStatusCode);
    }

    [Fact]
    public async Task SendAsync_MissingCredentials_ThrowsConfigurationException()
    {
        var options = ValidOptions();
        options.AccessKeySecret = "";
        var transport = new AliyunSmsTransport(
            new HttpClient(new StubHttpHandler((_, _) => Task.FromResult(SuccessResponse()))), options, new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsConfigurationException>(() => transport.SendAsync(Request()));
        Assert.Contains("AccessKeySecret", ex.Message);
    }

    [Fact]
    public async Task SendAsync_MissingTemplate_ThrowsConfigurationException()
    {
        var options = ValidOptions();
        options.TemplateCode = null;
        var transport = new AliyunSmsTransport(
            new HttpClient(new StubHttpHandler((_, _) => Task.FromResult(SuccessResponse()))), options, new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsConfigurationException>(() => transport.SendAsync(Request()));
        Assert.Contains("TemplateCode", ex.Message);
    }

    [Fact]
    public async Task SendAsync_Timeout_ThrowsDeliveryException()
    {
        var handler = new StubHttpHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return SuccessResponse();
        });
        var options = ValidOptions();
        options.TimeoutSeconds = 1;
        var transport = new AliyunSmsTransport(new HttpClient(handler), options, new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsDeliveryException>(() => transport.SendAsync(Request()));
        Assert.Equal("timeout", ex.ErrorCode);
    }
}
