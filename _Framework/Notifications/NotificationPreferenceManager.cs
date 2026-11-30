using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.Notifications;

/// <summary>
/// 通知偏好管理实现（V0.7.0 Store 红线清理正名：类名对齐所实现接口 <see cref="INotificationPreferenceManager"/>；
/// 对齐订阅先例 <see cref="NotificationSubscriptionManager"/>）——经
/// <see cref="NotificationPreferenceEntityDataService"/>（SG1 DataService）委托持久化，
/// 遵循数据访问红线（2026-09-07 用户裁定）：不直接注入 IFreeSql。
/// <para>ChannelsJson 序列化/反序列化：<c>System.Text.Json</c>（对齐 DataJson 模式，Oracle P2-3）。
/// 异常静默对齐既有扩展（查询失败返回 null/空，写入失败记录 Warning）。</para>
/// <para>V4.10.53（领域自治根治，ADR90 正确路线）：继承 <see cref="DomainServiceBase"/>——经基类 <c>User</c>
/// 获取用户上下文（IDomainUser 永不注册 DI）；注册形态用
/// <c>AddConstructibleService&lt;INotificationPreferenceManager, NotificationPreferenceManager&gt;</c>
/// （接口可构造守卫工厂 + 实现类 throw-factory）。
/// <b>命名（V0.7.0 Store 红线清理）</b>：类名对齐所实现接口 Manager（原 Store 后缀废弃）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class NotificationPreferenceManager : DomainServiceBase, INotificationPreferenceManager
{
    private NotificationPreferenceEntityDataService? _dataService;
    private readonly ILogger<NotificationPreferenceManager> _logger;

    private NotificationPreferenceEntityDataService DataService => _dataService ??= User.Use<NotificationPreferenceEntityDataService>();

    public NotificationPreferenceManager(
        IDomainUser user,
        ILogger<NotificationPreferenceManager> logger)
        : base(user)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<IReadOnlyList<string>?> GetChannelsAsync(
        long userId, string notificationName, CancellationToken ct = default)
    {
        try
        {
            var preference = await DataService.GetByUserAndNameAsync(userId, notificationName, ct);
            return DeserializeChannels(preference?.ChannelsJson);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "通知偏好查询失败: GetChannelsAsync ({UserId}/{Name})", userId, notificationName);
            return null;   // 回退定义级
        }
    }

    public async Task SetAsync(
        long userId, string notificationName, IReadOnlyList<string> channels, CancellationToken ct = default)
    {
        try
        {
            var json = SerializeChannels(channels);
            var preference = await DataService.GetByUserAndNameAsync(userId, notificationName, ct);
            if (preference == null)
            {
                await DataService.CreateAsync(new NotificationPreferenceEntity
                {
                    UserId = userId,
                    NotificationName = notificationName,
                    ChannelsJson = json,
                    CreateTime = DateTime.UtcNow,
                    UpdateTime = DateTime.UtcNow
                }, ct);
            }
            else
            {
                preference.ChannelsJson = json;
                preference.UpdateTime = DateTime.UtcNow;
                await DataService.UpdateAsync(preference, ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "通知偏好设置失败: SetAsync ({UserId}/{Name})", userId, notificationName);
        }
    }

    public async Task ClearAsync(long userId, string notificationName, CancellationToken ct = default)
    {
        try
        {
            await DataService.DeleteByUserAndNameAsync(userId, notificationName, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "通知偏好清除失败: ClearAsync ({UserId}/{Name})", userId, notificationName);
        }
    }

    public async Task<IReadOnlyDictionary<long, IReadOnlyList<string>?>> GetChannelsBatchAsync(
        IReadOnlyList<long> userIds, string notificationName, CancellationToken ct = default)
    {
        var result = new Dictionary<long, IReadOnlyList<string>?>();
        try
        {
            var map = await DataService.GetChannelsBatchAsync(userIds, notificationName, ct);
            foreach (var (uid, json) in map)
                result[uid] = DeserializeChannels(json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "通知偏好批量查询失败: GetChannelsBatchAsync ({Name})", notificationName);
        }
        return result;
    }

    /// <summary>通道列表 → JSON（null 输入 = null = 回退定义级；非空列表 = 用户偏好）。</summary>
    private static string? SerializeChannels(IReadOnlyList<string>? channels)
        => channels == null ? null : JsonSerializer.Serialize(channels);

    /// <summary>JSON → 通道列表（null/损坏输入 = null 回退定义级；[] = 空列表表示"不接收该通知"）。</summary>
    private static IReadOnlyList<string>? DeserializeChannels(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return null;   // 损坏数据回退定义级
        }
    }
}