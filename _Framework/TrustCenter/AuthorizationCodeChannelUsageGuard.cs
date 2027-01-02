using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.WeChatChannels;

namespace TKWF.Ext.TrustCenter;

/// <summary>
/// 通道在用守卫实现（TrustCenter 侧，E8；V0.3.0 结构化）——AuthorizationCode 按 <c>ChannelId</c> 关联；
/// 存在任意授权码行（含已用/已过期未清理——保守 fail-closed，防删通道后对账误判）即报告
/// <see cref="ChannelUsageItem"/>（Domain=TrustCenter, Category=AuthorizationCode, Count=行数）。
/// <para>经 <c>TryAddEnumerableConstructible&lt;IChannelUsageGuard, X&gt;()</c> 注册；仅实现窄 SPI 契约，不引微信协议/实现。</para>
/// </summary>
[DiContractIgnore]
internal sealed class AuthorizationCodeChannelUsageGuard : DomainServiceBase, IChannelUsageGuard
{
    public AuthorizationCodeChannelUsageGuard(IDomainUser user) : base(user) { }

    /// <inheritdoc />
    public async Task<ChannelUsageReport> CheckAsync(string channelId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(channelId))
            return ChannelUsageReport.Empty;

        var count = await User.Use<AuthorizationCodeEntityDataService>().CountAsync(a => a.ChannelId == channelId, ct);
        if (count <= 0)
            return ChannelUsageReport.Empty;

        return new ChannelUsageReport(new[]
        {
            new ChannelUsageItem("TrustCenter", "AuthorizationCode", count, "存在 OAuth 授权码记录"),
        });
    }
}
