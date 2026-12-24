using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKWF.Ext.WeChatChannels;
using TKWF.Ext.WeChatOperations.DTOs;
using Xunit;

namespace TKWF.Ext.WeChatOperations.Tests;

/// <summary>
/// T22 gate（2026-10-27 补，转达 DMP v0.9.21——SG2 门面聚合缺口）：<see cref="WeChatOperationsWebExtension"/>
/// 端点级黑盒冒烟——22 端点逐一断言<b>已挂载（200）+ handler→门面绑定（Fake Invoked）</b>——断链（未挂载 → 404）即测试红。
/// <para>背景：V0.4.0 曾删 WebExtension 依赖消费方 SG1b 聚合；B4（v4.10.82/83/84 referencesAspNetCore 门控）后扩展
/// 落入 ExtensionEndpointRegistrations 发射分支 → 消费方 SG2 结构性让路 → 22 端点两头落空（运行时 404）——V0.6.0
/// e770087 重建 WebExtension（DeclareEndpoints + MapGenerated + ExtensionModule 前缀）修复。此测试锁定该修复：
/// 端点挂载断链必须炸测试（此前 143 例门面单测全绿不覆盖 HTTP 端点 → 断链静默）。</para>
/// <para>认证语义：生成端点全 <c>RequireAuthorization()</c>；宿主 <c>HttpAuth.ExcludedPathPrefixes</c> 排除 /api
/// （对齐 AuthCenter 先例——401 fail-closed 归框架 HttpAuthentication 中间件测试域，非本扩展责任）。</para>
/// <para>前缀断言：<c>[assembly: ExtensionModule("WeChatOperations","wechat-ops")]</c> + RestBasePath 缺省 /api
/// → 组 = /api/wechat-ops（= <see cref="WeChatOperationsEndpointHost.Url"/> 常量）。</para>
/// </summary>
public sealed class WeChatOperationsWebExtensionTests
{
    private const string ChannelId = "wechat-mp-main";

    // ═══════════════════ 运营端点（7 门面） ═══════════════════
    // ⚠️ V0.9.0 拆分（2026-11-05）：GetChannels/PostChannels 端点随通道面下沉 WeChatChannels——
    //    运营 WebExtension 不再挂载 IChannelConfigService（MapGenerated 行移除）；通道端点为**非 Web 形态**
    //    （RestRoute 全段 `/wechat-channels/channels`——消费方 SG2 按 ADR47 生成控制器，URL = /api/wechat-channels/channels）。

[Fact]
    public async Task GetMenu_ReturnsCurrent_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url($"/channels/{ChannelId}/menu"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Menu.GetCurrentInvoked);
    }

    [Fact]
    public async Task PostMenu_PublishRequest_Binds_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.PostAsJsonAsync(WeChatOperationsEndpointHost.Url($"/channels/{ChannelId}/menu"),
            new PublishMenuRequest("""{"button":[{"type":"click","name":"测试","key":"test_key"}]}"""), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Menu.PublishInvoked);
    }

    [Fact]
    public async Task GetMenuVersions_ReturnsList_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url($"/channels/{ChannelId}/menu/versions"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Menu.ListVersionsInvoked);
    }

    [Fact]
    public async Task PostMenuRollback_Binds_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.PostAsJsonAsync(WeChatOperationsEndpointHost.Url($"/channels/{ChannelId}/menu/rollback"),
            new RollbackMenuRequest(5), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Menu.RollbackInvoked);
    }

    [Fact]
    public async Task GetRules_ReturnsList_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url($"/channels/{ChannelId}/rules?scene_type=2"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.ReplyRule.ListInvoked);
    }

    [Fact]
    public async Task PostRules_EntityBody_Binds_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.PostAsJsonAsync(WeChatOperationsEndpointHost.Url("/rules"),
            new { ChannelId, SceneType = 2, TriggerKey = "优惠", Content = "欢迎", IsEnabled = true }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.ReplyRule.SaveInvoked);
    }

    [Fact]
    public async Task DeleteRule_ReturnsOk_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.DeleteAsync(WeChatOperationsEndpointHost.Url("/rules/7"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.ReplyRule.DeleteInvoked);
    }

    [Fact]
    public async Task GetMessageBusiness_ReturnsState_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url("/message-business"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.MessageBusiness.GetInvoked);
    }

    [Fact]
    public async Task PostMessageBusiness_RequestBinds_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.PostAsJsonAsync(WeChatOperationsEndpointHost.Url("/message-business"),
            new SetMessageBusinessEnabledRequest(false), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.MessageBusiness.SetInvoked);
        Assert.False(WeChatOperationsEndpointHost.MessageBusiness.LastEnabled);
    }

    [Fact]
    public async Task GetMaterials_ReturnsList_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url("/materials?kind=1"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Material.ListInvoked);
    }

    [Fact]
    public async Task PostMaterials_EntityBody_Binds_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.PostAsJsonAsync(WeChatOperationsEndpointHost.Url("/materials"),
            new { Name = "促销图文", Kind = 2 }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Material.SaveInvoked);
    }

    [Fact]
    public async Task GetSubscriptionStats_ReturnsTrend_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url($"/channels/{ChannelId}/subscription-stats?from=2026-10-01&to=2026-10-31&source="), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.SubscriptionStat.TrendInvoked);
    }

    [Fact]
    public async Task GetSubscriptionStatsSummary_ReturnsSummary_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url($"/channels/{ChannelId}/subscription-stats/summary?from=2026-10-01&to=2026-10-31&source="), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.SubscriptionStat.SummaryInvoked);
    }

    [Fact]
    public async Task GetLogsInteractions_ReturnsList_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url($"/channels/{ChannelId}/logs/interactions?openId=u-1&triggerType=2"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.LogQuery.InteractionsInvoked);
    }

    [Fact]
    public async Task GetLogsPublishes_ReturnsList_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url($"/channels/{ChannelId}/logs/publishes"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.LogQuery.PublishesInvoked);
    }

    [Fact]
    public async Task GetStatus_ReturnsSummary_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url($"/channels/{ChannelId}/status"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Status.Invoked);
    }

    /// <summary>E1：运营通道目录端点 GET /api/wechat-ops/channels 已挂载并返回瘦 DTO 列表（200）。</summary>
    [Fact]
    public async Task GetChannels_Catalog_ReturnsList_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url("/channels"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Catalog.ListInvoked);
        var body = await resp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("wechat-mp-main", body);
        Assert.Contains("Db", body);
    }

    // ═══════════════════ 网关端点（1 门面 9 端点） ═══════════════════

    [Fact]
    public async Task GetGatewayRules_ReturnsList_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url("/gateway/rules?channelId=wechat-mp-main&msgType=text&eventType="), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Gateway.ListRulesInvoked);
    }

    [Fact]
    public async Task PostGatewayRules_EntityBody_Binds_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.PostAsJsonAsync(WeChatOperationsEndpointHost.Url("/gateway/rules"),
            new { ChannelId, Name = "路由规则", MsgType = "text", MatchMode = 1, TriggerKey = "优惠" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Gateway.SaveRuleInvoked);
    }

    [Fact]
    public async Task DeleteGatewayRule_Returns200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.DeleteAsync(WeChatOperationsEndpointHost.Url("/gateway/rules/11"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Gateway.DeleteRuleInvoked);
    }

    [Fact]
    public async Task GetGatewayEndpoints_ReturnsList_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url("/gateway/endpoints?channelId=wechat-mp-main"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Gateway.ListEndpointsInvoked);
    }

    [Fact]
    public async Task PostGatewayEndpoints_SaveEndpointRequest_Binds_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.PostAsJsonAsync(WeChatOperationsEndpointHost.Url("/gateway/endpoints"),
            new SaveEndpointRequest(0, ChannelId, "下游A", "https://downstream.example.com/webhook", null, "POST", 2, true, 0, "plain-token", 3, null), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Gateway.SaveEndpointInvoked);
    }

    [Fact]
    public async Task DeleteGatewayEndpoint_Returns200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.DeleteAsync(WeChatOperationsEndpointHost.Url("/gateway/endpoints/13"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Gateway.DeleteEndpointInvoked);
    }

    [Fact]
    public async Task GetGatewayStatus_ReturnsStatus_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url("/gateway/status"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Gateway.StatusInvoked);
    }

    [Fact]
    public async Task PostGatewayEnabled_Binds_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.PostAsJsonAsync(WeChatOperationsEndpointHost.Url("/gateway/enabled"),
            new SetGatewayEnabledRequest(true), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Gateway.SetEnabledInvoked);
    }

    [Fact]
    public async Task GetGatewayForwardLogs_ReturnsList_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url($"/gateway/forward-logs?channelId={ChannelId}"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.Gateway.ForwardLogsInvoked);
    }

    // ═══════════════════ WO-1：运营配置面 10 端点（/ops-config/*） ═══════════════════

    /// <summary>WO-1 路由断言：5 域 × GET/PUT 共 10 个 [ApiExpose] 相对路由 + 动词逐条锁定（防 Route 常量漂移）。</summary>
    [Theory]
    [InlineData(nameof(IOperationsConfigService.GetArticleReplyAsync), "/ops-config/article-reply", "GET")]
    [InlineData(nameof(IOperationsConfigService.SaveArticleReplyAsync), "/ops-config/article-reply", "PUT")]
    [InlineData(nameof(IOperationsConfigService.GetReplyTextAsync), "/ops-config/reply-text", "GET")]
    [InlineData(nameof(IOperationsConfigService.SaveReplyTextAsync), "/ops-config/reply-text", "PUT")]
    [InlineData(nameof(IOperationsConfigService.GetDegradeAsync), "/ops-config/degrade", "GET")]
    [InlineData(nameof(IOperationsConfigService.SaveDegradeAsync), "/ops-config/degrade", "PUT")]
    [InlineData(nameof(IOperationsConfigService.GetWeakIdentityAsync), "/ops-config/weak-identity", "GET")]
    [InlineData(nameof(IOperationsConfigService.SaveWeakIdentityAsync), "/ops-config/weak-identity", "PUT")]
    [InlineData(nameof(IOperationsConfigService.GetTicketAsync), "/ops-config/ticket", "GET")]
    [InlineData(nameof(IOperationsConfigService.SaveTicketAsync), "/ops-config/ticket", "PUT")]
    public void OpsConfig_ApiExpose_RouteAndVerb(string methodName, string route, string verb)
    {
        var expose = typeof(IOperationsConfigService).GetMethod(methodName)!
            .GetCustomAttribute<ApiExposeAttribute>();

        Assert.NotNull(expose);
        Assert.Equal(route, expose!.RestRoute);
        Assert.Equal(verb, expose.RestMethod);
    }

    /// <summary>WO-1 代表冒烟①：GET /ops-config/article-reply 已挂载（非 404）且 handler→门面绑定（Fake Invoked）。</summary>
    [Fact]
    public async Task GetOpsConfigArticleReply_ReturnsNull_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url("/ops-config/article-reply"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.OpsConfig.GetArticleReplyInvoked);
    }

    /// <summary>WO-1 代表冒烟②：PUT /ops-config/reply-text 绑定 SaveOpsConfigReplyTextRequest body + handler→门面绑定。</summary>
    [Fact]
    public async Task PutOpsConfigReplyText_BindsRequest_200()
    {
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var request = new SaveOpsConfigReplyTextRequest("服务暂停中", "感谢关注", 7);
        var resp = await client.PutAsJsonAsync(WeChatOperationsEndpointHost.Url("/ops-config/reply-text"), request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(WeChatOperationsEndpointHost.OpsConfig.SaveReplyTextInvoked);
        Assert.Equal(request, WeChatOperationsEndpointHost.OpsConfig.LastReplyTextRequest);
    }

    // ═══════════════════ 负向/边界 ═══════════════════

    [Fact]
    public async Task UnknownRoute_Returns404()
    {
        // 路由确实来自生成端点（非全放行兜底）——未知路径必须 404，证明冒烟有效
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.GetAsync(WeChatOperationsEndpointHost.Url("/channels/wechat-mp-main/does-not-exist"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }

    [Fact]
    public async Task RouteAsync_NotExposed_RouteThroughGateway404OrKnownRoutesOnly()
    {
        // RouteAsync 为进程内编排入口（V0.10.0 撤出契约面：IWeChatMessageRouter 非 wire 契约 +
        //   类方法 [GenerateIgnore] 阻断 B4 默认暴露）——无 /gateway/route 端点；断言该子路径 404（弱门——
        //   端点总表面 32 条中无 gateway/route 由生成物 grep 守卫，见迭代验证清单）
        var client = WeChatOperationsEndpointHost.Server.CreateClient();
        var resp = await client.PostAsync(WeChatOperationsEndpointHost.Url("/gateway/route"), new StringContent("{}", System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }
}
