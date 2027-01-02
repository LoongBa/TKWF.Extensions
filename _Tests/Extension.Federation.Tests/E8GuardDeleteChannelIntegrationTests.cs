using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Transactions;
using TKWF.Ext.Testing.Shared;
using TKWF.Ext.WeChatChannels;

namespace TKWF.Ext.Federation.Tests;

/// <summary>
/// E8 跨扩展集成测试（Federation 守卫 → WeChatChannels DeleteChannelAsync 真实枚举链）：
/// 真实 DI（WeChatChannels + Federation 双扩展初始器 + FreeSql SQLite + BindScope）——
/// 建通道 → 记录关注事件/状态 → 删除被 <see cref="FollowChannelUsageGuard"/> 拒绝（CHANNEL_IN_USE + Reason）→
/// 清理引用行后删除成功。
/// </summary>
public sealed class E8GuardDeleteChannelIntegrationTests : TestHostBase
{
    protected override TestUserInfo CreateUser() => new("e8-int-user", "E8 集成测试用户");

    protected override void SyncStructure(IFreeSql fsql)
    {
        fsql.CodeFirst.SyncStructure<WeChatChannelConfigEntity>();
        fsql.CodeFirst.SyncStructure<FollowEventEntity>();
        fsql.CodeFirst.SyncStructure<FollowStateEntity>();
    }

    protected override void ConfigureHost(IServiceCollection services)
    {
        new WeChatChannelsExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        new FederationExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        var user = new StubDomainUser();
        services.AddSingleton<IDomainUser>(sp => { user.ServiceProvider = sp; return user; });
        services.AddSingleton<IEntityDAC<WeChatChannelConfigEntity>>(sp =>
            new FreeSqlEntityDAC<WeChatChannelConfigEntity>(sp.GetRequiredService<UnitOfWorkManager>(), new DomainScopeConcurrencyGuard()));
        services.AddSingleton<IEntityDAC<FollowEventEntity>>(sp =>
            new FreeSqlEntityDAC<FollowEventEntity>(sp.GetRequiredService<UnitOfWorkManager>(), new DomainScopeConcurrencyGuard()));
        services.AddSingleton<IEntityDAC<FollowStateEntity>>(sp =>
            new FreeSqlEntityDAC<FollowStateEntity>(sp.GetRequiredService<UnitOfWorkManager>(), new DomainScopeConcurrencyGuard()));
        services.AddSingleton<WeChatChannelConfigEntityDataService>();
        services.AddSingleton<FollowEventEntityDataService>();
        services.AddSingleton<FollowStateEntityDataService>();
        services.AddOptions<WeChatChannelsOptions>().Configure(o => o.IsProduction = false);
        services.AddSingleton<ITransactionManager>(new RecordingTransactionManager());
    }

    [Fact]
    public async Task DeleteChannel_WithFollowEventAndState_RejectedThenSucceedsAfterCleanup()
    {
        using var _ = this;
        var (_, user) = BindTestScope();
        var ct = TestContext.Current.CancellationToken;
        const string ch = "ch-e8-federation";

        var channels = user.Use<IChannelConfigService>();
        var rowId = await channels.SaveChannelAsync(new SaveChannelRequest(
            Id: null, ChannelId: ch, AppId: "wx-e8-fed", DisplayName: "E8 关注域通道", IsEnabled: true,
            ChannelType: "wechat_event"), ct);

        var occurred = new DateTime(2026, 12, 25, 1, 0, 0, DateTimeKind.Unspecified);
        await user.Use<IFollowStateService>().RecordAsync(new ChannelEvent
        {
            ChannelId = ch,
            ChannelType = "wechat_event",
            ExternalUserId = "openid-e8-fed",
            EventType = "follow",
            OccurredAt = occurred,
            ReceivedAt = occurred.AddSeconds(1),
        }, ct);

        var rejected = await Assert.ThrowsAsync<DomainException>(() => channels.DeleteChannelAsync(rowId, ct));
        Assert.Equal("CHANNEL_IN_USE", rejected.ErrorCode);
        Assert.Contains("关注", rejected.Message);
        Assert.NotNull(await channels.GetByChannelIdAsync(ch, ct));   // 删除被拒，行仍在

        // 清理关注事件/状态行 → 放行
        var eventDs = user.Use<FollowEventEntityDataService>();
        var events = await eventDs.EntitySelectAsync(e => e.ChannelId == ch, 0, 100, null, ct);
        Assert.NotEmpty(events);
        await eventDs.EntityDeleteBatchAsync(events.Select(e => e.Id), ct);

        var stateDs = user.Use<FollowStateEntityDataService>();
        var states = await stateDs.EntitySelectAsync(s => s.ChannelId == ch, 0, 100, null, ct);
        Assert.NotEmpty(states);
        await stateDs.EntityDeleteBatchAsync(states.Select(s => s.Id), ct);

        Assert.True(await channels.DeleteChannelAsync(rowId, ct));
        Assert.Null(await channels.GetByChannelIdAsync(ch, ct));
    }

    [Fact]
    public async Task DeleteChannel_NoFollowData_Succeeds()
    {
        using var _ = this;
        var (_, user) = BindTestScope();
        var ct = TestContext.Current.CancellationToken;
        const string ch = "ch-e8-federation-clean";

        var channels = user.Use<IChannelConfigService>();
        var rowId = await channels.SaveChannelAsync(new SaveChannelRequest(
            Id: null, ChannelId: ch, AppId: "wx-e8-fed-clean", DisplayName: "E8 干净通道", IsEnabled: false,
            ChannelType: "wechat_event"), ct);

        Assert.True(await channels.DeleteChannelAsync(rowId, ct));
        Assert.Null(await channels.GetByChannelIdAsync(ch, ct));
    }
}
