using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain.Exceptions;
using TKWF.Ext.WeChatChannels;

namespace TKWF.Ext.WeChatChannels.Tests;

/// <summary>
/// V0.3.0 结构化通道影响预检测试——<see cref="IChannelConfigService.GetUsageAsync"/> 聚合全部
/// <see cref="IChannelUsageGuard"/>（Domain/Category/Count/Reason）；删除门禁与预检同源；守卫异常直接传播。
/// </summary>
public class ChannelUsageQueryTests : WeChatChannelsTestHost
{
    private const string MultiChannelId = "ch-usage-multi";
    private const string ThrowChannelId = "ch-usage-throw";
    private const string EmptyChannelId = "ch-usage-empty";

    private sealed class DelegatingUsageGuard : IChannelUsageGuard
    {
        public Task<ChannelUsageReport> CheckAsync(string channelId, CancellationToken ct = default)
        {
            if (channelId == ThrowChannelId)
                throw new InvalidOperationException("guard-down");
            if (channelId == MultiChannelId)
            {
                return Task.FromResult(new ChannelUsageReport(new[]
                {
                    new ChannelUsageItem("WeChatOperations", "ReplyRule", 2, "存在回复规则"),
                    new ChannelUsageItem("Federation", "FollowEvent", 1, "存在关注事件记录"),
                }));
            }
            return Task.FromResult(ChannelUsageReport.Empty);
        }
    }

    public ChannelUsageQueryTests()
        => ExtraServices = s => s.AddScoped<IChannelUsageGuard>(_ => new DelegatingUsageGuard());

    private static SaveChannelRequest Request(string channelId, string appId, bool enabled = true) =>
        new(Id: null, ChannelId: channelId, AppId: appId, DisplayName: "使用测试", IsEnabled: enabled,
            ChannelType: "wechat_event");

    [Fact]
    public async Task GetUsageAsync_Nonexistent_ReturnsNull()
    {
        using var _ = this;
        var (_, user) = BindScope();
        var usage = await user.Use<IChannelConfigService>().GetUsageAsync(999_999, TestContext.Current.CancellationToken);
        Assert.Null(usage);
    }

    [Fact]
    public async Task GetUsageAsync_AggregatesStructuredItems_AndDeleteGateSharesSameReport()
    {
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var id = await service.SaveChannelAsync(Request(MultiChannelId, "wx-usage-multi"), ct);

        var report = await service.GetUsageAsync(id, ct);
        Assert.NotNull(report);
        Assert.True(report!.InUse);
        Assert.Equal(2, report.Items.Count);
        Assert.Contains(report.Items, i => i.Domain == "WeChatOperations" && i.Category == "ReplyRule" && i.Count == 2 && i.Reason == "存在回复规则");
        Assert.Contains(report.Items, i => i.Domain == "Federation" && i.Category == "FollowEvent" && i.Count == 1 && i.Reason == "存在关注事件记录");

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.DeleteChannelAsync(id, ct));
        Assert.Equal(WeChatChannelErrorCodes.ChannelInUse, ex.ErrorCode);
        Assert.Contains("存在回复规则", ex.Message);
        Assert.Contains("存在关注事件记录", ex.Message);
        Assert.NotNull(await service.GetByChannelIdAsync(MultiChannelId, ct));
    }

    [Fact]
    public async Task GetUsageAsync_NoReferences_NotInUse()
    {
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var id = await service.SaveChannelAsync(Request(EmptyChannelId, "wx-usage-empty"), ct);

        var report = await service.GetUsageAsync(id, ct);
        Assert.NotNull(report);
        Assert.False(report!.InUse);
        Assert.Empty(report.Items);
    }

    [Fact]
    public async Task GuardException_Propagates_AndBlocksDelete()
    {
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var id = await service.SaveChannelAsync(Request(ThrowChannelId, "wx-usage-throw"), ct);

        var getEx = await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetUsageAsync(id, ct));
        Assert.Contains("guard-down", getEx.Message);

        var delEx = await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteChannelAsync(id, ct));
        Assert.Contains("guard-down", delEx.Message);
        Assert.NotNull(await service.GetByChannelIdAsync(ThrowChannelId, ct));
    }
}
