using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKWF.Federation.WeChat.MessageGateway;

namespace TKWF.Ext.WeChatOperations.Tests;

/// <summary>
/// V0.11.0 T40 P2：查询过滤器行为测试（读路径）——<see cref="IMessageGatewayService.ListForwardLogsAsync"/>
/// 的 <c>msgId</c>/<c>forwardLogId</c> 与 <see cref="ILogQueryService.ListInteractionsAsync"/> 的 <c>msgId</c>；
/// 同时锁定「无参不过滤」回归与「不匹配 → 空列表」形状。
/// </summary>
public class T40QueryFilterTests : WeChatOperationsTestHost
{
    private const string ChA = "ch-t40-filter";

    [Fact]
    public async Task ForwardLogs_FiltersByMsgIdAndForwardLogId_AndUnfilteredByDefault()
    {
        using var _ = this;
        var (_, user) = BindScope();
        var ds = user.Use<MessageForwardLogEntityDataService>();
        var first = await ds.EntityCreateAsync(NewForwardLog("m-1"), TestContext.Current.CancellationToken);
        var second = await ds.EntityCreateAsync(NewForwardLog("m-2"), TestContext.Current.CancellationToken);
        var svc = user.Use<IMessageGatewayService>();

        var all = await svc.ListForwardLogsAsync(ChA, ct: TestContext.Current.CancellationToken);
        var byMsg = await svc.ListForwardLogsAsync(ChA, msgId: "m-1", ct: TestContext.Current.CancellationToken);
        var byId = await svc.ListForwardLogsAsync(ChA, forwardLogId: second.Id, ct: TestContext.Current.CancellationToken);
        var missing = await svc.ListForwardLogsAsync(ChA, msgId: "m-none", ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, all.Count);
        Assert.Equal(first.Id, Assert.Single(byMsg).Id);
        Assert.Equal(second.Id, Assert.Single(byId).Id);
        Assert.Empty(missing);
    }

    [Fact]
    public async Task Interactions_FiltersByMsgId_AndUnfilteredByDefault()
    {
        using var _ = this;
        var (_, user) = BindScope();
        var ds = user.Use<InteractionLogEntityDataService>();
        await ds.EntityCreateAsync(NewInteraction("m-1"), TestContext.Current.CancellationToken);
        await ds.EntityCreateAsync(NewInteraction("m-2"), TestContext.Current.CancellationToken);
        var svc = user.Use<ILogQueryService>();

        var all = await svc.ListInteractionsAsync(ChA, ct: TestContext.Current.CancellationToken);
        var byMsg = await svc.ListInteractionsAsync(ChA, msgId: "m-2", ct: TestContext.Current.CancellationToken);
        var missing = await svc.ListInteractionsAsync(ChA, msgId: "m-none", ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, all.Count);
        Assert.Equal("m-2", Assert.Single(byMsg).MsgId);
        Assert.Empty(missing);
    }

    private static MessageForwardLogEntity NewForwardLog(string msgId) => new()
    {
        ChannelId = ChA,
        MsgId = msgId,
        FromUserName = "openid-t40",
        MessageType = "text",
        ForwardMode = WeChatMessageForwardModes.AsyncCopy,
        Status = WeChatMessageForwardLogStatus.Queued,
        CreateTime = DateTime.UtcNow,
        UpdateTime = DateTime.UtcNow,
    };

    private static InteractionLogEntity NewInteraction(string msgId) => new()
    {
        ChannelId = ChA,
        OpenId = "openid-t40",
        MsgTime = DateTime.UtcNow,
        MsgType = "text",
        MsgId = msgId,
        TriggerType = 2,
        CreateTime = DateTime.UtcNow,
        UpdateTime = DateTime.UtcNow,
    };
}
