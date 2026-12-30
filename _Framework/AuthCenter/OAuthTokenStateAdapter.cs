using System;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthServer.Spi;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// Token 状态检查 / access token 撤销适配器（v0.28.0 §4.6——框架 SPI <see cref="ITokenStateInspector"/> 的实现）。
/// <para><b>语义诚实、不假绿</b>（顺序固定）：</para>
/// <list type="number">
/// <item><c>IsRefreshToken == true</c> → <c>not_found</c>（refresh 权威在 <see cref="IRefreshTokenStore"/>，本 SPI 不重复存 refresh 状态）；</item>
/// <item><b>旧私有 token 隔离防线（P0-1，硬性）</b>：<c>Subject</c> 以 <c>"user:"</c> 开头（旧私有 <c>sub=user:{UId}</c>）<b>或</b>
/// <c>ClientId</c> 为空/空白（标准 access token 恒带 <c>client_id</c> claim）→ 立即 <c>not_found</c>，<b>不查黑名单、不查账号</b>；</item>
/// <item><b>黑名单</b>：<c>Jti</c> 非空 → 查 <see cref="AuthTokenBlacklistEntity"/>（复用既有 <c>AuthTokenBlacklistEntityDataService</c>）：
/// 命中且 <c>ExpiresAt &gt; now</c> → <c>blacklisted</c>；命中但黑名单行已过期（条目 TTL = token 自然过期点）→ <c>expired</c>；</item>
/// <item><b>账号</b>：<c>Subject</c> 非空 → 查 <see cref="AuthAccountEntity"/>：不存在 → <c>not_found</c>；<c>IsEnabled == false</c> →
/// <c>subject_disabled</c>（AuthCenter 扩展取值，框架 <see cref="TokenInactiveReasons"/> 未定义；内核只读 <c>Active</c>）；</item>
/// <item><b>TokenVersion 不比较（诚实限制）</b>：内核 Access JWT <b>不含</b> tokenVersion claim（<c>TokenInspectionQuery.TokenVersion</c> 恒为 null）→
/// 本 SPI <b>不做</b> TokenVersion 比较；替代保障 = 短 Access TTL + <c>sid</c> 会话删除 + <see cref="RevokeAsync"/> 黑名单，不宣称 TokenVersion 在线失效；</item>
/// <item><b>会话</b>：<c>SessionId</c> 非空 → 查会话行（缺失或已过空闲 TTL → <c>session_terminated</c>，与 <see cref="ISessionStore.FindAsync"/> 同语义）；</item>
/// <item>其余（无 <c>sid</c>、<c>client_credentials</c> access token）→ <c>Active=true, []</c>。</item>
/// </list>
/// <para><see cref="RevokeAsync"/>：写 <see cref="AuthTokenBlacklistEntity"/>（<c>Jti</c> 唯一幂等；<c>UserId=""</c> 固定空串——P1-4 定稿：
/// SPI 无 subject 参数，对齐既有缺省空串；黑名单读写只按 <c>Jti</c> 唯一索引、不依赖 <c>UserId</c>；<c>Reason = reason ?? "revoked"</c>；
/// UTC 落库）；随后 best-effort 回填既有读路径前置缓存 <see cref="ITokenBlacklistCache"/>（DB 唯一真相源）。</para>
/// <para>DI004：数据访问只经 <c>User.Use&lt;...DataService&gt;()</c> 懒加载；构造只注入 <see cref="IDomainUser"/>（+ 可选 <see cref="TimeProvider"/>）。
/// <c>[DiContractIgnore]</c>：运行时手写注册（T2 <c>AddConstructibleService</c>）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class OAuthTokenStateAdapter : DomainServiceBase, IAuthCenterOAuthTokenStateInspector
{
    /// <summary>AuthCenter 扩展取值（框架 <see cref="TokenInactiveReasons"/> 未定义；方案 §4.6 步骤 4 定稿）。</summary>
    internal const string SubjectDisabledReason = "subject_disabled";

    /// <summary>旧私有 token <c>sub</c> 前缀（<c>TokenService</c> 签发的 <c>user:{UId}</c>；标准面 <c>sub = UId</c> 无前缀）。</summary>
    private const string LegacyPrivateSubjectPrefix = "user:";

    /// <summary>撤销原因缺省值（对齐方案 §4.6：<c>Reason=reason ?? "revoked"</c>）。</summary>
    internal const string DefaultRevokeReason = "revoked";

    private readonly TimeProvider _timeProvider;
    private AuthTokenBlacklistEntityDataService? _blacklist;
    private AuthTokenBlacklistEntityDataService Blacklist => _blacklist ??= User.Use<AuthTokenBlacklistEntityDataService>();
    private AuthAccountEntityDataService? _accounts;
    private AuthAccountEntityDataService Accounts => _accounts ??= User.Use<AuthAccountEntityDataService>();
    private OAuthSessionEntityDataService? _sessions;
    private OAuthSessionEntityDataService Sessions => _sessions ??= User.Use<OAuthSessionEntityDataService>();

    public OAuthTokenStateAdapter(IDomainUser user, TimeProvider? timeProvider = null) : base(user)
        => _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<TokenInspectionResult> InspectAsync(TokenInspectionQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        // 1) refresh token：权威在 IRefreshTokenStore，本 SPI 不重复存 refresh 状态
        if (query.IsRefreshToken)
            return Inactive(TokenInactiveReasons.NotFound);

        // 2) 旧私有 token 隔离防线（P0-1，硬性）：sub 以 "user:" 开头 或 ClientId 空/空白 → 立即 not_found，
        //    不查黑名单、不查账号（防旧私有 token 与标准面混淆、防按旧 sub 探测账号存在性）
        if (IsLegacyPrivateToken(query))
            return Inactive(TokenInactiveReasons.NotFound);

        var now = _timeProvider.GetUtcNow();

        // 3) 黑名单（jti）
        if (!string.IsNullOrWhiteSpace(query.Jti))
        {
            var row = await Blacklist.GetByJtiAsync(query.Jti, ct);
            if (row is not null)
            {
                // 命中且未过期 → blacklisted；黑名单条目 TTL = token 自然过期点，行已过期 → token 已过期（expired）
                return OAuthStoreMapping.FromUtc(row.ExpiresAt) > now
                    ? Inactive(TokenInactiveReasons.Blacklisted)
                    : Inactive(TokenInactiveReasons.Expired);
            }
        }

        // 4) 账号：不存在 → not_found；禁用 → subject_disabled（AuthCenter 扩展取值）
        if (!string.IsNullOrWhiteSpace(query.Subject))
        {
            var account = await Accounts.GetByUIdAsync(query.Subject, ct);
            if (account is null)
                return Inactive(TokenInactiveReasons.NotFound);
            if (!account.IsEnabled)
                return Inactive(SubjectDisabledReason);
        }

        // 5) TokenVersion：内核 Access JWT 不含 tokenVersion claim（TokenInspectionQuery.TokenVersion 恒 null）→
        //    本 SPI 不做 TokenVersion 比较（诚实限制，不假绿）；替代保障 = 短 Access TTL + sid 会话删除 + RevokeAsync 黑名单。

        // 6) sid 会话：缺失或已过空闲 TTL → session_terminated（与 ISessionStore.FindAsync 同语义，纯读不懒删）
        if (!string.IsNullOrWhiteSpace(query.SessionId))
        {
            var session = await Sessions.GetBySessionIdAsync(query.SessionId, ct);
            if (session is null || OAuthStoreMapping.FromUtc(session.ExpiresAt) <= now)
                return Inactive(TokenInactiveReasons.SessionTerminated);
        }

        // 7) 其余（无 sid / client_credentials access token）→ active
        return new TokenInspectionResult(true, Array.Empty<string>());
    }

    /// <inheritdoc />
    public async Task RevokeAsync(string jti, DateTimeOffset expiresAt, string? reason = null, CancellationToken ct = default)
    {
        // 空白 jti 无索引键——静默无操作（幂等；对齐 TokenService.RevokeTokenAsync 首行守卫）
        if (string.IsNullOrWhiteSpace(jti))
            return;

        var expiresAtUtc = expiresAt.UtcDateTime;
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;

        var existing = await Blacklist.GetByJtiAsync(jti, ct);
        if (existing is null)
        {
            try
            {
                await Blacklist.CreateAsync(new AuthTokenBlacklistEntity
                {
                    Jti = jti,
                    // P1-4 定稿：SPI 无 subject 参数 → UserId 固定空串（对齐 TokenService.RevokeTokenAsync 缺省空串）；
                    // 黑名单读写只按 Jti 唯一索引，不依赖 UserId。
                    UserId = "",
                    ExpiresAt = expiresAtUtc,
                    RevokedAt = nowUtc,
                    Reason = string.IsNullOrWhiteSpace(reason) ? DefaultRevokeReason : reason,
                }, ct);
            }
            catch (Exception ex) when (OAuthStoreMapping.IsUniqueConstraintViolation(ex))
            {
                // 并发重复撤销：Jti 唯一索引冲突 → 幂等吞并（保留首次写入行）
            }
        }

        // 黑名单读路径前置缓存（既有 TokenService 验签路径经 ITokenBlacklistCache 短 TTL 预过滤）——best-effort：
        // 撤销已落库（DB 唯一真相源），缓存写入失败不使撤销失败。
        var cache = User.GetOptionalService<ITokenBlacklistCache>();
        if (cache is not null)
        {
            try
            {
                await cache.SetAsync(jti, expiresAtUtc, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 忽略：缓存失败不影响 DB 真相源
            }
        }
    }

    private static bool IsLegacyPrivateToken(TokenInspectionQuery query)
    {
        // 旧私有 token：无 client_id claim（或空白）
        if (string.IsNullOrWhiteSpace(query.ClientId))
            return true;
        // 旧私有 token：sub = "user:{UId}"（标准面 sub = UId 无前缀）
        return query.Subject is not null
            && query.Subject.StartsWith(LegacyPrivateSubjectPrefix, StringComparison.Ordinal);
    }

    private static TokenInspectionResult Inactive(string reason) => new(false, new[] { reason });
}
