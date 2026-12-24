using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthSurface;

/// <summary>
/// 兑换尝试日志门面（v0.5.0）——审计查询 + 保留期清理（扩展不内建调度器，消费方按指南周期调用 <see cref="PurgeExpiredAttemptsAsync"/>）。
/// </summary>
public interface IRedemptionAttemptLogService : IDomainService
{
    /// <summary>审计分页查询（filter 可空=全量；page≥1；pageSize 截断 ≤100；超大 page 返回空页且 Total 正确；倒序 AttemptedAtUtc/Id；不含明文/完整哈希）。</summary>
    Task<RedemptionAttemptPageDto> GetAttemptsAsync(
        RedemptionAttemptFilter? filter, int page, int pageSize, CancellationToken ct = default);

    /// <summary>按保留期清理过期尝试日志（<c>RedemptionAttemptRetentionDays</c> 默认 90；≤0 禁用返回 0；分批删除返回删除数）。</summary>
    Task<int> PurgeExpiredAttemptsAsync(CancellationToken ct = default);
}

/// <inheritdoc />
[DiContractIgnore]
internal sealed class RedemptionAttemptLogService : DomainServiceBase, IRedemptionAttemptLogService
{
    private readonly AuthSurfaceOptions _options;

    private RedemptionAttemptEntityDataService? _dataService;
    private RedemptionAttemptEntityDataService DataService
        => _dataService ??= User.Use<RedemptionAttemptEntityDataService>();

    public RedemptionAttemptLogService(IDomainUser user, Microsoft.Extensions.Options.IOptions<AuthSurfaceOptions> options)
        : base(user)
        => _options = options?.Value ?? new AuthSurfaceOptions();

    /// <inheritdoc />
    public async Task<RedemptionAttemptPageDto> GetAttemptsAsync(
        RedemptionAttemptFilter? filter, int page, int pageSize, CancellationToken ct = default)
    {
        var p = Math.Max(page, 1);
        var size = Math.Clamp(pageSize, 1, 100);
        // 页偏移以 long 计算并夹到 int.MaxValue（超大 page 不溢出为负 skip；结果为空页且 Total 正确）
        var offset = ((long)p - 1) * size;
        var skip = offset > int.MaxValue ? int.MaxValue : (int)offset;
        var (rows, total) = await DataService.GetPageAsync(filter, skip, size, ct);
        return new RedemptionAttemptPageDto(
            rows.Select(r => new RedemptionAttemptRowDto(
                    r.Id, r.UserId, r.CodeHashPrefix, r.CodeId, r.Result, r.AttemptedAtUtc))
                .ToList(),
            total);
    }

    /// <inheritdoc />
    public async Task<int> PurgeExpiredAttemptsAsync(CancellationToken ct = default)
    {
        if (_options.RedemptionAttemptRetentionDays <= 0) return 0;
        var cutoff = DateTime.UtcNow.AddDays(-_options.RedemptionAttemptRetentionDays);
        return await DataService.DeleteOlderThanAsync(cutoff, 500, ct);
    }
}
