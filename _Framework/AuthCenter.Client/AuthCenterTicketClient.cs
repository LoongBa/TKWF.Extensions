using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using TKWF.Ext.AuthCenter;
using TKWF.Ext.Federation;

namespace TKWF.Ext.AuthCenter.Client;

/// <summary>
/// <see cref="IAuthCenterTicketClient"/> 的默认实现（无状态薄客户端；不启用扩展、零实体、零持久化）。
/// <para><b>构造</b>：<c>HttpClient</c> + <see cref="IOptions{T}"/>&lt;<see cref="AuthCenterClientOptions"/>&gt;——
/// DI 路径经 <see cref="AuthCenterClientServiceCollectionExtensions.AddAuthCenterClient"/> 装配（typed client，
/// <c>IHttpClientFactory</c> 生命周期托管）；直构路径见 README（<c>new HttpClient(handler)</c> +
/// <c>Options.Create(options)</c>）。构造期校验配置（<see cref="InvalidOperationException"/> 明确消息），并把
/// <see cref="AuthCenterClientOptions.Timeout"/> 赋给 <c>HttpClient.Timeout</c>、<c>HttpClient.BaseAddress</c>
/// 为空时补设为 <see cref="AuthCenterClientOptions.BaseAddress"/>。</para>
/// <para><b>URL 合并语义</b>（测试锁定）：先给 <see cref="AuthCenterClientOptions.BaseAddress"/> 补尾斜杠，
/// 再把 <see cref="AuthCenterClientOptions.TicketRedeemPath"/> 去掉前导斜杠按相对 URI 解析——
/// 即 <c>BaseAddress=https://host/authcenter</c>（或 <c>.../authcenter/</c>）+ 默认路径
/// <c>/api/auth/login/ticket/redeem</c> → <c>https://host/authcenter/api/auth/login/ticket/redeem</c>；
/// <c>BaseAddress=https://host</c> → <c>https://host/api/auth/login/ticket/redeem</c>。
/// 宿主根地址请填 BaseAddress，端点路径请填 TicketRedeemPath（勿把子路径写进 BaseAddress 之外的位置）。</para>
/// <para><b>请求</b>：<c>POST</c> + JSON body <see cref="ExternalTicketRedeemRequest"/>（<see cref="JsonSerializerDefaults.Web"/>，
/// 输出 <c>{"ticket":"..."}</c>）。<b>响应</b>：2xx → 反序列化 <see cref="FederatedTicketPayload"/>（缺失/非 JSON/关键字段空白
/// → <see cref="AuthCenterClientErrorCodes.MalformedResponse"/>）；非 2xx → 解析 RFC 9457 ProblemDetails
/// （<c>title</c>/<c>detail</c>/<c>errorCode</c> 大小写容错）与 <c>Retry-After</c>（整数秒或 HTTP-date，非法忽略）→
/// <see cref="AuthCenterClientException"/>。</para>
/// <para><b>取消 / 超时 / 重试</b>：调用方取消令牌（<c>ct</c>）触发时原样透传
/// <see cref="OperationCanceledException"/>；<c>HttpClient</c> 超时（<see cref="TaskCanceledException"/> 且调用方未取消）
/// 与网络 <see cref="HttpRequestException"/> 归并为 <see cref="AuthCenterClientErrorCodes.Unavailable"/>（内联原异常）；
/// <b>不自动重试</b>（票据单次消费）。</para>
/// <para><b>安全</b>：不写任何日志（尤其不记录 ticket 与响应体明文）；异常消息与 <see cref="AuthCenterClientException.RawBody"/>
/// 均限长（RawBody 最多 2048 字符）且不含 ticket。</para>
/// </summary>
public sealed class AuthCenterTicketClient : IAuthCenterTicketClient
{
    /// <summary><see cref="AuthCenterClientException.RawBody"/> 截断上限（字符数，含省略号标记）。</summary>
    internal const int MaxRawBodyLength = 2048;

    /// <summary>成功响应体读取上限（字节）——票据载荷 &lt;1KB，32KB 足够且防超大响应内存峰值。</summary>
    private const int MaxSuccessBodyBytes = 32 * 1024;

    /// <summary>错误响应体读取上限（字节）——ProblemDetails 足够，再截断至 2048 字符。</summary>
    private const int MaxErrorBodyBytes = 4 * 1024;

    /// <summary>异常消息内 Title/Detail 摘录上限（字符数，含省略号标记）。</summary>
    private const int MaxMessageFieldLength = 200;

    /// <summary>Web 默认 JSON 约定（camelCase 属性名 + 大小写不敏感读取）。</summary>
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly AuthCenterClientOptions _options;

    /// <summary>构造业务兑票客户端。</summary>
    /// <param name="httpClient">出站 HttpClient（DI 路径由 <c>IHttpClientFactory</c> 提供；直构路径自行创建）。</param>
    /// <param name="options">客户端选项（构造期校验：BaseAddress 必填绝对 http/https URI、路径非空相对、Timeout 大于 0）。</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpClient"/> 或 <paramref name="options"/> 为 null。</exception>
    /// <exception cref="InvalidOperationException">选项缺 BaseAddress、路径非法或 Timeout 不大于 0。</exception>
    public AuthCenterTicketClient(HttpClient httpClient, IOptions<AuthCenterClientOptions> options)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        AuthCenterClientOptionsValidator.Validate(options.Value);

        _httpClient = httpClient;
        _options = options.Value;

        // 直构路径便利：BaseAddress 未设时补设；Timeout 以 Options 为单一来源
        _httpClient.BaseAddress ??= _options.BaseAddress;
        _httpClient.Timeout = _options.Timeout;
    }

    /// <inheritdoc />
    public async Task<FederatedTicketPayload> RedeemTicketAsync(string ticket, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ticket))
        {
            throw new ArgumentException("ticket 不能为空或空白。", nameof(ticket));
        }

        var requestUri = BuildRequestUri();
        using var request = new HttpRequestMessage(HttpMethod.Post, requestUri)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new ExternalTicketRedeemRequest(ticket), JsonOptions),
                Encoding.UTF8,
                "application/json"),
        };

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw CreateUnavailableException(ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // HttpClient.Timeout 到期（TaskCanceledException）——归并 Unavailable；
            // 调用方 ct 取消进入不了本分支（原样透传 OperationCanceledException）
            throw CreateUnavailableException(ex);
        }

        using (response)
        {
            string body;
            try
            {
                // 有上限读取响应体：成功 2xx 限 32KB（票据载荷 <1KB）；错误体限 4KB（再截断至 RawBody 2048 字符）——
                // 避免恶意/网关超大错误体全量缓冲造成内存峰值
                body = await ReadBodyBoundedAsync(
                    response.Content,
                    response.IsSuccessStatusCode ? MaxSuccessBodyBytes : MaxErrorBodyBytes,
                    ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw CreateUnavailableException(ex);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw CreateUnavailableException(ex);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw CreateHttpErrorException(response, body);
            }

            return DeserializePayload(body);
        }
    }

    /// <summary>有上限读取响应体为 UTF-8 字符串（达上限即停，不缓冲全部内容）。</summary>
    private static async Task<string> ReadBodyBoundedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[Math.Min(4096, maxBytes)];
        using var memory = new MemoryStream();
        while (memory.Length < maxBytes)
        {
            var remaining = maxBytes - (int)memory.Length;
            var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            memory.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length);
    }

    /// <summary>URL 合并：BaseAddress 补尾斜杠 + TicketRedeemPath 去前导斜杠按相对 URI 解析（保留 BaseAddress 路径前缀）。</summary>
    private Uri BuildRequestUri()
    {
        var baseText = _options.BaseAddress!.AbsoluteUri;
        if (!baseText.EndsWith('/'))
        {
            baseText += "/";
        }

        return new Uri(new Uri(baseText, UriKind.Absolute), _options.TicketRedeemPath.TrimStart('/'));
    }

    /// <summary>2xx 响应体 → 票据载荷；空体 / 非 JSON / 解析为 null / 关键字段空白 → MalformedResponse。</summary>
    private static FederatedTicketPayload DeserializePayload(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            throw new AuthCenterClientException(
                AuthCenterClientErrorCodes.MalformedResponse,
                "认证中心业务兑票响应体为空（期望 FederatedTicketPayload JSON）。");
        }

        FederatedTicketPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<FederatedTicketPayload>(body, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new AuthCenterClientException(
                AuthCenterClientErrorCodes.MalformedResponse,
                $"认证中心业务兑票响应不是合法的 FederatedTicketPayload JSON：{ex.Message}",
                rawBody: TruncateRawBody(body),
                innerException: ex);
        }

        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Provider)
            || string.IsNullOrWhiteSpace(payload.ChannelType)
            || string.IsNullOrWhiteSpace(payload.ChannelId)
            || string.IsNullOrWhiteSpace(payload.ExternalUserId)
            || string.IsNullOrWhiteSpace(payload.Assurance)
            || string.IsNullOrWhiteSpace(payload.Jti))
        {
            throw new AuthCenterClientException(
                AuthCenterClientErrorCodes.MalformedResponse,
                "认证中心业务兑票响应缺失 FederatedTicketPayload 关键字段（provider/channelType/channelId/externalUserId/assurance/jti）。",
                rawBody: TruncateRawBody(body));
        }

        return payload;
    }

    /// <summary>非 2xx → RFC 9457 ProblemDetails 解析（errorCode 缺失以 HTTP_{status} 兜底；Retry-After 解析；RawBody 截断）。</summary>
    private static AuthCenterClientException CreateHttpErrorException(HttpResponseMessage response, string body)
    {
        var statusCode = response.StatusCode;
        string? title = null;
        string? detail = null;
        string? errorCode = null;

        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    title = ReadStringPropertyIgnoreCase(doc.RootElement, "title");
                    detail = ReadStringPropertyIgnoreCase(doc.RootElement, "detail");
                    errorCode = ReadStringPropertyIgnoreCase(doc.RootElement, "errorCode");
                }
            }
            catch (JsonException)
            {
                // 非 JSON 错误体（网关 HTML / 纯文本等）：保留 RawBody，errorCode 走 HTTP_{status} 兜底
            }
        }

        var code = string.IsNullOrWhiteSpace(errorCode)
            ? string.Create(CultureInfo.InvariantCulture, $"HTTP_{(int)statusCode}")
            : errorCode!;
        var retryAfterSeconds = TryReadRetryAfterSeconds(response);

        var message = string.Create(CultureInfo.InvariantCulture, $"认证中心业务兑票失败：HTTP {(int)statusCode}（{code}）");
        if (!string.IsNullOrWhiteSpace(title))
        {
            message += $"；title={TruncateForMessage(title!)}";
        }

        if (!string.IsNullOrWhiteSpace(detail))
        {
            message += $"；detail={TruncateForMessage(detail!)}";
        }

        return new AuthCenterClientException(
            code,
            message,
            statusCode: statusCode,
            retryAfterSeconds: retryAfterSeconds,
            title: title,
            detail: detail,
            rawBody: string.IsNullOrWhiteSpace(body) ? null : TruncateRawBody(body));
    }

    /// <summary>读取字符串属性（名称大小写不敏感：服务端系统字段 PascalCase + 扩展字段 <c>errorCode</c> camelCase 均容错）。</summary>
    private static string? ReadStringPropertyIgnoreCase(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String
                && string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value.GetString();
            }
        }

        return null;
    }

    /// <summary>
    /// 解析 <c>Retry-After</c> 响应头：整数秒直取（下限 0）；HTTP-date 换算为相对当前的向上取整秒数（下限 0）；
    /// 非法值/缺失返回 null（忽略，不抛）。
    /// </summary>
    private static int? TryReadRetryAfterSeconds(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Retry-After", out var values))
        {
            return null;
        }

        var raw = values.FirstOrDefault()?.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        if (int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var deltaSeconds))
        {
            return Math.Max(0, deltaSeconds);
        }

        if (DateTimeOffset.TryParse(
                raw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal,
                out var retryAt))
        {
            var seconds = (retryAt - DateTimeOffset.UtcNow).TotalSeconds;
            if (seconds <= 0)
            {
                return 0;
            }

            return seconds >= int.MaxValue ? int.MaxValue : (int)Math.Ceiling(seconds);
        }

        return null;
    }

    /// <summary>网络失败/超时 → Unavailable（内联原始异常；消息区分超时与网络失败，均不含 ticket）。</summary>
    private static AuthCenterClientException CreateUnavailableException(Exception inner)
        => new(
            AuthCenterClientErrorCodes.Unavailable,
            inner is OperationCanceledException
                ? $"认证中心业务兑票超时或被中断（{AuthCenterClientErrorCodes.Unavailable}）。"
                : $"认证中心业务兑票网络失败（{AuthCenterClientErrorCodes.Unavailable}）：{inner.Message}",
            innerException: inner);

    /// <summary>响应体截断副本（最多 <see cref="MaxRawBodyLength"/> 字符，含省略号标记）。</summary>
    private static string TruncateRawBody(string body)
        => body.Length <= MaxRawBodyLength ? body : body[..(MaxRawBodyLength - 1)] + "…";

    /// <summary>异常消息内字段摘录（最多 <see cref="MaxMessageFieldLength"/> 字符，含省略号标记）。</summary>
    private static string TruncateForMessage(string text)
        => text.Length <= MaxMessageFieldLength ? text : text[..(MaxMessageFieldLength - 1)] + "…";
}
