using System;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Transactions;
using TKW.Framework.Utility.OAuthServer.Spi;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// refresh token 存储适配器（v0.28.0 §4.4——框架 SPI <see cref="IRefreshTokenStore"/> 的实现，表 <see cref="OAuthRefreshTokenEntity"/>）。
/// <para><b>UoW 硬要求（P0-2 定稿，fail-closed，无降级分支）</b>：<see cref="TryRotateAsync"/> 必须解析到
/// <see cref="ITransactionManager"/>（缺失 → <see cref="ServiceNotConfiguredException"/>）；
/// 单 UoW（<c>using var scope = await tm.BeginAsync(ct: ct)</c>）内完成「CAS 消费旧记录 + 插入 replacement」，
/// 显式 <c>CommitAsync</c>；任一步异常 → <c>RollbackAsync(CancellationToken.None)</c> 并重抛（旧行 <c>ConsumedAt</c>/
/// <c>ReplacedByHash</c> 一并回滚，无补偿逻辑）。</para>
/// <para>吊销原因语义（P1-1 定稿）：<c>RevokedReason</c> 落 <see cref="RefreshTokenRevokedReason"/> 枚举<b>名称</b>字符串
/// （写：<c>ToString()</c> + 定义校验；读：<c>Enum.TryParse</c> 校验失败 fail-loud）。
/// 框架 SPI 无 reason 参数 → 由本适配器映射为 <c>SessionTerminated</c>；领域联动一律经组合接口
/// <see cref="IAuthCenterOAuthRefreshTokenStore"/> 的带 reason 重载调用。</para>
/// <para>DI004：数据访问只经 <c>User.Use&lt;OAuthRefreshTokenEntityDataService&gt;()</c> 懒加载；构造只注入
/// <see cref="IDomainUser"/>（+ 可选 <see cref="TimeProvider"/>）。<c>[DiContractIgnore]</c>：运行时手写注册（T2 <c>AddConstructibleService</c>）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class OAuthRefreshTokenStoreAdapter : DomainServiceBase, IAuthCenterOAuthRefreshTokenStore
{
    private readonly TimeProvider _timeProvider;
    private OAuthRefreshTokenEntityDataService? _tokens;
    private OAuthRefreshTokenEntityDataService Tokens => _tokens ??= User.Use<OAuthRefreshTokenEntityDataService>();

    public OAuthRefreshTokenStoreAdapter(IDomainUser user, TimeProvider? timeProvider = null) : base(user)
        => _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task StoreAsync(RefreshTokenRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await Tokens.CreateAsync(ToEntity(record), ct);
    }

    /// <inheritdoc />
    public async Task<RefreshTokenRecord?> FindAsync(string tokenHash, CancellationToken ct = default)
    {
        var entity = await Tokens.GetByTokenHashAsync(tokenHash, ct);
        return entity is null ? null : ToRecord(entity);
    }

    /// <inheritdoc />
    public async Task<RefreshTokenRotationOutcome> TryRotateAsync(
        RefreshTokenRecord consumed, RefreshTokenRecord replacement, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(consumed);
        ArgumentNullException.ThrowIfNull(replacement);

        // P0-2 定稿：UoW 硬性前置（fail-closed）——消费旧记录 + 写新记录必须同一 UoW，不降级顺序执行
        var transactionManager = User.GetOptionalService<ITransactionManager>()
            ?? throw new ServiceNotConfiguredException(
                "ITransactionManager",
                "OAuthRefreshTokenStore.TryRotateAsync 需要 ITransactionManager：消费旧记录 + 写新记录必须同一 UoW（不降级顺序执行）");

        var consumedNowUtc = (consumed.ConsumedAt ?? _timeProvider.GetUtcNow()).UtcDateTime;

        using var scope = await transactionManager.BeginAsync(ct: ct);
        try
        {
            // ① CAS 消费旧记录（单语句：ConsumedAt IS NULL && RevokedAt IS NULL && ExpiresAt > consumedNow；
            //    SET ConsumedAt + ReplacedByHash 两列一次实体表达式）
            var affected = await Tokens.TryConsumeForRotationAsync(
                consumed.TokenHash, consumedNowUtc, replacement.TokenHash, ct);
            if (affected == 0)
            {
                // 回读分类：null → NotFound；RevokedAt != null → Revoked（优先于 Expired）；ConsumedAt != null → AlreadyConsumed；ExpiresAt <= consumedNow → Expired
                var current = await Tokens.GetByTokenHashAsync(consumed.TokenHash, ct);
                var conflict = ClassifyConflict(current, consumedNowUtc);
                await scope.RollbackAsync(CancellationToken.None);
                return new RefreshTokenRotationOutcome(false, null, conflict);
            }

            // ② 插入 replacement（FamilyId 同族、FamilyExpiresAt 继承原样；TokenHash 唯一索引兜底）
            await Tokens.CreateAsync(ToEntity(replacement), ct);
            await scope.CommitAsync(ct);
            return new RefreshTokenRotationOutcome(true, replacement, RefreshTokenRotationConflict.None);
        }
        catch
        {
            // 任一步异常：整 UoW 回滚（旧行 ConsumedAt/ReplacedByHash 一并回滚），无补偿逻辑，原样重抛
            await scope.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task RevokeFamilyAsync(string familyId, RefreshTokenRevokedReason reason, CancellationToken ct = default)
    {
        var reasonName = ToReasonName(reason);
        await Tokens.RevokeFamilyAsync(familyId, _timeProvider.GetUtcNow().UtcDateTime, reasonName, ct);
    }

    /// <inheritdoc />
    /// <remarks>框架 SPI 无 reason 参数 → 映射 <see cref="RefreshTokenRevokedReason.SessionTerminated"/>（语义 = 会话终止全量）。</remarks>
    public Task RevokeBySubjectAsync(string subject, string? clientId, CancellationToken ct = default)
        => RevokeBySubjectAsync(subject, clientId, RefreshTokenRevokedReason.SessionTerminated, ct);

    /// <inheritdoc />
    public async Task RevokeBySubjectAsync(string subject, string? clientId, RefreshTokenRevokedReason reason, CancellationToken ct = default)
    {
        var reasonName = ToReasonName(reason);
        await Tokens.RevokeBySubjectAsync(subject, clientId, _timeProvider.GetUtcNow().UtcDateTime, reasonName, ct);
    }

    /// <inheritdoc />
    public async Task RevokeBySessionAsync(string sessionId, RefreshTokenRevokedReason reason, CancellationToken ct = default)
    {
        var reasonName = ToReasonName(reason);
        await Tokens.RevokeBySessionAsync(sessionId, _timeProvider.GetUtcNow().UtcDateTime, reasonName, ct);
    }

    private static RefreshTokenRotationConflict ClassifyConflict(OAuthRefreshTokenEntity? current, DateTime consumedNowUtc)
    {
        if (current is null) return RefreshTokenRotationConflict.NotFound;
        if (current.RevokedAt is not null) return RefreshTokenRotationConflict.Revoked;
        if (current.ConsumedAt is not null) return RefreshTokenRotationConflict.AlreadyConsumed;
        if (OAuthStoreMapping.FromUtc(current.ExpiresAt) <= consumedNowUtc) return RefreshTokenRotationConflict.Expired;

        // CAS 条件全部满足却受影响 0——不可能态（不静默）；抛异常让事务回滚
        throw new InvalidOperationException($"refresh 轮换 CAS 未命中但重读状态无法分类（TokenHash={current.TokenHash}）");
    }

    private static string ToReasonName(RefreshTokenRevokedReason reason)
    {
        if (!Enum.IsDefined(reason))
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "未定义的 RefreshTokenRevokedReason 枚举值");
        return reason.ToString();
    }

    private static RefreshTokenRevokedReason? FromReasonName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        if (!Enum.TryParse<RefreshTokenRevokedReason>(name, ignoreCase: false, out var reason)
            || !Enum.IsDefined(reason)
            || int.TryParse(name, out _))
        {
            throw new InvalidOperationException($"RevokedReason 列值不是合法的 RefreshTokenRevokedReason 枚举名：{name}");
        }
        return reason;
    }

    private static OAuthRefreshTokenEntity ToEntity(RefreshTokenRecord record) => new()
    {
        TokenHash = record.TokenHash,
        FamilyId = record.FamilyId,
        ClientId = record.ClientId,
        Subject = record.Subject,
        Scope = record.Scope,
        SessionId = record.SessionId,
        IssuedAt = OAuthStoreMapping.ToUtc(record.IssuedAt),
        ExpiresAt = OAuthStoreMapping.ToUtc(record.ExpiresAt),
        ConsumedAt = OAuthStoreMapping.ToUtcOrNull(record.ConsumedAt),
        ReplacedByHash = record.ReplacedByHash,
        RevokedAt = OAuthStoreMapping.ToUtcOrNull(record.RevokedAt),
        RevokedReason = record.RevokedReason is null ? null : ToReasonName(record.RevokedReason.Value),
        FamilyExpiresAt = OAuthStoreMapping.ToUtcOrNull(record.FamilyExpiresAt),
    };

    private static RefreshTokenRecord ToRecord(OAuthRefreshTokenEntity entity) => new(
        TokenHash: entity.TokenHash,
        FamilyId: entity.FamilyId,
        ClientId: entity.ClientId,
        Subject: entity.Subject,
        Scope: entity.Scope,
        SessionId: entity.SessionId,
        IssuedAt: OAuthStoreMapping.FromUtc(entity.IssuedAt),
        ExpiresAt: OAuthStoreMapping.FromUtc(entity.ExpiresAt),
        ConsumedAt: OAuthStoreMapping.FromUtcOrNull(entity.ConsumedAt),
        ReplacedByHash: entity.ReplacedByHash,
        RevokedAt: OAuthStoreMapping.FromUtcOrNull(entity.RevokedAt),
        RevokedReason: FromReasonName(entity.RevokedReason),
        FamilyExpiresAt: OAuthStoreMapping.FromUtcOrNull(entity.FamilyExpiresAt));
}
