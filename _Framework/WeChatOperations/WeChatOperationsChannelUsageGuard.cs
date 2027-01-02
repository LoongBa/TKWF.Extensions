using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.WeChatChannels;

namespace TKWF.Ext.WeChatOperations;

/// <summary>
/// 通道在用守卫实现（WeChatOperations 侧；V0.3.0 结构化）——检查运营<b>有效配置</b>是否引用该通道，返回
/// 回复规则 / 菜单内容（快照 <c>MenuJson</c> 非空）/ 网关路由规则 / 下游端点四类结构化计数项
/// （Domain=WeChatOperations；Count&gt;0 才返回）。
/// <para><b>显式放行（不门禁）</b>：菜单版本（回滚历史）、交互/发布/转发日志、幂等键（历史/瞬态）不计入——
/// 避免已下线通道永不可清理。菜单快照按内容判定（空 MenuJson/已清空菜单放行）。</para>
/// <para>经 <c>TryAddEnumerableConstructible&lt;IChannelUsageGuard, X&gt;()</c> 注册。</para>
/// </summary>
[DiContractIgnore]
internal sealed class WeChatOperationsChannelUsageGuard : DomainServiceBase, IChannelUsageGuard
{
    public WeChatOperationsChannelUsageGuard(IDomainUser user) : base(user) { }

    /// <inheritdoc />
    public async Task<ChannelUsageReport> CheckAsync(string channelId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(channelId))
            return ChannelUsageReport.Empty;

        var items = new List<ChannelUsageItem>();

        var replyRuleCount = await User.Use<ReplyRuleEntityDataService>().CountAsync(e => e.ChannelId == channelId, ct);
        if (replyRuleCount > 0)
            items.Add(new ChannelUsageItem("WeChatOperations", "ReplyRule", replyRuleCount, "存在回复规则"));

        var menuSnapshotCount = await User.Use<MenuSnapshotEntityDataService>().CountAsync(e => e.ChannelId == channelId && e.MenuJson != "", ct);
        if (menuSnapshotCount > 0)
            items.Add(new ChannelUsageItem("WeChatOperations", "MenuSnapshot", menuSnapshotCount, "存在菜单内容"));

        var gatewayRuleCount = await User.Use<MessageRouteRuleEntityDataService>().CountAsync(e => e.ChannelId == channelId, ct);
        if (gatewayRuleCount > 0)
            items.Add(new ChannelUsageItem("WeChatOperations", "GatewayRouteRule", gatewayRuleCount, "存在网关路由规则"));

        var downstreamEndpointCount = await User.Use<DownstreamEndpointEntityDataService>().CountAsync(e => e.ChannelId == channelId, ct);
        if (downstreamEndpointCount > 0)
            items.Add(new ChannelUsageItem("WeChatOperations", "DownstreamEndpoint", downstreamEndpointCount, "存在下游端点"));

        return new ChannelUsageReport(items);
    }
}
