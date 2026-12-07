using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace TKWF.Sms.TencentCloud;

/// <summary>
/// 腾讯云短信传输实现（SendSms 2021-01-11，TC3-HMAC-SHA256）。
/// <para>零第三方 SDK：纯 <see cref="HttpClient"/> + BCL 加密；无 DI 生命周期、无持久化、无重试（短信非幂等，重复发送产生费用）。</para>
/// <para>配置缺失/非法 → <see cref="SmsConfigurationException"/>（调用方映射 503）；厂商失败/超时 → <see cref="SmsDeliveryException"/>（调用方映射 502）。</para>
/// <para>官方文档：https://cloud.tencent.com/document/api/382/55981（SendSms）/ https://cloud.tencent.com/document/api/1124/51865（签名 v3）。</para>
/// </summary>
public sealed class TencentCloudSmsTransport : ISmsTransport
{
    /// <summary>国内短信默认服务地址（国际短信为 <c>https://sms.intl.tencentcloudapi.com</c>，本包未做专门验证）。</summary>
    public const string DefaultEndpoint = "https://sms.tencentcloudapi.com";

    private const string Action = "SendSms";
    private const string ApiVersion = "2021-01-11";
    private const string ContentType = "application/json; charset=utf-8";
    private const string ProviderName = "tencentcloud";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly HttpClient _httpClient;
    private readonly TencentCloudSmsOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>生产构造：使用系统时钟。</summary>
    public TencentCloudSmsTransport(HttpClient httpClient, TencentCloudSmsOptions options)
        : this(httpClient, options, TimeProvider.System)
    {
    }

    /// <summary>测试构造：注入时钟（固定签名向量）。</summary>
    internal TencentCloudSmsTransport(HttpClient httpClient, TencentCloudSmsOptions options, TimeProvider timeProvider)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <inheritdoc />
    public SmsProviderKind Provider => SmsProviderKind.TencentCloud;

    /// <inheritdoc />
    public async Task<SmsDispatchReceipt> SendAsync(SmsDispatchRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var endpoint = ResolveEndpoint();
        var (templateId, parameterOrder) = ResolveTemplate(request.TemplateKey);
        var templateParameters = ResolveParameters(request, parameterOrder);

        var phoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber)
            ? throw new SmsConfigurationException(ProviderName, "手机号为空（TencentCloud）")
            : SmsPhoneNumbers.ToE164(request.PhoneNumber);

        var body = JsonSerializer.Serialize(new SendSmsBody(
            PhoneNumberSet: [phoneNumber],
            SmsSdkAppId: _options.SdkAppId,
            SignName: _options.SignName,
            TemplateId: templateId,
            TemplateParamSet: templateParameters), JsonOptions);

        var now = _timeProvider.GetUtcNow();
        var timestamp = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var date = now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var host = endpoint.Host;

        var canonicalRequest = TencentCloudSmsSigner.BuildCanonicalRequest(Action, host, ContentType, body);
        var stringToSign = TencentCloudSmsSigner.BuildStringToSign(timestamp, date, canonicalRequest);
        var signature = TencentCloudSmsSigner.BuildSignature(_options.SecretKey, date, stringToSign);
        var authorization = TencentCloudSmsSigner.BuildAuthorization(_options.SecretId, date, signature);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        httpRequest.Headers.Host = host;
        httpRequest.Headers.TryAddWithoutValidation("X-TC-Action", Action);
        httpRequest.Headers.TryAddWithoutValidation("X-TC-Version", ApiVersion);
        httpRequest.Headers.TryAddWithoutValidation("X-TC-Region", _options.Region);
        httpRequest.Headers.TryAddWithoutValidation("X-TC-Timestamp", timestamp);
        httpRequest.Headers.TryAddWithoutValidation("Authorization", authorization);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds)));

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(httpRequest, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SmsDeliveryException(ProviderName, "timeout",
                $"腾讯云短信请求超时（{_options.TimeoutSeconds}s）");
        }
        catch (HttpRequestException ex)
        {
            throw new SmsDeliveryException(ProviderName, "http_error", Truncate(ex.Message),
                httpStatusCode: ex.StatusCode is { } status ? (int)status : null, innerException: ex);
        }

        using (response)
        {
            string responseText;
            try
            {
                responseText = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new SmsDeliveryException(ProviderName, "timeout",
                    $"腾讯云短信响应读取超时（{_options.TimeoutSeconds}s）");
            }

            return ParseResponse(response, responseText);
        }
    }

    private Uri ResolveEndpoint()
    {
        EnsureConfigured(_options.SecretId, nameof(TencentCloudSmsOptions.SecretId));
        EnsureConfigured(_options.SecretKey, nameof(TencentCloudSmsOptions.SecretKey));
        EnsureConfigured(_options.SdkAppId, nameof(TencentCloudSmsOptions.SdkAppId));
        EnsureConfigured(_options.SignName, nameof(TencentCloudSmsOptions.SignName));
        EnsureConfigured(_options.Region, nameof(TencentCloudSmsOptions.Region));

        if (!Uri.TryCreate(_options.Endpoint, UriKind.Absolute, out var endpoint))
            throw new SmsConfigurationException(ProviderName, $"Endpoint 非法：{_options.Endpoint}");

        return endpoint;
    }

    private (string TemplateId, string[] ParameterOrder) ResolveTemplate(string templateKey)
    {
        if (string.IsNullOrWhiteSpace(templateKey))
            throw new SmsConfigurationException(ProviderName, "TemplateKey 为空");

        if (_options.Templates.TryGetValue(templateKey, out var template))
        {
            if (string.IsNullOrWhiteSpace(template.TemplateId))
                throw new SmsConfigurationException(ProviderName,
                    $"模板配置为空：Templates[{templateKey}].TemplateId");

            return (template.TemplateId, template.ParameterOrder ?? _options.ParameterOrder ?? [SmsDispatchKeys.Code]);
        }

        if (string.IsNullOrWhiteSpace(_options.TemplateId))
            throw new SmsConfigurationException(ProviderName,
                $"未配置短信模板：TemplateKey={templateKey}（配置 TencentCloud.TemplateId 或 TencentCloud.Templates[{templateKey}]）");

        return (_options.TemplateId!, _options.ParameterOrder ?? [SmsDispatchKeys.Code]);
    }

    private string[] ResolveParameters(SmsDispatchRequest request, string[]? parameterOrder)
    {
        if (parameterOrder is null || parameterOrder.Length == 0)
            throw new SmsConfigurationException(ProviderName, "ParameterOrder 为空");

        var values = new string[parameterOrder.Length];
        for (var i = 0; i < parameterOrder.Length; i++)
        {
            var key = parameterOrder[i];
            if (!request.Parameters.TryGetValue(key, out var value) || string.IsNullOrEmpty(value))
                throw new SmsConfigurationException(ProviderName,
                    $"模板变量缺失：{key}（TemplateKey={request.TemplateKey}）");
            values[i] = value;
        }

        return values;
    }

    private SmsDispatchReceipt ParseResponse(HttpResponseMessage response, string responseText)
    {
        var statusCode = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode)
            throw new SmsDeliveryException(ProviderName, $"http_{statusCode}",
                $"腾讯云短信请求失败（HTTP {statusCode}）", httpStatusCode: statusCode);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(responseText);
        }
        catch (JsonException ex)
        {
            throw new SmsDeliveryException(ProviderName, "invalid_response", "腾讯云响应不是合法 JSON", innerException: ex);
        }

        using (document)
        {
            if (!document.RootElement.TryGetProperty("Response", out var payload) ||
                payload.ValueKind != JsonValueKind.Object)
                throw new SmsDeliveryException(ProviderName, "invalid_response", "腾讯云响应缺少 Response");

            var requestId = payload.TryGetProperty("RequestId", out var requestIdElement)
                ? requestIdElement.GetString()
                : null;

            if (payload.TryGetProperty("Error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                var code = TryGetString(error, "Code") ?? "unknown";
                var message = TryGetString(error, "Message") ?? "腾讯云返回错误";
                throw new SmsDeliveryException(ProviderName, code, message, requestId, statusCode);
            }

            if (!payload.TryGetProperty("SendStatusSet", out var statuses) ||
                statuses.ValueKind != JsonValueKind.Array ||
                statuses.GetArrayLength() == 0)
                throw new SmsDeliveryException(ProviderName, "invalid_response", "腾讯云响应缺少 SendStatusSet", requestId);

            string? serialNo = null;
            foreach (var status in statuses.EnumerateArray())
            {
                serialNo ??= TryGetString(status, "SerialNo");
                var code = TryGetString(status, "Code");
                if (!string.Equals(code, "Ok", StringComparison.Ordinal))
                {
                    var message = TryGetString(status, "Message") ?? "腾讯云发送失败";
                    throw new SmsDeliveryException(ProviderName, code ?? "unknown", message,
                        requestId ?? serialNo, statusCode);
                }
            }

            return new SmsDispatchReceipt(ProviderName, serialNo, requestId);
        }
    }

    private void EnsureConfigured(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new SmsConfigurationException(ProviderName,
                $"腾讯云短信未配置：{name}（TKWF:AuthCenter:Sms:TencentCloud:{name}）");
    }

    private static string? TryGetString(JsonElement element, string propertyName)
        => element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string Truncate(string value)
        => value.Length <= 500 ? value : value[..500];

    private sealed record SendSmsBody(
        [property: JsonPropertyName("PhoneNumberSet")] string[] PhoneNumberSet,
        [property: JsonPropertyName("SmsSdkAppId")] string SmsSdkAppId,
        [property: JsonPropertyName("SignName")] string SignName,
        [property: JsonPropertyName("TemplateId")] string TemplateId,
        [property: JsonPropertyName("TemplateParamSet")] string[] TemplateParamSet);
}
