using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.Exceptions;
using TKWF.Sms;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心短信发送器——<see cref="ISmsSender"/> 的扩展内建实现（V0.17.0）。
/// <para>组合根按 <see cref="SmsOptions.Provider"/> 构造对应 <see cref="ISmsTransport"/>；本类只做领域消息 → 投递请求映射与异常语义转换：</para>
/// <list type="bullet">
/// <item>未配置提供方：生产抛 <see cref="SmsMockForbiddenException"/>（→ 503），开发日志 mock（既有语义）；</item>
/// <item><see cref="SmsConfigurationException"/> → <see cref="SmsMockForbiddenException"/>（→ 503，配置缺失/模板未映射）；</item>
/// <item><see cref="SmsDeliveryException"/> → <see cref="UpstreamServiceException"/>（→ 502，厂商失败/超时/限流）。</item>
/// </list>
/// <para>不持久化、不重试、不记录凭证与验证码（日志仅 Provider/模板键/消息号）。</para>
/// </summary>
internal sealed class AuthCenterSmsSender : ISmsSender
{
    private readonly ISmsTransport? _transport;
    private readonly AuthCenterOptions _options;
    private readonly ILogger<AuthCenterSmsSender> _logger;

    public AuthCenterSmsSender(
        ISmsTransport? transport,
        IOptions<AuthCenterOptions> options,
        ILogger<AuthCenterSmsSender> logger)
    {
        _transport = transport;
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task SendAsync(SmsMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (string.IsNullOrWhiteSpace(message.Phone))
            throw new DomainException("INVALID_PHONE") { ErrorCode = "INVALID_PHONE" };

        if (_transport is null)
        {
            if (_options.IsProduction)
                throw new SmsMockForbiddenException("SMS_SENDER_NOT_CONFIGURED");

            _logger.LogWarning(
                "ISmsSender 未装配（dev mock）——Phone={Phone} Scene={Scene} Code={Code}",
                message.Phone, message.Scene ?? SmsScenes.Login, message.Code);
            return;
        }

        var templateKey = string.IsNullOrWhiteSpace(message.Scene) ? SmsScenes.Login : message.Scene;
        var parameters = BuildParameters(message);

        string phoneNumber;
        try
        {
            phoneNumber = SmsPhoneNumbers.ToE164(message.Phone);
        }
        catch (ArgumentException)
        {
            throw new DomainException("INVALID_PHONE") { ErrorCode = "INVALID_PHONE" };
        }

        try
        {
            var receipt = await _transport.SendAsync(
                new SmsDispatchRequest(phoneNumber, templateKey, parameters, message.Content),
                ct).ConfigureAwait(false);

            _logger.LogInformation(
                "短信已提交 Provider={Provider} TemplateKey={TemplateKey} MessageId={MessageId} RequestId={RequestId}",
                receipt.Provider, templateKey, receipt.MessageId, receipt.RequestId);
        }
        catch (SmsConfigurationException ex)
        {
            throw new SmsMockForbiddenException(ex.Message);
        }
        catch (SmsDeliveryException ex)
        {
            throw new UpstreamServiceException($"sms:{ex.Provider}", ex.Message, ex.HttpStatusCode, ex)
            {
                ErrorCode = ex.ErrorCode
            };
        }
    }

    private static Dictionary<string, string> BuildParameters(SmsMessage message)
    {
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(message.Code))
            parameters[SmsDispatchKeys.Code] = message.Code;
        if (message.ExpiresInMinutes is { } minutes)
            parameters[SmsDispatchKeys.Minutes] = minutes.ToString(CultureInfo.InvariantCulture);
        return parameters;
    }
}
