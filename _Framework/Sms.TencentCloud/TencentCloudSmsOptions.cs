using System;
using System.Collections.Generic;

namespace TKWF.Sms.TencentCloud;

/// <summary>
/// 腾讯云短信配置（由 AuthCenter 嵌套持有：<c>TKWF:AuthCenter:Sms:TencentCloud</c>）。
/// <para>仅 POCO——不标注 <c>[Options]</c>、不独立绑定配置节（配置单源归领域层，P13）。</para>
/// </summary>
public sealed class TencentCloudSmsOptions
{
    /// <summary>SecretId（腾讯云 API 密钥，必填）。</summary>
    public string SecretId { get; set; } = "";

    /// <summary>SecretKey（腾讯云 API 密钥，必填；勿入日志）。</summary>
    public string SecretKey { get; set; } = "";

    /// <summary>SMS 应用 SdkAppId（控制台应用 ID，必填）。</summary>
    public string SdkAppId { get; set; } = "";

    /// <summary>已审核短信签名内容（如「某某科技」，必填）。</summary>
    public string SignName { get; set; } = "";

    /// <summary>地域（<c>X-TC-Region</c>，SendSms 2021-01-11 必填；默认 <c>ap-guangzhou</c>）。</summary>
    public string Region { get; set; } = "ap-guangzhou";

    /// <summary>服务地址（默认国内短信 <c>https://sms.tencentcloudapi.com</c>）。</summary>
    public string Endpoint { get; set; } = TencentCloudSmsTransport.DefaultEndpoint;

    /// <summary>单次请求超时（秒，默认 10；超时按上游故障处理，不重试）。</summary>
    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>缺省模板 ID（所有未被 <see cref="Templates"/> 覆盖的场景使用；未配置则发送时 503）。</summary>
    public string? TemplateId { get; set; }

    /// <summary>模板变量顺序（腾讯 <c>TemplateParamSet</c> 有序；默认只传 <see cref="SmsDispatchKeys.Code"/>）。</summary>
    public string[] ParameterOrder { get; set; } = [SmsDispatchKeys.Code];

    /// <summary>按场景键覆盖的模板（键 = <c>TemplateKey</c>，如 login/reset/bind）。</summary>
    public Dictionary<string, TencentCloudSmsTemplate> Templates { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>场景模板覆盖配置。</summary>
public sealed class TencentCloudSmsTemplate
{
    /// <summary>该场景使用的已审核模板 ID。</summary>
    public string TemplateId { get; set; } = "";

    /// <summary>该模板的变量顺序（null = 继承根 <see cref="TencentCloudSmsOptions.ParameterOrder"/>）。</summary>
    public string[]? ParameterOrder { get; set; }
}
