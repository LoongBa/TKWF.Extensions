using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthServer.Spi;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// OIDC 会话存储适配器（v0.28.0 §4.5——框架 SPI <see cref="ISessionStore"/> 的实现，表 <see cref="OAuthSessionEntity"/>）+ 空闲 TTL 滑动过期。
/// <para>空闲判定单源 = <c>ExpiresAt</c>（<c>now + OAuth.SessionIdleTimeoutMinutes</c>，默认 1440 分钟 = 24h；<c>&lt;= 0</c> → 使用期 fail-loud）。</para>
/// <list type="bullet">
/// <item><see cref="FindAsync"/>：命中但 <c>ExpiresAt &lt;= now</c> → 返回 <c>null</c> 并 best-effort 物理删除该行（失败忽略——清理 Job 兜底）；</item>
/// <item><see cref="SaveAsync"/>：不存在插入 / 存在按 SessionId 更新（<c>ExpiresAt = now + timeout</c> 每次顺延）；<c>SessionId</c> 唯一索引兜底并发
/// （唯一冲突 → 重读后更新一次；仍失败 fail-loud）；<c>Amr</c> 空存 <c>[]</c>；</item>
/// <item><see cref="TouchAsync"/>：仅 <c>ExpiresAt &gt; lastSeenUtc</c> 才顺延 <c>LastSeenUtc</c>/<c>ExpiresAt=lastSeenUtc+timeout</c>/<c>UpdateTime=now</c>（<b>不复活已过期会话</b>）；</item>
/// <item><see cref="DeleteAsync"/>/<see cref="DeleteBySubjectAsync"/>：物理删除（全端登出/停用/撤销联动）。</item>
/// </list>
/// <para>DI004：数据访问只经 <c>User.Use&lt;OAuthSessionEntityDataService&gt;()</c> 懒加载；构造只注入 <see cref="IDomainUser"/> +
/// 非域基础设施（可选 <c>IOptions&lt;AuthCenterOptions&gt;</c> / <see cref="TimeProvider"/>）。
/// <c>[DiContractIgnore]</c>：运行时手写注册（T2 <c>AddConstructibleService</c>）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class OAuthSessionStoreAdapter : DomainServiceBase, IAuthCenterOAuthSessionStore
{
    /// <summary>空闲 TTL 默认值（分钟）——<c>OAuth.SessionIdleTimeoutMinutes</c> 未配置时的缺省（方案 §6.1）。</summary>
    internal const int DefaultIdleTimeoutMinutes = 1440;

    private readonly TimeProvider _timeProvider;
    private readonly int _idleTimeoutMinutes;
    private OAuthSessionEntityDataService? _sessions;
    private OAuthSessionEntityDataService Sessions => _sessions ??= User.Use<OAuthSessionEntityDataService>();

    public OAuthSessionStoreAdapter(
        IDomainUser user,
        IOptions<AuthCenterOptions>? options = null,
        TimeProvider? timeProvider = null) : base(user)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _idleTimeoutMinutes = options?.Value.OAuth?.SessionIdleTimeoutMinutes ?? DefaultIdleTimeoutMinutes;
    }

    /// <summary>空闲 TTL（配置 <c>&lt;= 0</c> → fail-loud，不静默产出永不过期/立即过期会话）。</summary>
    private TimeSpan IdleTimeout
    {
        get
        {
            if (_idleTimeoutMinutes <= 0)
                throw new InvalidOperationException(
                    $"OAuth.SessionIdleTimeoutMinutes 配置非法（{_idleTimeoutMinutes}）：必须 > 0（启动诊断配置校验应已拦截）");
            return TimeSpan.FromMinutes(_idleTimeoutMinutes);
        }
    }

    /// <inheritdoc />
    public async Task<OidcSession?> FindAsync(string sessionId, CancellationToken ct = default)
    {
        var entity = await Sessions.GetBySessionIdAsync(sessionId, ct);
        if (entity is null)
            return null;

        var now = _timeProvider.GetUtcNow();
        if (OAuthStoreMapping.FromUtc(entity.ExpiresAt) <= now)
        {
            // 过期视为无效（内核 UserInfo/Introspect 视为 inactive）+ best-effort 懒删该行（失败忽略——清理 Job 兜底）
            try
            {
                await Sessions.DeleteBySessionIdAsync(sessionId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // best-effort：删除失败不影响「已过期 = 无效」判定
            }
            return null;
        }

        return new OidcSession(
            SessionId: entity.SessionId,
            Subject: entity.Subject,
            AuthTime: OAuthStoreMapping.FromUtc(entity.AuthTime),
            Amr: OAuthStoreMapping.DeserializeAmr(entity.Amr),
            Acr: entity.Acr,
            LastSeenUtc: OAuthStoreMapping.FromUtc(entity.LastSeenUtc));
    }

    /// <inheritdoc />
    public async Task SaveAsync(OidcSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var expiresAtUtc = nowUtc.Add(IdleTimeout);
        var amrJson = OAuthStoreMapping.SerializeAmr(session.Amr);

        var existing = await Sessions.GetBySessionIdAsync(session.SessionId, ct);
        if (existing is not null)
        {
            ApplyForSave(existing, session, amrJson, expiresAtUtc, nowUtc);
            await Sessions.UpdateAsync(existing, ct);
            return;
        }

        var entity = new OAuthSessionEntity
        {
            SessionId = session.SessionId,
            Subject = session.Subject,
            AuthTime = OAuthStoreMapping.ToUtc(session.AuthTime),
            Amr = amrJson,
            Acr = session.Acr,
            LastSeenUtc = OAuthStoreMapping.ToUtc(session.LastSeenUtc),
            ExpiresAt = expiresAtUtc,
            CreateTime = nowUtc,
            UpdateTime = nowUtc,
        };

        try
        {
            await Sessions.CreateAsync(entity, ct);
        }
        catch (Exception ex) when (OAuthStoreMapping.IsUniqueConstraintViolation(ex))
        {
            // SessionId 唯一索引兜底并发：重读后更新一次；仍失败（读不到/再次冲突）→ fail-loud
            var raced = await Sessions.GetBySessionIdAsync(session.SessionId, ct)
                ?? throw new InvalidOperationException(
                    $"OAuth 会话保存冲突（SessionId={session.SessionId}）：SessionId 唯一索引冲突后重读不到会话行", ex);
            ApplyForSave(raced, session, amrJson, expiresAtUtc, nowUtc);
            await Sessions.UpdateAsync(raced, ct);
        }
    }

    /// <inheritdoc />
    public async Task TouchAsync(string sessionId, DateTimeOffset lastSeenUtc, CancellationToken ct = default)
    {
        var lastSeen = lastSeenUtc.UtcDateTime;
        var expiresAtUtc = lastSeen.Add(IdleTimeout);
        var updateTimeUtc = _timeProvider.GetUtcNow().UtcDateTime;
        // 条件更新：仅未过期（ExpiresAt > lastSeenUtc）顺延——已过期会话受影响 0，不复活
        await Sessions.TouchAsync(sessionId, lastSeen, expiresAtUtc, updateTimeUtc, ct);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string sessionId, CancellationToken ct = default)
    {
        await Sessions.DeleteBySessionIdAsync(sessionId, ct);
    }

    /// <inheritdoc />
    public async Task DeleteBySubjectAsync(string subject, CancellationToken ct = default)
    {
        await Sessions.DeleteBySubjectAsync(subject, ct);
    }

    private static void ApplyForSave(
        OAuthSessionEntity target, OidcSession session, string amrJson, DateTime expiresAtUtc, DateTime nowUtc)
    {
        target.Subject = session.Subject;
        target.AuthTime = OAuthStoreMapping.ToUtc(session.AuthTime);
        target.Amr = amrJson;
        target.Acr = session.Acr;
        target.LastSeenUtc = OAuthStoreMapping.ToUtc(session.LastSeenUtc);
        target.ExpiresAt = expiresAtUtc;
        target.UpdateTime = nowUtc;
    }
}
