using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.Federation;

namespace TKWF.Ext.WeChatChannels;

/// <summary>
/// 通道目录内部只读实现（E1 / CO-EXT-UI1010）——DB 权威行 + 运行时 <see cref="IChannelRegistry"/> 并集。
/// <para><b>非 wire 实现类</b>：不挂 <c>[GenerateController]</c>（对齐非 catalog 内部接口先例——不生成端点），
/// 经 <c>AddConstructibleService&lt;IWeChatChannelCatalogReader, WeChatChannelCatalogReader&gt;()</c> 注册，
/// 调用方 <c>User.Use&lt;IWeChatChannelCatalogReader&gt;()</c> 帧内解析；实现继承 <see cref="DomainServiceBase"/>，
/// DataService 经基类 <c>User.Use&lt;WeChatChannelConfigEntityDataService&gt;()</c> 懒加载（DI004 零豁免）。</para>
/// <para><b>数据口径</b>：① DB 行（<c>TKWF_WeChatChannelConfig</c>）→ Source=Db，取实体字段（不含凭证）；
/// ② 运行时并集 = <c>IChannelRegistry.GetAllAsync()</c>（平台静态源 Priority 0 + WeChatChannels DB 源 Priority 100
/// 合并去重）仅取 <c>PlatformType == "wechat"</c>；DB 无同 id 行者 → Source=Static（DisplayName 退化为 ChannelId，
/// ChannelForm 取 Extra["channel_form"] 缺省 mp_service，HasCredentials 由明文投影字段是否存在判定）。
/// 同 ChannelId 以 DB 行为准（与 WeChatChannelRegistrySource Priority=100 覆盖语义一致）。</para>
/// <para><b>降级</b>：<c>IChannelRegistry</c> 未注册（未启用 Federation/平台装配）→ 仅返回 DB 行（静态通道运行时本不可选，
/// 不显示幻影）；registry 读取异常（非取消）→ Warning 日志后返回 DB 行（只读目录不可因并集失败阻断运营治理面）。</para>
/// <para><b>安全</b>：条目不含任何凭证明文/密文（<see cref="WeChatChannelCatalogEntry.HasCredentials"/> 仅布尔）。</para>
/// </summary>
[DiContractIgnore]
public sealed class WeChatChannelCatalogReader : DomainServiceBase, IWeChatChannelCatalogReader
{
    private const int DbListLimit = 1000;
    private const string DefaultChannelForm = "mp_service";

    private readonly ILogger<WeChatChannelCatalogReader>? _logger;

    private WeChatChannelConfigEntityDataService? _ds;
    private WeChatChannelConfigEntityDataService Ds => _ds ??= User.Use<WeChatChannelConfigEntityDataService>();

    /// <summary>构造——IDomainUser 帧内供给；logger 可选（DI 解析路径注入，极端降级路径可空不阻断）。</summary>
    public WeChatChannelCatalogReader(IDomainUser user, ILogger<WeChatChannelCatalogReader>? logger = null) : base(user)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WeChatChannelCatalogEntry>> ListCatalogAsync(CancellationToken ct = default)
    {
        // 上限 1000 无分页（EntitySelectAsync count 参数硬编码）——通道数量级为个位数~几十（平台手工维护），
        // 一次性全量投影语义保留；超出请评审增分页重载（对齐 ListChannelsAsync 契约——不静默截断）。
        var entities = await Ds.EntitySelectAsync(null, 0, DbListLimit, q => q.OrderBy(e => e.ChannelId), ct);
        var entries = new List<WeChatChannelCatalogEntry>(entities.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in entities)
        {
            if (string.IsNullOrWhiteSpace(e.ChannelId)) continue;
            if (!seen.Add(e.ChannelId)) continue;
            entries.Add(ToEntry(e));
        }

        // 运行时并集（可选）：IChannelRegistry 未注册（未启用 Federation/平台装配）→ DB-only；
        // 以 User.Use<IChannelRegistry>() 帧内解析（守卫工厂要求 CurrentAopUser，禁 GetOptionalService 直取）；
        // 未装配 → 捕获 DomainGuardException 走 DB-only；读取异常（非取消）→ Warning + DB-only（不阻断管理面只读目录）。
        IChannelRegistry? registry = null;
        try
        {
            registry = User.Use<IChannelRegistry>();
        }
        catch (DomainGuardException ex)
        {
            _logger?.LogDebug("通道目录运行时并集不可用（IChannelRegistry 未装配/未启用 Federation）——仅返回 DB 权威行：{Message}", ex.Message);
        }

        if (registry is not null)
        {
            try
            {
                var all = await registry.GetAllAsync(ct);
                foreach (var cfg in all)
                {
                    if (!string.Equals(cfg.PlatformType, "wechat", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.IsNullOrWhiteSpace(cfg.ChannelId)) continue;
                    // 同 ChannelId 以 DB 权威行为准（与 WeChatChannelRegistrySource Priority=100 语义一致）
                    if (!seen.Add(cfg.ChannelId)) continue;
                    entries.Add(ToEntry(cfg));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogWarning(ex,
                    "通道目录读取 IChannelRegistry 失败——降级为 DB 权威行（静态通道不显示）：{Message}", ex.Message);
                System.Diagnostics.Debug.WriteLine(
                    $"[WeChatChannelCatalogReader] IChannelRegistry 读取失败——降级为 DB 行：{ex.Message}");
            }
        }

        entries.Sort((a, b) => StringComparer.Ordinal.Compare(a.ChannelId, b.ChannelId));
        return entries;
    }

    /// <inheritdoc />
    public async Task<WeChatChannelCatalogEntry?> GetCatalogEntryAsync(string channelId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(channelId)) return null;
        var all = await ListCatalogAsync(ct);
        return all.FirstOrDefault(e => string.Equals(e.ChannelId, channelId, StringComparison.Ordinal));
    }

    private static WeChatChannelCatalogEntry ToEntry(WeChatChannelConfigEntity e)
        => new(
            ChannelId: e.ChannelId,
            DisplayName: e.DisplayName,
            Alias: e.Alias,
            IsEnabled: e.IsEnabled,
            ChannelForm: e.ChannelForm,
            HasCredentials: !string.IsNullOrWhiteSpace(e.AppSecretCipher)
                || !string.IsNullOrWhiteSpace(e.TokenCipher)
                || !string.IsNullOrWhiteSpace(e.EncodingAESKeyCipher),
            Source: WeChatChannelCatalogSources.Db);

    private static WeChatChannelCatalogEntry ToEntry(ChannelConfig c)
    {
        var form = c.Extra.TryGetValue("channel_form", out var f) && !string.IsNullOrWhiteSpace(f)
            ? f
            : DefaultChannelForm;
        var hasCredentials = !string.IsNullOrWhiteSpace(c.AppSecret)
            || (c.Extra.TryGetValue("Token", out var token) && !string.IsNullOrWhiteSpace(token))
            || (c.Extra.TryGetValue("EncodingAESKey", out var aesKey) && !string.IsNullOrWhiteSpace(aesKey));
        return new(
            ChannelId: c.ChannelId,
            DisplayName: c.ChannelId,
            Alias: c.Alias,
            IsEnabled: c.IsEnabled,
            ChannelForm: form,
            HasCredentials: hasCredentials,
            Source: WeChatChannelCatalogSources.Static);
    }
}
