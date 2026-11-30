using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.Tags;
using TKWF.Ext.Tagging;
using TKWF.Ext.Tagging.DTOs;

namespace TKWF.Ext.Tagging;

/// <summary>数据服务：标签规则实体（V0.3.0）——实体级查询/幂等 upsert 业务方法；
/// 并承载 <see cref="TagRule"/> ↔ <see cref="TagRuleEntity"/> 领域模型映射与领域模型签名 CRUD
/// （V0.5.0 Store 红线清理：原手写规则 Store 已删除，映射与操作迁入本分部）。</summary>
// 提示：标准 CRUD 逻辑和构造函数已由 TagRuleEntityDataService.g.cs 承载。
partial class TagRuleEntityDataService(IDomainUser user, IEntityDAC<TagRuleEntity> dac)
        : DomainDataServiceBase<TagRuleEntity, TagRuleEntityDto>(user, dac, hasSoftDelete:false)
{
    /// <summary>全量规则（按 Dimension + Priority 排序）——供 ITagService.LoadRules。</summary>
    public Task<List<TagRuleEntity>> GetAllOrderedAsync(CancellationToken ct = default)
        => EntitySelectAsync(r => true, 0, int.MaxValue,
            q => q.OrderBy(r => r.Dimension).ThenByDescending(r => r.Priority), ct);

    /// <summary>启用规则（LoadRules 过滤 IsEnabled）。</summary>
    public Task<List<TagRuleEntity>> GetEnabledAsync(CancellationToken ct = default)
        => EntitySelectAsync(r => r.IsEnabled, 0, int.MaxValue,
            q => q.OrderBy(r => r.Dimension).ThenByDescending(r => r.Priority), ct);

    /// <summary>按维度查询规则。</summary>
    public Task<List<TagRuleEntity>> GetByDimensionAsync(string dimension, CancellationToken ct = default)
        => EntitySelectAsync(r => r.Dimension == dimension, 0, int.MaxValue,
            q => q.OrderByDescending(r => r.Priority), ct);

    /// <summary>按业务键（Dimension+TagName+Pattern）查找唯一规则（幂等 upsert 用）。</summary>
    public Task<TagRuleEntity?> FindByBusinessKeyAsync(
        string dimension, string tagName, string pattern, CancellationToken ct = default)
        => EntityGetAsync(r => r.Dimension == dimension && r.TagName == tagName && r.Pattern == pattern, ct);

    /// <summary>幂等创建（业务键已存在返回既有；否则插入返回新实体）。</summary>
    public async Task<TagRuleEntity> CreateOrGetAsync(TagRuleEntity entity, CancellationToken ct = default)
    {
        var existing = await FindByBusinessKeyAsync(entity.Dimension, entity.TagName, entity.Pattern, ct);
        if (existing != null) return existing!;
        entity.CreateTime = DateTime.UtcNow;
        entity.UpdateTime = DateTime.UtcNow;
        return await EntityCreateAsync(entity, ct);
    }

    /// <summary>按业务键更新（不存在返回 null）。</summary>
    public async Task<TagRuleEntity?> UpdateByBusinessKeyAsync(TagRuleEntity entity, CancellationToken ct = default)
    {
        var existing = await FindByBusinessKeyAsync(entity.Dimension, entity.TagName, entity.Pattern, ct);
        if (existing == null) return null;
        entity.Id = existing.Id;
        entity.CreateTime = existing.CreateTime;
        entity.UpdateTime = DateTime.UtcNow;
        return await EntityUpdateAsync(entity, ct);
    }

    /// <summary>按 Id 删除（hasSoftDelete:false → 物理删，经 DeleteAsync 分派）。</summary>
    public Task<bool> DeleteByIdAsync(long id, CancellationToken ct = default)
        => DeleteAsync(id, ct);

    // ── 领域模型签名业务方法（V0.5.0：原手写规则 Store 迁入）──

    /// <summary>全量规则（按 Dimension + Priority 排序，领域模型 <see cref="TagRule"/> 返回）；异常静默（返回空）。</summary>
    public async Task<List<TagRule>> GetAllRulesAsync(CancellationToken ct = default)
    {
        try { return (await GetAllOrderedAsync(ct)).Select(ToModel).ToList(); }
        catch (Exception ex) { Logger?.LogWarning(ex, "标签规则全量读取失败"); return []; }
    }

    /// <summary>启用规则（领域模型 <see cref="TagRule"/> 返回，LoadRules 过滤 IsEnabled）；异常静默（返回空）。</summary>
    public async Task<List<TagRule>> GetEnabledRulesAsync(CancellationToken ct = default)
    {
        try { return (await GetEnabledAsync(ct)).Select(ToModel).ToList(); }
        catch (Exception ex) { Logger?.LogWarning(ex, "标签启用规则读取失败"); return []; }
    }

    /// <summary>按维度查询规则（领域模型 <see cref="TagRule"/> 返回）；异常静默（返回空）。</summary>
    public async Task<List<TagRule>> GetRulesByDimensionAsync(string dimension, CancellationToken ct = default)
    {
        try { return (await GetByDimensionAsync(dimension, ct)).Select(ToModel).ToList(); }
        catch (Exception ex) { Logger?.LogWarning(ex, "标签规则按维度读取失败: {Dim}", dimension); return []; }
    }

    /// <summary>创建规则（幂等：同 (Dimension,TagName,Pattern) 已存在返回既有 Id；成功返回新 Id；非法入参/失败返回 null）。</summary>
    public async Task<long?> CreateRuleAsync(TagRule rule, CancellationToken ct = default)
    {
        try
        {
            if (rule is null || string.IsNullOrWhiteSpace(rule.Dimension)
                || string.IsNullOrWhiteSpace(rule.TagName) || string.IsNullOrWhiteSpace(rule.Pattern))
                return null;

            var result = await CreateOrGetAsync(ToEntity(rule, new TagRuleEntity()), ct);
            return result.Id > 0 ? result.Id : null;
        }
        catch (Exception ex) { Logger?.LogWarning(ex, "标签规则创建失败: {Tag}", rule?.TagName); return null; }
    }

    /// <summary>更新规则（按业务键 (Dimension+TagName+Pattern) 定位；不存在/失败返回 false）。</summary>
    public async Task<bool> UpdateRuleAsync(TagRule rule, CancellationToken ct = default)
    {
        try
        {
            if (rule is null) return false;
            var result = await UpdateByBusinessKeyAsync(ToEntity(rule, new TagRuleEntity()), ct);
            return result != null;
        }
        catch (Exception ex) { Logger?.LogWarning(ex, "标签规则更新失败: {Tag}", rule?.TagName); return false; }
    }

    /// <summary>删除规则（按 Id；成功返回 true，失败返回 false）。</summary>
    public async Task<bool> DeleteRuleAsync(long id, CancellationToken ct = default)
    {
        try { return await DeleteByIdAsync(id, ct); }
        catch (Exception ex) { Logger?.LogWarning(ex, "标签规则删除失败: Id={Id}", id); return false; }
    }

    // ── 领域模型映射（TagRule ↔ TagRuleEntity）──

    private static TagRule ToModel(TagRuleEntity e) => new()
    {
        Dimension = e.Dimension,
        TagName = e.TagName,
        MatchMode = (TagMatchMode)e.MatchMode,
        Pattern = e.Pattern,
        IsEnabled = e.IsEnabled,
        Priority = e.Priority,
        ExclusionGroup = e.ExclusionGroup,
        IsDefaultRule = e.IsDefaultRule,
        DefaultTagName = e.DefaultTagName
    };

    private static TagRuleEntity ToEntity(TagRule rule, TagRuleEntity entity)
    {
        entity.Dimension = rule.Dimension;
        entity.TagName = rule.TagName;
        entity.MatchMode = (int)rule.MatchMode;
        entity.Pattern = rule.Pattern;
        entity.IsEnabled = rule.IsEnabled;
        entity.Priority = rule.Priority;
        entity.ExclusionGroup = rule.ExclusionGroup;
        entity.IsDefaultRule = rule.IsDefaultRule;
        entity.DefaultTagName = rule.DefaultTagName;
        return entity;
    }

    private ILogger<TagRuleEntityDataService>? Logger
        => User.GetOptionalService<ILogger<TagRuleEntityDataService>>();
}