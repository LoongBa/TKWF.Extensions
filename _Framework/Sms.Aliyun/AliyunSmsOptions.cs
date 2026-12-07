using System;
using System.Collections.Generic;

namespace TKWF.Sms.Aliyun;

/// <summary>
/// 阿里云短信配置（由 AuthCenter 嵌套持有：<c>TKWF:AuthCenter:Sms:Aliyun</c>）。
/// <para>仅 POCO——不标注 <c>[Options]</c>、不独立绑定配置节（配置单源归领域层，P13）。</para>
/// </summary>
public sealed class AliyunSmsOptions
{
    /// <summary>AccessKeyId（必填；勿入日志）。</summary>
    public string AccessKeyId { get; set; } = "";

    /// <summary>AccessKeySecret（必填；勿入日志）。</summary>
    public string AccessKeySecret { get; set; } = "";

    /// <summary>已审核短信签名名称（如「某某科技」，必填）。</summary>
    public string SignName { get; set; } = "";

    /// <summary>地域（<c>RegionId</c>，默认 <c>cn-hangzhou</c>；SendSms 公共参数）。</summary>
    public string RegionId { get; set; } = "cn-hangzhou";

    /// <summary>服务地址（默认 <c>https://dysmsapi.aliyuncs.com</c>）。</summary>
    public string Endpoint { get; set; } = AliyunSmsTransport.DefaultEndpoint;

    /// <summary>单次请求超时（秒，默认 10；超时按上游故障处理，不重试）。</summary>
    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>缺省模板 Code（所有未被 <see cref="Templates"/> 覆盖的场景使用；未配置则发送时 503）。</summary>
    public string? TemplateCode { get; set; }

    /// <summary>
    /// 缺省模板的变量白名单/改名（canonical 键 → 模板变量名）。
    /// <para><b>null/空 = 仅发送 <see cref="SmsDispatchKeys.Code"/></b>（验证码模板仅允许一个变量）；
    /// 模板声明多个变量时在此列出（如 <c>{ "code":"code", "minutes":"minutes" }</c>）。</para>
    /// </summary>
    public Dictionary<string, string>? ParameterNames { get; set; }

    /// <summary>按场景键覆盖的模板（键 = <c>TemplateKey</c>，如 login/reset/bind）。</summary>
    public Dictionary<string, AliyunSmsTemplate> Templates { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>场景模板覆盖配置。</summary>
public sealed class AliyunSmsTemplate
{
    /// <summary>该场景使用的已审核模板 Code（如 <c>SMS_123456789</c>）。</summary>
    public string TemplateCode { get; set; } = "";

    /// <summary>
    /// canonical 键 → 模板变量名映射（<b>白名单+改名</b>：仅列出的键会发送；缺省的根映射为仅 <c>code</c>）。
    /// 模板变量名与 <see cref="SmsDispatchKeys"/> 不一致时配置（如 <c>{ "code": "code1" }</c>）。
    /// <para>模板级语义：<c>null</c> = 继承根映射；<c>{}</c>（空映射）= 仅发送 <c>code</c>。</para>
    /// </summary>
    public Dictionary<string, string>? ParameterNames { get; set; }
}
