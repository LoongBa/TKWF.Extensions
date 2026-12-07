using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TKWF.Sms;

/// <summary>短信提供方类型（配置选择用；<see cref="None"/> = 未配置，生产环境按 fail-closed 处理）。</summary>
public enum SmsProviderKind
{
    /// <summary>未配置任何提供方（开发模式日志 mock；生产 503）。</summary>
    None = 0,

    /// <summary>腾讯云 SMS（TC3-HMAC-SHA256，SendSms 2021-01-11）。</summary>
    TencentCloud = 1,

    /// <summary>阿里云 SMS（ACS3-HMAC-SHA256，SendSms 2017-05-25）。</summary>
    Aliyun = 2
}

/// <summary>
/// 一次短信投递请求（提供方无关）。
/// <para><b>PhoneNumber</b>：调用方已归一化的号码（建议 <see cref="SmsPhoneNumbers.ToE164"/>）；提供方仍会校验。</para>
/// <para><b>TemplateKey</b>：逻辑场景键（如 <c>login</c>/<c>reset</c>/<c>bind</c>）——提供方按配置映射到已审核模板，不把厂商模板号泄进领域契约。</para>
/// <para><b>Parameters</b>：模板变量（canonical 键，如 <see cref="SmsDispatchKeys.Code"/>）——腾讯按配置顺序取值、阿里按配置改名。</para>
/// <para><b>FallbackText</b>：仅供日志/开发诊断，<b>永不作为正文发送</b>（国内短信必须走审核模板）。</para>
/// </summary>
public sealed record SmsDispatchRequest(
    string PhoneNumber,
    string TemplateKey,
    IReadOnlyDictionary<string, string> Parameters,
    string? FallbackText = null);

/// <summary>投递回执（厂商受理成功）。</summary>
/// <param name="Provider">提供方标识（<c>tencentcloud</c>/<c>aliyun</c>）。</param>
/// <param name="MessageId">厂商消息号（腾讯 SerialNo / 阿里 BizId；可空）。</param>
/// <param name="RequestId">厂商请求号（排查用）。</param>
public sealed record SmsDispatchReceipt(string Provider, string? MessageId, string? RequestId);

/// <summary>
/// 短信投递传输契约（纯协议层：签名 + 报文 + 错误解析；不持有 DI 生命周期、不持久化）。
/// <para>实现方为 <c>TKWF.Sms.{Provider}</c> 平台库；由扩展（AuthCenter）在组合根按配置选择装配。</para>
/// </summary>
public interface ISmsTransport
{
    /// <summary>提供方类型。</summary>
    SmsProviderKind Provider { get; }

    /// <summary>投递一条短信。配置缺失抛 <see cref="SmsConfigurationException"/>；厂商失败/超时抛 <see cref="SmsDeliveryException"/>。</summary>
    Task<SmsDispatchReceipt> SendAsync(SmsDispatchRequest request, CancellationToken ct = default);
}

/// <summary>
/// 配置缺失/非法（提供方已选但必填项为空、模板未映射、变量缺失）。
/// <para>调用方应映射为「服务未配置」语义（HTTP 503），而非业务失败。</para>
/// </summary>
public sealed class SmsConfigurationException : Exception
{
    /// <summary>提供方标识。</summary>
    public string Provider { get; }

    public SmsConfigurationException(string provider, string message)
        : base(message)
        => Provider = string.IsNullOrWhiteSpace(provider) ? "unknown" : provider;
}

/// <summary>
/// 厂商投递失败（业务错误码 / HTTP 非 2xx / 超时 / 响应不可解析）。
/// <para>调用方应映射为上游故障语义（HTTP 502），与「没配置」（503）区分。</para>
/// </summary>
public sealed class SmsDeliveryException : Exception
{
    /// <summary>提供方标识。</summary>
    public string Provider { get; }

    /// <summary>厂商错误码（或 <c>timeout</c>/<c>invalid_response</c>/<c>http_error</c>）。</summary>
    public string ErrorCode { get; }

    /// <summary>厂商请求号（可空）。</summary>
    public string? ProviderRequestId { get; }

    /// <summary>上游 HTTP 状态码（可空）。</summary>
    public int? HttpStatusCode { get; }

    public SmsDeliveryException(
        string provider,
        string errorCode,
        string message,
        string? providerRequestId = null,
        int? httpStatusCode = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Provider = string.IsNullOrWhiteSpace(provider) ? "unknown" : provider;
        ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? "unknown" : errorCode;
        ProviderRequestId = providerRequestId;
        HttpStatusCode = httpStatusCode;
    }
}

/// <summary>模板变量的 canonical 键（提供方配置侧负责顺序/改名）。</summary>
public static class SmsDispatchKeys
{
    /// <summary>验证码。</summary>
    public const string Code = "code";

    /// <summary>有效期（分钟）。</summary>
    public const string Minutes = "minutes";
}

/// <summary>手机号归一化（国内短信统一 <c>+86</c> E.164）。</summary>
public static class SmsPhoneNumbers
{
    /// <summary>
    /// 归一化为 <c>+86</c> E.164：接受 11 位裸号码、<c>+86</c>、<c>0086</c>、<c>86</c> 前缀、空格/连字符/括号。
    /// <para>无法识别为国家码形态时原样返回（去掉分隔符），交由提供方校验并返回业务错误。</para>
    /// </summary>
    /// <exception cref="ArgumentException">号码为空或仅含分隔符。</exception>
    public static string ToE164(string phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
            throw new ArgumentException("手机号不能为空", nameof(phone));

        // 上限防护：避免以不限长输入分配栈空间（StackOverflow 不可捕获）；正常 E.164 ≤ 16 字符。
        if (phone.Length > 32)
            throw new ArgumentException("手机号过长", nameof(phone));

        Span<char> buffer = stackalloc char[phone.Length];
        var length = 0;
        foreach (var ch in phone)
        {
            if (ch is ' ' or '-' or '(' or ')' or '\t')
                continue;
            buffer[length++] = ch;
        }

        if (length == 0)
            throw new ArgumentException("手机号不能为空", nameof(phone));

        var digits = new string(buffer[..length]);

        if (digits[0] == '+')
            return digits;

        if (digits.StartsWith("0086", StringComparison.Ordinal))
            return "+" + digits[2..];

        // 11 位国内手机号（1 开头）或 13 位 86 + 11 位
        if (digits.Length == 13 && digits.StartsWith("861", StringComparison.Ordinal))
            return "+" + digits;

        if (digits.Length == 11 && digits[0] == '1')
            return "+86" + digits;

        return digits;
    }
}
