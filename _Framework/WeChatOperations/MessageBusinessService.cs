using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.AuditLogging;
using TKWF.Ext.FeatureManagement;
using TKWF.Ext.Permissions.Abstractions;

namespace TKWF.Ext.WeChatOperations;

/// <summary>
/// 消息业务总开关受控读写门面（V0.11.0 T40——DMP-Lite 微信运营页"消息业务总开关"）。
/// <para>权威源不变：<c>WeChatOperations.MessageBusiness</c>（FeatureManagement Global 层 DB 值，唯一写路径
/// <see cref="IFeatureManager.SetValueAsync"/>）——本门面只是带权限键 + 业务审计的受控投影，不是第二份存储（P2）。
/// feature 名硬编码常量，签名不接受 name 参数（防退化为通用 Feature 写面）。</para>
/// <para>语义：<c>EffectiveEnabled = Options.MessageBusinessEnabled &amp;&amp; (Global 行值 ?? true)</c>——
/// Options 显式 false 为<b>硬关</b>（写 DB true 不生效，<see cref="MessageBusinessStateDto.OptionsOverride"/> 如实回显）。</para>
/// <para>审计：经 <see cref="IBusinessAuditWriter.SaveStrictAsync"/>（留痕失败即中止，对齐 P7"不静默降级"）；
/// 未启用 AuditLogging 的宿主（writer 未注册）→ WARN 跳过。</para>
/// </summary>
public interface IMessageBusinessService : IDomainService
{
    /// <summary>
    /// 读取消息业务总开关状态（生效值 / Options 值 / Global 层 DB 值 / Options 是否硬关覆盖）。
    /// <para>REST：<c>GET /api/wechat-ops/message-business</c>。</para>
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    [RequirePermission("WeChatOperations.Query")]
    [ApiExpose(RestRoute = "/message-business", RestMethod = "GET", ExposeGraphQL = false)]
    Task<MessageBusinessStateDto> GetMessageBusinessAsync(CancellationToken ct = default);

    /// <summary>
    /// 设置消息业务总开关（写 FeatureManagement Global 层 + 业务审计；返回写后状态）。
    /// <para>REST：<c>POST /api/wechat-ops/message-business</c>（wire DTO body——无敏感字段）。</para>
    /// <para>模块级全局：作用于全部 channel（feature 全 channel 一份），与 channel 选择器无关。</para>
    /// </summary>
    /// <param name="request">开关目标值。</param>
    /// <param name="ct">取消令牌。</param>
    [RequirePermission("WeChatOperations.Manage")]
    [ApiExpose(RestRoute = "/message-business", RestMethod = "POST", ExposeGraphQL = false)]
    Task<MessageBusinessStateDto> SetMessageBusinessEnabledAsync(
        SetMessageBusinessEnabledRequest request, CancellationToken ct = default);
}

/// <inheritdoc />
[DiContractIgnore]
[GenerateController]
public sealed class MessageBusinessService : DomainServiceBase, IMessageBusinessService
{
    private readonly WeChatOperationsOptions _options;
    private readonly ILogger? _logger;

    private IFeatureManager? _featureManager;
    private IFeatureManager Manager => _featureManager ??= User.Use<IFeatureManager>();

    public MessageBusinessService(
        IDomainUser user,
        IOptions<WeChatOperationsOptions>? options = null,
        ILogger? logger = null) : base(user)
    {
        _options = options?.Value ?? new WeChatOperationsOptions();
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<MessageBusinessStateDto> GetMessageBusinessAsync(CancellationToken ct = default)
    {
        var dbValue = await ReadGlobalDbValueAsync(ct);
        return BuildState(dbValue);
    }

    /// <inheritdoc />
    public async Task<MessageBusinessStateDto> SetMessageBusinessEnabledAsync(
        SetMessageBusinessEnabledRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = WeChatOperationsFeatureNames.MessageBusiness;
        var target = request.Enabled ? "true" : "false";

        var before = await ReadGlobalDbValueAsync(ct);
        await Manager.SetValueAsync(name, target, FeatureProviders.Global, null, ct);

        MessageBusinessStateDto state;
        try
        {
            state = BuildState(await ReadGlobalDbValueAsync(ct));
            await WriteAuditStrictAsync(request.Enabled, before, state, ct);
        }
        catch
        {
            await RestoreAsync(name, before, CancellationToken.None);
            throw;
        }

        return state;
    }

    /// <summary>审计严格失败补偿：恢复写入前的 Global 层值（无旧值则删除）——不静默留下未审计的开关变更。</summary>
    private async Task RestoreAsync(string name, string? before, CancellationToken ct)
    {
        try
        {
            if (before is null)
                await Manager.DeleteValueAsync(name, FeatureProviders.Global, null, ct);
            else
                await Manager.SetValueAsync(name, before, FeatureProviders.Global, null, ct);
        }
        catch (Exception ex)
        {
            _logger?.LogCritical(ex,
                "消息业务总开关审计失败后补偿恢复失败——开关可能已变更且无审计留痕（需人工核对）：Name={Name} Before={Before}",
                name, before);
        }
    }

    /// <summary>直读 FeatureManagement Global 层存值（不经 User→Role→Tenant 分层——与微信回调匿名读路径对齐）。</summary>
    private async Task<string?> ReadGlobalDbValueAsync(CancellationToken ct)
    {
        var values = await Manager.GetFeatureValuesAsync(FeatureProviders.Global, null, ct);
        return values.FirstOrDefault(v => v.Name == WeChatOperationsFeatureNames.MessageBusiness)?.Value;
    }

    private MessageBusinessStateDto BuildState(string? dbRaw)
    {
        var optionsEnabled = _options.MessageBusinessEnabled;
        var dbValue = dbRaw is null ? (bool?)null : bool.TryParse(dbRaw, out var parsed) && parsed;
        var effective = optionsEnabled && (dbRaw is null || (bool.TryParse(dbRaw, out var enabled) && enabled));
        return new MessageBusinessStateDto(
            EffectiveEnabled: effective,
            OptionsEnabled: optionsEnabled,
            DbValue: dbValue,
            OptionsOverride: !optionsEnabled && dbValue == true);
    }

    private async Task WriteAuditStrictAsync(
        bool enabled, string? before, MessageBusinessStateDto state, CancellationToken ct)
    {
        if (User.IsNoAuditActive) return;
        if (User.GetOptionalService<IBusinessAuditWriterAvailability>() is null)
        {
            _logger?.LogWarning("消息业务总开关写入：IBusinessAuditWriter 未注册（AuditLogging 未启用）——本次写操作无业务审计留痕");
            return;
        }
        var writer = User.Use<IBusinessAuditWriter>();

        await writer.SaveStrictAsync(new BusinessAuditEntry(
            AuditActor.User(User.UserId ?? "unknown", User.UserName),
            new AuditTarget("WeChatOperations.MessageBusiness", WeChatOperationsFeatureNames.MessageBusiness),
            AuditActionType.Configured,
            DateTimeOffset.UtcNow,
            Summary: $"enabled={enabled}; effective={state.EffectiveEnabled}; optionsOverride={state.OptionsOverride}",
            Before: before,
            After: enabled ? "true" : "false"), ct);
    }
}

/// <summary>消息业务总开关状态（只读投影——<b>不含任何凭证</b>）。</summary>
/// <param name="EffectiveEnabled">生效值（<c>Options.MessageBusinessEnabled &amp;&amp; (Global 行值 ?? true)</c>——页面展示以此为准）。</param>
/// <param name="OptionsEnabled">启动期 Options 值（false = 配置硬关）。</param>
/// <param name="DbValue">FeatureManagement Global 层存值（null = 未存值，按默认 true）。</param>
/// <param name="OptionsOverride">true = Options 硬关覆盖 DB 写入（写 true 不生效，页面须提示）。</param>
public sealed record MessageBusinessStateDto(
    bool EffectiveEnabled,
    bool OptionsEnabled,
    bool? DbValue,
    bool OptionsOverride);

/// <summary>消息业务总开关写入请求（wire DTO——无敏感字段）。</summary>
/// <param name="Enabled">目标值（true = 开启本地自动回复；false = 停发并统一维护提示）。</param>
public sealed record SetMessageBusinessEnabledRequest(bool Enabled);
