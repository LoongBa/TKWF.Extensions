using System.Collections.Generic;
using TKW.Framework.Domain;

namespace TKWF.Federation.WeChat;

/// <summary>
/// 微信公众平台 channel 配置（单公众号实例——按 <see cref="ChannelId"/> 区分多公众号）。
/// <para>凭证自持（Oracle P2-4）：channel 凭证归平台适配库自持，**不复用** Authentication
/// <c>IPlatformCredentialService</c>——开发明文 appsettings.json 配置；生产 AES-GCM 密文或装配注入
/// （K8s secret mount），AppSecret 永不明文进配置库。</para>
/// </summary>
public class WeChatChannelConfig
{
    /// <summary>channel 实例 id（公众号 id——T4/T5 <c>ISsoChannel.ChannelId</c> 选区依据）。</summary>
    public string ChannelId { get; set; } = "";

    /// <summary>
    /// 通道对外别名（可空，缺省 null = 对外用 <see cref="ChannelId"/>）。
    /// <para>语义：alias = 对外名（URL 路径段 /{prefix}/{platformId}/oauth/{alias}/callback / 展示 / 客户端入参），与内部
    /// <see cref="ChannelId"/> 一一对应；可读直观 + 保护内部持久化键（外部 URL 暴露 alias 不泄露公众号 id）。
    /// 解析统一经 <c>IChannelRegistry.GetByAliasOrIdAsync</c>（先 alias → 再 ChannelId）。</para>
    /// </summary>
    public string? Alias { get; set; }

    /// <summary>公众号 AppId（凭证解析键——WeChatApiClient 按 AppId 精确匹配）。</summary>
    public string AppId { get; set; } = "";

    /// <summary>公众号 AppSecret（生产 AES-GCM 密文或装配注入，永不明文进配置库）。</summary>
    public string AppSecret { get; set; } = "";

    /// <summary>公众号令牌（事件推送验签 <c>msg_signature</c> 用——T5 入站信任根）。</summary>
    public string Token { get; set; } = "";

    /// <summary>消息加解密密钥 EncodingAESKey（T5 事件推送 AES 解密用——43 字符，Base64Decode 派生 32 字节 AESKey）。</summary>
    public string EncodingAESKey { get; set; } = "";

    /// <summary>
    /// 通道级图文回复模板（可空——<c>null</c> = 走全局 <see cref="WechatEventReplyOptions.DefaultNewsReplyTemplate"/>）。
    /// <para>配置形态：直接 per-channel 配置目标图文（<c>enabled</c>/<c>articles</c>/<c>ttl_seconds</c>；<c>articles</c> 必填 1..8 篇，
    /// 每篇 <c>title/description/link/pic_url</c>；无单图文字段回退），
    /// 经 <see cref="WechatEventReplyHandlerBase.NewsReplyTemplateKey"/>（<c>news_reply</c>）投影进
    /// <c>ChannelConfig.Extra</c>——与 DB 动态权威层的通道级模板同一解析面（静态层/DB 层统一语义）。</para>
    /// </summary>
    public NewsReplyTemplateV2? NewsReplyTemplate { get; set; }
}

/// <summary>
/// 微信公众平台网关库配置选项（<c>TKWF:Federation:WeChat</c> 节——Channels 列表按公众号区分）。
/// <para>[Options("TKWF:Federation:WeChat")]：SG1 在消费方生成 GeneratedOptionsBindings，宿主启动期自动绑定
/// （对齐 AuthCenterOptions/FederationOptions 先例——模式 A 双通道；亦可在消费方 ConfigureExtensions 编程覆盖）。</para>
/// </summary>
[Options("TKWF:Federation:WeChat")]
public class WeChatOptions
{
    /// <summary>channel 配置列表（多公众号实例——每项一个 ChannelId/AppId/AppSecret/Token/EncodingAESKey）。</summary>
    public List<WeChatChannelConfig> Channels { get; set; } = [];
}
