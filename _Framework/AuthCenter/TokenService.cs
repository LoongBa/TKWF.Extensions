using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.Caching;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 令牌服务——手写 JWT（RS256）签发/验证/刷新/撤销（业界成熟重写，方案 §5.4）。
/// <para>摒弃 DMP 三缺陷：内存 Lazy&lt;RSA&gt; 密钥（重启丢失/多实例不一致）→ 持久化 PEM 密钥 + kid 轮换；
/// 内存 ConcurrentDictionary 黑名单（重启丢失）→ AuthTokenBlacklistEntity 落库 + IMemoryCache 短 TTL 前置过滤（Oracle C3）；
/// 直注入 IEntityDAC&lt;AuthRefreshToken&gt;（红线违规）→ 委托 AuthRefreshTokenEntityDataService。</para>
/// <para>🔒 验签安全加固清单（Oracle C1）：alg 强制 RS256 / FixedTimeEquals / RSA≥2048 / exp·iat / kid 白名单 / iss 校验 / Base64Url 边界。</para>
/// <para>B3b（MapGenerated 生成化）：<c>/refresh</c> 失败抛 <see cref="DomainException"/>（400——不再抛
/// AuthenticationException 以免误映射 401）；<c>/verify</c>/<c>/logout</c> 经 ambient
/// <see cref="TKW.Framework.Domain.Web.Authentication.ITokenVerificationContext"/> 读中间件写入的当前令牌产物。</para>
/// <para>V4.10.53（领域自治根治，ADR90，正确路线）：继承 <see cref="DomainServiceBase"/>——经基类 <c>User</c> 获取
/// 用户上下文（IDomainUser 永不注册 DI，旧 TryAddScoped 构造注入 IDomainUser 生产必失败）；DataService 仍经
/// <c>User.Use&lt;具体类&gt;()</c> NoAop 懒加载（DI004 零豁免）；注册改 <c>AddConstructibleService&lt;ITokenService, TokenService&gt;</c>。
/// <c>[DiContractIgnore]</c>：运行时手写注册，豁免 SG1a DI001 误报。</para>
/// </summary>
[DiContractIgnore]
public sealed class TokenService : DomainServiceBase, ITokenService, ITokenMetadataService
{
    private const string AlgHeader = "RS256";
    private const int RsaMinKeyBits = 2048;

    private readonly IOptions<AuthCenterOptions> _options;
    private AuthAccountEntityDataService? _accountDataService;
    private AuthRefreshTokenEntityDataService? _refreshTokenDataService;
    private AuthTokenBlacklistEntityDataService? _blacklistDataService;
    private readonly ITokenBlacklistCache _blacklistCache;
    private readonly ILogger<TokenService> _logger;

    // V0.11.0（方案 §6.4/T3 冻结判定收口）：冻结判定经 IFreezeStateProvider（多原因冻结行集合、帧内缓存）；
    // 替代 AuthAccount.IsFrozen/FreezeEnd 单槽派生属性（V0.9.0 遗留形态）。
    private IFreezeStateProvider? _freezeState;
    private IFreezeStateProvider FreezeState => _freezeState ??= User.Use<IFreezeStateProvider>();

    // E4 密钥管理抽象（V0.7.0）：开发模式临时 RSA 密钥集缓存（DI 单例 DevKeyCache——非静态，
    // 替代 V0.5.3 DevRsaKeyCache 进程内静态缓存；测试可并行化）；生产分支（PEM 文件）天然一致不走缓存。
    private readonly DevKeyCache<TokenService.RsaKeySet> _devKeys;

    private AuthAccountEntityDataService AccountDataService => _accountDataService ??= User.Use<AuthAccountEntityDataService>();
    private AuthRefreshTokenEntityDataService RefreshTokenDataService => _refreshTokenDataService ??= User.Use<AuthRefreshTokenEntityDataService>();
    private AuthTokenBlacklistEntityDataService BlacklistDataService => _blacklistDataService ??= User.Use<AuthTokenBlacklistEntityDataService>();

    // 签名密钥（懒加载——启动首个调用时加载，kid 轮换经 SigningKeys 遍历验证）
    private readonly Lazy<RsaKeySet> _keys;

    public TokenService(
        IDomainUser user,
        DevKeyCache<TokenService.RsaKeySet> devKeys,
        IOptions<AuthCenterOptions> options,
        ITokenBlacklistCache blacklistCache,
        ILogger<TokenService> logger)
        : base(user)
    {
        _options = options;
        _blacklistCache = blacklistCache ?? throw new ArgumentNullException(nameof(blacklistCache));
        _logger = logger;
        _devKeys = devKeys;
        // V0.3.1：Lazy 委托到 LoadKeysCore（单一真相源）——runtime 实例路径与 Initializer
        // 系统作用域预检共用同一实现（Initializer 经 scope.System.Use<ITokenService>() 解析实例后
        // 调实例 EnsureKeysLoaded()，A' 裁定——领域自治铁律零妥协，见 ADR61 Oracle B4）
        _keys = new Lazy<RsaKeySet>(() => LoadKeysCore(), isThreadSafe: true);
    }

    public async Task<TokenIssueResult> IssueTokenAsync(TokenIssueRequest request, CancellationToken ct = default)
    {
        var keys = _keys.Value;
        var now = DateTime.UtcNow;
        var jti = NewTokenId();
        // AC-08（V0.13.1）：长时表态——IsLongLived 时 access exp 按 LongLivedTokenExpirationDays（天）签发
        //（壳端/低敏会话显式请求；默认 false 保持 2h 语义零变化；refresh 生命周期不变——仍是 30d rotation 收权点）
        var exp = request.IsLongLived
            ? now.AddDays(_options.Value.LongLivedTokenExpirationDays)
            : now.AddMinutes(_options.Value.AccessTokenExpirationMinutes);

        var payload = new Dictionary<string, object>
        {
            ["iss"] = _options.Value.Issuer,
            ["sub"] = $"user:{request.UserId}",
            ["userId"] = request.UserId,
            ["authType"] = request.AuthType,
            ["auth_level"] = request.AuthLevel,
            // AC-08（V0.13.1）：长时态标记恒写布尔（验签侧统一读 Claims["long_lived"]="true"/"false"；旧 token 无该键——容缺失）
            ["long_lived"] = request.IsLongLived,
            ["exp"] = new DateTimeOffset(exp).ToUnixTimeSeconds(),
            ["iat"] = new DateTimeOffset(now).ToUnixTimeSeconds(),
            ["jti"] = jti,
            ["kid"] = keys.CurrentKid
        };

        // T5（2026-10-09 三层边界）：外部 IdP 登录 token 写 channel_type claim（非空时写——平台差异归渠道类型）
        if (!string.IsNullOrEmpty(request.ChannelType))
            payload["channel_type"] = request.ChannelType;

        // Iter-6（2026-10-11 v4.10.71 OAuth 资源服务器中间件配套，A1）：aud claim（AuthCenterOptions.Audience 非空时写——
        // 框架中间件强校验 aud（缺失 missing_aud 拒），补后独立服务可统一经框架中间件验 AuthCenter token；空 = 向后兼容不写）
        if (!string.IsNullOrEmpty(_options.Value.Audience))
            payload["aud"] = _options.Value.Audience;

        var accessToken = SignToken(payload, keys);

        // Refresh rotation：SHA256 落库（不存明文）+ TokenVersion 闭环（账号当前版本）
        var account = await AccountDataService.GetByUIdAsync(request.UserId, ct);
        var refreshToken = NewTokenId();
        await RefreshTokenDataService.CreateAsync(new AuthRefreshTokenEntity
        {
            Jti = jti,
            UserId = request.UserId,
            AuthType = request.AuthType,
            TokenHash = Sha256Hex(refreshToken),
            TokenVersion = account?.TokenVersion ?? 0,
            ExpiresAt = now.AddDays(_options.Value.RefreshTokenExpirationDays),
            DeviceInfo = request.DeviceInfo,
            CreateTime = now
        }, ct);

        return new TokenIssueResult(accessToken, refreshToken,
            request.IsLongLived
                ? (int)TimeSpan.FromDays(_options.Value.LongLivedTokenExpirationDays).TotalSeconds
                : _options.Value.AccessTokenExpirationMinutes * 60);
    }

    public async Task<TokenValidationResult> ValidateTokenAsync(string accessToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken)) throw new AuthenticationException("TOKEN_MALFORMED");

        var keys = _keys.Value;
        var (header, payload, signature, signingInput) = ParseToken(accessToken);

        // C1-a：alg 强制 RS256（防 alg=none / HS256 伪造）——header 为 Base64Url，先解码。
        // AC-03（B 档）：格式类异常（Base64 解码失败/JSON 结构非法/缺 alg 键）统一归一 TOKEN_MALFORMED
        //（原散乱 FormatException/JsonException/KeyNotFoundException 上抛），含 alg 语义分派保持安全分类。
        using var headerDoc = DecodeSegment(header);
        var alg = headerDoc.RootElement.TryGetProperty("alg", out var algEl) ? algEl.GetString() : null;
        if (alg is null)
            throw new AuthenticationException("TOKEN_MALFORMED");
        if (!string.Equals(alg, AlgHeader, StringComparison.Ordinal))
            throw new AuthenticationException("ALG_NOT_ALLOWED");

        // C1-e：kid 白名单校验（防 kid 注入——验证遍历 SigningKeys）
        var kid = headerDoc.RootElement.TryGetProperty("kid", out var kidEl) ? kidEl.GetString() : null;
        if (string.IsNullOrEmpty(kid) || !keys.VerifyKeys.TryGetValue(kid, out var verifyKey))
            throw new AuthenticationException("KID_UNKNOWN");

        // C1-b：签名验证经 RSA.VerifyData（.NET BCL——RS256 验签标准路径；FixedTimeEquals 语义适用于对称 MAC 比对，非 RSA 验签）
        // C1-g：签名范围 base64url(header).base64url(payload)
        var signatureBytes = DecodeBase64UrlOrThrow(signature);
        var expectedSignature = verifyKey.VerifyData(
            Encoding.UTF8.GetBytes(signingInput), signatureBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (!expectedSignature)
            throw new AuthenticationException("INVALID_SIGNATURE");

        // C1-d：exp/iat 校验（iat 不得未来；exp 不得过去）——payload 为 Base64Url，先解码
        using var payloadDoc = DecodeSegment(payload);
        var root = payloadDoc.RootElement;
        var now = DateTime.UtcNow;
        var nowUnix = new DateTimeOffset(now).ToUnixTimeSeconds();
        var iat = root.TryGetProperty("iat", out var iatEl) && iatEl.TryGetInt64(out var iatVal) ? iatVal : 0;
        var exp = root.TryGetProperty("exp", out var expEl) && expEl.TryGetInt64(out var expVal) ? expVal : 0;
        if (iat > nowUnix + 60) throw new AuthenticationException("IAT_IN_FUTURE");
        if (exp <= nowUnix) throw new AuthenticationException("TOKEN_EXPIRED");

        // C1-f：iss 校验（多 auth 实例隔离——Oracle 8.4）
        if (!string.Equals(root.TryGetProperty("iss", out var issEl) ? issEl.GetString() : null,
                _options.Value.Issuer, StringComparison.Ordinal))
            throw new AuthenticationException("ISS_MISMATCH");

        var jti = root.TryGetProperty("jti", out var jtiEl) ? jtiEl.GetString() : null;
        var userId = root.TryGetProperty("userId", out var uidEl) ? uidEl.GetString() : null;
        if (string.IsNullOrEmpty(jti) || string.IsNullOrEmpty(userId))
            throw new AuthenticationException("TOKEN_MALFORMED");

        // Oracle C3：黑名单缓存短 TTL 前置过滤（避免每请求 1 次 DB lookup；V0.21.0 抽象 ITokenBlacklistCache 可替换）
        if (await _blacklistCache.ContainsAsync(jti, ct))
            throw new AuthenticationException("TOKEN_REVOKED");
        var blacklisted = await BlacklistDataService.GetByJtiAsync(jti, ct);
        if (blacklisted != null)
        {
            await _blacklistCache.SetAsync(jti, blacklisted.ExpiresAt, ct);
            throw new AuthenticationException("TOKEN_REVOKED");
        }

        // v0.18.0 Phase 1（v4.10.176 回执 §四.3）：规范 claim 缺键/形态非法 fail-closed——不再静默默认 Sms/Phone。
        if (!root.TryGetProperty(AuthCenterTokenClaimKeys.AuthType, out var atEl)
            || atEl.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(atEl.GetString()))
            throw new AuthenticationException(AuthCenterTokenClaimKeys.InvalidClaimsCode);
        var authType = atEl.GetString()!;

        if (!root.TryGetProperty(AuthCenterTokenClaimKeys.AuthLevel, out var alEl)
            || alEl.ValueKind != JsonValueKind.Number
            || !alEl.TryGetInt32(out var authLevel))
            throw new AuthenticationException(AuthCenterTokenClaimKeys.InvalidClaimsCode);

        // T5（2026-10-09 三层边界）：回读 channel_type claim（外部 IdP 登录 token 非空；可缺省，存在时须为字符串）
        string? channelType = null;
        if (root.TryGetProperty(AuthCenterTokenClaimKeys.ChannelType, out var ctEl))
        {
            if (ctEl.ValueKind != JsonValueKind.String)
                throw new AuthenticationException(AuthCenterTokenClaimKeys.InvalidClaimsCode);
            var rawChannelType = ctEl.GetString();
            channelType = string.IsNullOrEmpty(rawChannelType) ? null : rawChannelType;
        }

        var claims = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var prop in root.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
                claims[prop.Name] = prop.Value.GetString()!;
            else if (prop.Value.ValueKind == JsonValueKind.Number)
                claims[prop.Name] = prop.Value.GetRawText();
            else if (prop.Value.ValueKind == JsonValueKind.True)
                claims[prop.Name] = "true";
            else if (prop.Value.ValueKind == JsonValueKind.False)
                claims[prop.Name] = "false";
        }
        // 顶层字段与 Claims 规范键按同规则构建（verifier/restorer/ambient 三处共用 AuthCenterTokenClaimKeys 单源）。
        claims[AuthCenterTokenClaimKeys.UserId] = userId;
        claims[AuthCenterTokenClaimKeys.Jti] = jti;
        claims[AuthCenterTokenClaimKeys.Exp] = exp.ToString(CultureInfo.InvariantCulture);
        claims[AuthCenterTokenClaimKeys.AuthType] = authType;
        claims[AuthCenterTokenClaimKeys.AuthLevel] = authLevel.ToString(CultureInfo.InvariantCulture);
        if (channelType is not null)
            claims[AuthCenterTokenClaimKeys.ChannelType] = channelType;
        else
            claims.Remove(AuthCenterTokenClaimKeys.ChannelType);

        return new TokenValidationResult(
            userId, authType, authLevel, jti,
            DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime, claims, channelType);
    }

    public async Task<TokenResponse> RefreshTokenAsync(RefreshRequest request, CancellationToken ct = default)
    {
        try
        {
            var refreshToken = request.EffectiveRefreshToken;
            if (string.IsNullOrWhiteSpace(refreshToken)) throw new AuthenticationException("REFRESH_NOT_FOUND");

            var row = await RefreshTokenDataService.GetByTokenHashAsync(Sha256Hex(refreshToken), ct);
            if (row == null) throw new AuthenticationException("REFRESH_NOT_FOUND");

            // 重用检测（业界 BCP）：已撤销 TokenHash 再次出现 → 判定泄露 → 撤销该用户全部 refresh + Warning
            if (row.IsRevoked)
            {
                _logger.LogWarning("Refresh token reuse detected for user {UserId} — revoking all refresh tokens", row.UserId);
                await RefreshTokenDataService.RevokeAllByUserIdAsync(row.UserId, ct);
                throw new AuthenticationException("REFRESH_REUSED");
            }

            if (row.ExpiresAt <= DateTime.UtcNow) throw new AuthenticationException("REFRESH_EXPIRED");

            var account = await AccountDataService.GetByUIdAsync(row.UserId, ct);
            if (account == null || !account.IsEnabled) throw new AuthenticationException("ACCOUNT_NOT_FOUND");
            if (await FreezeState.IsFrozenAsync(account.UId, ct: ct)) throw new AuthenticationException("ACCOUNT_FROZEN");   // V0.11.0 冻结判定（多原因冻结行集合——refresh 续期拦截）

            // TokenVersion 闭环：刷新时校验（不匹配 → 拒绝——密码/绑定变更后旧 refresh 失效）
            if (row.TokenVersion != account.TokenVersion) throw new AuthenticationException("REFRESH_STALE");

            // Oracle M1：条件撤销（TryMarkRevokedAsync 防 TOCTOU）——输者触发重用检测
            //（并发同 token 刷新：谁先 TryMarkRevoked 赢；输者 false → 判定泄露 → 撤销该用户全部 refresh）
            if (!await RefreshTokenDataService.TryMarkRevokedAsync(row.Id, DateTime.UtcNow, ct))
            {
                _logger.LogWarning("Refresh token race detected for user {UserId} — revoking all refresh tokens", row.UserId);
                await RefreshTokenDataService.RevokeAllByUserIdAsync(row.UserId, ct);
                throw new AuthenticationException("REFRESH_REUSED");
            }

            // V0.11.0（方案 §6.5/T9）：AuthLevel 由 AuthFactor 派生（账号不再落该列）
            var authLevel = await User.Use<IAuthFactorService>().GetAuthLevelAsync(account.UId, ct);
            var result = await IssueTokenAsync(new TokenIssueRequest(
                row.UserId, row.AuthType, authLevel, row.DeviceInfo), ct);

            return new TokenResponse(result.AccessToken, result.RefreshToken, "Bearer", result.ExpiresIn);
        }
        catch (AuthenticationException ex)
        {
            // B3b：业务失败不再抛 AuthenticationException（中间件会误映射 401 AUTH_REQUIRED）——
            // 转 DomainException（400），ErrorCode 保留原语义码（REFRESH_NOT_FOUND/ACCOUNT_FROZEN 等）
            throw new DomainException(ex.Message, ex.Message, ex);
        }
    }

    public async Task RevokeTokenAsync(string jti, string reason, string? userId = null, DateTime? tokenExpiresAt = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(jti)) return;

        var existing = await BlacklistDataService.GetByJtiAsync(jti, ct);
        if (existing != null)
        {
            // 幂等：已有黑名单行——仍回填缓存命中（TTL 受 min(expiresAt, 45s) 约束）
            await _blacklistCache.SetAsync(jti, existing.ExpiresAt, ct);
            return;
        }

        // AC-08（V0.13.1，评审 P1-3）黑名单 TTL 适配：ExpiresAt 覆盖 token 全生命——
        //   ① 调用方持验签结果传 token 实际 exp（logout 链路 ambient 已带，L321 透传）= 精准覆盖（含 7d 长时态）；
        //   ② 缺省（纯 jti 撤销、无载荷）按签发语义保守回退 LongLivedTokenExpirationDays 天
        //      （任何签发形态均覆盖——黑名单行 jti 唯一只增，多留不早删无副作用，防清理任务提前删除失效行）。
        var now = DateTime.UtcNow;
        var expiresAt = tokenExpiresAt ?? now.AddDays(_options.Value.LongLivedTokenExpirationDays);
        await BlacklistDataService.CreateAsync(new AuthTokenBlacklistEntity
        {
            Jti = jti,
            // AC-11（B 档）：可选 userId 参数（logout 链路带上下文传入）——黑名单行落真实归属者，
            // 替代原空串（审计留痕受益：UserId 可追溯撤销来源账号）；默认 null 保持既有调用零改动
            UserId = userId ?? "",
            ExpiresAt = expiresAt,
            RevokedAt = now,
            Reason = reason
        }, ct);
        await _blacklistCache.SetAsync(jti, expiresAt, ct);
    }

    /// <inheritdoc />
    public async Task<int> RevokeAllForUserAsync(string userId, string reason = "security", CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("userId 不能为空", nameof(userId));

        var now = DateTime.UtcNow;
        // ① 先取该用户全部未过期 refresh 行（含已轮转撤销行——其 jti 对应的旧 access token 可能尚未过期，
        //    仍须进黑名单；撤销后/轮转后行仍在表内，须在 RevokeAllByUserId 之前捕获全部 jti）
        var active = await RefreshTokenDataService.EntitySelectAsync(
            r => r.UserId == userId && r.ExpiresAt > now,
            0, int.MaxValue, q => q.OrderByDescending(r => r.CreateTime), ct);

        // ② 全部未撤销 refresh 标记撤销（reuse 检测语义）
        await RefreshTokenDataService.RevokeAllByUserIdAsync(userId, ct);

        // ③ 逐条幂等写黑名单（保守覆盖长时态 access——与 RevokeTokenAsync 缺省回退同源 LongLivedTokenExpirationDays）
        var expiresAt = now.AddDays(_options.Value.LongLivedTokenExpirationDays);
        var written = 0;
        foreach (var row in active)
        {
            if (string.IsNullOrWhiteSpace(row.Jti)) continue;
            if (await BlacklistDataService.GetByJtiAsync(row.Jti, ct) is not null)
            {
                await _blacklistCache.SetAsync(row.Jti, expiresAt, ct);
                continue;
            }
            await BlacklistDataService.CreateAsync(new AuthTokenBlacklistEntity
            {
                Jti = row.Jti,
                UserId = userId,
                ExpiresAt = expiresAt,
                RevokedAt = now,
                Reason = reason,
            }, ct);
            await _blacklistCache.SetAsync(row.Jti, expiresAt, ct);
            written++;
        }

        // ④ TokenVersion++（并发/后续 refresh 失配；不存在 uid 影响 0 行不抛）
        await AccountDataService.IncrementTokenVersionAsync(userId, ct);
        return written;
    }

    // Oracle5（2026-10-24 ambient 方案 A）：/verify、/logout 生成化数据源——读取中间件写入的当前令牌
    // 验签产物（经 DomainUser.GetService 解析框架 Web 层 ITokenVerificationContext——守护工厂帧内可用；
    // 未注册/非 Web 解析路径返回 null = 未 Bearer 认证 → 抛 AuthenticationException("AUTH_REQUIRED")（401 语义正确，
    // 生成端点 .RequireAuthorization() 前置拦截下属防御性兜底）。

    /// <inheritdoc />
    public Task<VerifyResponse> GetCurrentTokenInfoAsync(CancellationToken ct = default)
    {
        var ambient = User.GetService<TKW.Framework.Domain.Web.Authentication.ITokenVerificationContext>()?.Current;
        if (ambient is null)
            throw new AuthenticationException("AUTH_REQUIRED");

        // v0.18.0 Phase 1：ambient 迁至 Claims 规范键读取并缺键 fail-closed（禁静默默认 Sms/Phone）。
        var authType = ambient.GetClaim(AuthCenterTokenClaimKeys.AuthType);
        var authLevelText = ambient.GetClaim(AuthCenterTokenClaimKeys.AuthLevel);
        if (string.IsNullOrWhiteSpace(authType)
            || string.IsNullOrWhiteSpace(authLevelText)
            || !int.TryParse(authLevelText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var authLevel)
            || string.IsNullOrWhiteSpace(ambient.UserId)
            || string.IsNullOrWhiteSpace(ambient.Jti))
            throw new AuthenticationException(AuthCenterTokenClaimKeys.InvalidClaimsCode);

        return Task.FromResult(new VerifyResponse(
            Valid: true,
            UserId: ambient.UserId,
            AuthType: authType,
            AuthLevel: authLevel,
            Exp: ambient.ExpiresAtUtc.ToUnixTimeSeconds(),
            Jti: ambient.Jti));
    }

    /// <inheritdoc />
    public async Task RevokeCurrentSessionAsync(CancellationToken ct = default)
    {
        var ambient = User.GetService<TKW.Framework.Domain.Web.Authentication.ITokenVerificationContext>()?.Current;
        if (ambient is null)
            throw new AuthenticationException("AUTH_REQUIRED"); // 非 Bearer 认证请求——无当前令牌可撤销（应被 401 前置拦截）

        // AC-08（V0.13.1，评审 P1-3）：logout 链路 ambient 已带 token exp——透传黑名单行覆盖 token 全生命（含 7d 长时态）
        await RevokeTokenAsync(ambient.Jti, "logout", ambient.UserId, ambient.ExpiresAtUtc.UtcDateTime, ct);
    }

    /// <summary>启动预检（Initializer.InitializeAsync 经系统作用域解析实例后调用）——触发密钥懒加载，生产 fail-fast（缺 Issuer/密钥 → InvalidOperationException）。</summary>
    internal void EnsureKeysLoaded() => _ = _keys.Value;

    /// <inheritdoc />
    public TokenMetadataSnapshot GetMetadata()
    {
        var keys = _keys.Value;
        var items = new List<TokenSigningKeyMetadata>(keys.VerifyKeys.Count);
        foreach (var pair in keys.VerifyKeys.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var parameters = pair.Value.ExportParameters(false);
            if (parameters.Modulus is null || parameters.Exponent is null)
                throw new InvalidOperationException($"RSA 验证密钥缺公钥参数：kid={pair.Key}");
            items.Add(new TokenSigningKeyMetadata(
                "RSA",
                "sig",
                "RS256",
                pair.Key,
                Base64UrlEncode(parameters.Modulus),
                Base64UrlEncode(parameters.Exponent)));
        }
        return new TokenMetadataSnapshot(_options.Value.Issuer, items);
    }

    // ── 私有实现 ──────────────────────────────────────────────────────────

    // V0.5.3：private → internal——DevRsaKeyCache（开发模式密钥集进程内缓存）复用同一类型（token 签发/验签一致性密钥对）
    // E4 密钥管理抽象（V0.7.0）：实现 IDisposable——DevKeyCache<TKey> 约束（class, IDisposable）前置条件；
    // ResetForTests 销毁时 Dispose 已缓存密钥集（原 DevRsaKeyCache.ResetForTests 的 Dispose 行为移入类型自身）
    // 兼容性注记：TokenService 为 public（B3b [GenerateController] 要求），嵌套密钥集随之 public——
    // 内部仍仅限本程序集构造（AddConstructibleService 守卫工厂 + Initializer DevKeyCache 注册）
    public sealed record RsaKeySet(string CurrentKid, RSA SigningKey, Dictionary<string, RSA> VerifyKeys) : IDisposable
    {
        public void Dispose()
        {
            SigningKey.Dispose();
            foreach (var k in VerifyKeys.Values) k.Dispose();
        }
    }

    /// <summary>
    /// 加载签名密钥（fail-fast：生产缺密钥/默认值 → 拒绝启动；开发自动生成临时密钥 + Warning）。
    /// <para>kid 轮换（JWK RFC 7517 语义）：CurrentKid 指定签发；验证遍历 SigningKeys 全量 kid 匹配。</para>
    /// <para>V0.3.1：单一真相源——runtime 实例 Lazy 与 Initializer 系统作用域预检
    /// （经 scope.System.Use&lt;ITokenService&gt;() 解析实例）共享同一实现。</para>
    /// <para>V0.5.3（转达-2026-10-05 修复）：开发模式（SigningKeyPath 未配置 &amp;&amp; !IsProduction）临时密钥
    /// 进程内共享——修复跨 scoped 实例密钥不一致（签发实例与验签实例各自 RSA.Create → INVALID_SIGNATURE）；
    /// 生产分支（PEM 文件）天然一致不走缓存。</para>
    /// <para>E4 密钥管理抽象（V0.7.0）：改为实例方法——dev 分支经注入的
    /// <see cref="DevKeyCache{TKey}"/> DI 单例缓存（替代 V0.5.3 DevRsaKeyCache 进程内静态缓存）。</para>
    /// </summary>
    private RsaKeySet LoadKeysCore()
    {
        var o = _options.Value;
        var logger = _logger;

        if (string.IsNullOrEmpty(o.Issuer))
        {
            if (o.IsProduction) throw new InvalidOperationException("AuthCenterOptions.Issuer 未配置——生产环境禁止签发/验证令牌");
            logger.LogWarning("AuthCenterOptions.Issuer 未配置——开发环境使用空签发者");
        }

        var signingKey = CreateRsaFromPem(o.SigningKeyPath);
        var currentKid = string.IsNullOrEmpty(o.CurrentKid) ? "rsa-key-1" : o.CurrentKid;

        if (signingKey == null)
        {
            // 生产 fail-fast；开发自动生成临时密钥（不落盘——重启即变，仅开发便利）
            if (o.IsProduction)
                throw new InvalidOperationException($"AuthCenterOptions.SigningKeyPath 未配置——生产环境必须提供 RSA 私钥 PEM（kid={currentKid}）");
            logger.LogWarning("AuthCenterOptions.SigningKeyPath 未配置——开发环境自动生成临时 RSA 密钥（重启即变，仅限开发）");
            // E4 密钥管理抽象（V0.7.0）：DI 单例缓存（DevKeyCache 双重校验锁）——每个 scoped 实例解析同一密钥集，
            // 消除"签发实例与验签实例密钥不同 → INVALID_SIGNATURE"（跨实例验签失败）；仅 dev 分支触发。
            return _devKeys.GetOrCreate(() => CreateDevKeySet(currentKid, o, logger));
        }

        EnsureKeyLength(signingKey);

        var verifyKeys = new Dictionary<string, RSA>(StringComparer.Ordinal);
        if (o.SigningKeys.Count > 0)
        {
            foreach (var cfg in o.SigningKeys)
            {
                if (string.IsNullOrEmpty(cfg.Kid)) continue;
                var rsa = CreateRsaFromPem(cfg.PrivateKeyPath) ?? CreateRsaFromPem(cfg.PublicKeyPath);
                if (rsa == null) continue;
                EnsureKeyLength(rsa);
                verifyKeys[cfg.Kid] = rsa;
            }
            // CurrentKid 未列入 SigningKeys 时补充（签发密钥即验证密钥）
            if (!verifyKeys.ContainsKey(currentKid)) verifyKeys[currentKid] = signingKey;
        }
        else
        {
            verifyKeys[currentKid] = signingKey;
        }

        logger.LogInformation("认证中心签名密钥已加载：kid={CurrentKid}，验证密钥数={Count}", currentKid, verifyKeys.Count);
        return new RsaKeySet(currentKid, signingKey, verifyKeys);
    }

    /// <summary>构建开发模式密钥集（工厂——DevKeyCache 仅首次执行；dev 分支 signingKey 恒为 null，直接 RSA.Create）。</summary>
    private static RsaKeySet CreateDevKeySet(string currentKid, AuthCenterOptions o, ILogger logger)
    {
        var signingKey = RSA.Create(RsaMinKeyBits);
        EnsureKeyLength(signingKey);

        var verifyKeys = new Dictionary<string, RSA>(StringComparer.Ordinal);
        if (o.SigningKeys.Count > 0)
        {
            foreach (var cfg in o.SigningKeys)
            {
                if (string.IsNullOrEmpty(cfg.Kid)) continue;
                var rsa = CreateRsaFromPem(cfg.PrivateKeyPath) ?? CreateRsaFromPem(cfg.PublicKeyPath);
                if (rsa == null) continue;
                EnsureKeyLength(rsa);
                // AC-18（B 档）：dev 模式配置撞 kid → Warning 告警（重复定义后覆盖先——语义与生产 LoadKeysCore 分支一致）
                if (verifyKeys.ContainsKey(cfg.Kid))
                    logger.LogWarning("认证中心 dev 密钥集配置撞 kid：kid={Kid} 重复定义——后配置覆盖先配置（检查 AuthCenterOptions.SigningKeys）", cfg.Kid);
                verifyKeys[cfg.Kid] = rsa;
            }
            if (!verifyKeys.ContainsKey(currentKid)) verifyKeys[currentKid] = signingKey;
        }
        else
        {
            verifyKeys[currentKid] = signingKey;
        }

        logger.LogInformation("认证中心签名密钥已加载：kid={CurrentKid}，验证密钥数={Count}", currentKid, verifyKeys.Count);
        return new RsaKeySet(currentKid, signingKey, verifyKeys);
    }

    private static RSA? CreateRsaFromPem(string? pemPath)
    {
        if (string.IsNullOrEmpty(pemPath) || !File.Exists(pemPath)) return null;
        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(File.ReadAllText(pemPath));
            return rsa;
        }
        catch
        {
            rsa.Dispose();
            return null;
        }
    }

    private static void EnsureKeyLength(RSA rsa)
    {
        // C1-c：RSA 密钥长度校验 ≥ 2048-bit（启动 fail-fast）
        if (rsa.KeySize < RsaMinKeyBits)
            throw new InvalidOperationException($"RSA 密钥长度 {rsa.KeySize} < {RsaMinKeyBits}——认证中心要求 ≥2048-bit");
    }

    private (string Header, string Payload, string Signature, string SigningInput) ParseToken(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3) throw new AuthenticationException("TOKEN_MALFORMED");
        return (parts[0], parts[1], parts[2], parts[0] + "." + parts[1]);
    }

    private string SignToken(Dictionary<string, object> payload, RsaKeySet keys)
    {
        var headerJson = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["alg"] = AlgHeader,
            ["typ"] = "JWT",
            ["kid"] = keys.CurrentKid
        });
        var payloadJson = JsonSerializer.Serialize(payload);

        var headerB64 = Base64UrlEncode(Encoding.UTF8.GetBytes(headerJson));
        var payloadB64 = Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        var signingInput = headerB64 + "." + payloadB64;

        var signature = keys.SigningKey.SignData(
            Encoding.UTF8.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return signingInput + "." + Base64UrlEncode(signature);
    }

    private static string NewTokenId()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Base64UrlEncode(bytes);
    }

    /// <summary>SHA256 hex（小写）——Refresh Token 落库 / PKCE verifier hash / 验证码散列统一约定。</summary>
    public static string Sha256Hex(string input)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));

    /// <summary>Base64Url 编码（RFC 7515——trim padding，+/ 替换 -_）。</summary>
    public static string Base64UrlEncode(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Base64Url 解码（补齐 padding，-_ 还原 +/；非法字符抛 FormatException）。</summary>
    public static byte[] Base64UrlDecode(string input)
    {
        var s = input.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
            case 1: throw new FormatException("Invalid Base64Url string");
        }
        return Convert.FromBase64String(s);
    }

    /// <summary>Base64Url 解码 + 格式类异常归一（AC-03：非法 Base64 → TOKEN_MALFORMED，不上抛散乱 FormatException）。</summary>
    private static byte[] DecodeBase64UrlOrThrow(string segment)
    {
        try
        {
            return Base64UrlDecode(segment);
        }
        catch (FormatException)
        {
            throw new AuthenticationException("TOKEN_MALFORMED");
        }
    }

    /// <summary>解码 JWT 段并解析 JSON（AC-03：Base64 非法 / JSON 结构非法 → TOKEN_MALFORMED——JWT 结构段格式类异常统一归一）。</summary>
    private static JsonDocument DecodeSegment(string segment)
    {
        try
        {
            return JsonDocument.Parse(DecodeBase64UrlOrThrow(segment));
        }
        catch (JsonException)
        {
            throw new AuthenticationException("TOKEN_MALFORMED");
        }
    }
}
