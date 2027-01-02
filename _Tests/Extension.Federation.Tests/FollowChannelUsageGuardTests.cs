using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain;
using TKWF.Ext.WeChatChannels;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.Federation.Tests;

/// <summary>
/// E8 通道在用守卫测试（Federation 侧）——<see cref="FollowChannelUsageGuard"/>：FollowEvent / FollowState 按
/// <c>ChannelId</c> 存在引用即 InUse（Reason 含来源），无引用/空白/其他通道放行；Initializer 集合注册形态断言。
/// 生产路径：真实 DI（FederationExtensionInitializer.ConfigureServices）+ FreeSql SQLite + BindScope + Use。
/// </summary>
public sealed class FollowChannelUsageGuardTests : TestHostBase
{
    protected override TestUserInfo CreateUser() => new("follow-guard-user", "E8 守卫测试用户");

    protected override void SyncStructure(IFreeSql fsql)
    {
        fsql.CodeFirst.SyncStructure<FollowEventEntity>();
        fsql.CodeFirst.SyncStructure<FollowStateEntity>();
    }

    protected override void ConfigureHost(IServiceCollection services)
    {
        new FederationExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        FederationTestHost.RegisterEntityDacs(services);
    }

    [Fact]
    public async Task Check_NoRows_Clears_BlankAlsoClears()
    {
        using var _ = this;
        var (_, user) = BindTestScope();
        var guard = user.Use<FollowChannelUsageGuard>();
        var ct = TestContext.Current.CancellationToken;

        Assert.False((await guard.CheckAsync("ch-empty", ct)).InUse);
        Assert.False((await guard.CheckAsync("   ", ct)).InUse);
    }

    [Fact]
    public async Task Check_FollowEventExists_InUseWithEventReason_OtherChannelClears()
    {
        using var _ = this;
        var (_, user) = BindTestScope();
        var ct = TestContext.Current.CancellationToken;
        var now = new DateTime(2026, 12, 25, 1, 0, 0, DateTimeKind.Utc);

        await user.Use<FollowEventEntityDataService>().EntityCreateAsync(new FollowEventEntity
        {
            ChannelId = "ch-event",
            ExternalUserId = "openid-1",
            EventType = "follow",
            OccurredAt = now,
            ReceivedAt = now,
            DedupeKey = "ch-event|follow|openid-1|1||",
            CreatedAt = now,
        }, ct);

        var guard = user.Use<FollowChannelUsageGuard>();
        var hit = await guard.CheckAsync("ch-event", ct);
        Assert.True(hit.InUse);
        var item = Assert.Single(hit.Items);
        Assert.Equal("Federation", item.Domain);
        Assert.Equal("FollowEvent", item.Category);
        Assert.Equal(1, item.Count);
        Assert.Contains("关注事件", item.Reason);

        Assert.False((await guard.CheckAsync("ch-other", ct)).InUse);
    }

    [Fact]
    public async Task Check_FollowStateExists_InUseWithStateReason()
    {
        using var _ = this;
        var (_, user) = BindTestScope();
        var ct = TestContext.Current.CancellationToken;
        var now = new DateTime(2026, 12, 25, 1, 0, 0, DateTimeKind.Utc);

        await user.Use<FollowStateEntityDataService>().EntityCreateAsync(new FollowStateEntity
        {
            ChannelId = "ch-state",
            ExternalUserId = "openid-2",
            IsFollowing = true,
            LastEventType = "follow",
            LastEventAt = now,
            LastReceivedAt = now,
            CreatedAt = now,
            UpdateTime = now,
        }, ct);

        var hit = await user.Use<FollowChannelUsageGuard>().CheckAsync("ch-state", ct);
        Assert.True(hit.InUse);
        var item = Assert.Single(hit.Items);
        Assert.Equal("FollowState", item.Category);
        Assert.Contains("关注状态", item.Reason);
    }

    [Fact]
    public void Initializer_Registers_Guard_AsEnumerableConstructible()
    {
        var services = new ServiceCollection();
        new FederationExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        var descriptor = services.FirstOrDefault(d =>
            d.ServiceType == typeof(IChannelUsageGuard) && d.ImplementationFactory is not null);
        Assert.NotNull(descriptor);
        Assert.Equal(ServiceLifetime.Scoped, descriptor!.Lifetime);
        // 实现类 throw-factory 注册（禁止直接 DI 解析）
        Assert.Contains(services, d => d.ServiceType == typeof(FollowChannelUsageGuard) && d.ImplementationFactory is not null);
    }
}
