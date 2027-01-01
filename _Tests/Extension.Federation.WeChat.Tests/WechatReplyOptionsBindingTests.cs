using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace TKWF.Federation.WeChat.Tests;

/// <summary>
/// BD-008 回归：<c>NewsReplyTemplateV2</c>/<c>NewsReplyArticle</c> Options 绑定（.NET 10 ConfigurationBinder）
/// ——snake_case 配置键（<c>enabled/articles/ttl_seconds</c>、<c>title/description/link/pic_url</c>）须正确绑定；
/// JSON 反序列化（<c>[JsonPropertyName]</c>）与位置构造重载保持可用。
/// <para>根因（v0.21.0 修复前）：位置记录主构造参数上的 <c>[property: ConfigurationKeyName]</c> 被 .NET 10
/// <c>ConfigurationBinder</c> 忽略（构造参数绑定按参数名匹配 → <c>ttl_seconds</c> 抛 parameter 'TtlSeconds' 无匹配 / 缺 PicUrl 静默）；
/// 改为无参构造 + init 属性后按属性级 <c>ConfigurationKeyName</c> 属性绑定生效。</para>
/// </summary>
public class WechatReplyOptionsBindingTests
{
    [Fact]
    public void Bind_EventReplyDefaultTemplate_SnakeCase_BindsTtlSecondsAndPicUrl()
    {
        const string prefix = "TKWF:Federation:WeChat:EventReply:DefaultNewsReplyTemplate";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{prefix}:enabled"] = "true",
            [$"{prefix}:articles:0:title"] = "欢迎 {uid}",
            [$"{prefix}:articles:0:description"] = "desc",
            [$"{prefix}:articles:0:link"] = "https://example.com/a",
            [$"{prefix}:articles:0:pic_url"] = "https://img.example.com/a.png",
            [$"{prefix}:ttl_seconds"] = "300",
        }).Build();

        var options = config.GetSection("TKWF:Federation:WeChat:EventReply").Get<WechatEventReplyOptions>();

        Assert.NotNull(options);
        var template = options!.DefaultNewsReplyTemplate;
        Assert.NotNull(template);
        Assert.True(template!.Enabled);
        Assert.Equal(300, template.TtlSeconds);
        var article = Assert.Single(template.Articles!);
        Assert.Equal("欢迎 {uid}", article.Title);
        Assert.Equal("desc", article.Description);
        Assert.Equal("https://example.com/a", article.Link);
        Assert.Equal("https://img.example.com/a.png", article.PicUrl);
    }

    [Fact]
    public void Bind_WeChatChannels_PerChannelNewsReplyTemplate_SnakeCase()
    {
        const string channel = "TKWF:Federation:WeChat:Channels:0";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{channel}:ChannelId"] = "gh_1",
            [$"{channel}:AppId"] = "wx1",
            [$"{channel}:NewsReplyTemplate:enabled"] = "true",
            [$"{channel}:NewsReplyTemplate:articles:0:title"] = "通道模板",
            [$"{channel}:NewsReplyTemplate:articles:0:pic_url"] = "https://img.example.com/chan.png",
            [$"{channel}:NewsReplyTemplate:ttl_seconds"] = "120",
        }).Build();

        var options = config.GetSection("TKWF:Federation:WeChat").Get<WeChatOptions>();

        Assert.NotNull(options);
        var ch = Assert.Single(options!.Channels);
        Assert.Equal("gh_1", ch.ChannelId);
        var template = ch.NewsReplyTemplate;
        Assert.NotNull(template);
        Assert.True(template!.Enabled);
        Assert.Equal(120, template.TtlSeconds);
        var article = Assert.Single(template.Articles!);
        Assert.Equal("通道模板", article.Title);
        Assert.Equal("https://img.example.com/chan.png", article.PicUrl);
    }

    [Fact]
    public void Bind_PascalCaseKeys_UnderscoreKeysDoNotBind()
    {
        // v0.21.0（BD-008 P3-4 负向锁定）：配置键口径以 snake_case 为准——单词键大小写不敏感（Enabled/Articles/Title 可绑定），
        // 带下划线键（ttl_seconds/pic_url）只认 snake_case（PascalCase TtlSeconds/PicUrl 不绑定 → null）
        const string prefix = "TKWF:Federation:WeChat:EventReply:DefaultNewsReplyTemplate";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{prefix}:Enabled"] = "true",
            [$"{prefix}:Articles:0:Title"] = "Pascal 标题",
            [$"{prefix}:Articles:0:PicUrl"] = "https://img.example.com/pascal.png",
            [$"{prefix}:TtlSeconds"] = "300",
        }).Build();

        var template = config.GetSection(prefix).Get<NewsReplyTemplateV2>();

        Assert.True(template?.Enabled);
        Assert.NotNull(template?.Articles);
        Assert.Equal("Pascal 标题", template!.Articles![0].Title);
        Assert.Null(template.Articles[0].PicUrl);
        Assert.Null(template.TtlSeconds);
    }

    [Fact]
    public void Json_Deserialize_NewsReplyTemplateV2_SnakeCase_And_PositionalCtor_StillWork()
    {
        var template = JsonSerializer.Deserialize<NewsReplyTemplateV2>(
            """{"enabled":true,"articles":[{"title":"t","description":"d","link":"l","pic_url":"p"}],"ttl_seconds":300}""");

        Assert.NotNull(template);
        Assert.True(template!.Enabled);
        Assert.Equal(300, template.TtlSeconds);
        var article = Assert.Single(template.Articles!);
        Assert.Equal("t", article.Title);
        Assert.Equal("p", article.PicUrl);

        var viaCtor = new NewsReplyTemplateV2(true, [new NewsReplyArticle("T", "D", "L", "P")], 300);
        Assert.Equal(300, viaCtor.TtlSeconds);
        Assert.Equal("P", viaCtor.Articles![0].PicUrl);
    }
}
