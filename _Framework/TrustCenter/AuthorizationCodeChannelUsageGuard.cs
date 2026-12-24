using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.WeChatChannels;

namespace TKWF.Ext.TrustCenter;

/// <summary>
/// 通道在用守卫实现（TrustCenter 侧，E8 / CO-EXT-UI1010）——OAuth 授权码（<see cref="AuthorizationCodeEntity"/>）按
/// <c>ChannelId</c> 关联；存在任意授权码行（含已用/已过期未清理——保守 fail-closed，防删通道后对账误判）即拒删。
/// <para><b>放行边界</b>：<c>channelId</c> 空白（契约 fail-open 约定）；无该通道授权码行。过期/历史行可由既有
/// <c>IAuthorizationCodeService.CleanupExpiredAsync</c>（<c>AuthorizationCodeRetentionDays</c> 默认 7 天）清理后放行。</para>
/// <para>经 <c>TryAddEnumerableConstructible&lt;IChannelUsageGuard, AuthorizationCodeChannelUsageGuard&gt;()</c> 注册；
/// 仅实现窄 SPI 契约（<see cref="IChannelUsageGuard"/>），不引微信协议/实现（信任内核纯签发边界不变）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class AuthorizationCodeChannelUsageGuard : DomainServiceBase, IChannelUsageGuard
{
    /// <summary>构造——IDomainUser 帧内供给（集合版守卫工厂）；DataService 经基类 <c>User.Use&lt;T&gt;()</c> 懒加载（DI004）。</summary>
    public AuthorizationCodeChannelUsageGuard(IDomainUser user) : base(user) { }

    /// <inheritdoc />
    public async Task<ChannelUsageCheck> CheckAsync(string channelId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(channelId))
            return new ChannelUsageCheck(false);

        var row = await User.Use<AuthorizationCodeEntityDataService>().EntityGetAsync(a => a.ChannelId == channelId, ct);
        return row is null
            ? new ChannelUsageCheck(false)
            : new ChannelUsageCheck(true, "存在 OAuth 授权码记录");
    }
}
