using System.Collections.Generic;
using System.Text.Json.Serialization;

using Microsoft.Extensions.Configuration;

using TKWF.Ext.Federation;

namespace TKWF.Federation.WeChat;

/// <summary>
/// 业务回复载荷（方案 §3.2 返回载荷类型——基类负责包微信 XML 信封，子类零 XML 感知）。
/// <para>语义（优先级 <b>RawXml &gt; News &gt; Content</b>）：<see cref="RawXml"/> 原始 XML 透传最优先；
/// <see cref="News"/> 图文回复次之（<c>RawXml</c> 为空时用，基类 <see cref="WechatEventReplyHandlerBase.BuildReplyResult"/>
/// 组装 news 信封时优先）；<see cref="Content"/> 文本回复兜底（<c>RawXml</c>/<c>News</c> 均空时用）。
/// 三者均为 null → 基类返回 null（不占 first-non-null-wins 槽——其它 handler 继续）。</para>
/// <para>⚠️ V0.4.2 <see cref="RawXml"/> 逃逸口（Oracle P0-1 选 A）：非空时
/// <see cref="WechatEventReplyHandlerBase.BuildReplyResult"/> <b>直接返回该原始 XML</b>
/// （跳过 text/news 重组——SyncProxy 下游自组信封 XML 原样回复，防双重信封）；默认 null。
/// 优先级：<b>RawXml &gt; News &gt; Content</b>。</para>
/// <para>消费方形态（方案 §3.7）：分支虚方法返回 <see cref="WechatReplyPayload"/> 或 null（不回复）。
/// 子类构造见 <see cref="EventReplyNewsArticle"/>（Title/Description/Url/PicUrl——微信图文条目）。</para>
/// </summary>
/// <param name="Content">文本回复内容（优先级最低——<see cref="RawXml"/>/<see cref="News"/> 均空时兜底；null = 无文本）。</param>
/// <param name="News">图文回复条目列表（多图文——优先于 <see cref="Content"/>、低于 <see cref="RawXml"/>；null = 无图文）。</param>
/// <param name="RawXml">原始 XML 透传逃逸口（V0.4.2 Oracle P0-1 选 A——完整微信被动回复 XML，
/// 下游自组信封；非空时 <see cref="WechatEventReplyHandlerBase.BuildReplyResult"/> 直接返回该 XML，
/// 跳过重组防双重信封；null = 不使用）。</param>
public sealed record WechatReplyPayload(
    string? Content = null,
    IReadOnlyList<EventReplyNewsArticle>? News = null,
    string? RawXml = null);

/// <summary>
/// 图文模板条目（<c>Channel.Extra["news_reply"]</c> JSON <c>articles</c> 数组元素——微信图文条目，
/// 占位符可替换；V0.4.1 多图文模板结构）。
/// <para>双绑定：<c>JsonPropertyName</c>（JSON 序列化/反序列化——Extra 存储面）+
/// <c>ConfigurationKeyName</c>（Options 绑定面——appsettings 全局/通道模板配置，snake_case 一致）。</para>
/// <para>⚠️ v0.21.0（BD-008 修复）：采用**无参构造 + init 属性**（非位置记录主构造参数）——.NET 10
/// <c>ConfigurationBinder</c> 的构造参数绑定按参数名匹配配置键，不读取主构造参数上的
/// <c>[property: ConfigurationKeyName]</c>；改为属性绑定时才按属性级 <c>ConfigurationKeyName</c> 生效
/// （snake_case：<c>title/description/link/pic_url</c>；PascalCase <c>PicUrl</c> 不再绑定）。
/// 保留位置构造重载供代码内构造与 JSON 反序列化（JSON 键仍 snake_case，经 <c>JsonPropertyName</c>）。</para>
/// </summary>
public sealed record NewsReplyArticle
{
    /// <summary>无参构造（ConfigurationBinder 属性绑定 / JSON 反序列化入口）。</summary>
    public NewsReplyArticle() { }

    /// <summary>位置构造（代码内构造便捷重载；参数名与属性同名——保留既有命名参数调用）。</summary>
    public NewsReplyArticle(string? Title, string? Description, string? Link, string? PicUrl)
    {
        this.Title = Title;
        this.Description = Description;
        this.Link = Link;
        this.PicUrl = PicUrl;
    }

    /// <summary>图文标题（配置键 <c>title</c>）。</summary>
    [JsonPropertyName("title"), ConfigurationKeyName("title")]
    public string? Title { get; init; }

    /// <summary>图文描述（配置键 <c>description</c>）。</summary>
    [JsonPropertyName("description"), ConfigurationKeyName("description")]
    public string? Description { get; init; }

    /// <summary>图文跳转链接（配置键 <c>link</c>）。</summary>
    [JsonPropertyName("link"), ConfigurationKeyName("link")]
    public string? Link { get; init; }

    /// <summary>图文封面图 URL（配置键 <c>pic_url</c>；缺失 = 无图）。</summary>
    [JsonPropertyName("pic_url"), ConfigurationKeyName("pic_url")]
    public string? PicUrl { get; init; }
}

/// <summary>
/// 多图文模板 DTO（<c>Channel.Extra["news_reply"]</c> JSON——V0.4.1
/// <see cref="WechatTemplateEventReplyHandler"/>，方案 §3.2.3）。
/// <para><b>articles 数组必填</b>（多图文——1..8 篇；无文章时模板视为无效不回复）：</para>
/// <code>
/// { "enabled": true, "articles": [ { "title": "...", "description": "...", "link": "...", "pic_url": "..." }, ... ] }
/// </code>
/// <para><see cref="TtlSeconds"/> 票据 TTL 秒（模板链传入 <see cref="WechatTemplateEventReplyHandler"/>，null = 缺省配置）。</para>
/// <para>双绑定：<c>JsonPropertyName</c>（JSON 存储面）+ <c>ConfigurationKeyName</c>
/// （Options 绑定面——<see cref="WechatEventReplyOptions.DefaultNewsReplyTemplate"/> 与
/// <see cref="WeChatChannelConfig.NewsReplyTemplate"/> 的 appsettings snake_case 配置键一致）。</para>
/// <para>⚠️ v0.21.0（BD-008 修复）：无参构造 + init 属性（非位置记录主构造参数）——确保 .NET 10
/// <c>ConfigurationBinder</c> 按属性级 <c>ConfigurationKeyName</c> 绑定 snake_case
/// （<c>enabled/articles/ttl_seconds</c>；PascalCase 不再绑定）；保留位置构造重载（代码内构造）。</para>
/// </summary>
public sealed record NewsReplyTemplateV2
{
    /// <summary>无参构造（ConfigurationBinder 属性绑定 / JSON 反序列化入口）。</summary>
    public NewsReplyTemplateV2() { }

    /// <summary>位置构造（代码内构造便捷重载；参数名与属性同名——保留既有命名参数调用）。</summary>
    public NewsReplyTemplateV2(bool? Enabled, IReadOnlyList<NewsReplyArticle>? Articles, int? TtlSeconds)
    {
        this.Enabled = Enabled;
        this.Articles = Articles;
        this.TtlSeconds = TtlSeconds;
    }

    /// <summary>模板启用开关（配置键 <c>enabled</c>）。</summary>
    [JsonPropertyName("enabled"), ConfigurationKeyName("enabled")]
    public bool? Enabled { get; init; }

    /// <summary>多图文条目（配置键 <c>articles</c>；1..8 篇，必填）。</summary>
    [JsonPropertyName("articles"), ConfigurationKeyName("articles")]
    public IReadOnlyList<NewsReplyArticle>? Articles { get; init; }

    /// <summary>票据 TTL 秒（配置键 <c>ttl_seconds</c>；null = 缺省配置）。</summary>
    [JsonPropertyName("ttl_seconds"), ConfigurationKeyName("ttl_seconds")]
    public int? TtlSeconds { get; init; }
}