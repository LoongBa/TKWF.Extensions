using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.Permissions.Abstractions;
using TKWF.Ext.WeChatChannels;
using TKWF.Ext.WeChatOperations.DTOs;

namespace TKWF.Ext.WeChatOperations;

/// <summary>
/// 运营面通道目录门面（E1 / CO-EXT-UI1010——DMP v0.10.10 §二 E1）：
/// 仅因 <c>WeChatOperations.Query</c> 权限即可读取通道瘦目录（无需 <c>WeChatChannels.Query</c>——数据经
/// <see cref="IWeChatChannelCatalogReader"/> 内部只读契约，不经过 <c>IChannelConfigService</c> 权限面）。
/// <para>数据源 = DB 权威行 + 运行时 <c>IChannelRegistry</c> 并集（<c>Source</c> 徽标区分 Db/Static）；DTO 不含任何
/// 凭证明文/密文。REST：<c>GET /api/wechat-ops/channels</c>（<c>ExposeGraphQL=false</c> 最小暴露面）。</para>
/// </summary>
public interface IWeChatChannelCatalogService : IDomainService
{
    /// <summary>通道瘦目录列表（按 ChannelId Ordinal 升序；字段 ChannelId/DisplayName/Alias/IsEnabled/ChannelForm/HasCredentials/Source；
    /// 无通道 → 空列表不抛）。
    /// <para>REST：<c>GET /api/wechat-ops/channels</c>（权限 <c>WeChatOperations.Query</c>）。</para></summary>
    [RequirePermission("WeChatOperations.Query")]
    [ApiExpose(RestRoute = "/channels", RestMethod = "GET", ExposeGraphQL = false)]
    Task<IReadOnlyList<WeChatChannelCatalogItemDto>> ListChannelsAsync(CancellationToken ct = default);
}

/// <inheritdoc />
[DiContractIgnore]
[GenerateController]
public sealed class WeChatChannelCatalogService : DomainServiceBase, IWeChatChannelCatalogService
{
    private IWeChatChannelCatalogReader? _reader;
    private IWeChatChannelCatalogReader Reader => _reader ??= User.Use<IWeChatChannelCatalogReader>();

    /// <summary>构造——IDomainUser 帧内供给（AddConstructibleService 守卫工厂）；不注入任何门面/DataService。</summary>
    public WeChatChannelCatalogService(IDomainUser user) : base(user) { }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WeChatChannelCatalogItemDto>> ListChannelsAsync(CancellationToken ct = default)
    {
        var entries = await Reader.ListCatalogAsync(ct);
        return entries
            .Select(e => new WeChatChannelCatalogItemDto(
                ChannelId: e.ChannelId,
                DisplayName: e.DisplayName,
                Alias: e.Alias,
                IsEnabled: e.IsEnabled,
                ChannelForm: e.ChannelForm,
                HasCredentials: e.HasCredentials,
                Source: e.Source))
            .ToList();
    }
}
