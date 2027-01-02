using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Transactions;
using TKWF.Ext.AuditLogging;
using TKWF.Ext.Federation;
using TKWF.Federation.WeChat;

namespace TKWF.Ext.WeChatChannels;

/// <summary>
/// 公众号渠道配置门面实现（2026-11-05 拆分下沉——契约在 WeChatChannels.Abstractions，本类为主包实现）。
/// <para><b>凭证安全（Oracle P1）</b>：<see cref="SaveChannelAsync"/> 入参经 <see cref="SaveChannelRequest"/> wire DTO——
/// 三凭证字段（AppSecret/Token/EncodingAESKey）为<b>明文</b>经 body 传输（防 query string URL 泄漏）；门面经 keyed
/// <see cref="TKW.Framework.Domain.KeyManagement.ISymmetricKeyProvider"/> AES-GCM 加密落库；
/// DTO 投影 (<see cref="WeChatChannelConfigDto"/>) <b>不含凭证</b>——密文不回显。</para>
/// <para><b>V0.3.0 通道治理补齐</b>：连通性测试（经平台库 <see cref="WeChatApiClient.ProbeCredentialsAsync"/>，不触碰生产缓存）、
/// 结构化影响报告（<see cref="IChannelUsageGuard"/> 聚合，删除门禁同源）、领域业务审计（可选 AuditLogging.Abstractions；
/// 事务内严格失败回滚；Commit 成功后发布 <see cref="ChannelConfigChanged"/>）、凭证/身份 fail-closed 校验。</para>
/// </summary>
[DiContractIgnore]
[GenerateController]
public sealed class ChannelConfigService : DomainServiceBase, IChannelConfigService
{
    private readonly TKW.Framework.Domain.KeyManagement.ISymmetricKeyProvider _keys;
    private readonly ITransactionManager _transactionManager;
    private readonly ILogger<ChannelConfigService>? _logger;
    private readonly IReadOnlyList<IChannelUsageGuard> _usageGuards;
    private readonly IOptions<WeChatChannelsOptions> _options;
    private readonly IMemoryCache _memoryCache;

    /// <summary>节流检查-占位临界区（同进程内串行，防并发双击穿透；配合 IMemoryCache 绝对过期）。</summary>
    private static readonly object ConnectivityThrottleGate = new();

    private WeChatChannelConfigEntityDataService? _ds;
    private WeChatChannelConfigEntityDataService Ds => _ds ??= User.Use<WeChatChannelConfigEntityDataService>();

    /// <summary>D03 1.6 channel alias slug 规则——3-64 位小写字母/数字/连字符，首字符须字母或数字
    /// （值已 Trim + ToLowerInvariant 归一后匹配；请求空白时不参与校验）。</summary>
    private static readonly Regex AliasPattern = new("^[a-z0-9][a-z0-9-]{1,62}[a-z0-9]$", RegexOptions.Compiled);

    /// <summary>协议通道类型白名单（D03——wechat_oauth / wechat_event 双通道；平台库 ISsoChannel.ChannelType 选区）。
    /// <para>与 <see cref="ChannelTypeRegistry"/>（通道形态 wechat 域）正交——协议类型不经注册表；未知值拒透传存储。</para></summary>
    private static readonly System.Collections.Generic.HashSet<string> LegalChannelTypes = new(
        System.StringComparer.OrdinalIgnoreCase)
    {
        "wechat_oauth",
        "wechat_event",
    };

    /// <summary>构造——<paramref name="usageGuards"/> 为集合版守卫工厂帧内供给；<paramref name="transactionManager"/> 为
    /// 框架非领域基础设施（写路径 + 审计 + 事件时序事务边界；参照 MenuService 先例）。</summary>
    public ChannelConfigService(
        IDomainUser user,
        [Microsoft.Extensions.DependencyInjection.FromKeyedServices(TKW.Framework.Domain.KeyManagement.SymmetricKeyProviderKeys.WeChatChannels)]
        TKW.Framework.Domain.KeyManagement.ISymmetricKeyProvider keys,
        ITransactionManager transactionManager,
        IOptions<WeChatChannelsOptions> options,
        IMemoryCache memoryCache,
        ILogger<ChannelConfigService>? logger = null,
        IEnumerable<IChannelUsageGuard>? usageGuards = null) : base(user)
    {
        _keys = keys ?? throw new ArgumentNullException(nameof(keys));
        _transactionManager = transactionManager ?? throw new ArgumentNullException(nameof(transactionManager));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _memoryCache = memoryCache ?? throw new ArgumentNullException(nameof(memoryCache));
        _logger = logger;
        _usageGuards = usageGuards?.ToList() ?? new List<IChannelUsageGuard>();
    }

    /// <inheritdoc />
    public async Task<WeChatChannelConfigDto?> GetAsync(string appId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return null;
        var entity = await Ds.EntityGetAsync(e => e.AppId == appId, ct);
        return entity is null ? null : ToDto(entity);
    }

    /// <inheritdoc />
    public async Task<WeChatChannelConfigDto?> GetByChannelIdAsync(string channelId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(channelId))
            return null;
        var entity = await Ds.EntityGetAsync(e => e.ChannelId == channelId, ct);
        return entity is null ? null : ToDto(entity);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WeChatChannelConfigDto>> ListChannelsAsync(CancellationToken ct = default)
    {
        // 上限 1000 无分页（EntitySelectAsync count 参数硬编码）——通道数量级为个位数~几十（平台手工维护），
        // 一次性全量投影语义保留；超出请评审增分页重载（对齐 ListChannelsAsync 契约——不静默截断）。
        var entities = await Ds.EntitySelectAsync(null, 0, 1000, q => q.OrderBy(e => e.ChannelId), ct);
        var list = new List<WeChatChannelConfigDto>(entities.Count);
        foreach (var e in entities) list.Add(ToDto(e));
        return list;
    }

    /// <inheritdoc />
    public async Task<ChannelUsageReport?> GetUsageAsync(long id, CancellationToken ct = default)
    {
        var db = await Ds.EntityGetAsync(e => e.Id == id, ct);
        if (db is null) return null;
        return await BuildUsageReportAsync(db.ChannelId, ct);
    }

    /// <inheritdoc />
    public async Task<WeChatChannelConnectivityResult> TestConnectivityAsync(long id, CancellationToken ct = default)
    {
        var db = await Ds.EntityGetAsync(e => e.Id == id, ct);
        if (db is null)
            throw new DomainException($"公众号配置不存在：Id={id}") { ErrorCode = WeChatChannelErrorCodes.ChannelNotFound };

        var apiClient = User.GetOptionalService<WeChatApiClient>();
        if (apiClient is null)
            throw new DomainException("微信平台库客户端未装配（请确认已调用 AddWeChatFederationChannels）")
            {
                ErrorCode = WeChatChannelErrorCodes.WeChatClientNotConfigured,
            };

        var minInterval = _options.Value.ConnectivityTestMinIntervalSeconds > 0
            ? _options.Value.ConnectivityTestMinIntervalSeconds
            : 2;
        var throttleKey = $"wechat-channels:connectivity-test:{User.TenantId?.ToString() ?? "-"}:{db.ChannelId}";
        lock (ConnectivityThrottleGate)
        {
            if (_memoryCache.TryGetValue(throttleKey, out _))
            {
                return new WeChatChannelConnectivityResult(
                    false, WeChatChannelErrorCodes.ConnectivityTestRateLimited, "连通性测试过于频繁，请稍后重试",
                    null, 0, DateTime.UtcNow);
            }
            _memoryCache.Set(throttleKey, true, TimeSpan.FromSeconds(minInterval));
        }

        var timeoutSeconds = _options.Value.ConnectivityTestTimeoutSeconds;
        if (timeoutSeconds <= 0) timeoutSeconds = 5;
        if (timeoutSeconds > 30) timeoutSeconds = 30;

        var started = System.Diagnostics.Stopwatch.StartNew();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            var probe = await apiClient.ProbeCredentialsAsync(db.AppId, linked.Token);
            return new WeChatChannelConnectivityResult(
                probe.Success, probe.ErrorCode, probe.Message, probe.UpstreamErrCode, probe.LatencyMs, DateTime.UtcNow);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new WeChatChannelConnectivityResult(
                false, WeChatChannelErrorCodes.WeChatUpstreamTimeout, "微信上游超时", null, started.ElapsedMilliseconds,
                DateTime.UtcNow);
        }
    }

    /// <inheritdoc />
    public async Task<long> SaveChannelAsync(SaveChannelRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ChannelId)) throw new ArgumentException("ChannelId 必填", nameof(request));
        if (string.IsNullOrWhiteSpace(request.AppId)) throw new ArgumentException("AppId 必填", nameof(request));

        // D03 1.2 通道形态校验（fail-fast——误传协议类型 wechat_oauth/wechat_event 被拦截）
        var channelForm = string.IsNullOrWhiteSpace(request.ChannelForm) ? "mp_service" : request.ChannelForm.Trim().ToLowerInvariant();
        if (!ChannelTypeRegistry.IsLegal("wechat", channelForm))
            throw new ArgumentException($"通道形态非法：{request.ChannelForm}（合法值见 ChannelTypeRegistry wechat 域）", nameof(request));
        var verification = string.IsNullOrWhiteSpace(request.Verification) ? "none" : request.Verification.Trim().ToLowerInvariant();
        if (verification is not ("none" or "verified"))
            throw new ArgumentException($"认证状态非法：{request.Verification}（none/verified）", nameof(request));

        // 协议通道类型白名单校验（fail-fast）
        var channelType = string.IsNullOrWhiteSpace(request.ChannelType) ? "wechat_event" : request.ChannelType.Trim().ToLowerInvariant();
        if (!LegalChannelTypes.Contains(channelType))
            throw new ArgumentException($"ChannelType 非法：{request.ChannelType}（合法值 wechat_oauth / wechat_event）", nameof(request));

        // V0.3.0 凭证 fail-closed：非 null 空白字符串拒绝（消除空串加密→密文非空但解密为空/HasCredentials 误报）
        EnsureCredentialNotBlank(request.AppSecret, nameof(request.AppSecret));
        EnsureCredentialNotBlank(request.Token, nameof(request.Token));
        EnsureCredentialNotBlank(request.EncodingAesKey, nameof(request.EncodingAesKey));

        // 构造实体（wire DTO → 领域实体——凭证承载于 DTO 明文，服务端加密落库）
        var entity = new WeChatChannelConfigEntity
        {
            Id = request.Id ?? 0,
            ChannelId = request.ChannelId,
            AppId = request.AppId,
            DisplayName = request.DisplayName ?? "",
            Remark = request.Remark,
            IsEnabled = request.IsEnabled,
            ChannelType = channelType,
            ChannelForm = channelForm,
            Verification = verification,
            Alias = string.IsNullOrWhiteSpace(request.Alias) ? null : request.Alias.Trim().ToLowerInvariant(),
        };

        // D03 1.6 channel alias 规则——slug 格式校验（仅当请求提供了非空 Alias）
        if (entity.Alias is not null && !AliasPattern.IsMatch(entity.Alias))
            throw new DomainException($"channel alias 格式非法：'{request.Alias}'（要求 3-64 位小写字母/数字/连字符，首字符须字母或数字）")
            { ErrorCode = WeChatChannelErrorCodes.ChannelAliasInvalid };

        await using var scope = await _transactionManager.BeginAsync(ct: ct);

        var now = TruncateToSecond(DateTime.UtcNow);
        if (entity.Id == 0)
        {
            // 新建：三类唯一冲突分条件预查（P14 结构化错误码；DB 唯一索引仍并发兜底）
            await EnsureNoConflictsAsync(entity.Id, entity.ChannelId, entity.AppId, entity.Alias, ct);

            entity.AppSecretCipher = EncryptOrEmpty(request.AppSecret);
            entity.TokenCipher = EncryptOrEmpty(request.Token);
            entity.EncodingAESKeyCipher = EncryptOrEmpty(request.EncodingAesKey);
            entity.CreateTime = now;
            entity.UpdateTime = now;
            var created = await Ds.EntityCreateAsync(entity, ct);
            await WriteBusinessAuditAsync(
                AuditActionType.Created,
                created.ChannelId,
                before: null,
                after: Snapshot(created),
                summary: $"action=create; enabled={created.IsEnabled}; credentialConfigured={HasAnyCredential(created)}",
                ct);
            await scope.CommitAsync(ct);
            await PublishChangedAsync(created.ChannelId, created.UpdateTime.Ticks);   // Commit 成功后发布
            return created.Id;
        }

        // 更新——目标存在性 + 不变键（P7/P14）
        var db = await Ds.EntityGetAsync(e => e.Id == entity.Id, ct);
        if (db is null)
            throw new DomainException($"公众号配置不存在：Id={entity.Id}") { ErrorCode = WeChatChannelErrorCodes.ChannelNotFound };
        if (!string.Equals(db.ChannelId, entity.ChannelId, StringComparison.Ordinal))
            throw new DomainException($"channel ChannelId 不可修改（既有 '{db.ChannelId}'，请求 '{entity.ChannelId}'），如需变更请新建通道")
            { ErrorCode = WeChatChannelErrorCodes.ChannelIdImmutable };
        if (!string.Equals(db.AppId, entity.AppId, StringComparison.Ordinal))
            throw new DomainException($"channel AppId 不可修改（既有 '{db.AppId}'，请求 '{entity.AppId}'），如需变更请新建通道")
            { ErrorCode = WeChatChannelErrorCodes.ChannelAppIdImmutable };

        // D03 1.6 alias 不可变 fail-fast（并发窗口由下方 CAS WHERE 兜底）
        if (!string.IsNullOrWhiteSpace(db.Alias) && entity.Alias is not null && db.Alias != entity.Alias)
            throw new DomainException($"channel alias 不可修改（既有 '{db.Alias}'，请求 '{entity.Alias}'），如需改名请新建通道")
            { ErrorCode = WeChatChannelErrorCodes.ChannelAliasImmutable };

        // 一次性设置 alias（库中为空）时预查占用（同值/保持旧值放行）
        if (entity.Alias is not null && string.IsNullOrWhiteSpace(db.Alias))
        {
            var aliasOwner = await Ds.EntityGetAsync(e => e.Alias == entity.Alias && e.Id != entity.Id, ct);
            if (aliasOwner is not null)
                throw new DomainException($"channel alias 已被占用：'{entity.Alias}'（Id={aliasOwner.Id}）")
                { ErrorCode = WeChatChannelErrorCodes.ChannelAliasInUse };
        }

        var appSecretCipher = request.AppSecret is not null ? _keys.Encrypt(request.AppSecret) : db.AppSecretCipher;
        var tokenCipher = request.Token is not null ? _keys.Encrypt(request.Token) : db.TokenCipher;
        var aesKeyCipher = request.EncodingAesKey is not null ? _keys.Encrypt(request.EncodingAesKey) : db.EncodingAESKeyCipher;

        // CAS 条件更新（请求无 alias 时不 SET Alias 列；有 alias 时 WHERE 要求库中 alias 为空或同值）
        int affected;
        if (entity.Alias is not null)
        {
            affected = await Ds.EntityUpdateWhereAsync(
                e => e.Id == entity.Id && (e.Alias == null || e.Alias == entity.Alias),
                e => new WeChatChannelConfigEntity
                {
                    ChannelId = entity.ChannelId,
                    AppId = entity.AppId,
                    DisplayName = entity.DisplayName,
                    Remark = entity.Remark,
                    IsEnabled = entity.IsEnabled,
                    ChannelType = entity.ChannelType,
                    ChannelForm = entity.ChannelForm,
                    Verification = entity.Verification,
                    Alias = entity.Alias,
                    AppSecretCipher = appSecretCipher,
                    TokenCipher = tokenCipher,
                    EncodingAESKeyCipher = aesKeyCipher,
                    UpdateTime = now,
                }, ct);
        }
        else
        {
            affected = await Ds.EntityUpdateWhereAsync(
                e => e.Id == entity.Id,
                e => new WeChatChannelConfigEntity
                {
                    ChannelId = entity.ChannelId,
                    AppId = entity.AppId,
                    DisplayName = entity.DisplayName,
                    Remark = entity.Remark,
                    IsEnabled = entity.IsEnabled,
                    ChannelType = entity.ChannelType,
                    ChannelForm = entity.ChannelForm,
                    Verification = entity.Verification,
                    AppSecretCipher = appSecretCipher,
                    TokenCipher = tokenCipher,
                    EncodingAESKeyCipher = aesKeyCipher,
                    UpdateTime = now,
                }, ct);
        }
        if (affected == 0)
        {
            var stillExists = await Ds.EntityGetAsync(e => e.Id == entity.Id, ct);
            if (stillExists is null)
                throw new DomainException($"公众号配置不存在：Id={entity.Id}") { ErrorCode = WeChatChannelErrorCodes.ChannelNotFound };
            throw new DomainException("channel alias 并发冲突：alias 已被并发设置或修改，请刷新后重试")
            { ErrorCode = WeChatChannelErrorCodes.ChannelAliasImmutable };
        }

        var updated = new WeChatChannelConfigEntity
        {
            Id = db.Id,
            ChannelId = entity.ChannelId,
            AppId = entity.AppId,
            DisplayName = entity.DisplayName,
            Remark = entity.Remark,
            IsEnabled = entity.IsEnabled,
            ChannelType = entity.ChannelType,
            ChannelForm = entity.ChannelForm,
            Verification = entity.Verification,
            Alias = entity.Alias ?? db.Alias,
            AppSecretCipher = appSecretCipher,
            TokenCipher = tokenCipher,
            EncodingAESKeyCipher = aesKeyCipher,
            CreateTime = db.CreateTime,
            UpdateTime = now,
        };
        var appSecretRotated = request.AppSecret is not null;
        var tokenRotated = request.Token is not null;
        var aesKeyRotated = request.EncodingAesKey is not null;
        await WriteBusinessAuditAsync(
            AuditActionType.Updated,
            updated.ChannelId,
            before: Snapshot(db),
            after: Snapshot(updated),
            summary: $"action=update; enabled={db.IsEnabled}->{updated.IsEnabled}; credentialRotated={appSecretRotated || tokenRotated || aesKeyRotated}"
                + $"; appSecretRotated={appSecretRotated}; tokenRotated={tokenRotated}; encodingAesKeyRotated={aesKeyRotated}",
            ct);
        await scope.CommitAsync(ct);
        await PublishChangedAsync(updated.ChannelId, now.Ticks);   // Commit 成功后发布
        return updated.Id;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteChannelAsync(long id, CancellationToken ct = default)
    {
        var db = await Ds.EntityGetAsync(e => e.Id == id, ct);
        if (db is null) return false;

        var report = await BuildUsageReportAsync(db.ChannelId, ct);
        if (report.InUse)
        {
            var reasons = string.Join("；", report.Items.Select(i => i.Reason));
            throw new DomainException($"通道在用，禁止硬删：{db.ChannelId}（{reasons}）")
            {
                ErrorCode = WeChatChannelErrorCodes.ChannelInUse,
            };
        }

        await using var scope = await _transactionManager.BeginAsync(ct: ct);
        var affected = await Ds.EntityDeleteBatchAsync(new[] { id }, ct);
        if (affected > 0)
        {
            await WriteBusinessAuditAsync(
                AuditActionType.Deleted,
                db.ChannelId,
                before: Snapshot(db),
                after: null,
                summary: $"action=delete; enabled={db.IsEnabled}",
                ct);
        }
        await scope.CommitAsync(ct);
        if (affected > 0)
            await PublishChangedAsync(db.ChannelId, db.UpdateTime.Ticks);   // Commit 成功后发布
        return affected > 0;
    }

    /// <summary>结构化引用报告聚合（<see cref="GetUsageAsync"/> 与删除门禁同源；守卫异常直接传播不吞）。</summary>
    private async Task<ChannelUsageReport> BuildUsageReportAsync(string channelId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(channelId)) return ChannelUsageReport.Empty;
        var items = new List<ChannelUsageItem>();
        foreach (var guard in _usageGuards)
        {
            var report = await guard.CheckAsync(channelId, ct);
            if (report is null) continue;
            foreach (var item in report.Items)
            {
                if (item is not null && item.Count > 0) items.Add(item);
            }
        }
        return new ChannelUsageReport(items);
    }

    /// <summary>三类唯一冲突分条件预查（ChannelId / AppId / Alias；同值放行由调用方边界决定）。</summary>
    private async Task EnsureNoConflictsAsync(long selfId, string channelId, string appId, string? alias, CancellationToken ct)
    {
        var cidOwner = await Ds.EntityGetAsync(e => e.ChannelId == channelId, ct);
        if (cidOwner is not null && cidOwner.Id != selfId)
            throw new DomainException($"公众号配置冲突：ChannelId 已被占用（Id={cidOwner.Id}）")
            { ErrorCode = WeChatChannelErrorCodes.ChannelIdInUse };

        var appOwner = await Ds.EntityGetAsync(e => e.AppId == appId, ct);
        if (appOwner is not null && appOwner.Id != selfId)
            throw new DomainException($"公众号配置冲突：AppId 已被占用（Id={appOwner.Id}）")
            { ErrorCode = WeChatChannelErrorCodes.ChannelAppIdInUse };

        if (alias is not null)
        {
            var aliasOwner = await Ds.EntityGetAsync(e => e.Alias == alias, ct);
            if (aliasOwner is not null && aliasOwner.Id != selfId)
                throw new DomainException($"公众号配置冲突：Alias 已被占用（Id={aliasOwner.Id}）")
                { ErrorCode = WeChatChannelErrorCodes.ChannelAliasInUse };
        }
    }

    private static void EnsureCredentialNotBlank(string? value, string field)
    {
        if (value is not null && string.IsNullOrWhiteSpace(value))
            throw new DomainException($"{field} 不能为空白字符串（null 表示保持既有凭证）")
            { ErrorCode = WeChatChannelErrorCodes.ChannelCredentialInvalid };
    }

    private sealed record ChannelAuditSnapshot(
        long Id,
        string ChannelId,
        string AppId,
        string DisplayName,
        string? Remark,
        bool IsEnabled,
        string ChannelType,
        string ChannelForm,
        string Verification,
        string? Alias);

    private static ChannelAuditSnapshot Snapshot(WeChatChannelConfigEntity e)
        => new(e.Id, e.ChannelId, e.AppId, e.DisplayName, e.Remark, e.IsEnabled, e.ChannelType, e.ChannelForm, e.Verification, e.Alias);

    private static bool HasAnyCredential(WeChatChannelConfigEntity e)
        => !string.IsNullOrWhiteSpace(e.AppSecretCipher)
           || !string.IsNullOrWhiteSpace(e.TokenCipher)
           || !string.IsNullOrWhiteSpace(e.EncodingAESKeyCipher);

    /// <summary>
    /// 业务审计写入（可选 AuditLogging——装配时严格写入（失败抛出让事务回滚）；未装配跳过 + Warning；
    /// <see cref="IDomainUser.IsNoAuditActive"/> 时跳过；脱敏快照绝不含凭证明文/密文/token）。
    /// </summary>
    private async Task WriteBusinessAuditAsync(
        string actionType,
        string channelId,
        ChannelAuditSnapshot? before,
        ChannelAuditSnapshot? after,
        string summary,
        CancellationToken ct)
    {
        if (User.IsNoAuditActive) return;
        if (User.GetOptionalService<IBusinessAuditWriterAvailability>() is null)
        {
            _logger?.LogWarning("通道配置写入：IBusinessAuditWriter 未注册（AuditLogging 未启用）——本次写操作无业务审计留痕（action={Action}, channelId={ChannelId}）",
                actionType, channelId);
            return;
        }
        var writer = User.Use<IBusinessAuditWriter>();
        await writer.SaveStrictAsync(new BusinessAuditEntry(
            AuditActor.User(User.UserId ?? "unknown", User.UserName),
            new AuditTarget("WeChatChannels.Channel", channelId),
            actionType,
            DateTimeOffset.UtcNow,
            Summary: summary,
            Before: before,
            After: after), ct);
    }

    /// <summary>
    /// 落库后发布 <see cref="ChannelConfigChanged"/> 域事件（D03 §4.2.3 事件失效——<c>ChannelConfigChangedHandler</c>
    /// 订阅失效缓存命中通道）；仅在事务 Commit 成功后调用（审计回滚不发布/不失效缓存）。
    /// </summary>
    private async Task PublishChangedAsync(string channelId, long dataVersion)
    {
        try
        {
            var evt = new ChannelConfigChanged(channelId, dataVersion);
            var bus = User.GetService<TKW.Framework.Domain.Events.ILocalEventBus>();
            if (bus is not null)
                await bus.PublishAsync(evt);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "[ChannelConfigService] ChannelConfigChanged 发布失败：{Message}", ex.Message);
            System.Diagnostics.Debug.WriteLine($"[ChannelConfigService] ChannelConfigChanged 发布失败：{ex.Message}");
        }
    }

    private string EncryptOrEmpty(string? plain)
        => string.IsNullOrWhiteSpace(plain) ? string.Empty : _keys.Encrypt(plain);

    /// <summary>DTO 投影——不含凭证密文（Oracle P1 安全：密文不回显；契约 DTO 在 Abstractions）。</summary>
    private static WeChatChannelConfigDto ToDto(WeChatChannelConfigEntity e)
        => new(
            Id: e.Id,
            ChannelId: e.ChannelId,
            AppId: e.AppId,
            DisplayName: e.DisplayName,
            Remark: e.Remark,
            IsEnabled: e.IsEnabled,
            ChannelType: e.ChannelType,
            Alias: e.Alias,
            ChannelForm: e.ChannelForm,
            Verification: e.Verification,
            HasCredentials: HasAnyCredential(e),
            CreateTime: e.CreateTime,
            UpdateTime: e.UpdateTime);

    private static DateTime TruncateToSecond(DateTime value)
        => new(value.Ticks - value.Ticks % TimeSpan.TicksPerSecond, value.Kind);
}
