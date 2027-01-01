using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

using TKWF.Ext.Federation;

namespace TKWF.Federation.WeChat;

/// <summary>
/// 模板驱动 handler（方案 docs/Federation/v0.4.0-Wechat事件回复Handler基类与二级分发-开发方案.md §3.3——
/// 消费方<b>显式注册</b>，Oracle P0-1：平台库不默认注册 handler 实例防过度设计）。
/// <para>覆盖 <see cref="WechatEventReplyHandlerBase.OnDefaultAsync"/>——<b>模板解析链 4 级</b>：
/// ① <c>Channel.Extra["news_reply"]</c>（per-channel：静态投影 / DB 动态权威层）→
/// ② <see cref="WechatEventReplyOptions.DefaultNewsReplyTemplate"/>（全局默认）→
/// ③ <see cref="WechatEventReplyOptions.EnableBuiltInTestTemplate"/> 内置测试卡片（开发期零 seed 冒烟）→
/// ④ <c>null</c>（纯文本模式，不回复图文）。占位符 <c>{uid}/{openid}/{channel_id}/{channel_type}</c> 替换，
/// <c>{ticket}</c> 经签票替换为免登链接（完整 URL）；<b>需求 B（2026-11-05）新增 <c>{ticket_value}</c> 占位符</b>
/// ——替换为<b>裸票据串</b>（落地 URL 由消费方图文模板自拼）；双占位符并存 = 合法场景（一次签票同票双形态，
/// 不置空任何一方）。</para>
/// <para><b>多图文</b>：<c>articles</c> 数组（1..8 篇，占位符替换逐篇应用；必填，无单图文字段回退）。</para>
/// <para><b>免登链接基址解析链（BuildTicketUrlAsync 内，三级）</b>：
/// <c>FederationLoginEntryOptions.ChannelBaseUrls[channelId]</c> → <c>FederationEventReplyOptions.TestTicketEndpointBaseUrl</c>
/// → <c>ctx.BaseUrl</c>（装配层请求 Host 注入 <c>scheme://host</c>——本站点落地，零配置直觉）；
/// 三级均空 → <c>CombineUrl</c> 相对路径兜底（微信图文 link 实际链路恒有 <c>ctx.BaseUrl</c>）。</para>
/// <para>注册（消费方）：<c>services.TryAddEnumerableConstructible&lt;IEventReplyHandler, WechatTemplateEventReplyHandler&gt;()</c>；
/// 与 <see cref="WechatProbeEventReplyHandler"/> <b>互斥使用</b>（Oracle P2-5——同时注册时 first-non-null-wins，
/// 幂等语义，使用指南声明）。</para>
/// <para><b>v0.7.0 升级为可继承 T1 业务基座（排他单模型）</b>：解除 sealed——特殊业务需求
/// （如规则驱动 <c>WeChatOperationsReplyHandler</c>）<b>继承本类</b>而非裸基类
/// <see cref="WechatEventReplyHandlerBase"/>——未覆盖分支天然走模板兜底（OnDefaultAsync 继承），
/// 模板渲染/签票能力随继承复用，消除重复实现。</para>
/// </summary>
[DiContractIgnore]
public class WechatTemplateEventReplyHandler : WechatEventReplyHandlerBase
{
    /// <summary>
    /// 构造（守卫工厂 ActivatorUtilities 帧内供给 IDomainUser——logger/options 从 DI 解析（可空
    /// 容错，对齐 <see cref="WechatEventReplyHandlerBase"/> 形态）；<see cref="WechatEventReplyOptions"/>
    /// 供 <c>RequireUidForTicket</c> 门控读取）。
    /// </summary>
    public WechatTemplateEventReplyHandler(
        IDomainUser user,
        Microsoft.Extensions.Options.IOptions<WechatEventReplyOptions>? options = null,
        ILogger? logger = null) : base(user, logger)
    {
        _replyOptions = options;
        _logger = logger ?? NullLogger.Instance;
    }

    private readonly Microsoft.Extensions.Options.IOptions<WechatEventReplyOptions>? _replyOptions;
    private readonly ILogger _logger;

    /// <summary>
    /// 兜底分支（模板驱动）：读 <c>Channel.Extra["news_reply"]</c> 模板 → 构造图文回复载荷。
    /// <para><b>模板缺失/损坏 → null</b>（Oracle P0-2）；<c>Enabled ≠ true</c> → null
    /// （不回复不拦截——业务 handler 正常流转）；<c>Channel</c> 未富化（registry 查不到）→ <c>Channel.Extra</c> 为
    /// null → 模板读取 null → 不回复。</para>
    /// <para><b>多图文</b>：<see cref="ReadMultiNewsTemplate"/> 读 <c>articles</c> 数组（1..8 篇，
    /// 占位符替换逐篇应用）；<b>I2-8 / 需求 B {ticket} 支持</b>——模板含
    /// <c>{ticket}</c>（完整 URL）/ <c>{ticket_value}</c>（裸票）时经 <see cref="WechatEventReplyHandlerBase.ResolveTicketAsync"/>
    /// 签免登票据（<c>TtlSeconds</c> 模板 TTL 优先——需求 B 起返回 <see cref="TicketIssueResult"/> 双值，
    /// 两占位符同票同源，<b>双占位符并存不置空</b>）。</para>
    /// </summary>
    protected override async Task<WechatReplyPayload?> OnDefaultAsync(WechatEventContext ctx, CancellationToken ct)
    {
        // 模板解析链（4 级）：① Channel.Extra["news_reply"]（per-channel：静态投影/DB 动态权威层）
        // → ② Options.DefaultNewsReplyTemplate（全局默认）→ ③ EnableBuiltInTestTemplate 内置测试卡片（开发期）
        // → ④ null（纯文本模式——不回复图文）。①②③ 相互独立来源，逐级回退；全空且无内置 → null。
        // v0.21.0（BD-008 审核 P2-1）：属性绑定下 PascalCase/错键会产出「全 null 空壳」实例——不得当作有效模板
        // 短路遮蔽下级链；空壳/无效（enabled 非 true 或 articles 空）落 Warning 后按未配置继续下级链；
        // 显式 enabled=false 仍按 Oracle P0-2 静默不回复（统一语义）。
        var template = ResolveTemplate(ctx);
        if (template is null || template.Enabled is false)
            return null;
        if (template.Enabled is not true || template.Articles is not { Count: > 0 })
            return null;

        // v0.7.0 uid 绑定门（RequireUidForTicket=true 且编排层未富化 uid → 不回复——
        // 登录卡只发给已绑定平台账号的用户，对齐主包 LandingTicketHandler 门控语义）
        if (_replyOptions?.Value.RequireUidForTicket == true && string.IsNullOrEmpty(ctx.UId))
            return null;

        // I2-8 / 需求 B：签一次免登票据（模板 TtlSeconds 优先 → FederationLoginEntryOptions.TicketTtlSeconds 缺省——ResolveTicketAsync 内；
        // 内置测试模板经 ctx.BaseUrl（请求 Host 推导）组装本站点免登链接——零配置链路）。
        // ⚠️ 缺口修复（2026-10-26 复审）：内置测试模板的目标是"点击卡片 → 显示解票信息"——该语义只有
        // 测试端点（HandleTestTicket GET 匿名兑票 → 200 JSON）满足；免登 URL（{TicketPath}?ticket=）走
        // 消费方 SPA 落地，Platform.Web 无前端 → 点击 404 死链。故内置模板分支走 ResolveTestTicketUrlAsync
        // （{baseUrl}{RoutePrefix}/wechat/test/{channelId}/{ticket}），业务模板（Extra/全局默认）保持免登 URL。
        // 需求 B（2026-11-05）：业务模板分支改双值（裸票 + URL 同票）——{ticket_value}/{ticket} 双占位符并存合法
        // （用户裁定"不是二选一"），一次签票同票同源。
        TicketIssueResult? ticketResult = null;
        string? testTicketUrl = null;
        if (IsBuiltInTestTemplate(template))
        {
            testTicketUrl = await ResolveTestTicketUrlAsync(ctx, ct, template.TtlSeconds);
        }
        else
        {
            ticketResult = await ResolveTicketAsync(ctx, ct, template.TtlSeconds);
        }

        // 占位符替换逐篇应用（{uid}/{openid}/{channel_id}/{channel_type}/{ticket}/{ticket_value}——需求 B 6 参重载）
        var articles = BuildArticles(template, ctx, ticketResult?.Url ?? testTicketUrl, ticketResult?.Ticket);

        return new WechatReplyPayload(News: articles);
    }

    /// <summary>
    /// 模板解析链求值（v0.21.0 BD-008 审核 P2-1）：逐级候选校验——空壳（全 null）/ 无效（enabled 非 true 或 articles 空）
    /// 落 Warning 并按未配置继续下级链；显式 <c>enabled=false</c> 原样返回（调用方静默不回复，不回落下级）；
    /// 有效模板（<c>enabled=true</c> + <c>articles</c> 非空）返回；③ 内置测试卡片门控 <c>EnableBuiltInTestTemplate</c>。
    /// </summary>
    private NewsReplyTemplateV2? ResolveTemplate(WechatEventContext ctx)
    {
        var fromChannel = EvaluateCandidate(ReadMultiNewsTemplate(ctx.Channel?.Extra), "Channel.Extra[\"news_reply\"]");
        if (fromChannel is not null) return fromChannel;

        var fromGlobal = EvaluateCandidate(_replyOptions?.Value.DefaultNewsReplyTemplate, "DefaultNewsReplyTemplate");
        if (fromGlobal is not null) return fromGlobal;

        return _replyOptions?.Value.EnableBuiltInTestTemplate == true ? BuiltInTestTemplate : null;
    }

    /// <summary>候选模板校验：null / 空壳 / 无效 → Warning + null（继续下级）；显式 disabled / 有效 → 原样返回。</summary>
    private NewsReplyTemplateV2? EvaluateCandidate(NewsReplyTemplateV2? template, string source)
    {
        if (template is null) return null;

        // 空壳判定：配置段存在但未命中任何 snake_case 键（典型 = 旧 PascalCase 键/拼写错误，.NET 10 属性绑定静默产出全 null）
        if (template.Enabled is null && template.Articles is null && template.TtlSeconds is null)
        {
            _logger.LogWarning(
                "微信图文模板配置未绑定任何有效键（来源 {Source}）——请检查配置键须为 snake_case（enabled/articles/ttl_seconds，每篇 title/description/link/pic_url；PascalCase 不再绑定，见 v0.21.0 BD-008）；已按未配置处理并继续下级模板链",
                source);
            return null;
        }

        if (template.Enabled == false)
            return template;   // 显式关闭：静默不回复（Oracle P0-2——不回落下级）

        if (template.Enabled == true && template.Articles is { Count: > 0 })
            return template;

        _logger.LogWarning(
            "微信图文模板配置无效（来源 {Source}：enabled 非 true 或 articles 为空/未绑定）——已按未配置处理并继续下级模板链（v0.21.0 BD-008）",
            source);
        return null;
    }

    /// <summary>内置测试模板判定（ReferenceEquals 精确比对——唯一内置静态实例，防同名模板误判）。</summary>
    private static bool IsBuiltInTestTemplate(NewsReplyTemplateV2 template)
        => ReferenceEquals(template, BuiltInTestTemplate);

    /// <summary>内置测试图文模板（开发期 <see cref="WechatEventReplyOptions.EnableBuiltInTestTemplate"/> 门控——
    /// 模板链①②均空时回退；标题"链路测试·{text}"（{text} = 用户文本原文，事件类无正文回退 {type}——v0.16.1 动态化），
    /// link 含 <c>{ticket}</c> 签票占位、pic_url 空 = 图片不存在）。</summary>
    private static readonly NewsReplyTemplateV2 BuiltInTestTemplate = new(
        Enabled: true,
        Articles:
        [
            new NewsReplyArticle(
                Title: "链路测试·{text}",
                Description: "点击验证完整回复链路（{text}）",
                Link: "{ticket}",
                PicUrl: null),
        ],
        TtlSeconds: null);

    /// <summary>
    /// 多图文模板读取（<c>Channel.Extra["news_reply"]</c> JSON——<see cref="NewsReplyTemplateV2"/>；
    /// <b>缺失/损坏 → null</b>，Oracle P0-2 统一语义——不回退内置模板、不拦截业务 handler；
    /// <c>enabled=false</c> 由调用方判定）。
    /// </summary>
    private static NewsReplyTemplateV2? ReadMultiNewsTemplate(IReadOnlyDictionary<string, string?>? extra)
    {
        if (extra is null || !extra.TryGetValue(NewsReplyTemplateKey, out var raw) || string.IsNullOrWhiteSpace(raw))
            return null;
        try
        {
            return JsonSerializer.Deserialize<NewsReplyTemplateV2>(raw);
        }
        catch (JsonException)
        {
            return null;   // 配置损坏 → null（不拦截业务 handler——Oracle P0-2）
        }
    }

    /// <summary>
    /// 图文条目构建——<see cref="NewsReplyTemplateV2.Articles"/> 数组（多图文，微信上限 8 篇——
    /// <c>Take(8)</c> 钳制；调用方已校验非空）。
    /// 占位符替换逐篇应用（需求 B 6 参重载：<c>{ticket}</c> → <paramref name="ticketUrl"/>（完整 URL）、
    /// <c>{ticket_value}</c> → <paramref name="ticketValue"/>（裸票，同票双形态）；可空 → 空串替换；
    /// Q1 类型可区分（v0.16.0）：新增 <c>{msg_type}</c>/<c>{event}</c> 占位符 + 合并占位符 <c>{type}</c>（按 MsgType 分流——事件消息显示 Event（CLICK/VIEW 等），普通消息显示 MsgType（text/image 等））——内置"链路测试"卡片标题可体现触发源（如 <c>链路测试·CLICK</c>/<c>链路测试·text</c>），业务模板同受益）。
    /// </summary>
    private static IReadOnlyList<EventReplyNewsArticle> BuildArticles(NewsReplyTemplateV2 template, WechatEventContext ctx,
        string? ticketUrl, string? ticketValue)
    {
        // {text} 回退 {type}：事件类消息无用户正文，回退触发源值防空后缀（"链路测试·CLICK" 可读）
        string Render(string? text)
        {
            var typeValue = string.Equals(ctx.MsgType, "event", StringComparison.OrdinalIgnoreCase)
                ? ctx.Event ?? ctx.MsgType ?? string.Empty
                : ctx.MsgType ?? string.Empty;
            var userText = string.IsNullOrWhiteSpace(ctx.Content)
                ? typeValue
                : ctx.Content.Trim();

            return ReplacePlaceholders(text ?? string.Empty, ctx.UId, ctx.OpenId, ctx.ChannelId, ticketUrl, ticketValue)
                .Replace("{msg_type}", ctx.MsgType ?? string.Empty)
                .Replace("{event}", ctx.Event ?? string.Empty)
                .Replace("{type}", typeValue)
                .Replace("{text}", userText);
        }

        return template.Articles!
            .Take(8)
            .Select(a => new EventReplyNewsArticle(
                Render(a.Title),
                Render(a.Description),
                Render(a.Link),
                a.PicUrl))
            .ToList();
    }
}
