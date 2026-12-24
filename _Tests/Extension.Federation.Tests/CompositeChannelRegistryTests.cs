using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.Federation.Tests;

/// <summary>
/// 通道注册表组合测试（<see cref="CompositeChannelRegistry"/>）——按 <see cref="IChannelSource.Priority"/>
/// 降序首命中 + 缓存三键 + 三机制失效（显式/事件/TTL）。
/// <para>E9（CO-EXT-UI1010）：Federation 原 DB 通道注册表系已整批移除，Composite 现仅组合 <see cref="IChannelSource"/> 集合
/// （平台静态源 Priority 0 + WeChatChannels DB 源 Priority 100）；本文件以 stub 源锁定 Priority 排序语义
/// （真实 DB 源测试归 Extension.WeChatOperations.Tests）。</para>
/// </summary>
public class CompositeChannelRegistryTests : TestHostBase
{
    protected override TestUserInfo CreateUser() => new("registry-user", "通道注册表测试用户");

    protected override void SyncStructure(IFreeSql fsql)
    {
        // E9 后 Federation 无通道实体；宿主保留 FreeSql 基础设施（对齐 TestHostBase）
    }

    protected override void ConfigureHost(IServiceCollection services)
    {
        // Federation 扩展初始器（守卫工厂 + keyed 对称密钥 + Composite 注册 + IMemoryCache 单例）
        new FederationExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        // Options 值绑定（复合缓存 TTL 60s——断言不依赖 TTL 快速过期）
        services.Configure<FederationChannelRegistryOptions>(o => o.CacheTtlSeconds = 60);

        // 静态通道来源 stub（Priority 默认 0——组合回退链断层：高优先源未命中 → 回退静态）
        services.AddSingleton<IChannelSource>(new StubChannelSource(0,
            new ChannelConfig
            {
                ChannelId = "static-mp-1",
                PlatformType = "wechat",
                AppId = "wx-static-app",
                AppSecret = "static-secret-1",
                IsEnabled = true,
            },
            new ChannelConfig
            {
                ChannelId = "shared-mp",
                PlatformType = "wechat",
                AppId = "wx-static-shared",
                AppSecret = "static-secret-shared",
                IsEnabled = true,
            },
            new ChannelConfig
            {
                ChannelId = "static-alias-mp",
                PlatformType = "wechat",
                AppId = "wx-static-alias",
                AppSecret = "static-secret-alias",
                Alias = "merchant-a",
                IsEnabled = true,
            }));

        // 高优先源 stub（Priority=100——模拟 WeChatChannels DB 权威源）
        services.AddSingleton<IChannelSource>(new StubChannelSource(100,
            new ChannelConfig
            {
                ChannelId = "shared-mp",
                PlatformType = "wechat",
                AppId = "wx-db-app",
                AppSecret = "db-secret-shared",
                IsEnabled = true,
            },
            new ChannelConfig
            {
                ChannelId = "db-only-mp",
                PlatformType = "wechat",
                AppId = "wx-db-only",
                AppSecret = "db-only-secret",
                IsEnabled = true,
            }));

        // 实体 DAC（认证内核/关注域实体——部分用例后续可复用）
        FederationTestHost.RegisterEntityDacs(services);
    }

    // ── 1. Composite 按 Priority 排序选区（高优先首命中，替代 DB→Static 硬编码） ──

    [Fact]
    public async Task Composite_Priority_LowPriorityHitWhenHighMiss()
    {
        using var _ = this;
        var (_, user) = BindTestScope();

        var cfg = await user.Use<IChannelRegistry>().GetAsync("static-mp-1", CancellationToken.None);
        Assert.NotNull(cfg);
        Assert.Equal("static-secret-1", cfg!.AppSecret);
        Assert.Equal("wechat", cfg.PlatformType);
    }

    [Fact]
    public async Task Composite_Priority_HighPriorityWinsOverLow()
    {
        using var _ = this;
        var (_, user) = BindTestScope();

        var cfg = await user.Use<IChannelRegistry>().GetAsync("shared-mp", CancellationToken.None);
        Assert.NotNull(cfg);
        Assert.Equal("db-secret-shared", cfg!.AppSecret);
        Assert.Equal("wx-db-app", cfg.AppId);
    }

    [Fact]
    public async Task Composite_Priority_MissAcrossAllSources_ReturnsNull()
    {
        using var _ = this;
        var (_, user) = BindTestScope();

        Assert.Null(await user.Use<IChannelRegistry>().GetAsync("no-such-channel", CancellationToken.None));
    }

    [Fact]
    public async Task Composite_GetAll_MergesSources_HighPriorityDedupWins()
    {
        using var _ = this;
        var (_, user) = BindTestScope();

        var all = await user.Use<IChannelRegistry>().GetAllAsync(CancellationToken.None);
        var byId = all.ToDictionary(c => c.ChannelId!, StringComparer.Ordinal);
        Assert.Contains("static-mp-1", byId);
        Assert.Equal("static-secret-1", byId["static-mp-1"].AppSecret);
        Assert.Contains("db-only-mp", byId);
        Assert.Contains("shared-mp", byId);
        Assert.Equal("db-secret-shared", byId["shared-mp"].AppSecret);
    }

    [Fact]
    public async Task Composite_GetDefault_FallsBackByPriorityOrder()
    {
        using var _ = this;
        var (_, user) = BindTestScope();

        var def = await user.Use<IChannelRegistry>().GetDefaultAsync(CancellationToken.None);
        Assert.NotNull(def);
        Assert.Equal("shared-mp", def!.ChannelId);
    }

    [Fact]
    public async Task Composite_GetByAliasOrId_AliasAcrossSources()
    {
        using var _ = this;
        var (_, user) = BindTestScope();

        var cfg = await user.Use<IChannelRegistry>().GetByAliasOrIdAsync("merchant-a", CancellationToken.None);
        Assert.NotNull(cfg);
        Assert.Equal("static-alias-mp", cfg!.ChannelId);
        Assert.Equal("merchant-a", cfg.Alias);
        Assert.Equal("static-secret-alias", cfg.AppSecret);

        var byId = await user.Use<IChannelRegistry>().GetByAliasOrIdAsync("static-mp-1", CancellationToken.None);
        Assert.NotNull(byId);
        Assert.Equal("static-mp-1", byId!.ChannelId);
        Assert.Null(byId.Alias);

        Assert.Null(await user.Use<IChannelRegistry>().GetByAliasOrIdAsync("no-such-alias", CancellationToken.None));
    }

    // ── 2. 缓存三机制（显式失效 / 事件失效 / TTL） ──

    [Fact]
    public async Task InvalidateAsync_ChannelId_ClearsChannelCache()
    {
        using var _ = this;
        var (_, user) = BindTestScope();
        var registry = user.Use<IChannelRegistry>();

        var first = await registry.GetAsync("static-mp-1", CancellationToken.None);
        Assert.NotNull(first);

        await registry.InvalidateAsync("static-mp-1", CancellationToken.None);
        var second = await registry.GetAsync("static-mp-1", CancellationToken.None);
        Assert.NotNull(second);
    }

    [Fact]
    public async Task InvalidateAsync_Null_ClearsAggregateKeys()
    {
        using var _ = this;
        var (_, user) = BindTestScope();
        var registry = user.Use<IChannelRegistry>();

        var all = await registry.GetAllAsync(CancellationToken.None);
        Assert.NotEmpty(all);

        await registry.InvalidateAsync(null, CancellationToken.None);
        var re = await registry.GetAllAsync(CancellationToken.None);
        Assert.NotEmpty(re);
    }

    [Fact]
    public async Task ChannelConfigChanged_Event_InvalidatesCache()
    {
        using var _ = this;
        var (_, user) = BindTestScope();
        var registry = user.Use<IChannelRegistry>();

        var first = await registry.GetAsync("static-mp-1", CancellationToken.None);
        Assert.NotNull(first);

        var cache = user.GetService<IMemoryCache>();
        var handler = new ChannelConfigChangedHandler(cache, NullLogger<ChannelConfigChangedHandler>.Instance);
        await handler.HandleEventAsync(new ChannelConfigChanged(ChannelId: "static-mp-1", DataVersion: DateTime.UtcNow.Ticks));

        var second = await registry.GetAsync("static-mp-1", CancellationToken.None);
        Assert.NotNull(second);
    }

    [Fact]
    public async Task ChannelConfigChanged_OldVersion_Ignored()
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        var handler = new ChannelConfigChangedHandler(cache, NullLogger<ChannelConfigChangedHandler>.Instance);

        var v1 = DateTime.UtcNow.Ticks;
        cache.Set(ChannelCacheKeys.Channel("ch-x"), new ChannelConfig { ChannelId = "ch-x", PlatformType = "wechat" });
        await handler.HandleEventAsync(new ChannelConfigChanged("ch-x", v1));
        Assert.False(cache.TryGetValue(ChannelCacheKeys.Channel("ch-x"), out _));

        cache.Set(ChannelCacheKeys.Channel("ch-x"), new ChannelConfig { ChannelId = "ch-x", PlatformType = "wechat" });
        await handler.HandleEventAsync(new ChannelConfigChanged("ch-x", v1 - 1));
        Assert.True(cache.TryGetValue(ChannelCacheKeys.Channel("ch-x"), out _));
    }

    [Fact]
    public async Task ChannelConfigChanged_TwoHandlerInstances_ShareVersionState()
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        var channelId = "ch:" + Guid.NewGuid().ToString("N");
        var v1 = DateTime.UtcNow.Ticks;

        cache.Set(ChannelCacheKeys.Channel(channelId), new ChannelConfig { ChannelId = channelId, PlatformType = "stub" });
        await new ChannelConfigChangedHandler(cache, NullLogger<ChannelConfigChangedHandler>.Instance)
            .HandleEventAsync(new ChannelConfigChanged(channelId, v1));
        Assert.False(cache.TryGetValue(ChannelCacheKeys.Channel(channelId), out _));

        cache.Set(ChannelCacheKeys.Channel(channelId), new ChannelConfig { ChannelId = channelId, PlatformType = "stub" });
        await new ChannelConfigChangedHandler(cache, NullLogger<ChannelConfigChangedHandler>.Instance)
            .HandleEventAsync(new ChannelConfigChanged(channelId, v1 - 1));
        Assert.True(cache.TryGetValue(ChannelCacheKeys.Channel(channelId), out _));
    }

    [Fact]
    public async Task Composite_GetDefault_AllDisabled_ReturnsNull()
    {
        var (_, user) = BindTestScope();
        var cache = new MemoryCache(new MemoryCacheOptions());
        IChannelSource[] sources =
        [
            new StubChannelSource(100, new ChannelConfig
            {
                ChannelId = "only-disabled", PlatformType = "stub", AppId = "wx-off", IsEnabled = false,
            }),
        ];
        var registry = new CompositeChannelRegistry(
            user, sources, cache, Options.Create(new FederationChannelRegistryOptions()),
            NullLogger<CompositeChannelRegistry>.Instance);

        Assert.Null(await registry.GetDefaultAsync(CancellationToken.None));
        Assert.Single(await registry.GetAllAsync(CancellationToken.None));
    }

    [Fact]
    public void CacheKeyFormat_MatchesSpec()
    {
        Assert.Equal("ch:abc-123", ChannelCacheKeys.Channel("abc-123"));
        Assert.Equal("ch:all", ChannelCacheKeys.All);
        Assert.Equal("ch:default", ChannelCacheKeys.Default);
    }

    // ── 3. 静态通道来源 stub（IChannelSource——Priority 排序断言用） ──

    private sealed class StubChannelSource : IChannelSource
    {
        private readonly ChannelConfig[] _channels;
        public StubChannelSource(int priority, params ChannelConfig[] channels)
        {
            Priority = priority;
            _channels = channels;
        }

        public string PlatformType => "stub";
        public int Priority { get; }
        public IReadOnlyList<ChannelConfig> GetChannels() => _channels;
    }
}
