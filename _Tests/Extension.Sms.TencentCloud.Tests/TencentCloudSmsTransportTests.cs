using System.Net;
using System.Net.Http;
using TKWF.Sms.TencentCloud.Tests;

namespace TKWF.Sms.TencentCloud.Tests;

public sealed class TencentCloudSmsTransportTests
{
    private static readonly DateTimeOffset FixedNow = DateTimeOffset.FromUnixTimeSeconds(1551113065);

    private static TencentCloudSmsOptions ValidOptions() => new()
    {
        SecretId = "AKIDTESTONLY0000000000000000000000",
        SecretKey = "test-secret-key-for-vector-only",
        SdkAppId = "1400000000",
        SignName = "TestSign",
        Region = "ap-guangzhou",
        TemplateId = "1234567",
        ParameterOrder = [SmsDispatchKeys.Code, SmsDispatchKeys.Minutes],
        TimeoutSeconds = 5
    };

    private static SmsDispatchRequest Request(string scene = "login") => new(
        PhoneNumber: "13800138000",
        TemplateKey: scene,
        Parameters: new Dictionary<string, string>
        {
            [SmsDispatchKeys.Code] = "123456",
            [SmsDispatchKeys.Minutes] = "5"
        },
        FallbackText: "您的验证码是 123456");

    private static HttpResponseMessage SuccessResponse() => StubHttpHandler.Json(
        "{\"Response\":{\"SendStatusSet\":[{\"SerialNo\":\"sn-1\",\"PhoneNumber\":\"+8613800138000\",\"Fee\":1,\"Code\":\"Ok\",\"Message\":\"send success\"}],\"RequestId\":\"req-1\"}}");

    [Fact]
    public async Task SendAsync_Success_BuildsSignedRequestAndReturnsReceipt()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(SuccessResponse()));
        var transport = new TencentCloudSmsTransport(new HttpClient(handler), ValidOptions(), new FixedTimeProvider(FixedNow));

        var receipt = await transport.SendAsync(Request());

        Assert.Equal(SmsProviderKind.TencentCloud, transport.Provider);
        Assert.Equal("tencentcloud", receipt.Provider);
        Assert.Equal("sn-1", receipt.MessageId);
        Assert.Equal("req-1", receipt.RequestId);

        var request = Assert.IsType<HttpRequestMessage>(handler.LastRequest);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("sms.tencentcloudapi.com", request.Headers.Host);
        Assert.Equal("SendSms", Assert.Single(request.Headers.GetValues("X-TC-Action")));
        Assert.Equal("2021-01-11", Assert.Single(request.Headers.GetValues("X-TC-Version")));
        Assert.Equal("ap-guangzhou", Assert.Single(request.Headers.GetValues("X-TC-Region")));
        Assert.Equal("1551113065", Assert.Single(request.Headers.GetValues("X-TC-Timestamp")));

        var authorization = Assert.Single(request.Headers.GetValues("Authorization"));
        Assert.StartsWith(
            "TC3-HMAC-SHA256 Credential=AKIDTESTONLY0000000000000000000000/2019-02-25/sms/tc3_request, SignedHeaders=content-type;host;x-tc-action, Signature=",
            authorization);

        var body = Assert.IsType<string>(handler.LastBody);
        Assert.Contains("\"PhoneNumberSet\":[\"+8613800138000\"]", body);
        Assert.Contains("\"SmsSdkAppId\":\"1400000000\"", body);
        Assert.Contains("\"SignName\":\"TestSign\"", body);
        Assert.Contains("\"TemplateId\":\"1234567\"", body);
        Assert.Contains("\"TemplateParamSet\":[\"123456\",\"5\"]", body);
    }

    [Fact]
    public async Task SendAsync_PerNumberFailure_ThrowsDeliveryExceptionWithProviderCode()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(StubHttpHandler.Json(
            "{\"Response\":{\"SendStatusSet\":[{\"SerialNo\":\"\",\"Fee\":0,\"Code\":\"FailedOperation.TemplateIncorrectOrUnapproved\",\"Message\":\"template not approved\"}],\"RequestId\":\"req-2\"}}")));
        var transport = new TencentCloudSmsTransport(new HttpClient(handler), ValidOptions(), new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsDeliveryException>(() => transport.SendAsync(Request()));

        Assert.Equal("FailedOperation.TemplateIncorrectOrUnapproved", ex.ErrorCode);
        Assert.Equal("req-2", ex.ProviderRequestId);
        Assert.Equal("tencentcloud", ex.Provider);
    }

    [Fact]
    public async Task SendAsync_ApiError_ThrowsDeliveryException()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(StubHttpHandler.Json(
            "{\"Response\":{\"Error\":{\"Code\":\"AuthFailure.SignatureFailure\",\"Message\":\"bad signature\"},\"RequestId\":\"req-3\"}}")));
        var transport = new TencentCloudSmsTransport(new HttpClient(handler), ValidOptions(), new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsDeliveryException>(() => transport.SendAsync(Request()));

        Assert.Equal("AuthFailure.SignatureFailure", ex.ErrorCode);
        Assert.Equal("req-3", ex.ProviderRequestId);
    }

    [Fact]
    public async Task SendAsync_HttpError_ThrowsDeliveryExceptionWithStatus()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(StubHttpHandler.Json("gateway down", HttpStatusCode.BadGateway)));
        var transport = new TencentCloudSmsTransport(new HttpClient(handler), ValidOptions(), new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsDeliveryException>(() => transport.SendAsync(Request()));

        Assert.Equal("http_502", ex.ErrorCode);
        Assert.Equal(502, ex.HttpStatusCode);
        Assert.DoesNotContain("gateway down", ex.Message);
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("{\"Response\":{\"SendStatusSet\":[],\"RequestId\":\"r\"}}")]
    [InlineData("{\"Other\":{}}")]
    public async Task SendAsync_MalformedResponse_ThrowsInvalidResponse(string body)
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(StubHttpHandler.Json(body)));
        var transport = new TencentCloudSmsTransport(new HttpClient(handler), ValidOptions(), new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsDeliveryException>(() => transport.SendAsync(Request()));
        Assert.Equal("invalid_response", ex.ErrorCode);
    }

    [Fact]
    public async Task SendAsync_MissingCredentials_ThrowsConfigurationException()
    {
        var options = ValidOptions();
        options.SecretId = "";
        var transport = new TencentCloudSmsTransport(
            new HttpClient(new StubHttpHandler((_, _) => Task.FromResult(SuccessResponse()))), options, new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsConfigurationException>(() => transport.SendAsync(Request()));
        Assert.Contains("SecretId", ex.Message);
    }

    [Fact]
    public async Task SendAsync_MissingTemplate_ThrowsConfigurationException()
    {
        var options = ValidOptions();
        options.TemplateId = null;
        var transport = new TencentCloudSmsTransport(
            new HttpClient(new StubHttpHandler((_, _) => Task.FromResult(SuccessResponse()))), options, new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsConfigurationException>(() => transport.SendAsync(Request()));
        Assert.Contains("TemplateId", ex.Message);
    }

    [Fact]
    public async Task SendAsync_SceneTemplateOverride_UsesSceneTemplateAndOrder()
    {
        var options = ValidOptions();
        options.Templates["reset"] = new TencentCloudSmsTemplate
        {
            TemplateId = "7654321",
            ParameterOrder = [SmsDispatchKeys.Code]
        };
        var handler = new StubHttpHandler((_, _) => Task.FromResult(SuccessResponse()));
        var transport = new TencentCloudSmsTransport(new HttpClient(handler), options, new FixedTimeProvider(FixedNow));

        await transport.SendAsync(Request("reset"));

        var body = Assert.IsType<string>(handler.LastBody);
        Assert.Contains("\"TemplateId\":\"7654321\"", body);
        Assert.Contains("\"TemplateParamSet\":[\"123456\"]", body);
    }

    [Fact]
    public async Task SendAsync_MissingParameter_ThrowsConfigurationException()
    {
        var handler = new StubHttpHandler((_, _) => Task.FromResult(SuccessResponse()));
        var transport = new TencentCloudSmsTransport(new HttpClient(handler), ValidOptions(), new FixedTimeProvider(FixedNow));

        var request = new SmsDispatchRequest("13800138000", "login",
            new Dictionary<string, string> { [SmsDispatchKeys.Code] = "123456" });

        var ex = await Assert.ThrowsAsync<SmsConfigurationException>(() => transport.SendAsync(request));
        Assert.Contains(SmsDispatchKeys.Minutes, ex.Message);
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
        var transport = new TencentCloudSmsTransport(new HttpClient(handler), options, new FixedTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<SmsDeliveryException>(() => transport.SendAsync(Request()));
        Assert.Equal("timeout", ex.ErrorCode);
    }
}
