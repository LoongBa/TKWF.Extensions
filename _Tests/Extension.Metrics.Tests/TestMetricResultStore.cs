using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.Metrics.Tests;

/// <summary>
/// 测试 Store——模拟消费方 <see cref="IMetricResultStore"/> 实现（消费方模拟，红线合规）。
/// <para><b>红线（2026-09-07 裁定）</b>：本 Store 不注入 IFreeSql/IEntityDAC，仅经
/// <see cref="TestMetricResultEntityDataService"/> public 委托方法访问数据。</para>
/// <para>行→实体映射：Value 用 switch 三路径（null→null / string 直通 / 复杂对象 JsonSerializer.Serialize
/// 复用 <see cref="MetricResultMapper.JsonOptions"/>，对齐方案 §3.4 示例 ③）；实体→行：ValueText 原样返回
/// （存储态字符串，Query 返回标准化行 Value = 落库文本）。</para>
/// <para>ADR88/DI004：DataService 不再构造注入——经 IDomainUser.Use&lt;T&gt;() 懒加载（扩展侧测试桩整改）。</para>
/// </summary>
public sealed class TestMetricResultStore : IMetricResultStore
{
    private readonly IDomainUser _user;
    private readonly bool _supportsDimensionFilter;
    private TestMetricResultEntityDataService? _ds;

    private TestMetricResultEntityDataService Ds => _ds ??= _user.Use<TestMetricResultEntityDataService>();

    /// <summary>
    /// 构造消费方 Store。
    /// <para><paramref name="supportsDimensionFilter"/> 模拟消费方是否实现维度过滤：false（默认）→ 传
    /// DimensionFilter 时按契约 <b>先校验 filter 合法性（ArgumentException）再抛 <see cref="MetricResultFilterNotSupportedException"/></b>；
    /// true → 以 <see cref="MetricResultFilter"/> 在内存执行子集过滤（测试规模小，仅在测试桩使用；生产建议 SQL JSON 下推或受控内存过滤）。</para>
    /// </summary>
    /// <param name="user">域用户。</param>
    /// <param name="supportsDimensionFilter">是否支持 DimensionFilter（默认 false）。</param>
    public TestMetricResultStore(IDomainUser user, bool supportsDimensionFilter = false)
    {
        _user = user ?? throw new ArgumentNullException(nameof(user));
        _supportsDimensionFilter = supportsDimensionFilter;
    }

    /// <inheritdoc />
    public async Task<int> SaveAsync(IReadOnlyList<MetricResultRow> rows, CancellationToken ct = default)
    {
        if (rows == null || rows.Count == 0) return 0;

        var entities = rows.Select(r => new TestMetricResultEntity
        {
            SpecKey = r.SpecKey,
            Name = r.Name,
            // P3：Value 后引擎不变量为标量（decimal/double/string/null）——标量经 JsonSerializer 序列化（decimal→"12.5"），
            // string 直通，null→null；复杂对象 JSON 化（防御——契约保留 object? 容纳自定义计算器）。
            ValueText = r.Value switch
            {
                null => null,
                string s => s,
                _ => JsonSerializer.Serialize(r.Value, MetricResultMapper.JsonOptions)
            },
            Unit = r.Unit,
            DimensionsJson = r.DimensionsJson,
            CalculatedAtUtc = r.CalculatedAtUtc
        }).ToList();

        await Ds.CreateBatchAsync(entities, ct);
        return entities.Count;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MetricResultRow>> QueryAsync(MetricResultQuery query, CancellationToken ct = default)
    {
        var (skip, take) = NormalizePage(query.Skip, query.Take);

        // 契约顺序（P7）：先校验 filter 合法性（空表/空结果集/Take<=0 也不得跳过），再判能力。
        Func<string?, bool>? matches = null;
        if (query.DimensionFilter is not null)
        {
            matches = MetricResultFilter.Create(query.DimensionFilter);
            if (!_supportsDimensionFilter)
                throw new MetricResultFilterNotSupportedException(query.SpecKey,
                    "测试 Store 未实现 DimensionFilter——按契约 fail-loud（禁止返回未过滤结果）");
        }

        // P4：Take<0 → 0 行（NormalizePage 归零）。⚠️ FreeSql `.Take(0)` 语义为"不限制"（返回全量）而非空集——
        // 须提前短路返回空集，不能把 take=0 传给 DataService。
        if (take <= 0) return [];

        if (matches is not null)
        {
            // 支持过滤路径（测试桩内存过滤）：先取基础条件全量（take=0 → FreeSql 不限制），过滤后再分页
            var all = await Ds.QueryByMetricAsync(
                query.SpecKey, query.Name, query.FromUtc, query.ToUtc, 0, 0, ct);
            return all
                .Select(MapToRow)
                .Where(r => matches(r.DimensionsJson))
                .Skip(skip)
                .Take(take)
                .ToList();
        }

        var entities = await Ds.QueryByMetricAsync(
            query.SpecKey, query.Name, query.FromUtc, query.ToUtc, skip, take, ct);

        return entities.Select(MapToRow).ToList();
    }

    /// <inheritdoc />
    public async Task<long> CountAsync(MetricResultQuery query, CancellationToken ct = default)
    {
        Func<string?, bool>? matches = null;
        if (query.DimensionFilter is not null)
        {
            matches = MetricResultFilter.Create(query.DimensionFilter);
            if (!_supportsDimensionFilter)
                throw new MetricResultFilterNotSupportedException(query.SpecKey,
                    "测试 Store 未实现 DimensionFilter——按契约 fail-loud（禁止返回未过滤计数）");
        }

        if (matches is not null)
        {
            var all = await Ds.QueryByMetricAsync(
                query.SpecKey, query.Name, query.FromUtc, query.ToUtc, 0, 0, ct);
            return all.Select(MapToRow).LongCount(r => matches(r.DimensionsJson));
        }

        return await Ds.CountByMetricAsync(
            query.SpecKey, query.Name, query.FromUtc, query.ToUtc, ct);
    }

    /// <inheritdoc />
    public Task<int> CleanupExpiredAsync(int retentionDays, int batchSize = 500, CancellationToken ct = default)
    {
        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
        return Ds.DeleteBeforeAsync(cutoff, batchSize, ct);
    }

    /// <summary>
    /// 分页规范化——Skip 下限 0；Take 静默钳制 [1,200]（P4）：超界 → 200；Take&lt;0 → 0（返回空集，调用方短路）；
    /// Take=0 → 50（消费方选择——视为"使用默认值"，因契约"钳制到 [1,200]"可被解读为 Take=0 → 1，此处选默认更符合直觉）。
    /// </summary>
    private static (int Skip, int Take) NormalizePage(int skip, int take)
    {
        skip = Math.Max(0, skip);
        if (take < 0) return (skip, 0);
        take = Math.Min(take, 200);
        if (take < 1) take = 50;
        return (skip, take);
    }

    /// <summary>实体 → 标准化行（Value = ValueText 存储态文本；SpecKey/DimensionsJson 透传）。</summary>
    private static MetricResultRow MapToRow(TestMetricResultEntity e)
        => new(e.SpecKey, e.Name, e.ValueText, e.Unit, e.DimensionsJson, e.CalculatedAtUtc);
}