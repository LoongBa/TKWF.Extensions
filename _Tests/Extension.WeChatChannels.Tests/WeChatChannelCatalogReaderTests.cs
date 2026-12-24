using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using TKWF.Ext.Federation;
using TKWF.Ext.WeChatChannels;
using Xunit;

namespace TKWF.Ext.WeChatChannels.Tests;

/// <summary>
/// 通道目录内部只读契约实现测试（E1 / CO-EXT-UI1010）——生产路径（WeChatChannelsTestHost 真实 DI +
/// 文件 SQLite + BindScope + <c>User.Use&lt;IWeChatChannelCatalogReader&gt;()</c>）。
/// <para>覆盖：DB 行投影（Source=Db、HasCredentials 布尔、disabled 行保留、排序、无凭证字段）、
/// 无 IChannelRegistry 时 DB-only 不抛、DB + IChannelRegistry 并集（Source=Static、同 id DB 胜出、
/// 非 wechat 过滤、ChannelForm 缺省）、registry 异常降级 DB、<see cref="IWeChatChannelCatalogReader.GetCatalogEntryAsync"/>。</para>
/// </summary>
public class WeChatChannelCatalogReaderTests : WeChatChannelsTestHost
{
    private sealed class StubChannelRegistry : IChannelRegistry
    {
        private readonly IReadOnlyList<ChannelConfig> _channels;
        private readonly bool _throw;

        public StubChannelRegistry(IReadOnlyList<ChannelConfig> channels, bool @throw = false)
        {
            _channels = channels;
            _throw = @throw;
        }

        public Task<ChannelConfig?> GetAsync(string channelId, CancellationToken ct = default)
            => Task.FromResult(_channels.FirstOrDefault(c => c.ChannelId == channelId));

        public Task<ChannelConfig?> GetByAliasOrIdAsync(string key, CancellationToken ct = default)
            => Task.FromResult(_channels.FirstOrDefault(c => c.Alias == key) ?? _channels.FirstOrDefault(c => c.ChannelId == key));

        public Task<IReadOnlyList<ChannelConfig>> GetAllAsync(CancellationToken ct = default)
        {
            if (_throw) throw new InvalidOperationException("registry boom");
            return Task.FromResult(_channels);
        }

        public Task<ChannelConfig?> GetDefaultAsync(CancellationToken ct = default)
            => Task.FromResult(_channels.FirstOrDefault());

        public Task InvalidateAsync(string? channelId = null, CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>并集测试宿主——在 WeChatChannels 生产装配之上注册 stub IChannelRegistry（模拟 Federation 启用）。</summary>
    private sealed class UnionHost : WeChatChannelsTestHost
    {
        public StubChannelRegistry Registry { get; set; } = new([]);

        protected override void ConfigureHost(IServiceCollection services)
        {
            base.ConfigureHost(services);
            services.AddSingleton<IChannelRegistry>(sp => Registry);
        }
    }

    /// <summary>DB 行投影：Source=Db、字段映射、HasCredentials 真/假、disabled 行保留、按 ChannelId 排序。</summary>
    [Fact]
    public async Task DbRows_ProjectFields_SourceDb_DisabledKept_Sorted()
    {
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;

        var svc = user.Use<IChannelConfigService>();
        await svc.SaveChannelAsync(new SaveChannelRequest(null, "ch-b", "wx-b", "B 号", IsEnabled: false,
            ChannelType: "wechat_event", ChannelForm: "mp_subscription", AppSecret: "sec-b"), ct);
        await svc.SaveChannelAsync(new SaveChannelRequest(null, "ch-a", "wx-a", "A 号", IsEnabled: true,
            ChannelType: "wechat_event", ChannelForm: "mp_service", Alias: "merchant-a", AppSecret: "sec-a"), ct);

        var entries = await user.Use<IWeChatChannelCatalogReader>().ListCatalogAsync(ct);

        Assert.Equal(new[] { "ch-a", "ch-b" }, entries.Select(e => e.ChannelId).ToArray());
        var a = entries[0];
        Assert.Equal("A 号", a.DisplayName);
        Assert.Equal("merchant-a", a.Alias);
        Assert.True(a.IsEnabled);
        Assert.Equal("mp_service", a.ChannelForm);
        Assert.True(a.HasCredentials);          // 仅 AppSecret 密文非空亦为 true
        Assert.Equal(WeChatChannelCatalogSources.Db, a.Source);

        var b = entries[1];
        Assert.False(b.IsEnabled);              // disabled 行保留（UI 以 IsEnabled 过滤）
        Assert.Equal("mp_subscription", b.ChannelForm);
        Assert.Null(b.Alias);
    }

    /// <summary>DB 行无凭证 → HasCredentials=false；空表 → 空列表不抛；无 registry（Federation 未装配）→ DB-only。</summary>
    [Fact]
    public async Task DbOnly_NoRegistry_ReturnsDbRowsWithoutThrow()
    {
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;

        var reader = user.Use<IWeChatChannelCatalogReader>();
        Assert.Empty(await reader.ListCatalogAsync(ct));

        await user.Use<IChannelConfigService>().SaveChannelAsync(new SaveChannelRequest(null, "ch-nocreds", "wx-n", "无凭证",
            IsEnabled: true, ChannelType: "wechat_event"), ct);

        var entries = await reader.ListCatalogAsync(ct);
        var row = Assert.Single(entries);
        Assert.False(row.HasCredentials);
        Assert.Equal(WeChatChannelCatalogSources.Db, row.Source);
        Assert.Null(await reader.GetCatalogEntryAsync("  ", ct));
        Assert.Null(await reader.GetCatalogEntryAsync("not-exist", ct));
        Assert.Equal("ch-nocreds", (await reader.GetCatalogEntryAsync("ch-nocreds", ct))!.ChannelId);
    }

    /// <summary>DB + registry 并集：静态源 Source=Static、同 id DB 行胜出、非 wechat 平台过滤、ChannelForm 缺省、
    /// HasCredentials 来自静态明文投影；条目类型无任何凭证属性（反射断言）。</summary>
    [Fact]
    public async Task Union_DbAndRegistry_StaticFlagged_DbWins_Sorted_Filtered()
    {
        using var host = new UnionHost();
        host.Registry = new StubChannelRegistry(
        [
            new ChannelConfig
            {
                ChannelId = "static-only", PlatformType = "wechat", Alias = "static-alias",
                Extra = new Dictionary<string, string?> { ["Token"] = "tok", ["EncodingAESKey"] = "key" },
                IsEnabled = true,
            },
            new ChannelConfig
            {
                ChannelId = "shared-id", PlatformType = "wechat", Alias = "static-alias-lost",
                AppSecret = "static-secret", IsEnabled = true,
            },
            new ChannelConfig
            {
                ChannelId = "qq-only", PlatformType = "qq", AppId = "qq-app", AppSecret = "qq-secret", IsEnabled = true,
            },
            new ChannelConfig
            {
                ChannelId = "static-nocreds", PlatformType = "wechat", IsEnabled = false,
                Extra = new Dictionary<string, string?> { ["channel_form"] = "mp_subscription" },
            },
        ]);

        var (_, user) = host.BindScope();
        var ct = TestContext.Current.CancellationToken;
        await user.Use<IChannelConfigService>().SaveChannelAsync(new SaveChannelRequest(null, "shared-id", "wx-shared",
            "DB 权威名", IsEnabled: true, ChannelType: "wechat_event", ChannelForm: "mini_program", AppSecret: "db-secret"), ct);

        var entries = await user.Use<IWeChatChannelCatalogReader>().ListCatalogAsync(ct);

        Assert.Equal(new[] { "shared-id", "static-nocreds", "static-only" }, entries.Select(e => e.ChannelId).ToArray());
        var shared = entries[0];
        Assert.Equal(WeChatChannelCatalogSources.Db, shared.Source);
        Assert.Equal("DB 权威名", shared.DisplayName);
        Assert.Equal("mini_program", shared.ChannelForm);

        var staticNoCreds = entries[1];
        Assert.Equal(WeChatChannelCatalogSources.Static, staticNoCreds.Source);
        Assert.False(staticNoCreds.IsEnabled);
        Assert.Equal("mp_subscription", staticNoCreds.ChannelForm);
        Assert.False(staticNoCreds.HasCredentials);
        Assert.Equal("static-nocreds", staticNoCreds.DisplayName);

        var staticOnly = entries[2];
        Assert.Equal(WeChatChannelCatalogSources.Static, staticOnly.Source);
        Assert.Equal("static-only", staticOnly.DisplayName);
        Assert.Equal("static-alias", staticOnly.Alias);
        Assert.Equal("mp_service", staticOnly.ChannelForm);     // Extra 无 channel_form → 缺省
        Assert.True(staticOnly.HasCredentials);

        // 无凭证字段（内部条目仅布尔 HasCredentials）
        Assert.Null(typeof(WeChatChannelCatalogEntry).GetProperty("AppSecret"));
        Assert.Null(typeof(WeChatChannelCatalogEntry).GetProperty("Token"));
        Assert.Null(typeof(WeChatChannelCatalogEntry).GetProperty("AppSecretCipher"));
    }

    /// <summary>registry 读取异常（非取消）→ 降级返回 DB 行（不抛、只读目录不阻断）。</summary>
    [Fact]
    public async Task Union_RegistryThrows_DegradesToDbRows()
    {
        using var host = new UnionHost();
        host.Registry = new StubChannelRegistry([], @throw: true);
        var (_, user) = host.BindScope();
        var ct = TestContext.Current.CancellationToken;

        await user.Use<IChannelConfigService>().SaveChannelAsync(new SaveChannelRequest(null, "ch-db", "wx-db",
            "DB 号", IsEnabled: true, ChannelType: "wechat_event"), ct);

        var entries = await user.Use<IWeChatChannelCatalogReader>().ListCatalogAsync(ct);
        var row = Assert.Single(entries);
        Assert.Equal("ch-db", row.ChannelId);
        Assert.Equal(WeChatChannelCatalogSources.Db, row.Source);
    }
}
