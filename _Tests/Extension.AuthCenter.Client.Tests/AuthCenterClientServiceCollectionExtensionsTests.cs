using System.Net;

namespace TKWF.Ext.AuthCenter.Client.Tests;

/// <summary>
/// AddAuthCenterClient DI 装配测试：注册期配置 fail-fast（缺 BaseAddress / 路径非法 / Timeout 不大于 0）、
/// typed client 可解析并走 TestHandler 完成一次兑票（无真实网络）。
/// </summary>
public sealed class AuthCenterClientServiceCollectionExtensionsTests
{
    [Fact]
    public async Task AddAuthCenterClient_RegistersResolvableTypedClient_ThatUsesConfiguredBaseAddress()
    {
        var handler = new AuthCenterClientTestHandler(_ => AuthCenterClientTestHandler.Json(TestPayloads.PayloadJson));
        var services = new ServiceCollection();
        services.AddLogging();

        var returned = services.AddAuthCenterClient(o =>
        {
            o.BaseAddress = new Uri("https://auth.example.com/authcenter");
            o.Timeout = TimeSpan.FromSeconds(10);
        });

        Assert.Same(services, returned);

        // 同一 typed client 名称（IAuthCenterTicketClient）挂测试主 handler——不发真实网络
        services.AddHttpClient<IAuthCenterTicketClient, AuthCenterTicketClient>()
            .ConfigurePrimaryHttpMessageHandler(() => handler);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<AuthCenterClientOptions>>().Value;
        Assert.Equal(new Uri("https://auth.example.com/authcenter"), options.BaseAddress);
        Assert.Equal("/api/auth/login/ticket/redeem", options.TicketRedeemPath);
        Assert.Equal(TimeSpan.FromSeconds(10), options.Timeout);

        var client = provider.GetRequiredService<IAuthCenterTicketClient>();

        var payload = await client.RedeemTicketAsync("ticket-di-1", TestContext.Current.CancellationToken);

        Assert.Equal("wechat", payload.Provider);
        Assert.Equal("gh_1234567890", payload.ChannelId);
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal(
            new Uri("https://auth.example.com/authcenter/api/auth/login/ticket/redeem"),
            handler.LastRequest.RequestUri);
    }

    [Fact]
    public async Task AddAuthCenterClient_DiClient_PropagatesTypedErrorContract()
    {
        var handler = new AuthCenterClientTestHandler(_ =>
            AuthCenterClientTestHandler.Json(
                """{"title":"票据无效","status":400,"detail":"invalid","errorCode":"TICKET_INVALID"}""",
                HttpStatusCode.BadRequest));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthCenterClient(o => o.BaseAddress = new Uri("https://auth.example.com"));
        services.AddHttpClient<IAuthCenterTicketClient, AuthCenterTicketClient>()
            .ConfigurePrimaryHttpMessageHandler(() => handler);

        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IAuthCenterTicketClient>();

        var ex = await Assert.ThrowsAsync<AuthCenterClientException>(
            () => client.RedeemTicketAsync("ticket-di-2", TestContext.Current.CancellationToken));

        Assert.Equal(AuthCenterClientErrorCodes.TicketInvalid, ex.ErrorCode);
        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("票据无效", ex.Title);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public void AddAuthCenterClient_MissingBaseAddress_ThrowsInvalidOperationExceptionAtRegistration()
    {
        var services = new ServiceCollection();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            services.AddAuthCenterClient(o => { o.Timeout = TimeSpan.FromSeconds(5); }));

        Assert.Contains("BaseAddress", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://evil.example.com/api/auth/login/ticket/redeem")]
    [InlineData("//evil.example.com/api/auth/login/ticket/redeem")]
    public void AddAuthCenterClient_InvalidPath_ThrowsInvalidOperationExceptionAtRegistration(string path)
    {
        var services = new ServiceCollection();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            services.AddAuthCenterClient(o =>
            {
                o.BaseAddress = new Uri("https://auth.example.com");
                o.TicketRedeemPath = path;
            }));

        Assert.Contains("TicketRedeemPath", ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void AddAuthCenterClient_NonPositiveTimeout_ThrowsInvalidOperationExceptionAtRegistration(int seconds)
    {
        var services = new ServiceCollection();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            services.AddAuthCenterClient(o =>
            {
                o.BaseAddress = new Uri("https://auth.example.com");
                o.Timeout = TimeSpan.FromSeconds(seconds);
            }));

        Assert.Contains("Timeout", ex.Message);
    }

    [Fact]
    public void AddAuthCenterClient_NullArguments_ThrowArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ((IServiceCollection)null!).AddAuthCenterClient(o => o.BaseAddress = new Uri("https://auth.example.com")));

        Assert.Throws<ArgumentNullException>(() =>
            new ServiceCollection().AddAuthCenterClient(null!));
    }
}
