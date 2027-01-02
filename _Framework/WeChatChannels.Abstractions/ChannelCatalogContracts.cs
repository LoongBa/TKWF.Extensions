using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.WeChatChannels;

/// <summary>
/// 微信通道目录内部只读契约（E1 / CO-EXT-UI1010——跨扩展 C# 读面）。
/// <para><b>非 wire 契约</b>：<see cref="IDomainService"/> 仅进程内 C# 调用；<b>无</b> <c>[RequirePermission]</c>、
/// <b>无</b> <c>[ApiExpose]</c>、不进 <c>[GenerateController]</c> catalog——不暴露 REST/GraphQL 端点，也不引入
/// <c>WeChatChannels.Query</c> 权限传递（供运营面目录门面与状态聚合读取；运营门面自行以 <c>WeChatOperations.Query</c> 门控）。</para>
/// <para>数据口径（DB + 运行时并集）：DB 行来自 <c>WeChatChannelConfigEntityDataService</c>（<see cref="WeChatChannelCatalogSources.Db"/>）；
/// 运行时可用而 DB 无行的通道（平台静态源等）来自 <c>IChannelRegistry.GetAllAsync()</c>（<see cref="WeChatChannelCatalogSources.Static"/>，
/// 同 ChannelId 以 DB 行为准）；DOT 投影不含任何凭证明文/密文（<see cref="WeChatChannelCatalogEntry.HasCredentials"/> 仅布尔）。</para>
/// </summary>
public interface IWeChatChannelCatalogReader : IDomainService
{
    /// <summary>读取全部公众号通道目录条目（按 <see cref="WeChatChannelCatalogEntry.ChannelId"/> Ordinal 升序确定性输出；
    /// 无通道 → 空列表不抛）。</summary>
    Task<IReadOnlyList<WeChatChannelCatalogEntry>> ListCatalogAsync(CancellationToken ct = default);

    /// <summary>按 ChannelId 精确读取单个目录条目（空白/不存在 → null）。</summary>
    Task<WeChatChannelCatalogEntry?> GetCatalogEntryAsync(string channelId, CancellationToken ct = default);
}

/// <summary>通道目录条目的来源徽标值（<see cref="WeChatChannelCatalogEntry.Source"/> 单点常量）。</summary>
public static class WeChatChannelCatalogSources
{
    /// <summary>DB 权威行（<c>TKWF_WeChatChannelConfig</c>——治理面可 CRUD，Permission=100 覆盖静态源）。</summary>
    public const string Db = "Db";

    /// <summary>运行时静态源（<c>IChannelRegistry</c> 聚合的平台库 Options 投影——DB 无同 id 行时才列出）。</summary>
    public const string Static = "Static";
}

/// <summary>
/// 通道目录瘦投影（内部读契约；<b>不含凭证明文/密文</b>）。字段与运营面目录 DTO 对齐但独立于 wire 契约，
/// 不携带主键/时间戳/凭证信息。
/// </summary>
/// <param name="ChannelId">管理/内部寻址唯一值（ops 端点只接受它，不接受 Alias）。</param>
/// <param name="DisplayName">展示名（DB 行取存储值；静态源退化为 ChannelId）。</param>
/// <param name="Alias">对外路由别名（可空；仅 Federation 外部入口按 alias/ChannelId 双键解析；管理/运营面不按 alias 寻址）。</param>
/// <param name="IsEnabled">启用状态（UI 过滤可用通道的权威信号）。</param>
/// <param name="ChannelForm">通道形态（mp_service/mp_subscription/mini_program/work_wechat；静态源缺省 mp_service）。</param>
/// <param name="HasCredentials">是否已配置凭证（明文/密文均不回显，仅布尔指示可出站）。</param>
/// <param name="Source">数据来源（<see cref="WeChatChannelCatalogSources"/>：Db / Static）。</param>
public sealed record WeChatChannelCatalogEntry(
    string ChannelId,
    string DisplayName,
    string? Alias,
    bool IsEnabled,
    string ChannelForm,
    bool HasCredentials,
    string Source);
