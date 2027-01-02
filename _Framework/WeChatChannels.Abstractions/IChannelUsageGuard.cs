using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.WeChatChannels;

/// <summary>
/// 通道在用守卫契约（引用数据属主向通道聚合报告引用——<see cref="IChannelConfigService.GetUsageAsync"/> 预检与
/// <see cref="IChannelConfigService.DeleteChannelAsync"/> 删除门禁共用同一聚合）。
/// <para><b>可选 SPI</b>：WeChatChannels 主包（平台模式）不感知运营/关注/授权码/商户数据；数据属主（WeChatOperations /
/// Federation / TrustCenter / 消费方平台域）实现本契约并经 <c>TryAddEnumerableConstructible&lt;IChannelUsageGuard, X&gt;()</c>
/// 注册，返回结构化引用项（<see cref="ChannelUsageItem"/>，仅 <c>Count &gt; 0</c> 的项）。零实现 = 平台独用（空报告）。</para>
/// <para><b>异常语义</b>：守卫读取异常直接传播（不吞、不降级、不重试）；调用方按“检查失败 = 操作失败”处理（fail-closed）。</para>
/// </summary>
public interface IChannelUsageGuard : IDomainService
{
    /// <summary>检查通道引用。约定：<paramref name="channelId"/> 为空/空白时返回空报告（<c>Items</c> 为空）；否则返回全部
    /// <c>Count &gt; 0</c> 的引用项。</summary>
    Task<ChannelUsageReport> CheckAsync(string channelId, CancellationToken ct = default);
}

/// <summary>
/// 单条通道引用项（结构化影响报告元素）。
/// </summary>
/// <param name="Domain">数据属主标识（如 <c>WeChatOperations</c> / <c>Federation</c> / <c>TrustCenter</c> / 消费方自定义 <c>DmpPlatform</c>）。</param>
/// <param name="Category">分类键（如 <c>ReplyRule</c> / <c>MenuSnapshot</c> / <c>GatewayRouteRule</c> / <c>DownstreamEndpoint</c> / <c>FollowEvent</c> / <c>FollowState</c> / <c>AuthorizationCode</c>）。</param>
/// <param name="Count">引用行数（&gt; 0）。</param>
/// <param name="Reason">面向终端用户的说明短句（禁止含密钥/个人敏感信息）。</param>
public sealed record ChannelUsageItem(string Domain, string Category, long Count, string Reason);

/// <summary>
/// 通道引用报告（<see cref="IChannelUsageGuard.CheckAsync"/> 返回；<see cref="InUse"/> 为 <see cref="Items"/> 派生属性，单一事实源）。
/// </summary>
/// <param name="Items">非空引用项集合（无引用为空集合）。</param>
public sealed record ChannelUsageReport(IReadOnlyList<ChannelUsageItem> Items)
{
    /// <summary>是否存在引用（<c>Items.Count &gt; 0</c>）。</summary>
    public bool InUse => Items.Count > 0;

    /// <summary>空报告（无引用）。</summary>
    public static ChannelUsageReport Empty { get; } = new(System.Array.Empty<ChannelUsageItem>());
}
