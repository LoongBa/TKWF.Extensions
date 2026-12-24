using System.Collections.Generic;

namespace TKWF.Federation.WeChat;

/// <summary>
/// 微信模板消息（cgi-bin/message/template/send 请求载荷）。
/// <para>Data 为模板字段键 → 文本值映射（序列化为微信协议 <c>{"&lt;key&gt;":{"value":"&lt;value&gt;"}}</c>）；
/// 字段键名/模板 ID/跳转 URL 均由调用方（消费方领域配置）决定，平台库不做业务字段语义硬编码。</para>
/// <para>Url 非空时序列化为 <c>url</c> 字段；null/空白时省略该字段（微信协议允许不传）。
/// 小程序跳转（miniprogram）/颜色（color）按需再评估，本迭代不建模（YAGNI）。</para>
/// <para><see cref="ToString"/> 遮蔽 <see cref="Data"/> 值（模板字段可能承载口令/验证码——日志/诊断/异常消息不得输出明文）。</para>
/// </summary>
public sealed record WeChatTemplateMessage(
    string ToUserOpenId,
    string TemplateId,
    IReadOnlyDictionary<string, string> Data,
    string? Url = null)
{
    /// <summary>ToString 输出键名与 URL，<c>Data</c> 值一律遮蔽（不打印明文）。</summary>
    public override string ToString()
    {
        var keys = Data is null ? string.Empty : string.Join(", ", Data.Keys);
        return $"WeChatTemplateMessage {{ ToUserOpenId = {ToUserOpenId}, TemplateId = {TemplateId}, DataKeys = [{keys}], Url = {Url} }}";
    }
}
