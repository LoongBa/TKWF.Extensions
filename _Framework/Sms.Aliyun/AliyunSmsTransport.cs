using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TKWF.Sms.Aliyun;

/// <summary>
/// 阿里云短信传输实现（SendSms 2017-05-25，RPC 风格 + ACS3-HMAC-SHA256 V3 签名）。
/// <para>零第三方 SDK：纯 <see cref="HttpClient"/> + BCL 加密；无 DI 生命周期、无持久化、无重试（短信非幂等，重复发送产生费用）。</para>
/// <para>配置缺失/非法 → <see cref="SmsConfigurationException"/>（调用方映射 503）；厂商失败/超时 → <see cref="SmsDeliveryException"/>（调用方映射 502）。</para>
/// <para>官方文档：https://help.aliyun.com/zh/sms/developer-reference/api-dysmsapi-2017-05-25-sendsms /
/// https://help.aliyun.com/zh/sdk/product-overview/v3-request-structure-and-signature（V3 签名）。</para>
/// </summary>
public sealed class AliyunSmsTransport : ISmsTransport
{
    /// <summary>国内短信默认服务地址。</summary>
    public const string DefaultEndpoint = "https://dysmsapi.aliyuncs.com";

    private const string Action = "SendSms";
    private const string ApiVersion = "2017-05-25";
    private const string ProviderName = "aliyun";

    private readonly HttpClient _httpClient;
    private readonly AliyunSmsOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>生产构造：使用系统时钟。</summary>
    public AliyunSmsTransport(HttpClient httpClient, AliyunSmsOptions options)
        : this(httpClient, options, TimeProvider.System)
    {
    }

    /// <summary>测试构造：注入时钟（固定签名向量）。</summary>
    internal AliyunSmsTransport(HttpClient httpClient, AliyunSmsOptions options, TimeProvider timeProvider)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <inheritdoc />
    public SmsProviderKind Provider => SmsProviderKind.Aliyun;

    /// <inheritdoc />
    public async Task<SmsDispatchReceipt> SendAsync(SmsDispatchRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var endpoint = ResolveEndpoint();
        var (templateCode, parameterNames) = ResolveTemplate(request.TemplateKey);

        var phoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber)
            ? throw new SmsConfigurationException(ProviderName, "手机号为空（Aliyun）")
            : SmsPhoneNumbers.ToE164(request.PhoneNumber);

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Action"] = Action,
            ["Version"] = ApiVersion,
            ["RegionId"] = _options.RegionId,
            ["PhoneNumbers"] = phoneNumber,
            ["SignName"] = _options.SignName,
            ["TemplateCode"] = templateCode
        };

        var templateParameters = ResolveTemplateParameters(request, parameterNames);
        if (templateParameters.Count > 0)
            parameters["TemplateParam"] = JsonSerializer.Serialize(templateParameters);

        var canonicalQuery = AliyunSmsSigner.BuildCanonicalQueryString(parameters);

        var now = _timeProvider.GetUtcNow();
        var date = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var nonce = Guid.NewGuid().ToString("N");
        var emptyPayloadHash = AliyunSmsSigner.Sha256Hex("");

        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = endpoint.Host,
            ["x-acs-action"] = Action,
            ["x-acs-version"] = ApiVersion,
            ["x-acs-date"] = date,
            ["x-acs-signature-nonce"] = nonce,
            ["x-acs-content-sha256"] = emptyPayloadHash
        };

        var canonicalHeaders = AliyunSmsSigner.BuildCanonicalHeaders(headers);
        var signedHeaders = AliyunSmsSigner.BuildSignedHeaders(headers.Keys);
        var canonicalRequest = AliyunSmsSigner.BuildCanonicalRequest(
            "POST", "/", canonicalQuery, canonicalHeaders, signedHeaders, emptyPayloadHash);
        var stringToSign = AliyunSmsSigner.BuildStringToSign(canonicalRequest);
        var signature = AliyunSmsSigner.BuildSignature(_options.AccessKeySecret, stringToSign);
        var authorization = AliyunSmsSigner.BuildAuthorization(_options.AccessKeyId, signedHeaders, signature);

        var requestUri = new Uri($"{endpoint.GetLeftPart(UriPartial.Authority)}/?{canonicalQuery}");
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, requestUri)
        {
            Content = new ByteArrayContent([])
        };
        httpRequest.Headers.Host = endpoint.Host;
        httpRequest.Headers.TryAddWithoutValidation("x-acs-action", Action);
        httpRequest.Headers.TryAddWithoutValidation("x-acs-version", ApiVersion);
        httpRequest.Headers.TryAddWithoutValidation("x-acs-date", date);
        httpRequest.Headers.TryAddWithoutValidation("x-acs-signature-nonce", nonce);
        httpRequest.Headers.TryAddWithoutValidation("x-acs-content-sha256", emptyPayloadHash);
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
                $"阿里云短信请求超时（{_options.TimeoutSeconds}s）");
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
                    $"阿里云短信响应读取超时（{_options.TimeoutSeconds}s）");
            }

            return ParseResponse(response, responseText);
        }
    }

    private Uri ResolveEndpoint()
    {
        EnsureConfigured(_options.AccessKeyId, nameof(AliyunSmsOptions.AccessKeyId));
        EnsureConfigured(_options.AccessKeySecret, nameof(AliyunSmsOptions.AccessKeySecret));
        EnsureConfigured(_options.SignName, nameof(AliyunSmsOptions.SignName));
        EnsureConfigured(_options.RegionId, nameof(AliyunSmsOptions.RegionId));

        if (!Uri.TryCreate(_options.Endpoint, UriKind.Absolute, out var endpoint))
            throw new SmsConfigurationException(ProviderName, $"Endpoint 非法：{_options.Endpoint}");

        return endpoint;
    }

    private (string TemplateCode, IReadOnlyDictionary<string, string>? ParameterNames) ResolveTemplate(string templateKey)
    {
        if (string.IsNullOrWhiteSpace(templateKey))
            throw new SmsConfigurationException(ProviderName, "TemplateKey 为空");

        if (_options.Templates.TryGetValue(templateKey, out var template))
        {
            if (string.IsNullOrWhiteSpace(template.TemplateCode))
                throw new SmsConfigurationException(ProviderName,
                    $"模板配置为空：Templates[{templateKey}].TemplateCode");

            return (template.TemplateCode, template.ParameterNames ?? _options.ParameterNames);
        }

        if (string.IsNullOrWhiteSpace(_options.TemplateCode))
            throw new SmsConfigurationException(ProviderName,
                $"未配置短信模板：TemplateKey={templateKey}（配置 Aliyun.TemplateCode 或 Aliyun.Templates[{templateKey}]）");

        return (_options.TemplateCode!, _options.ParameterNames);
    }

    private static Dictionary<string, string> ResolveTemplateParameters(
        SmsDispatchRequest request, IReadOnlyDictionary<string, string>? parameterNames)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        if (parameterNames is null || parameterNames.Count == 0)
        {
            if (!request.Parameters.TryGetValue(SmsDispatchKeys.Code, out var code) || string.IsNullOrEmpty(code))
                throw new SmsConfigurationException(ProviderName,
                    $"模板变量缺失：{SmsDispatchKeys.Code}（TemplateKey={request.TemplateKey}）");

            result[SmsDispatchKeys.Code] = code;
            return result;
        }

        foreach (var (canonicalKey, templateName) in parameterNames)
        {
            if (string.IsNullOrWhiteSpace(templateName))
                throw new SmsConfigurationException(ProviderName,
                    $"模板变量名映射为空：{canonicalKey}（ParameterNames 值不能为空白）");

            if (!request.Parameters.TryGetValue(canonicalKey, out var value) || string.IsNullOrEmpty(value))
                throw new SmsConfigurationException(ProviderName,
                    $"模板变量缺失：{canonicalKey}（TemplateKey={request.TemplateKey}）");

            result[templateName] = value;
        }

        if (result.Count == 0)
            throw new SmsConfigurationException(ProviderName, "ParameterNames 未提供任何有效模板变量");

        return result;
    }

    private SmsDispatchReceipt ParseResponse(HttpResponseMessage response, string responseText)
    {
        var statusCode = (int)response.StatusCode;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(responseText);
        }
        catch (JsonException ex)
        {
            var errorCode = response.IsSuccessStatusCode ? "invalid_response" : $"http_{statusCode}";
            throw new SmsDeliveryException(ProviderName, errorCode,
                $"阿里云短信响应不可解析（HTTP {statusCode}）",
                httpStatusCode: statusCode, innerException: ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new SmsDeliveryException(ProviderName, "invalid_response", "阿里云响应不是 JSON 对象", httpStatusCode: statusCode);

            var code = TryGetString(root, "Code");
            var message = TryGetString(root, "Message");
            var requestId = TryGetString(root, "RequestId");

            if (!response.IsSuccessStatusCode || !string.Equals(code, "OK", StringComparison.Ordinal))
            {
                throw new SmsDeliveryException(ProviderName, code ?? $"http_{statusCode}",
                    message ?? "阿里云短信发送失败", requestId, statusCode);
            }

            return new SmsDispatchReceipt(ProviderName, TryGetString(root, "BizId"), requestId);
        }
    }

    private void EnsureConfigured(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new SmsConfigurationException(ProviderName,
                $"阿里云短信未配置：{name}（TKWF:AuthCenter:Sms:Aliyun:{name}）");
    }

    private static string? TryGetString(JsonElement element, string propertyName)
        => element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string Truncate(string value)
        => value.Length <= 500 ? value : value[..500];
}
