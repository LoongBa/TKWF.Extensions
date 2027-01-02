using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Transactions;
using TKWF.Ext.Permissions.Abstractions;
using TKWF.Ext.WeChatChannels;
using TKWF.Ext.WeChatOperations.DTOs;
using TKWF.Federation.WeChat;

namespace TKWF.Ext.WeChatOperations;

/// <summary>
/// 公众号菜单门面（两阶段底层能力——设计文档 §3.3.2）——
/// 拉取当前菜单（get_current_selfmenu_info）/ 全量覆盖发布（menu/create）/ 本地基准快照 / 版本备份 / 回滚 / 删除。
/// <para>职责分离（Oracle P1）：发布动作 MenuVersion（记内容 before/after JSON + 发布人/结果——回滚数据源）
/// + MenuPublishLog（记审计 who/when/action=Read/Create/Delete/Test，不含 JSON）同时记录——同一事务保证
/// MenuSnapshot 与 MenuVersion 一致性（Oracle P2）；非发布操作（读取/删除）只记 MenuPublishLog。</para>
/// <para>出站：经 <see cref="WeChatApiClient"/>（平台库——typed client DI 注入，凭证经 IWeChatCredentialResolver
/// 解析——DB 优先 → Options 降级；非 IDomainService 基础设施，可 ctor 注入）。</para>
/// <para>消费方：<c>User.Use&lt;IMenuService&gt;()</c>（AddConstructibleService 守卫工厂，帧内解析）。</para>
/// </summary>
public interface IMenuService : IDomainService
{
    /// <summary>拉取当前生效菜单（get_current_selfmenu_info——拉微信 → 存 MenuSnapshot 本地基准 + 记 PublishLog Read）；
    /// 返回结构化结果（菜单未配置 → null）。
    /// <para>REST：<c>GET /api/wechat-ops/channels/{channelId}/menu</c>。</para></summary>
    [RequirePermission("WeChatOperations.Manage")]
    [ApiExpose(RestRoute = "/channels/{channelId}/menu", RestMethod = "GET")]
    Task<WeChatSelfMenuInfoResult?> GetCurrentAsync(string channelId, CancellationToken ct = default);

    /// <summary>发布/全量覆盖自定义菜单（menu/create raw JSON 透传 → 拉取确认 → 事务：MenuSnapshot 更新 +
    /// MenuVersion 追加 + MenuPublishLog Create）——返回发布后当前菜单结构（确认拉取）。
    /// <para><b>best-effort 确认语义（v0.8.1，ADR-Federation.WeChat-菜单发布确认语义）</b>：确认拉取失败
    /// （网络/超时/限流/微信 5xx——非形状缺陷）时仍以提交结构落本地（快照/版本/审计 Remark 标注），
    /// 后续 <see cref="GetCurrentAsync"/> 拉取微信侧真实状态自愈——消除"微信侧已生效、本地未落"半成功副作用。
    /// 失败时返回的为<b>提交结构包装的降级结果</b>（非微信侧真实结构）；极端（提交 JSON 非法）→ 返回 null 且快照置空。</para>
    /// <para>REST：<c>POST /api/wechat-ops/channels/{channelId}/menu</c>（单复杂参数 <see cref="PublishMenuRequest"/> → [FromBody]——menuJson 走 body 防 URL/日志泄漏）。</para></summary>
    [RequirePermission("WeChatOperations.Manage")]
    [ApiExpose(RestRoute = "/channels/{channelId}/menu", RestMethod = "POST")]
    Task<WeChatSelfMenuInfoResult?> PublishAsync(string channelId, PublishMenuRequest request, CancellationToken ct = default);

    /// <summary>版本历史（MenuVersion——按 VersionNo 升序；回滚数据源列表）。
    /// <para>REST：<c>GET /api/wechat-ops/channels/{channelId}/menu/versions</c>。</para></summary>
    [RequirePermission("WeChatOperations.Query")]
    [ApiExpose(RestRoute = "/channels/{channelId}/menu/versions", RestMethod = "GET")]
    Task<IReadOnlyList<MenuVersionEntity>> ListVersionsAsync(string channelId, CancellationToken ct = default);

    /// <summary>回滚到指定版本（加载该版本 AfterJson 重新发布 → 追加新版本 + 审计——同 PublishAsync 全链）。
    /// <para>REST：<c>POST /api/wechat-ops/channels/{channelId}/menu/rollback</c>（单复杂参数 <see cref="RollbackMenuRequest"/> → [FromBody]）。</para></summary>
    [RequirePermission("WeChatOperations.Manage")]
    [ApiExpose(RestRoute = "/channels/{channelId}/menu/rollback", RestMethod = "POST")]
    Task<WeChatSelfMenuInfoResult?> RollbackAsync(string channelId, RollbackMenuRequest request, CancellationToken ct = default);

    /// <summary>菜单树 click 类型按钮标识列表（递归收集 click 按钮 Key——DMP-Lite 5.4 自动生成映射行；
    /// 数据源 = 本地基准快照 JSON（<see cref="MenuSnapshotEntity.MenuJson"/>——发布/拉取确认的结构化 poco 序列化）；
    /// 快照空/解析失败 → 空列表）。
    /// <para>REST：<c>GET /api/wechat-ops/channels/{channelId}/menu/click-keys</c>（V0.10.1 反向治理——
    /// DMP AdminUI click 映射页数据源真实业务消费，oracle-pro6 裁决补 REST；ExposeGraphQL 显式关闭，
    /// 最小暴露面——SG3/REST 客户端走 REST 通道）。</para></summary>
    [RequirePermission("WeChatOperations.Query")]
    [ApiExpose(RestRoute = "/channels/{channelId}/menu/click-keys", RestMethod = "GET", ExposeGraphQL = false)]
    Task<IReadOnlyList<string>> GetClickKeysAsync(string channelId, CancellationToken ct = default);
}

/// <summary>
/// 菜单内部能力 C# 接口（V0.12.0——非 catalog 契约面 / 不驻 wire：无 <c>[GenerateController]</c>，不生成 REST/GraphQL）。
/// <para>对齐 ADR-WeChatOperations-内部编排入口不驻契约面：「wire 契约只承载 wire 方法」——本接口方法为
/// 内部能力（<see cref="IMenuService"/> 契约面外），由独立实现类 <see cref="MenuInternalService"/> 承载
/// （v4.10.234 适配：SG1b W10 B21 门面接口按全名 Ordinal 确定性选择，单实现多 IDomainService 接口会被内部接口
/// 抢占契约面；wire 门面实现类只实现 wire 接口，内部接口实现类不挂 <c>[GenerateController]</c> 自然不暴露）。</para>
/// </summary>
public interface IMenuInternalService : IDomainService
{
    /// <summary>本地基准快照（MenuSnapshot——最近一次发布/拉取确认的完整 JSON；无 → null）。
    /// <para>内部能力：<see cref="MenuService.PublishAsync"/> / <see cref="MenuService.GetClickKeysAsync"/> 数据源；非 wire（无 REST/GraphQL）。</para></summary>
    [RequirePermission("WeChatOperations.Query")]
    Task<string?> GetSnapshotAsync(string channelId, CancellationToken ct = default);

    /// <summary>删除当前自定义菜单（menu/delete + PublishLog Delete 审计——本地快照/版本保留可追溯）。
    /// <para>内部能力（能力保全）：高操作权限，无 wire 消费证据——非 wire（无 REST/GraphQL）。</para></summary>
    [RequirePermission("WeChatOperations.Manage")]
    Task DeleteAsync(string channelId, CancellationToken ct = default);
}

/// <inheritdoc />
[DiContractIgnore]
[GenerateController]
public sealed class MenuService : DomainServiceBase, IMenuService
{
    private readonly WeChatApiClient _apiClient;
    private readonly ITransactionManager _transactionManager;
    private readonly ILogger? _logger;

    private MenuSnapshotEntityDataService? _snapDs;
    private MenuSnapshotEntityDataService SnapDs => _snapDs ??= User.Use<MenuSnapshotEntityDataService>();
    private MenuVersionEntityDataService? _verDs;
    private MenuVersionEntityDataService VerDs => _verDs ??= User.Use<MenuVersionEntityDataService>();
    private MenuPublishLogEntityDataService? _logDs;
    private MenuPublishLogEntityDataService LogDs => _logDs ??= User.Use<MenuPublishLogEntityDataService>();

    public MenuService(IDomainUser user, WeChatApiClient apiClient, ITransactionManager transactionManager, ILogger? logger = null)
        : base(user)
    {
        _apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
        _transactionManager = transactionManager ?? throw new ArgumentNullException(nameof(transactionManager));
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<WeChatSelfMenuInfoResult?> GetCurrentAsync(string channelId, CancellationToken ct = default)
    {
        var cfg = await ResolveConfigAsync(channelId, ct);
        var token = await _apiClient.GetAccessTokenAsync(cfg.AppId, "mp", ct);
        var result = await _apiClient.GetCurrentSelfMenuInfoAsync(token, ct);

        // 本地基准快照（存在 → 更新；不存在 → 创建）+ PublishLog Read 审计
        await using var scope = await BeginTxAsync(ct);
        await UpsertSnapshotAsync(channelId, result, ct);
        await LogDs.EntityCreateAsync(new MenuPublishLogEntity
        {
            ChannelId = channelId,
            Operator = Operator(),
            OperateAt = DateTime.UtcNow,
            Action = 1, // Read
            Remark = "get_current_selfmenu_info 拉取确认",
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, ct);
        await scope.CommitAsync(ct);
        return result;
    }

    /// <inheritdoc />
    public async Task<WeChatSelfMenuInfoResult?> PublishAsync(string channelId, PublishMenuRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.MenuJson);
        var menuJson = request.MenuJson;
        var cfg = await ResolveConfigAsync(channelId, ct);
        var token = await _apiClient.GetAccessTokenAsync(cfg.AppId, "mp", ct);
        var beforeJson = await ReadSnapshotAsync(channelId, ct);

        await _apiClient.CreateMenuAsync(token, menuJson, ct);
        // 拉取确认（发布成功语义）——best-effort：微信侧已生效、确认拉取失败（网络/超时/限流/微信 5xx）时
        // 以提交结构 WrapSubmittedMenuJson 落本地（快照/版本/审计仍记），后续 GetCurrentAsync 拉取真实状态自愈
        WeChatSelfMenuInfoResult? confirmed;
        var confirmFailed = false;
        try
        {
            confirmed = await _apiClient.GetCurrentSelfMenuInfoAsync(token, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // 含超时型（TaskCanceledException 且 ct 未取消——HttpClient 超时默认如此）；真取消（ct 已请求）传播
            _logger?.LogWarning(ex, "菜单发布到微信成功，但确认拉取失败（best-effort 落库，下次 GetCurrentAsync 自愈）：channelId={ChannelId}", channelId);
            confirmed = WrapSubmittedMenuJson(menuJson);
            confirmFailed = true;
        }

        // 事务：MenuSnapshot 更新 + MenuVersion 追加（VersionNo 递增）+ PublishLog Create 审计
        await using var scope = await BeginTxAsync(ct);
        await UpsertSnapshotAsync(channelId, confirmed, ct);
        var versionNo = (await VerDs.EntitySelectAsync(v => v.ChannelId == channelId, 0, int.MaxValue,
                q => q.OrderByDescending(v => v.VersionNo), ct).ConfigureAwait(false)).FirstOrDefault()?.VersionNo ?? 0;
        await VerDs.EntityCreateAsync(new MenuVersionEntity
        {
            ChannelId = channelId,
            VersionNo = versionNo + 1,
            BeforeJson = beforeJson,
            AfterJson = menuJson,          // 本版本最终结构（raw JSON 透传原样——回滚数据源）
            Operator = Operator(),
            PublishedAt = DateTime.UtcNow,
            Result = 1,                    // Success
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, ct);
        await LogDs.EntityCreateAsync(new MenuPublishLogEntity
        {
            ChannelId = channelId,
            Operator = Operator(),
            OperateAt = DateTime.UtcNow,
            Action = 2,                    // Create（发布）
            Remark = $"menu/create 发布（v{versionNo + 1}）{(confirmFailed ? "（确认拉取失败 best-effort）" : string.Empty)}",
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, ct);
        await scope.CommitAsync(ct);
        return confirmed;
    }

    /// <summary>本地基准快照读取（内部数据源——wire 方法 PublishAsync/GetClickKeysAsync 使用）。</summary>
    private async Task<string?> ReadSnapshotAsync(string channelId, CancellationToken ct)
    {
        var snap = await SnapDs.EntityGetAsync(s => s.ChannelId == channelId, ct);
        return snap is null or { MenuJson: "" } ? null : snap.MenuJson;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MenuVersionEntity>> ListVersionsAsync(string channelId, CancellationToken ct = default)
        => await VerDs.EntitySelectAsync(v => v.ChannelId == channelId, 0, 1000,
            q => q.OrderBy(v => v.VersionNo), ct);

    /// <inheritdoc />
    public async Task<WeChatSelfMenuInfoResult?> RollbackAsync(string channelId, RollbackMenuRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.VersionId <= 0) throw new ArgumentException("versionId 必填", nameof(request));
        var version = await VerDs.EntityGetAsync(v => v.Id == request.VersionId, ct);
        if (version is null)
            throw new InvalidOperationException($"菜单版本不存在：Id={request.VersionId}");
        if (version.ChannelId != channelId)
            throw new InvalidOperationException($"菜单版本不属于该公众号：版本属 ChannelId={version.ChannelId}，请求属 {channelId}");
        return await PublishAsync(version.ChannelId, new PublishMenuRequest(version.AfterJson), ct);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetClickKeysAsync(string channelId, CancellationToken ct = default)
    {
        var menuJson = await ReadSnapshotAsync(channelId, ct);
        if (string.IsNullOrWhiteSpace(menuJson)) return Array.Empty<string>();

        WeChatSelfMenuInfoResult? result;
        try
        {
            result = JsonSerializer.Deserialize<WeChatSelfMenuInfoResult>(menuJson);
        }
        catch (JsonException)
        {
            return Array.Empty<string>();   // 快照损坏 → 空列表（对齐"快照空/解析失败 → 空列表"语义）
        }
        if (result?.SelfMenuInfo?.Button is not { Length: > 0 } buttons)
            return Array.Empty<string>();

        var keys = new List<string>();
        CollectClickKeys(buttons, keys);
        return keys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>递归收集 click 类型按钮 Key（SubButton 子菜单递归——菜单树全深度；非 click 类型跳过）。</summary>
    private static void CollectClickKeys(WeChatMenuButton[] buttons, List<string> keys)
    {
        foreach (var button in buttons)
        {
            if (button is null) continue;
            if (string.Equals(button.Type, "click", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(button.Key))
                keys.Add(button.Key);
            if (button.SubButton is { Length: > 0 })
                CollectClickKeys(button.SubButton, keys);
        }
    }

    // ─── 内部（框架红线合规：DataService 经 User.Use 懒加载，零 ORM） ───

    private Task<ITransactionScope> BeginTxAsync(CancellationToken ct)
        => _transactionManager.BeginAsync(ct: ct);

    private async Task UpsertSnapshotAsync(string channelId, WeChatSelfMenuInfoResult? current, CancellationToken ct)
    {
        var snap = await SnapDs.EntityGetAsync(s => s.ChannelId == channelId, ct);
        var menuJson = SerializeForSnapshot(current);
        if (snap is null)
        {
            await SnapDs.EntityCreateAsync(new MenuSnapshotEntity
            {
                ChannelId = channelId,
                MenuJson = menuJson,
                UpdatedAt = DateTime.UtcNow,
                CreateTime = DateTime.UtcNow,
                UpdateTime = DateTime.UtcNow,
            }, ct);
        }
        else
        {
            snap.MenuJson = menuJson;
            snap.UpdatedAt = DateTime.UtcNow;
            snap.UpdateTime = DateTime.UtcNow;
            await SnapDs.EntityUpdateAsync(snap, ct);
        }
    }

    /// <summary>快照承载（结构化 poco → JSON——本地权威基线；无菜单（is_menu_open=0/null）→ 空快照）。</summary>
    private static string SerializeForSnapshot(WeChatSelfMenuInfoResult? current)
        => current is null ? "" : System.Text.Json.JsonSerializer.Serialize(current);

    /// <summary>确认拉取失败时以提交结构构造快照承载（<c>{"is_menu_open":1,"selfmenu_info":&lt;raw&gt;}</c>——
    /// POCO 形状，<see cref="GetClickKeysAsync"/> 可解析；raw 内 sub_button 数组形状由
    /// <see cref="WeChatSubButtonListConverter"/> 接受；极端（raw 非合法 JSON 对象）→ null 空快照，
    /// 版本 AfterJson 仍保 raw 可回滚）。</summary>
    private static WeChatSelfMenuInfoResult? WrapSubmittedMenuJson(string menuJson)
    {
        try
        {
            return JsonSerializer.Deserialize<WeChatSelfMenuInfoResult>(
                $"{{\"is_menu_open\":1,\"selfmenu_info\":{menuJson}}}");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<WeChatChannelConfigDto> ResolveConfigAsync(string channelId, CancellationToken ct)
    {
        var cfg = await User.Use<IChannelConfigService>().GetByChannelIdAsync(channelId, ct);
        if (cfg is null)
            throw new InvalidOperationException($"公众号配置不存在：ChannelId={channelId}（请先经 IChannelConfigService.SaveChannelAsync 配置）");
        if (!cfg.IsEnabled)
            throw new DomainException($"公众号通道已停用：ChannelId={channelId}")
            { ErrorCode = WeChatChannelErrorCodes.ChannelDisabled };
        return cfg;
    }

    private string Operator()
        => User.IsAuthenticated && !string.IsNullOrWhiteSpace(User.UserId) ? User.UserId : "system";
}

/// <summary>
/// 菜单内部能力实现（非 wire——独立实现类，不挂 <c>[GenerateController]</c>，仅进程内 C# 接口）。
/// <para>框架 v4.10.234 / SG1b W10 B21 适配：门面接口按全名 Ordinal 确定性选择，单实现类多
/// <c>: IDomainService</c> 接口会被内部接口抢占契约面 → 内部能力独立实现类承载，wire 门面
/// <see cref="MenuService"/> 仅实现 <see cref="IMenuService"/>。</para>
/// </summary>
[DiContractIgnore]
internal sealed class MenuInternalService : DomainServiceBase, IMenuInternalService
{
    private readonly WeChatApiClient _apiClient;
    private readonly ITransactionManager _transactionManager;

    private MenuSnapshotEntityDataService? _snapDs;
    private MenuSnapshotEntityDataService SnapDs => _snapDs ??= User.Use<MenuSnapshotEntityDataService>();
    private MenuPublishLogEntityDataService? _logDs;
    private MenuPublishLogEntityDataService LogDs => _logDs ??= User.Use<MenuPublishLogEntityDataService>();

    public MenuInternalService(
        IDomainUser user,
        WeChatApiClient apiClient,
        ITransactionManager transactionManager)
        : base(user)
    {
        _apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
        _transactionManager = transactionManager ?? throw new ArgumentNullException(nameof(transactionManager));
    }

    /// <inheritdoc />
    public async Task<string?> GetSnapshotAsync(string channelId, CancellationToken ct = default)
    {
        var snap = await SnapDs.EntityGetAsync(s => s.ChannelId == channelId, ct);
        return snap is null or { MenuJson: "" } ? null : snap.MenuJson;
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string channelId, CancellationToken ct = default)
    {
        var cfg = await ResolveConfigAsync(channelId, ct);
        var token = await _apiClient.GetAccessTokenAsync(cfg.AppId, "mp", ct);
        await _apiClient.DeleteMenuAsync(token, ct);

        await using var scope = await _transactionManager.BeginAsync(ct: ct);
        // 本地快照置空（微信侧菜单已删——本地基准同步）
        var snap = await SnapDs.EntityGetAsync(s => s.ChannelId == channelId, ct);
        if (snap is not null)
        {
            snap.MenuJson = "";
            snap.UpdatedAt = DateTime.UtcNow;
            snap.UpdateTime = DateTime.UtcNow;
            await SnapDs.EntityUpdateAsync(snap, ct);
        }
        await LogDs.EntityCreateAsync(new MenuPublishLogEntity
        {
            ChannelId = channelId,
            Operator = Operator(),
            OperateAt = DateTime.UtcNow,
            Action = 3,                    // Delete
            Remark = "menu/delete 删除自定义菜单",
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, ct);
        await scope.CommitAsync(ct);
    }

    private async Task<WeChatChannelConfigDto> ResolveConfigAsync(string channelId, CancellationToken ct)
    {
        var cfg = await User.Use<IChannelConfigService>().GetByChannelIdAsync(channelId, ct);
        if (cfg is null)
            throw new InvalidOperationException($"公众号配置不存在：ChannelId={channelId}（请先经 IChannelConfigService.SaveChannelAsync 配置）");
        if (!cfg.IsEnabled)
            throw new DomainException($"公众号通道已停用：ChannelId={channelId}")
            { ErrorCode = WeChatChannelErrorCodes.ChannelDisabled };
        return cfg;
    }

    private string Operator()
        => User.IsAuthenticated && !string.IsNullOrWhiteSpace(User.UserId) ? User.UserId : "system";
}