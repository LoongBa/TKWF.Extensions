using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.Exceptions;
using TKWF.Sms;
using TKWF.Sms.Aliyun;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

public sealed class AuthCenterSmsSenderTests
{
    [Fact]
    public async Task SendAsync_NoProviderInProduction_ThrowsSmsMockForbidden()
    {
        var sender = CreateSender(transport: null, isProduction: true);

        await Assert.ThrowsAsync<SmsMockForbiddenException>(() =>
            sender.SendAsync(new SmsMessage("13800138000", "content", Code: "123456", Scene: SmsScenes.Login)));
    }

    [Fact]
    public async Task SendAsync_NoProviderInDevelopment_DoesNotThrow()
    {
        var sender = CreateSender(transport: null, isProduction: false);

        await sender.SendAsync(new SmsMessage("13800138000", "content", Code: "123456", Scene: SmsScenes.Login));
    }

    [Fact]
    public async Task SendAsync_WithTransport_ForwardsTemplateKeyAndParameters()
    {
        var transport = new CapturingTransport();
        var sender = CreateSender(transport, isProduction: true);
        var message = new SmsMessage("138 0013 8000", "content", Code: "123456", Scene: SmsScenes.Reset, ExpiresInMinutes: 5);

        await sender.SendAsync(message);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("+8613800138000", request.PhoneNumber);
        Assert.Equal("reset", request.TemplateKey);
        Assert.Equal("123456", request.Parameters[SmsDispatchKeys.Code]);
        Assert.Equal("5", request.Parameters[SmsDispatchKeys.Minutes]);
        Assert.Equal("content", request.FallbackText);
    }

    [Fact]
    public async Task SendAsync_SceneMissing_DefaultsToLoginTemplateKey()
    {
        var transport = new CapturingTransport();
        var sender = CreateSender(transport, isProduction: true);

        await sender.SendAsync(new SmsMessage("13800138000", "content", Code: "123456"));

        Assert.Equal("login", Assert.Single(transport.Requests).TemplateKey);
    }

    [Fact]
    public async Task SendAsync_ConfigurationFailure_MapsToSmsMockForbidden()
    {
        var sender = CreateSender(new ThrowingTransport(new SmsConfigurationException("tencentcloud", "missing")), isProduction: true);

        await Assert.ThrowsAsync<SmsMockForbiddenException>(() =>
            sender.SendAsync(new SmsMessage("13800138000", "content", Code: "123456", Scene: SmsScenes.Login)));
    }

    [Fact]
    public async Task SendAsync_DeliveryFailure_MapsToUpstreamServiceException()
    {
        var delivery = new SmsDeliveryException("aliyun", "isv.SMS_TEMPLATE_ILLEGAL", "template illegal", "req-1", 400);
        var sender = CreateSender(new ThrowingTransport(delivery), isProduction: true);

        var ex = await Assert.ThrowsAsync<UpstreamServiceException>(() =>
            sender.SendAsync(new SmsMessage("13800138000", "content", Code: "123456", Scene: SmsScenes.Login)));

        Assert.Equal("isv.SMS_TEMPLATE_ILLEGAL", ex.ErrorCode);
        Assert.Equal(400, ex.UpstreamStatusCode);
        Assert.Equal("sms:aliyun", ex.UpstreamName);
    }

    [Fact]
    public void Initializer_RegistersSmsSender_WithNoneProvider()
    {
        var services = new ServiceCollection();
        new AuthCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        services.AddLogging();

        using var provider = services.BuildServiceProvider();
        var sender = provider.GetRequiredService<ISmsSender>();

        Assert.IsType<AuthCenterSmsSender>(sender);
    }

    [Fact]
    public async Task SendAsync_EmptyPhone_ThrowsDomainException()
    {
        var sender = CreateSender(new CapturingTransport(), isProduction: true);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            sender.SendAsync(new SmsMessage("  ", "content", Code: "123456", Scene: SmsScenes.Login)));

        Assert.Equal("INVALID_PHONE", ex.ErrorCode);
    }

    [Fact]
    public async Task SendAsync_OverlongPhone_ThrowsDomainException()
    {
        var sender = CreateSender(new CapturingTransport(), isProduction: true);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            sender.SendAsync(new SmsMessage(new string('1', 40), "content", Code: "123456", Scene: SmsScenes.Login)));

        Assert.Equal("INVALID_PHONE", ex.ErrorCode);
    }

    [Fact]
    public async Task SendAsync_AliyunEndToEnd_VerificationTemplateSendsOnlyCode()
    {
        var handler = new CapturingHandler(
            "{\"Code\":\"OK\",\"Message\":\"OK\",\"BizId\":\"biz-1\",\"RequestId\":\"req-1\"}");
        var options = new AuthCenterOptions
        {
            IsProduction = true,
            Sms = new SmsOptions
            {
                Provider = SmsProviderKind.Aliyun,
                Aliyun = new AliyunSmsOptions
                {
                    AccessKeyId = "LTAI-TEST",
                    AccessKeySecret = "test-secret",
                    SignName = "测试",
                    TemplateCode = "SMS_1"
                }
            }
        };
        var transport = new AliyunSmsTransport(new HttpClient(handler), options.Sms.Aliyun);
        var sender = new AuthCenterSmsSender(transport, Options.Create(options), NullLogger<AuthCenterSmsSender>.Instance);

        await sender.SendAsync(new SmsMessage(
            "13800138000", "content", Code: "123456", Scene: SmsScenes.Login, ExpiresInMinutes: 5));

        var requestUri = Assert.IsType<Uri>(handler.LastRequestUri);
        var query = requestUri.Query;
        Assert.Contains("TemplateParam=%7B%22code%22%3A%22123456%22%7D", query);
        Assert.DoesNotContain("minutes", query);
    }

    private static AuthCenterSmsSender CreateSender(ISmsTransport? transport, bool isProduction)
        => new(
            transport,
            Options.Create(new AuthCenterOptions { IsProduction = isProduction }),
            NullLogger<AuthCenterSmsSender>.Instance);

    private sealed class CapturingTransport : ISmsTransport
    {
        public List<SmsDispatchRequest> Requests { get; } = [];

        public SmsProviderKind Provider => SmsProviderKind.TencentCloud;

        public Task<SmsDispatchReceipt> SendAsync(SmsDispatchRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(new SmsDispatchReceipt("tencentcloud", "sn-1", "req-1"));
        }
    }

    private sealed class ThrowingTransport(Exception exception) : ISmsTransport
    {
        public SmsProviderKind Provider => SmsProviderKind.Aliyun;

        public Task<SmsDispatchReceipt> SendAsync(SmsDispatchRequest request, CancellationToken ct = default)
            => Task.FromException<SmsDispatchReceipt>(exception);
    }

    private sealed class CapturingHandler(string responseJson) : HttpMessageHandler
    {
        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            });
        }
    }
}
