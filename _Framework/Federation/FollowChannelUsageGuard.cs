using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.WeChatChannels;

namespace TKWF.Ext.Federation;

/// <summary>
/// 通道在用守卫实现（Federation 侧，E8 / CO-EXT-UI1010；V0.3.0 结构化）——关注关系域按 <c>ChannelId</c> 关联数据：
/// FollowEvent / FollowState 各自报告结构化 <see cref="ChannelUsageItem"/>（Domain=Federation, Count=行数；Count&gt;0 才返回）。
/// <para>经 <c>TryAddEnumerableConstructible&lt;IChannelUsageGuard, FollowChannelUsageGuard&gt;()</c> 注册；
/// <c>WeChatChannels</c> <c>IChannelConfigService.GetUsageAsync/DeleteChannelAsync</c> 帧内聚合。</para>
/// </summary>
[DiContractIgnore]
internal sealed class FollowChannelUsageGuard : DomainServiceBase, IChannelUsageGuard
{
    /// <summary>构造——IDomainUser 帧内供给；DataService 经基类 <c>User.Use&lt;T&gt;()</c> 懒加载（DI004）。</summary>
    public FollowChannelUsageGuard(IDomainUser user) : base(user) { }

    /// <inheritdoc />
    public async Task<ChannelUsageReport> CheckAsync(string channelId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(channelId))
            return ChannelUsageReport.Empty;

        var items = new List<ChannelUsageItem>();
        var eventCount = await User.Use<FollowEventEntityDataService>().CountAsync(e => e.ChannelId == channelId, ct);
        if (eventCount > 0)
            items.Add(new ChannelUsageItem("Federation", "FollowEvent", eventCount, "存在关注事件记录"));

        var stateCount = await User.Use<FollowStateEntityDataService>().CountAsync(s => s.ChannelId == channelId, ct);
        if (stateCount > 0)
            items.Add(new ChannelUsageItem("Federation", "FollowState", stateCount, "存在关注状态记录"));

        return new ChannelUsageReport(items);
    }
}
