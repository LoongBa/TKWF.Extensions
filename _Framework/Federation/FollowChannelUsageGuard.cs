using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.WeChatChannels;

namespace TKWF.Ext.Federation;

/// <summary>
/// 通道在用守卫实现（Federation 侧，E8 / CO-EXT-UI1010）——关注关系域按 <c>ChannelId</c> 关联数据：
/// 关注事件事实（<see cref="FollowEventEntity"/>）或关注状态聚合根（<see cref="FollowStateEntity"/>）存在引用即拒删。
/// <para><b>显式放行（不门禁）</b>：<c>channelId</c> 空白（契约 fail-open 约定——调用方只传持久化行有效 ChannelId）；
/// 无关注事件/状态行（其他通道/未产生关注数据）。E9 已移除 Federation 原 DB 通道注册表实体，范围收敛为两关注域实体。</para>
/// <para>经 <c>TryAddEnumerableConstructible&lt;IChannelUsageGuard, FollowChannelUsageGuard&gt;()</c> 注册；
/// <c>WeChatChannels</c> <c>IChannelConfigService.DeleteChannelAsync</c> 帧内枚举（`CHANNEL_IN_USE`）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class FollowChannelUsageGuard : DomainServiceBase, IChannelUsageGuard
{
    /// <summary>构造——IDomainUser 帧内供给（集合版守卫工厂）；DataService 经基类 <c>User.Use&lt;T&gt;()</c> 懒加载（DI004）。</summary>
    public FollowChannelUsageGuard(IDomainUser user) : base(user) { }

    /// <inheritdoc />
    public async Task<ChannelUsageCheck> CheckAsync(string channelId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(channelId))
            return new ChannelUsageCheck(false);

        if (await User.Use<FollowEventEntityDataService>().EntityGetAsync(e => e.ChannelId == channelId, ct) is not null)
            return new ChannelUsageCheck(true, "存在关注事件记录");
        if (await User.Use<FollowStateEntityDataService>().EntityGetAsync(s => s.ChannelId == channelId, ct) is not null)
            return new ChannelUsageCheck(true, "存在关注状态记录");

        return new ChannelUsageCheck(false);
    }
}
