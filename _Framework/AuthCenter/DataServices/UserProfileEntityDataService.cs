using System;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.AuthCenter;
using TKWF.Ext.AuthCenter.DTOs;

namespace TKWF.Ext.AuthCenter;

/// <summary>数据服务：用户档案实体——认证中心基础档案 1:1（V0.9.0 凭据/档案表级分离 A.1：Nickname/Avatar/Birthday/Gender/Email）。
/// <para>红线（数据访问）：档案读写经 SG1 生成 <see cref="UserProfileEntityDataService"/>——零 ORM 直注入。</para>
/// <para>V0.9.0（T2/T3）：档案读写入口——AuthAccountUserProfileSource / AuthAccountQueryService.ToDto 等消费方经此读写 1:1 档案。</para>
/// <para>v0.27.0 WP-D：<c>ScimExternalId</c> 读写辅助与唯一冲突判据（SCIM externalId 与迁移导入共用；唯一索引
/// <c>TKWFIX_UserProfile_ScimExtId</c>，NULL 放行、空串统一转 null）。</para></summary>
// 提示：标准 CRUD 逻辑和构造函数已由 UserProfileEntityDataService.g.cs 承载。
// 这里的分部类仅用于编写特定的业务查询方法。
//
// 【V4.9.40 架构说明】
// - DataService 为 sealed 分部类，.g.cs 承载所有 CRUD 和搜索能力
// - 自定义业务逻辑 → 在 `Services/` 下创建 Service 类，标注 `[GenerateController]`
// - 数据过滤干预 → 实现 IGlobalQueryFilter（初始化器基类 DomainHostInitializerBase 已实现，override Apply<T> 即可）
// - 不要手动创建 Controller 类（V3.7 起由 SG 自动生成）
 partial class UserProfileEntityDataService(IDomainUser user, IEntityDAC<UserProfileEntity> dac)
        : DomainDataServiceBase<UserProfileEntity, UserProfileEntityDto>(user, dac, hasSoftDelete:false) 
{
    /// <summary>按平台内部 id 查档案（1:1——AuthAccount.UId 唯一；null=未建档）。</summary>
    public async Task<UserProfileEntity?> GetByUIdAsync(string uid, CancellationToken ct = default)
        => await EntityGetAsync(p => p.UId == uid, ct);

    /// <summary>档案 1:1 upsert——按 UId 存在则更新（Nickname/Avatar/Birthday/Gender/Email + UpdateTime），不存在则建。</summary>
    public async Task<UserProfileEntity> CreateOrUpdateAsync(UserProfileEntity profile, CancellationToken ct = default)
    {
        // 生日为日期值（date-only）：统一归一成 UTC 当日 00:00，避免 SQLite 类型处理器把 Unspecified 按本机时区
        // 换算成 UTC 后跨时区回读偏移一天（如 1990-05-20 → 1990-05-19T16:00Z）；OIDC birthdate 等投影直接取日期段。
        profile.Birthday = NormalizeBirthday(profile.Birthday);
        var existing = await GetByUIdAsync(profile.UId, ct);
        if (existing is null)
        {
            profile.CreateTime = DateTime.UtcNow;
            profile.UpdateTime = DateTime.UtcNow;
            await EntityCreateAsync(profile, ct);
            return profile;
        }

        existing.Nickname = profile.Nickname;
        existing.Avatar = profile.Avatar;
        existing.Birthday = profile.Birthday;
        existing.Gender = profile.Gender;
        existing.Email = profile.Email;
        existing.ScimExternalId = profile.ScimExternalId;
        existing.UpdateTime = DateTime.UtcNow;
        await EntityUpdateAsync(existing, ct);
        return existing;
    }

    private static DateTime? NormalizeBirthday(DateTime? birthday)
        => birthday is { } b ? DateTime.SpecifyKind(b.Date, DateTimeKind.Utc) : null;

    /// <summary>按 Email 查档案（找回链路 Email 通道——UId 从档案导入；联系方式角色查询）。</summary>
    public async Task<UserProfileEntity?> GetByEmailAsync(string email, CancellationToken ct = default)
        => await EntityGetAsync(p => p.Email == email, ct);

    /// <summary>按 SCIM externalId 查档案（v0.27.0 WP-D §2.3/§2.7.2——唯一索引 <c>TKWFIX_UserProfile_ScimExtId</c> 反查）。</summary>
    public async Task<UserProfileEntity?> GetByScimExternalIdAsync(string externalId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(externalId))
            return null;
        var normalized = externalId.Trim();
        return await EntityGetAsync(p => p.ScimExternalId == normalized, ct);
    }

    /// <summary>SCIM externalId 是否已被其他 UId 占用（唯一性预检；<paramref name="exceptUid"/> 自身放行）。</summary>
    public async Task<bool> IsScimExternalIdTakenAsync(string? externalId, string? exceptUid, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(externalId))
            return false;
        var row = await GetByScimExternalIdAsync(externalId, ct);
        return row is not null && !string.Equals(row.UId, exceptUid, StringComparison.Ordinal);
    }

    /// <summary>
    /// SCIM 写面档案 upsert（v0.27.0 WP-D §2.3）：仅更新 Nickname/Email/ScimExternalId（Avatar/Birthday/Gender
    /// 等其他档案字段原样保留）；无行创建。空串 externalId 统一转 null。
    /// </summary>
    public async Task<UserProfileEntity> SaveScimFieldsAsync(
        string uid, string? nickname, string? email, string? scimExternalId, CancellationToken ct = default)
    {
        var normalizedExternalId = NormalizeExternalId(scimExternalId);
        var now = DateTime.UtcNow;
        var existing = await GetByUIdAsync(uid, ct);
        if (existing is null)
        {
            var created = new UserProfileEntity
            {
                UId = uid,
                Nickname = nickname,
                Email = email,
                ScimExternalId = normalizedExternalId,
                CreateTime = now,
                UpdateTime = now,
            };
            return await EntityCreateAsync(created, ct);
        }

        existing.Nickname = nickname;
        existing.Email = email;
        existing.ScimExternalId = normalizedExternalId;
        existing.UpdateTime = now;
        return await EntityUpdateAsync(existing, ct);
    }

    /// <summary>
    /// 迁移导入/覆盖档案 upsert（v0.27.0 WP-D §3.4）：按包内档案全量字段（Nickname/Avatar/Birthday/Gender/Email/
    /// ScimExternalId/ProfileSource/LastProfileSourceAt）落库；生日沿用 <see cref="NormalizeBirthday"/> 归一。
    /// </summary>
    public async Task<UserProfileEntity> SaveMigrationProfileAsync(UserProfileEntity source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        source.Birthday = NormalizeBirthday(source.Birthday);
        var normalizedExternalId = NormalizeExternalId(source.ScimExternalId);
        var now = DateTime.UtcNow;
        var existing = await GetByUIdAsync(source.UId, ct);
        if (existing is null)
        {
            source.ScimExternalId = normalizedExternalId;
            source.CreateTime = now;
            source.UpdateTime = now;
            await EntityCreateAsync(source, ct);
            return source;
        }

        existing.Nickname = source.Nickname;
        existing.Avatar = source.Avatar;
        existing.Birthday = source.Birthday;
        existing.Gender = source.Gender;
        existing.Email = source.Email;
        existing.ScimExternalId = normalizedExternalId;
        existing.ProfileSource = source.ProfileSource;
        existing.LastProfileSourceAt = source.LastProfileSourceAt;
        existing.UpdateTime = now;
        await EntityUpdateAsync(existing, ct);
        return existing;
    }

    /// <summary>唯一冲突判据（SCIM externalId 唯一索引 <c>TKWFIX_UserProfile_ScimExtId</c> 或列级约束）——多方言沿 InnerException 链判定。</summary>
    internal static bool IsScimExternalIdConflict(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            var message = current.Message;
            if (message.Contains("TKWFIX_UserProfile_ScimExtId", StringComparison.OrdinalIgnoreCase)
                || message.Contains("ScimExternalId", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string? NormalizeExternalId(string? externalId)
        => string.IsNullOrWhiteSpace(externalId) ? null : externalId.Trim();

     // 场景：业务驱动的删除（自动按 HasSoftDelete 分派：有软删→软删，无软删→物理删）
     public async Task<bool> AdminDeleteAsync(long id, CancellationToken ct = default)
     {
         // 公共 DeleteAsync 自动分派——不调用 [Obsolete] 的 InternalHardDeleteAsync（ADR15）
         return await DeleteAsync(id, ct);
     }
}
