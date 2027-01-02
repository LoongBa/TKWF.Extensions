using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TKW.Framework.Domain;
using TKWF.Ext.Permissions.Abstractions;
using TKWF.Ext.WeChatChannels;
using TKWF.Ext.WeChatOperations.DTOs;
using TKWF.Federation.WeChat;

namespace TKWF.Ext.WeChatOperations.Tests;

/// <summary>
/// 运营面通道目录门面测试（E1 / CO-EXT-UI1010）——生产路径（<see cref="WeChatOperationsTestHost"/> 双白名单
/// 双扩展装配 + 真实 DI + BindScope + <c>User.Use&lt;IWeChatChannelCatalogService&gt;()</c>）。
/// <para>覆盖：DB + 静态源并集、字段投影与 Source 徽标、权限/路由/GraphQL 关闭特性、DTO 零凭证、排序；
/// 以及状态聚合不再依赖 IChannelConfigService（替换为抛异常 Fake 后仍可判定连接）。</para>
/// </summary>
public class WeChatChannelCatalogServiceTests : WeChatOperationsTestHost
{
    private sealed class ThrowingChannelConfigService : IChannelConfigService
    {
        public Task<WeChatChannelConfigDto?> GetAsync(string appId, CancellationToken ct = default)
            => throw new InvalidOperationException("status/catalog 不应再经 IChannelConfigService（权限传递依赖）");
        public Task<WeChatChannelConfigDto?> GetByChannelIdAsync(string channelId, CancellationToken ct = default)
            => throw new InvalidOperationException("status/catalog 不应再经 IChannelConfigService（权限传递依赖）");
        public Task<IReadOnlyList<WeChatChannelConfigDto>> ListChannelsAsync(CancellationToken ct = default)
            => throw new InvalidOperationException("status/catalog 不应再经 IChannelConfigService（权限传递依赖）");
        public Task<long> SaveChannelAsync(SaveChannelRequest request, CancellationToken ct = default)
            => throw new InvalidOperationException("channel write not used");
        public Task<bool> DeleteChannelAsync(long id, CancellationToken ct = default)
            => throw new InvalidOperationException("channel delete not used");
        public Task<ChannelUsageReport?> GetUsageAsync(long id, CancellationToken ct = default)
            => throw new InvalidOperationException("channel usage not used");
        public Task<WeChatChannelConnectivityResult> TestConnectivityAsync(long id, CancellationToken ct = default)
            => throw new InvalidOperationException("channel connectivity not used");
    }

    /// <summary>目录合并投影：DB 行 Source=Db + 静态 Options 通道 Source=Static；按 ChannelId 排序；DTO 零凭证字段。</summary>
    [Fact]
    public async Task ListChannels_MergesDbAndStatic_Sorted_NoCredentials()
    {
        ConfigureWeChatOptions = o => o.Channels.Add(new WeChatChannelConfig
        {
            ChannelId = "static-mp",
            AppId = "wx-static",
            AppSecret = "static-secret",
        });

        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;

        await user.Use<IChannelConfigService>().SaveChannelAsync(new SaveChannelRequest(
            Id: null, ChannelId: "db-mp", AppId: "wx-db", DisplayName: "DB 公众号", IsEnabled: true,
            ChannelType: "wechat_event", ChannelForm: "mp_service", Alias: "db-alias", AppSecret: "db-secret"), ct);

        var list = await user.Use<IWeChatChannelCatalogService>().ListChannelsAsync(ct);

        Assert.Equal(new[] { "db-mp", "static-mp" }, list.Select(x => x.ChannelId).ToArray());
        var db = list[0];
        Assert.Equal("DB 公众号", db.DisplayName);
        Assert.Equal("db-alias", db.Alias);
        Assert.True(db.IsEnabled);
        Assert.Equal("mp_service", db.ChannelForm);
        Assert.True(db.HasCredentials);
        Assert.Equal("Db", db.Source);

        var st = list[1];
        Assert.Equal("static-mp", st.DisplayName);
        Assert.Null(st.Alias);
        Assert.True(st.IsEnabled);
        Assert.Equal("mp_service", st.ChannelForm);
        Assert.True(st.HasCredentials);
        Assert.Equal("Static", st.Source);

        // DTO 零凭证字段
        Assert.Null(typeof(WeChatChannelCatalogItemDto).GetProperty("AppSecret"));
        Assert.Null(typeof(WeChatChannelCatalogItemDto).GetProperty("Token"));
        Assert.Null(typeof(WeChatChannelCatalogItemDto).GetProperty("EncodingAesKey"));
        Assert.Null(typeof(WeChatChannelCatalogItemDto).GetProperty("AppSecretCipher"));
    }

    /// <summary>目录端点契约形状：WeChatOperations.Query 权限 + REST GET /channels + GraphQL 显式关闭。</summary>
    [Fact]
    public void CatalogContract_RequiresOpsQuery_RestOnly_GraphQLClosed()
    {
        var method = typeof(IWeChatChannelCatalogService).GetMethod(nameof(IWeChatChannelCatalogService.ListChannelsAsync))!;
        var perm = method.GetCustomAttributes().OfType<RequirePermissionAttribute>().Single();
        Assert.Equal(new[] { "WeChatOperations.Query" }, perm.Permissions);

        var expose = method.GetCustomAttributes().OfType<TKW.Framework.CodeGeneration.ApiExposeAttribute>().Single();
        Assert.True(expose.ExposeRest);
        Assert.Equal("/channels", expose.RestRoute);
        Assert.Equal("GET", expose.RestMethod);
        Assert.False(expose.ExposeGraphQL);
    }

    /// <summary>状态聚合不依赖 IChannelConfigService：替换为抛异常 Fake 后仍可连接判定（DB 行凭证齐全 → Connected）。</summary>
    [Fact]
    public async Task Status_DoesNotDependOnChannelConfigService_DbRowConnected()
    {
        ConfigureExtraServices = s => s.Replace(ServiceDescriptor.Scoped<IChannelConfigService>(_ => new ThrowingChannelConfigService()));
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;

        var entity = await user.Use<WeChatChannelConfigEntityDataService>().EntityCreateAsync(new WeChatChannelConfigEntity
        {
            ChannelId = "ch-status-db",
            AppId = "wx-status-db",
            DisplayName = "状态 DB",
            IsEnabled = true,
            ChannelType = "wechat_event",
            ChannelForm = "mp_service",
            Verification = "none",
            AppSecretCipher = "cipher-a",
            TokenCipher = "",
            EncodingAESKeyCipher = "",
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, ct);
        Assert.True(entity.Id > 0);

        var status = await user.Use<IWeChatOperationsStatusService>().GetStatusSummaryAsync("ch-status-db", ct);

        Assert.True(status.Connected);
        Assert.Equal("channel config found", status.ConnectedDetail);
    }

    /// <summary>状态聚合：静态源通道（DB 无行）有凭证 → Connected=true；无凭证 → 未连接（目录并集语义）。</summary>
    [Fact]
    public async Task Status_StaticChannel_MergedCatalog_ReflectsConnectivity()
    {
        ConfigureWeChatOptions = o =>
        {
            o.Channels.Add(new WeChatChannelConfig { ChannelId = "static-ok", AppId = "wx-ok", AppSecret = "s" });
            o.Channels.Add(new WeChatChannelConfig { ChannelId = "static-nocred", AppId = "wx-no" });
        };
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;

        var ok = await user.Use<IWeChatOperationsStatusService>().GetStatusSummaryAsync("static-ok", ct);
        Assert.True(ok.Connected);
        Assert.Equal("channel config found", ok.ConnectedDetail);

        var noCred = await user.Use<IWeChatOperationsStatusService>().GetStatusSummaryAsync("static-nocred", ct);
        Assert.False(noCred.Connected);
        Assert.Equal("channel config found but credentials missing", noCred.ConnectedDetail);

        var missing = await user.Use<IWeChatOperationsStatusService>().GetStatusSummaryAsync("missing-ch", ct);
        Assert.False(missing.Connected);
        Assert.Equal("no channel config", missing.ConnectedDetail);
    }
}
