using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TKWF.Ext.AuthCenter.Client;

/// <summary>
/// 测试用 <see cref="HttpMessageHandler"/>（public——供消费方单测/联调；不发起任何真实网络请求）。
/// <para>用法：把 responder 委托交给本 handler，注入 <see cref="HttpClient"/>（直构）或经
/// <c>services.AddHttpClient&lt;IAuthCenterTicketClient, AuthCenterTicketClient&gt;().ConfigurePrimaryHttpMessageHandler(() =&gt; handler)</c>
/// （DI 路径），然后按需断言捕获的请求（方法、URI、请求体文本）与调用次数。</para>
/// <para><b>捕获语义</b>：请求体文本在委托给 responder 前捕获（<see cref="LastRequestBodyText"/>）——响应返回后
/// <see cref="HttpRequestMessage"/> 已被客户端释放（Content 不可再读），请用 <see cref="LastRequestBodyText"/> 断言 body；
/// <see cref="LastRequest"/> 的 Method/RequestUri/Headers 在释放后仍可读。</para>
/// </summary>
public sealed class AuthCenterClientTestHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
    private readonly object _gate = new();
    private readonly List<HttpRequestMessage> _requests = new();

    /// <summary>以异步委托构造（完整控制：可读请求、可返回错误、可按取消令牌抛异常）。</summary>
    /// <param name="responder">响应生成委托（入参：请求、取消令牌）。</param>
    public AuthCenterClientTestHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        _responder = responder;
    }

    /// <summary>以同步委托构造（常见场景：按请求直接返回固定响应）。</summary>
    /// <param name="responder">响应生成委托（入参：请求）。</param>
    public AuthCenterClientTestHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : this(CreateSyncAdapter(responder))
    {
    }

    /// <summary>已捕获的请求数（调用序号 = 该请求在 <see cref="Requests"/> 中的索引 + 1）。</summary>
    public int RequestCount
    {
        get
        {
            lock (_gate)
            {
                return _requests.Count;
            }
        }
    }

    /// <summary>最后一次捕获的请求（无请求时为 null；Method/RequestUri/Headers 可读，Content 已随客户端释放）。</summary>
    public HttpRequestMessage? LastRequest
    {
        get
        {
            lock (_gate)
            {
                return _requests.Count == 0 ? null : _requests[^1];
            }
        }
    }

    /// <summary>全部已捕获请求的只读快照（按到达顺序；每项的可读约束同 <see cref="LastRequest"/>）。</summary>
    public IReadOnlyList<HttpRequestMessage> Requests
    {
        get
        {
            lock (_gate)
            {
                return _requests.ToArray();
            }
        }
    }

    /// <summary>最后一次请求的 body 文本（UTF-8；无请求或无 body 时为 null）。</summary>
    public string? LastRequestBodyText { get; private set; }

    /// <summary>生成 <c>application/json</c> 响应（UTF-8）的便利工厂。</summary>
    /// <param name="json">响应体 JSON 文本。</param>
    /// <param name="statusCode">HTTP 状态码（默认 200）。</param>
    public static HttpResponseMessage Json(string json, HttpStatusCode statusCode = HttpStatusCode.OK)
        => new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        string? bodyText = null;
        if (request.Content is not null)
        {
            bodyText = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }

        lock (_gate)
        {
            _requests.Add(request);
            LastRequestBodyText = bodyText;
        }

        return await _responder(request, cancellationToken).ConfigureAwait(false);
    }

    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> CreateSyncAdapter(
        Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        return (request, _) => Task.FromResult(responder(request));
    }
}
