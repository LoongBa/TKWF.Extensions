using System;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthServer.Spi;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 授权码存储适配器（v0.28.0 §4.3——框架 SPI <see cref="IAuthorizationCodeStore"/> 的实现，表 <see cref="OAuthAuthorizationCodeEntity"/>）。
/// <para>语义定稿（P1-2）：</para>
/// <list type="bullet">
/// <item><see cref="StoreAsync"/>：<c>CodeHash</c> 唯一插入，冲突 → fail-loud <see cref="InvalidOperationException"/>（防哈希碰撞/重复覆写）；</item>
/// <item><see cref="FindAsync"/>：<b>纯读预检、不消费</b>（兑换前校验 client/redirect_uri/PKCE 绑定——绑定失败不得烧掉合法码）；</item>
/// <item><see cref="TryConsumeAsync"/>：先纯读判存在/过期（过期 → <c>Expired</c>，<b>不 CAS、不写库、不烧码</b>）→ 单语句 CAS
/// （<c>WHERE CodeHash=@h AND ConsumedAt IS NULL</c>，ADR89 <c>EntityUpdateWhereAsync</c>）→ 受影响 1 重读回投成功记录；
/// 受影响 0 重读分类 <c>NotFound</c>/<c>Expired</c>/<c>AlreadyConsumed</c>（并发竞争失败方）；</item>
/// <item><see cref="RevokeBySubjectAsync"/>：按 (Subject, ClientId) 条件置 <c>ConsumedAt</c>（不物理删，保留审计痕迹）。</item>
/// </list>
/// <para>DI004：数据访问只经 <c>User.Use&lt;OAuthAuthorizationCodeEntityDataService&gt;()</c> 懒加载（禁裸 ORM/IEntityDAC/Store）；
/// 构造只注入 <see cref="IDomainUser"/>（+ 可选 <see cref="TimeProvider"/> 非域基础设施）。<c>[DiContractIgnore]</c>：运行时手写注册
/// （T2 <c>AddConstructibleService</c>），豁免 SG1a DI001 误报。</para>
/// </summary>
[DiContractIgnore]
internal sealed class OAuthAuthorizationCodeStoreAdapter : DomainServiceBase, IAuthCenterOAuthAuthorizationCodeStore
{
    private readonly TimeProvider _timeProvider;
    private OAuthAuthorizationCodeEntityDataService? _codes;
    private OAuthAuthorizationCodeEntityDataService Codes => _codes ??= User.Use<OAuthAuthorizationCodeEntityDataService>();

    public OAuthAuthorizationCodeStoreAdapter(IDomainUser user, TimeProvider? timeProvider = null) : base(user)
        => _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task StoreAsync(AuthorizationCodeRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        try
        {
            await Codes.CreateAsync(ToEntity(record), ct);
        }
        catch (Exception ex) when (OAuthStoreMapping.IsUniqueConstraintViolation(ex))
        {
            throw new InvalidOperationException(
                $"授权码哈希重复（TKWFIX_OAuthAuthorizationCode_CodeHash 唯一索引冲突）：拒绝重复覆写/哈希碰撞（CodeHash={record.CodeHash}）",
                ex);
        }
    }

    /// <inheritdoc />
    public async Task<AuthorizationCodeRecord?> FindAsync(string codeHash, CancellationToken ct = default)
    {
        var entity = await Codes.GetByCodeHashAsync(codeHash, ct);
        return entity is null ? null : ToRecord(entity);
    }

    /// <inheritdoc />
    public async Task<AuthorizationCodeConsumption> TryConsumeAsync(string codeHash, CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow();

        // 1) 纯读预检（不写库）：不存在 → NotFound；已过期 → Expired（不 CAS、不标记消费——过期码永不成功消费）
        var precheck = await Codes.GetByCodeHashAsync(codeHash, ct);
        if (precheck is null)
            return new AuthorizationCodeConsumption(false, null, AuthorizationCodeConsumeFailure.NotFound);
        if (IsExpired(precheck, now))
            return new AuthorizationCodeConsumption(false, null, AuthorizationCodeConsumeFailure.Expired);

        // 2) 单语句 CAS 消费：WHERE CodeHash=@h AND ConsumedAt IS NULL → SET ConsumedAt=@now
        var affected = await Codes.TryConsumeAsync(codeHash, now.UtcDateTime, ct);
        if (affected == 1)
        {
            // 重读并回投成功记录（调用方据此取得绑定字段）
            var consumedRow = await Codes.GetByCodeHashAsync(codeHash, ct);
            if (consumedRow is null)
                throw new InvalidOperationException($"授权码 CAS 成功后重读不到记录（CodeHash={codeHash}）");
            return new AuthorizationCodeConsumption(true, ToRecord(consumedRow), AuthorizationCodeConsumeFailure.None);
        }

        // 3) 受影响 0（并发竞争失败方）→ 重读分类：null → NotFound；过期 → Expired；已消费 → AlreadyConsumed
        var current = await Codes.GetByCodeHashAsync(codeHash, ct);
        if (current is null)
            return new AuthorizationCodeConsumption(false, null, AuthorizationCodeConsumeFailure.NotFound);
        if (IsExpired(current, now))
            return new AuthorizationCodeConsumption(false, null, AuthorizationCodeConsumeFailure.Expired);
        if (current.ConsumedAt is not null)
            return new AuthorizationCodeConsumption(false, null, AuthorizationCodeConsumeFailure.AlreadyConsumed);

        // CAS 条件（未过期且 ConsumedAt == null）全部满足却受影响 0——不可能态，fail-loud 不静默归因
        throw new InvalidOperationException($"授权码 CAS 未命中但重读状态无法分类（CodeHash={codeHash}）");
    }

    /// <inheritdoc />
    public async Task RevokeBySubjectAsync(string subject, string clientId, CancellationToken ct = default)
    {
        await Codes.RevokeBySubjectAsync(subject, clientId, _timeProvider.GetUtcNow().UtcDateTime, ct);
    }

    private static bool IsExpired(OAuthAuthorizationCodeEntity entity, DateTimeOffset now)
        => OAuthStoreMapping.FromUtc(entity.ExpiresAt) <= now;

    private static OAuthAuthorizationCodeEntity ToEntity(AuthorizationCodeRecord record) => new()
    {
        CodeHash = record.CodeHash,
        ClientId = record.ClientId,
        Subject = record.Subject,
        RedirectUri = record.RedirectUri,
        Scope = record.Scope,
        Nonce = record.Nonce,
        CodeChallenge = record.CodeChallenge,
        CodeChallengeMethod = record.CodeChallengeMethod,
        SessionId = record.SessionId,
        AuthTime = OAuthStoreMapping.ToUtc(record.AuthTime),
        Amr = OAuthStoreMapping.SerializeAmr(record.Amr),
        Acr = record.Acr,
        IssuedAt = OAuthStoreMapping.ToUtc(record.IssuedAt),
        ExpiresAt = OAuthStoreMapping.ToUtc(record.ExpiresAt),
        ConsumedAt = null,
    };

    private static AuthorizationCodeRecord ToRecord(OAuthAuthorizationCodeEntity entity) => new(
        CodeHash: entity.CodeHash,
        ClientId: entity.ClientId,
        Subject: entity.Subject,
        RedirectUri: entity.RedirectUri,
        Scope: entity.Scope,
        Nonce: entity.Nonce,
        CodeChallenge: entity.CodeChallenge,
        CodeChallengeMethod: entity.CodeChallengeMethod,
        SessionId: entity.SessionId,
        AuthTime: OAuthStoreMapping.FromUtc(entity.AuthTime),
        Amr: OAuthStoreMapping.DeserializeAmr(entity.Amr),
        Acr: entity.Acr,
        IssuedAt: OAuthStoreMapping.FromUtc(entity.IssuedAt),
        ExpiresAt: OAuthStoreMapping.FromUtc(entity.ExpiresAt));
}
