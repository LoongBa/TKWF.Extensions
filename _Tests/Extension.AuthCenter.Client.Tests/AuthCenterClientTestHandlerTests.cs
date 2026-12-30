using System.Net;
using System.Text;

namespace TKWF.Ext.AuthCenter.Client.Tests;

/// <summary>AuthCenterClientTestHandler 自身契约：记录请求与调用次数、委托 responder、同步/异步重载、Json 便利工厂。</summary>
public sealed class AuthCenterClientTestHandlerTests
{
    [Fact]
    public async Task SendAsync_RecordsRequestAndBody_AndDelegatesToResponder()
    {
        var handler = new AuthCenterClientTestHandler(_ => AuthCenterClientTestHandler.Json("""{"ok":true}"""));
        using var http = new HttpClient(handler);

        var response = await http.PostAsync(
            "https://auth.example.com/api/auth/login/ticket/redeem",
            new StringContent("""{"ticket":"t-1"}""", Encoding.UTF8, "application/json"),
            TestContext.Current.CancellationToken);

        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal("""{"ticket":"t-1"}""", handler.LastRequestBodyText);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal(new Uri("https://auth.example.com/api/auth/login/ticket/redeem"), handler.LastRequest.RequestUri);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SendAsync_AsyncOverload_SeesRequestAndCanSetStatusCode()
    {
        var handler = new AuthCenterClientTestHandler((req, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = new StringContent($"path={req.RequestUri?.AbsolutePath}", Encoding.UTF8, "text/plain"),
            }));
        using var http = new HttpClient(handler);

        var response = await http.GetAsync("https://auth.example.com/ping", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("path=/ping", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Null(handler.LastRequestBodyText);

        var second = await http.GetAsync("https://auth.example.com/ping2", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal(2, handler.RequestCount);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public void Constructor_NullResponder_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new AuthCenterClientTestHandler((Func<HttpRequestMessage, HttpResponseMessage>)null!));
        Assert.Throws<ArgumentNullException>(() =>
            new AuthCenterClientTestHandler((Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>)null!));
    }
}
