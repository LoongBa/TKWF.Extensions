using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain;
using TKWF.Ext.AuditLogging;
using TKWF.Ext.FeatureManagement;
using TKWF.Ext.Testing.Shared;
using TKWF.Federation.WeChat;
using TKWF.Federation.WeChat.MessageGateway;

using TKWF.Ext.Federation;

namespace TKWF.Ext.WeChatOperations.Tests;

/// <summary>
/// 消息业务总开关测试（DMP-Lite 5.8——<see cref="WeChatOperationsOptions.MessageBusinessEnabled"/>）：
/// 默认 true 既有行为零回归（关键词回复照常）/ 关闭（false）本地回复停发——text 返回维护提示
/// （<see cref="WeChatOperationsOptions.DefaultReplyText"/> 兜底文案）、subscribe 不再出欢迎语 /
/// <b>转发网关不受控</b>——总开关关闭但网关 <see cref="IWeChatMessageRouter.RouteAsync"/> 先行仍转发生效
/// （AsyncCopy 命中 → 转发日志 Queued 落库——网关先行于总开关判定，handler 首行挂载序）。
/// <para>生产路径：<c>user.Use&lt;WeChatOperationsReplyHandler&gt;()</c> NoAop 直建（守卫工厂 ctor 帧内供给
/// IDomainUser + IOptions 从 DI 解析——<see cref="WeChatOperationsTestHost.ConfigureOperationsOptions"/> 编程覆盖）；
/// 总开关每测试独立宿主（<c>ConfigureOperationsOptions</c> 逐宿主注入——无静态污染）。</para>
/// </summary>
[Collection(GatewayStaticStateCollection.Name)]
public class MessageBusinessSwitchTests : WeChatOperationsTestHost
{
    private const string ChA = "ch-switch";
    private const string OpenId = "openid-switch";
    private const string MaintenanceText = "系统维护中，请稍后再试。";

    // ═══════════════════ 默认 true（既有行为零回归） ═══════════════════

    /// <summary>默认开关（不配置）MessageBusinessEnabled=true → 关键词回复照常（既有行为零回归）。</summary>
    [Fact]
    public async Task Default_True_KeywordReply_ZeroRegression()
    {
        using var _ = this;
        var (_, user) = BindScope();
        await SeedReplyRuleAsync(user, ChA, WeChatReplySceneTypes.Keyword, triggerKey: "你好", matchMode: 1, replyText: "你好呀！");

        var reply = await HandlerFor(user).HandleAsync(Ctx(("msg_type", "text"), ("content", "你好"),
            ("from_user_name", OpenId), ("channel_id", ChA)), CancellationToken.None);

        Assert.NotNull(reply);
        Assert.Contains("<Content><![CDATA[你好呀！]]></Content>", reply!.Content);
    }

    // ═══════════════════ 关闭（本地回复停发） ═══════════════════

    /// <summary>开关关闭 → text 消息本地回复停发——返回维护提示（DefaultReplyText 兜底文案），关键词规则不再回复。</summary>
    [Fact]
    public async Task Disabled_TextMessage_MaintenanceReply_KeywordNotReplied()
    {
        ConfigureOperationsOptions = o => { o.MessageBusinessEnabled = false; o.DefaultReplyText = MaintenanceText; };
        using var _ = this;
        var (_, user) = BindScope();
        await SeedReplyRuleAsync(user, ChA, WeChatReplySceneTypes.Keyword, triggerKey: "你好", matchMode: 1, replyText: "你好呀！");

        var reply = await HandlerFor(user).HandleAsync(Ctx(("msg_type", "text"), ("content", "你好"),
            ("from_user_name", OpenId), ("channel_id", ChA)), CancellationToken.None);

        // 本地回复停发 → 统一维护提示；关键词规则文案不再出现
        Assert.NotNull(reply);
        Assert.Contains($"<Content><![CDATA[{MaintenanceText}]]></Content>", reply!.Content);
        Assert.DoesNotContain("你好呀！", reply.Content);
    }

    /// <summary>开关关闭 → subscribe 事件不再出欢迎语（欢迎语规则文案不回复——统一维护提示）。</summary>
    [Fact]
    public async Task Disabled_SubscribeEvent_NoWelcomeReply()
    {
        ConfigureOperationsOptions = o => { o.MessageBusinessEnabled = false; o.DefaultReplyText = MaintenanceText; };
        using var _ = this;
        var (_, user) = BindScope();
        await SeedReplyRuleAsync(user, ChA, WeChatReplySceneTypes.Subscribe, replyText: "欢迎关注本公众号！");

        var reply = await HandlerFor(user).HandleAsync(Ctx(("msg_type", "event"), ("event", "subscribe"),
            ("from_user_name", OpenId), ("channel_id", ChA)), CancellationToken.None);

        Assert.NotNull(reply);
        Assert.Contains($"<Content><![CDATA[{MaintenanceText}]]></Content>", reply!.Content);
        Assert.DoesNotContain("欢迎关注本公众号！", reply.Content);   // 欢迎语不再出
    }

    // ═══════════════════ 转发网关不受控 ═══════════════════

    /// <summary>总开关关闭但网关先行：handler 首行 <see cref="IWeChatMessageRouter.RouteAsync"/> 仍执行——
    /// AsyncCopy 规则命中 → 转发日志 Queued 落库（网关先行于总开关判定，不受控）；随后总开关判定 →
    /// 本地回复停发返回维护提示（双断言：转发仍生效 + 本地停发）。</summary>
    [Fact]
    public async Task Disabled_GatewayStillForwards_AsyncCopyQueuedPersisted()
    {
        ConfigureOperationsOptions = o => { o.MessageBusinessEnabled = false; o.DefaultReplyText = MaintenanceText; };
        ConfigureGatewayOptions = o => o.GatewayEnabled = true;
        using var _ = this;
        var (provider, user) = BindScope();
        ResetGatewayEnabledOverride();
        var epId = await SeedEndpointAsync(user, ChA, "copy-ep", "https://down.example.com");
        await SeedRouteRuleAsync(user, ChA, WeChatMessageForwardModes.AsyncCopy, endpointId: epId, msgType: "text", matchMode: WeChatMessageMatchModes.None);

        var reply = await HandlerFor(user).HandleAsync(Ctx(("msg_type", "text"), ("content", "异步抄送"),
            ("from_user_name", OpenId), ("channel_id", ChA),
            ("__decrypted_xml", WeChatOperationsTestSupport.WxXml(("MsgType", "text"), ("Content", "异步抄送"),
                ("MsgId", "m-switch"), ("CreateTime", "1730000000")))), CancellationToken.None);

        // ① 网关先行不受控——AsyncCopy 命中 → 转发日志 Queued 落库（EnqueueAsync 首步）
        var queued = await provider.GetRequiredService<IFreeSql>().Select<MessageForwardLogEntity>()
            .Where(l => l.ChannelId == ChA && l.Status == WeChatMessageForwardLogStatus.Queued)
            .FirstAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(queued);
        Assert.Equal(epId, queued!.DownstreamEndpointId);
        Assert.Equal(WeChatMessageForwardModes.AsyncCopy, queued.ForwardMode);
        Assert.Equal("m-switch", queued.MsgId);

        // ② 总开关关闭 → 本地回复停发（维护提示兜底）
        Assert.NotNull(reply);
        Assert.Contains($"<Content><![CDATA[{MaintenanceText}]]></Content>", reply!.Content);
    }

    // ═══════════════════ V0.11.0 T40 受控读写门面 ═══════════════════

    /// <summary>默认态：Global 层无存值 → Effective=true / DbValue=null / OptionsOverride=false。</summary>
    [Fact]
    public async Task Facade_Default_EffectiveTrue_NoDbValue()
    {
        using var _ = this;
        var (_, user) = BindScope();

        var state = await user.Use<IMessageBusinessService>().GetMessageBusinessAsync(TestContext.Current.CancellationToken);

        Assert.True(state.EffectiveEnabled);
        Assert.True(state.OptionsEnabled);
        Assert.Null(state.DbValue);
        Assert.False(state.OptionsOverride);
    }

    /// <summary>Set(false) → Global 行落库 + 门面读一致 + handler 实际行为一致（文本消息维护提示）。</summary>
    [Fact]
    public async Task Facade_SetFalse_PersistsGlobalRow_AndHandlerParity()
    {
        ConfigureOperationsOptions = o => o.DefaultReplyText = MaintenanceText;
        using var _ = this;
        var (provider, user) = BindScope();
        await SeedReplyRuleAsync(user, ChA, WeChatReplySceneTypes.Keyword, triggerKey: "你好", matchMode: 1, replyText: "你好呀！");

        var state = await user.Use<IMessageBusinessService>()
            .SetMessageBusinessEnabledAsync(new SetMessageBusinessEnabledRequest(false), TestContext.Current.CancellationToken);

        Assert.False(state.EffectiveEnabled);
        Assert.False(state.DbValue);
        Assert.False(state.OptionsOverride);

        var row = await provider.GetRequiredService<IFreeSql>().Select<FeatureValueEntity>()
            .Where(v => v.Name == WeChatOperationsFeatureNames.MessageBusiness && v.ProviderName == FeatureProviders.Global)
            .FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal("false", row.Value);

        var reply = await HandlerFor(user).HandleAsync(Ctx(("msg_type", "text"), ("content", "你好"),
            ("from_user_name", OpenId), ("channel_id", ChA)), CancellationToken.None);
        Assert.NotNull(reply);
        Assert.Contains($"<Content><![CDATA[{MaintenanceText}]]></Content>", reply!.Content);
    }

    /// <summary>Options 硬关 + Set(true) → DB 写 true 但不生效，OptionsOverride 如实回显。</summary>
    [Fact]
    public async Task Facade_OptionsHardOff_SetTrue_NotEffective_OptionsOverrideTrue()
    {
        ConfigureOperationsOptions = o => o.MessageBusinessEnabled = false;
        using var _ = this;
        var (_, user) = BindScope();

        var state = await user.Use<IMessageBusinessService>()
            .SetMessageBusinessEnabledAsync(new SetMessageBusinessEnabledRequest(true), TestContext.Current.CancellationToken);

        Assert.True(state.DbValue);
        Assert.False(state.EffectiveEnabled);
        Assert.True(state.OptionsOverride);
    }

    /// <summary>读语义锁定 Global 层：User 层历史值（绕过写侧校验直写 DataService 造数）不影响门面状态。</summary>
    [Fact]
    public async Task Facade_Read_IgnoresNonGlobalLayers()
    {
        using var _ = this;
        var (_, user) = BindScope();
        await SeedMessageBusinessLayerAsync(user, "false", FeatureProviders.User, "user-42");

        var state = await user.Use<IMessageBusinessService>().GetMessageBusinessAsync(TestContext.Current.CancellationToken);

        Assert.Null(state.DbValue);
        Assert.True(state.EffectiveEnabled);
    }

    /// <summary>审计：注册 IBusinessAuditWriter → 写开关产生一条业务审计（Actor/Target/Before/After）。</summary>
    [Fact]
    public async Task Facade_Set_WritesBusinessAudit()
    {
        var writer = new RecordingBusinessAuditWriter();
        ConfigureExtraServices = s =>
        {
            s.AddSingleton<IBusinessAuditWriter>(writer);
            s.AddSingleton<IBusinessAuditWriterAvailability, TestBusinessAuditWriterAvailability>();
        };
        using var _ = this;
        var (_, user) = BindScope();

        await user.Use<IMessageBusinessService>()
            .SetMessageBusinessEnabledAsync(new SetMessageBusinessEnabledRequest(true), TestContext.Current.CancellationToken);

        var entry = Assert.Single(writer.Entries);
        Assert.Equal(WeChatOperationsFeatureNames.MessageBusiness, entry.Target.TargetId);
        Assert.Equal(AuditActionType.Configured, entry.ActionType);
        Assert.Equal(AuditActorType.User, entry.Actor.Type);
        Assert.Equal("user-42", entry.Actor.Id);
        Assert.Null(entry.Before);
        Assert.Equal("true", entry.After);
    }

    /// <summary>审计严格失败 → 写端点抛错且开关写入补偿恢复（不留下未审计变更）。</summary>
    [Fact]
    public async Task Facade_AuditStrictFailure_RestoresSwitchWrite()
    {
        var writer = new RecordingBusinessAuditWriter { ThrowOnStrict = true };
        ConfigureExtraServices = s =>
        {
            s.AddSingleton<IBusinessAuditWriter>(writer);
            s.AddSingleton<IBusinessAuditWriterAvailability, TestBusinessAuditWriterAvailability>();
        };
        using var _ = this;
        var (_, user) = BindScope();
        var service = user.Use<IMessageBusinessService>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetMessageBusinessEnabledAsync(
            new SetMessageBusinessEnabledRequest(false), TestContext.Current.CancellationToken));

        var state = await service.GetMessageBusinessAsync(TestContext.Current.CancellationToken);
        Assert.Null(state.DbValue);
        Assert.True(state.EffectiveEnabled);
    }

    /// <summary>未启用 AuditLogging（writer 未注册）→ 写开关不抛、状态生效（WARN 留痕）。</summary>
    [Fact]
    public async Task Facade_NoAuditWriter_DoesNotThrow()
    {
        using var _ = this;
        var (_, user) = BindScope();

        var state = await user.Use<IMessageBusinessService>()
            .SetMessageBusinessEnabledAsync(new SetMessageBusinessEnabledRequest(false), TestContext.Current.CancellationToken);

        Assert.False(state.EffectiveEnabled);
    }

    /// <summary>handler 忽略非 Global 层（定义级 AllowedProviders=["Global"]）——User 层历史值（直写 DataService 造数）不影响实际回复。</summary>
    [Fact]
    public async Task Handler_IgnoresNonGlobalLayers()
    {
        ConfigureOperationsOptions = o => o.DefaultReplyText = MaintenanceText;
        using var _ = this;
        var (_, user) = BindScope();
        await SeedReplyRuleAsync(user, ChA, WeChatReplySceneTypes.Keyword, triggerKey: "你好", matchMode: 1, replyText: "你好呀！");
        await SeedMessageBusinessLayerAsync(user, "false", FeatureProviders.User, "user-42");

        var reply = await HandlerFor(user).HandleAsync(Ctx(("msg_type", "text"), ("content", "你好"),
            ("from_user_name", OpenId), ("channel_id", ChA)), CancellationToken.None);

        Assert.NotNull(reply);
        Assert.Contains("<Content><![CDATA[你好呀！]]></Content>", reply!.Content);
        Assert.DoesNotContain(MaintenanceText, reply.Content);
    }

    /// <summary>干扰态 parity：Global=false + User 层 true → 门面 Effective=false 且 handler 维护提示（Global 单一权威）。</summary>
    [Fact]
    public async Task Handler_GlobalFalse_UserLayerTrue_StillMaintenance_Parity()
    {
        ConfigureOperationsOptions = o => o.DefaultReplyText = MaintenanceText;
        using var _ = this;
        var (_, user) = BindScope();
        await SeedReplyRuleAsync(user, ChA, WeChatReplySceneTypes.Keyword, triggerKey: "你好", matchMode: 1, replyText: "你好呀！");
        await user.Use<IMessageBusinessService>()
            .SetMessageBusinessEnabledAsync(new SetMessageBusinessEnabledRequest(false), TestContext.Current.CancellationToken);
        await SeedMessageBusinessLayerAsync(user, "true", FeatureProviders.User, "user-42");

        var state = await user.Use<IMessageBusinessService>().GetMessageBusinessAsync(TestContext.Current.CancellationToken);
        var reply = await HandlerFor(user).HandleAsync(Ctx(("msg_type", "text"), ("content", "你好"),
            ("from_user_name", OpenId), ("channel_id", ChA)), CancellationToken.None);

        Assert.False(state.EffectiveEnabled);
        Assert.NotNull(reply);
        Assert.Contains($"<Content><![CDATA[{MaintenanceText}]]></Content>", reply!.Content);
    }

    /// <summary>定义形状锁：MessageBusiness 定义声明 <c>AllowedProviders</c> 仅 Global（读侧强制 Global 的前提）。</summary>
    [Fact]
    public async Task Definition_DeclaresGlobalOnlyAllowedProviders()
    {
        using var _ = this;
        var (_, user) = BindScope();

        var definitions = await user.Use<IFeatureManager>().GetDefinitionsAsync(TestContext.Current.CancellationToken);
        var definition = Assert.Single(definitions, d => d.Name == WeChatOperationsFeatureNames.MessageBusiness);

        Assert.NotNull(definition.AllowedProviders);
        Assert.Equal(new[] { FeatureProviders.Global }, definition.AllowedProviders);
    }

    // ═══════════════════ v0.5.0 写侧校验（FeatureManagement fail-closed） ═══════════════════

    /// <summary>写侧拒绝非 Global 层（User/Role/Tenant）→ FEATURE_PROVIDER_NOT_ALLOWED 且无行落库；Global 允许。</summary>
    [Fact]
    public async Task Write_NonGlobalLayers_ThrowsProviderNotAllowed_GlobalAllowed()
    {
        using var _ = this;
        var (_, user) = BindScope();
        var manager = user.Use<IFeatureManager>();

        foreach (var (provider, key) in new[]
                 {
                     (FeatureProviders.User, "user-42"),
                     (FeatureProviders.Role, "admin"),
                     (FeatureProviders.Tenant, "1"),
                 })
        {
            var ex = await Assert.ThrowsAsync<FeatureManagementException>(() =>
                manager.SetValueAsync(WeChatOperationsFeatureNames.MessageBusiness, "false", provider, key,
                    TestContext.Current.CancellationToken));
            Assert.Equal(FeatureManagementErrorCodes.ProviderNotAllowed, ex.ErrorCode);
            Assert.Contains(provider, ex.Message);
        }

        Assert.Empty(await manager.GetFeatureValuesAsync(null, null, TestContext.Current.CancellationToken));

        await manager.SetValueAsync(
            WeChatOperationsFeatureNames.MessageBusiness, "false", FeatureProviders.Global, null,
            TestContext.Current.CancellationToken);
        var row = Assert.Single(await manager.GetFeatureValuesAsync(null, null, TestContext.Current.CancellationToken));
        Assert.Equal(FeatureProviders.Global, row.ProviderName);
    }

    /// <summary>写侧拒绝未注册 Provider → FEATURE_PROVIDER_UNKNOWN。</summary>
    [Fact]
    public async Task Write_UnknownProvider_ThrowsProviderUnknown()
    {
        using var _ = this;
        var (_, user) = BindScope();

        var ex = await Assert.ThrowsAsync<FeatureManagementException>(() =>
            user.Use<IFeatureManager>().SetValueAsync(
                WeChatOperationsFeatureNames.MessageBusiness, "false", "Nope", "k",
                TestContext.Current.CancellationToken));

        Assert.Equal(FeatureManagementErrorCodes.ProviderUnknown, ex.ErrorCode);
    }

    /// <summary>历史非允许层行清理通道：DeleteValueAsync 不校验 AllowedProviders。</summary>
    [Fact]
    public async Task DeleteValue_NonGlobalHistoricalRow_StillReachable()
    {
        using var _ = this;
        var (_, user) = BindScope();
        await SeedMessageBusinessLayerAsync(user, "false", FeatureProviders.User, "user-42");

        await user.Use<IFeatureManager>().DeleteValueAsync(
            WeChatOperationsFeatureNames.MessageBusiness, FeatureProviders.User, "user-42",
            TestContext.Current.CancellationToken);

        Assert.Empty(await user.Use<IFeatureManager>().GetFeatureValuesAsync(null, null, TestContext.Current.CancellationToken));
    }

    /// <summary>历史非允许层行造数（绕过 Manager 写侧校验，直写 FeatureValue DataService——仅测试模拟存量脏数据）。</summary>
    private static async Task SeedMessageBusinessLayerAsync(
        DomainUser<TestUserInfo> user, string value, string providerName, string providerKey)
    {
        await user.Use<FeatureValueEntityDataService>().SetAsync(new FeatureValueEntity
        {
            Name = WeChatOperationsFeatureNames.MessageBusiness,
            Value = value,
            ProviderName = providerName,
            ProviderKey = providerKey,
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, TestContext.Current.CancellationToken);
    }

    // ═══════════════════ 辅助 ═══════════════════

    /// <summary>测试用 Availability 标记（非守卫投影；随 fake writer 同步注册）。</summary>
    private sealed class TestBusinessAuditWriterAvailability : IBusinessAuditWriterAvailability
    {
    }

    private sealed class RecordingBusinessAuditWriter : IBusinessAuditWriter
    {
        public List<BusinessAuditEntry> Entries { get; } = new();
        public bool ThrowOnStrict { get; set; }

        public Task SaveAsync(BusinessAuditEntry entry, CancellationToken ct = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }

        public Task SaveBatchAsync(IReadOnlyList<BusinessAuditEntry> entries, CancellationToken ct = default)
        {
            Entries.AddRange(entries);
            return Task.CompletedTask;
        }

        public Task SaveStrictAsync(BusinessAuditEntry entry, CancellationToken ct = default)
        {
            if (ThrowOnStrict) throw new InvalidOperationException("audit-down");
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private static WeChatOperationsReplyHandler HandlerFor(DomainUser<TestUserInfo> user)
        => user.Use<WeChatOperationsReplyHandler>();

    /// <summary>构造事件上下文参数包（对齐 WeChatOperationsReplyHandlerTests）。</summary>
    private static TKWF.Ext.Federation.ChannelEventDispatch Ctx(params (string Key, string? Value)[] parameters)
        => WeChatOperationsTestSupport.CreateEventContext(parameters);

    /// <summary>种子回复规则（ReplyRuleEntityDataService 生产路径直写——欢迎语/关键词规则数据源）。</summary>
    private static async Task<long> SeedReplyRuleAsync(DomainUser<TestUserInfo> user, string channelId, int sceneType,
        string? triggerKey = null, int matchMode = 0, string? replyText = null)
    {
        var ds = user.Use<ReplyRuleEntityDataService>();
        var created = await ds.EntityCreateAsync(new ReplyRuleEntity
        {
            ChannelId = channelId,
            SceneType = sceneType,
            TriggerKey = triggerKey,
            MatchMode = matchMode,
            ReplyText = replyText,
            IsEnabled = true,
            SortOrder = 1,
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, TestContext.Current.CancellationToken);
        return created.Id;
    }

    /// <summary>种子网关路由规则（MessageRouteRuleEntityDataService 生产路径直写——对齐 MessageGatewayRoutingTests）。</summary>
    private static async Task<long> SeedRouteRuleAsync(DomainUser<TestUserInfo> user, string channelId, int forwardMode,
        long? endpointId = null, string? msgType = null, int matchMode = WeChatMessageMatchModes.None)
    {
        var ds = user.Use<MessageRouteRuleEntityDataService>();
        var created = await ds.EntityCreateAsync(new MessageRouteRuleEntity
        {
            ChannelId = channelId,
            MsgType = msgType,
            MatchMode = matchMode,
            ForwardMode = forwardMode,
            EndpointId = endpointId,
            IsEnabled = true,
            SortOrder = 1,
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, TestContext.Current.CancellationToken);
        return created.Id;
    }

    /// <summary>种子下游端点（DownstreamEndpointEntityDataService 生产路径直写——无鉴权端点）。</summary>
    private static async Task<long> SeedEndpointAsync(DomainUser<TestUserInfo> user, string channelId, string name, string baseUrl)
    {
        var ds = user.Use<DownstreamEndpointEntityDataService>();
        var created = await ds.EntityCreateAsync(new DownstreamEndpointEntity
        {
            ChannelId = channelId,
            Name = name,
            BaseUrl = baseUrl,
            HttpMethod = "POST",
            TimeoutSeconds = 2,
            IsEnabled = true,
            AuthType = WeChatEndpointAuthTypes.None,
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, TestContext.Current.CancellationToken);
        return created.Id;
    }
}
