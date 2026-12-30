using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthClient;
using TKW.Framework.Utility.OAuthServer;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// OAuth 标准协议面领域门面实现（v0.28.0 §4.0/§5.5——Web 薄、领域厚；DI004 合规：组合接口经
/// <c>User.Use&lt;IAuthCenterOAuth...&gt;()</c> 懒加载，框架处理器在方法内构造纯 POCO）。
/// <para>构造只注入非域基础设施：<c>IDomainUser</c>/<c>IOptions&lt;AuthCenterOptions&gt;</c>/<c>ISigningKeyRing</c>/
/// <c>IRateLimitCheck</c>/可选 Web 开关 Options（Discovery 端点字段裁剪）/可选 <c>TimeProvider</c>/可选
/// <c>IHttpContextAccessor</c>（UserInfo 缺 IP 参数时取 RemoteIpAddress 作限流分区）/可选日志。</para>
/// <para>错误模型：OAuth 标准错误体 <c>{error, error_description?, state?}</c>（不走 DomainException 私有信封）；
/// <c>OAuthProtocolException</c>/<c>SigningKeyRingException</c>/配置/数据 fail-loud 一律收敛 500 <c>{"error":"server_error"}</c>
/// （日志含 ErrorCode 要点，不泄露细节到响应体）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class AuthCenterOAuthProtocolService : DomainServiceBase, IAuthCenterOAuthProtocolService
{
    private const string BasicChallenge = "Basic realm=\"authcenter\"";
    private const string RateLimitExceededDescription = "rate limit exceeded";

    private static readonly string[] DefaultScopes = ["openid", "profile", "email"];

    private readonly IOptions<AuthCenterOptions> _options;
    private readonly ISigningKeyRing _keyRing;
    private readonly IRateLimitCheck _rateLimit;
    private readonly IOptions<AuthCenterEndpointOptions>? _endpointOptions;
    private readonly TimeProvider _timeProvider;
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly ILogger<AuthCenterOAuthProtocolService>? _logger;

    public AuthCenterOAuthProtocolService(
        IDomainUser user,
        IOptions<AuthCenterOptions> options,
        ISigningKeyRing keyRing,
        IRateLimitCheck rateLimit,
        IOptions<AuthCenterEndpointOptions>? endpointOptions = null,
        TimeProvider? timeProvider = null,
        IHttpContextAccessor? httpContextAccessor = null,
        ILogger<AuthCenterOAuthProtocolService>? logger = null) : base(user)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _keyRing = keyRing ?? throw new ArgumentNullException(nameof(keyRing));
        _rateLimit = rateLimit ?? throw new ArgumentNullException(nameof(rateLimit));
        _endpointOptions = endpointOptions;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _httpContextAccessor = httpContextAccessor;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<OAuthEndpointResult> GetDiscoveryAsync(string? remoteIp, CancellationToken ct = default)
        => ExecuteAsync("discovery", async () =>
        {
            var oauth = ResolveOAuthOptions();
            var limited = CheckRateLimit($"oauth:discovery:{Partition(remoteIp)}", oauth.RateLimits.DiscoveryPerMinutePerIp);
            if (limited is not null)
                return limited;

            var options = _options.Value;
            var endpoints = ResolveEndpointOptions();
            var issuerUri = new Uri(options.Issuer, UriKind.Absolute);
            var baseUrl = options.Issuer.TrimEnd('/');

            var claimsMapping = User.Use<IAuthCenterOAuthUserClaimsProvider>().GetScopeClaimMapping();
            var authorizeEnabled = endpoints.AuthorizeEndpointEnabled;
            var tokenEnabled = endpoints.TokenEndpointEnabled;

            // v0.29.0 2b §4.1：仅启用的 2b 端点声明对应字段（null 即省略，不伪造未实现能力）
            string[]? grantTypesSupported = null;
            if (tokenEnabled)
            {
                grantTypesSupported = authorizeEnabled
                    ? new[] { "authorization_code", "refresh_token", "client_credentials" }
                    : new[] { "client_credentials" };
            }

            string[]? idTokenAlgorithms = null;
            if (authorizeEnabled && tokenEnabled)
            {
                var keys = await _keyRing.GetKeysAsync(ct);
                var now = _timeProvider.GetUtcNow();
                var activeAlgorithms = keys
                    .Where(k => k.State == SigningKeyState.Active && (k.NotBefore is null || k.NotBefore <= now))
                    .Select(k => k.Algorithm)
                    .ToHashSet(StringComparer.Ordinal);
                var ordered = BuildServerOptions(_options.Value, keys.Select(k => k.Algorithm))
                    .SigningAlgorithms
                    .Where(activeAlgorithms.Contains)
                    .ToArray();
                if (ordered.Length > 0)
                    idTokenAlgorithms = ordered;
            }

            var config = new DiscoveryConfiguration
            {
                Issuer = issuerUri,
                AuthorizationEndpoint = authorizeEnabled ? new Uri(baseUrl + "/authorize", UriKind.Absolute) : null,
                TokenEndpoint = tokenEnabled ? new Uri(baseUrl + "/token", UriKind.Absolute) : null,
                JwksUri = endpoints.JwksEndpointEnabled ? new Uri(baseUrl + "/jwks", UriKind.Absolute) : null,
                UserInfoEndpoint = endpoints.UserInfoEndpointEnabled ? new Uri(baseUrl + "/userinfo", UriKind.Absolute) : null,
                IntrospectionEndpoint = endpoints.IntrospectEndpointEnabled ? new Uri(baseUrl + "/introspect", UriKind.Absolute) : null,
                RevocationEndpoint = endpoints.RevokeEndpointEnabled ? new Uri(baseUrl + "/revoke", UriKind.Absolute) : null,
                EndSessionEndpoint = endpoints.EndSessionEndpointEnabled ? new Uri(baseUrl + "/end_session", UriKind.Absolute) : null,
                ResponseTypesSupported = authorizeEnabled ? new[] { "code" } : null,
                ResponseModesSupported = authorizeEnabled ? new[] { "query" } : null,
                GrantTypesSupported = grantTypesSupported,
                SubjectTypesSupported = new[] { "public" },
                IdTokenSigningAlgValuesSupported = idTokenAlgorithms,
                ScopesSupported = MergeScopes(oauth),
                ClaimsSupported = MergeClaimsSupported(claimsMapping),
                TokenEndpointAuthMethodsSupported = tokenEnabled
                    ? new[] { "client_secret_basic", "client_secret_post", "none" }
                    : null,
                CodeChallengeMethodsSupported = authorizeEnabled ? new[] { "S256" } : null,
            };

            var document = DiscoveryDocumentBuilder.Build(config);
            if (authorizeEnabled)
            {
                // S3：框架 DiscoveryDocumentBuilder 无 authorization_response_iss_parameter_supported（不改框架）→
                // 扩展侧复制既有属性并追加（RFC 9207；v0.29.0 2b §4.1）
                return new OAuthEndpointResult(
                    200,
                    OAuthProtocolJson.AppendBooleanProperty(document, "authorization_response_iss_parameter_supported", true));
            }
            return new OAuthEndpointResult(200, document.GetRawText());
        });

    /// <inheritdoc />
    public Task<OAuthEndpointResult> GetJwksAsync(string? remoteIp, CancellationToken ct = default)
        => ExecuteAsync("jwks", async () =>
        {
            var oauth = ResolveOAuthOptions();
            var limited = CheckRateLimit($"oauth:jwks:{Partition(remoteIp)}", oauth.RateLimits.JwksPerMinutePerIp);
            if (limited is not null)
                return limited;

            var keys = await _keyRing.GetVerificationKeysAsync(ct);
            var document = JwksBuilder.Build(keys);
            return new OAuthEndpointResult(200, document.GetRawText());
        });

    /// <inheritdoc />
    public Task<OAuthEndpointResult> GetUserInfoAsync(string? bearerAccessToken, string? remoteIp, CancellationToken ct = default)
        => ExecuteAsync("userinfo", async () =>
        {
            var oauth = ResolveOAuthOptions();
            // P2-3：与其它端点同构——优先取 Web 薄层显式传入的 remoteIp；缺失时才回退 IHttpContextAccessor（兼容旧调用）
            var ip = string.IsNullOrWhiteSpace(remoteIp)
                ? _httpContextAccessor?.HttpContext?.Connection?.RemoteIpAddress?.ToString()
                : remoteIp;
            var limited = CheckRateLimit($"oauth:userinfo:{Partition(ip)}", oauth.RateLimits.UserInfoPerMinutePerIp);
            if (limited is not null)
                return limited;

            var serverOptions = await CreateServerOptionsAsync(ct);
            var claimsProvider = User.Use<IAuthCenterOAuthUserClaimsProvider>();
            var inspector = User.Use<IAuthCenterOAuthTokenStateInspector>();
            var sessions = User.Use<IAuthCenterOAuthSessionStore>();
            var handler = new UserInfoHandler(_keyRing, claimsProvider, inspector, sessions, serverOptions, _timeProvider);

            var outcome = await handler.HandleAsync(bearerAccessToken, ct);
            if (outcome.Succeeded)
                return new OAuthEndpointResult(200, SerializeClaims(outcome.Claims!));

            var error = outcome.Error ?? OAuthErrorFactory.InvalidToken();
            var status = error.Error switch
            {
                OAuthErrorCodes.InvalidRequest => 400,
                OAuthErrorCodes.InvalidToken => 401,
                OAuthErrorCodes.InsufficientScope => 403,
                _ => 400,
            };
            return new OAuthEndpointResult(
                status,
                OAuthProtocolJson.SerializeError(error),
                outcome.WwwAuthenticate ?? OAuthErrorFactory.BuildWwwAuthenticateBearer(null, error));
        });

    /// <inheritdoc />
    public Task<OAuthEndpointResult> RejectClientAuthenticationAsync(
        string endpoint,
        string? remoteIp,
        string? clientId = null,
        CancellationToken ct = default)
        => ExecuteAsync(endpoint, () => ClientAuthFailedAsync(
            string.IsNullOrWhiteSpace(endpoint) ? "client_auth" : endpoint,
            auth: null,
            remoteIp,
            "invalid_basic",
            ct,
            clientId));

    /// <inheritdoc />
    public Task<OAuthEndpointResult> IntrospectAsync(
        ClientAuthenticationRequest auth,
        string? token,
        string? tokenTypeHint,
        string? remoteIp,
        CancellationToken ct = default)
        => ExecuteAsync("introspect", async () =>
        {
            var oauth = ResolveOAuthOptions();
            var registry = User.Use<IAuthCenterOAuthClientRegistry>();
            var authOutcome = await OAuthClientAuthenticator.AuthenticateAsync(auth, registry, ct);
            if (!authOutcome.IsAuthenticated || authOutcome.Client is null)
                return await ClientAuthFailedAsync("introspect", auth, remoteIp, "invalid_client", ct);

            var client = authOutcome.Client;
            if (client.ClientType == OAuthClientType.Public)
                return await ClientAuthFailedAsync("introspect", auth, remoteIp, "public_client_rejected", ct, client.ClientId);

            var limited = CheckRateLimit($"oauth:introspect:{client.ClientId}", oauth.RateLimits.IntrospectPerMinutePerClient);
            if (limited is not null)
                return limited;

            var serverOptions = await CreateServerOptionsAsync(ct);
            var handler = new IntrospectionHandler(
                _keyRing,
                User.Use<IAuthCenterOAuthRefreshTokenStore>(),
                User.Use<IAuthCenterOAuthTokenStateInspector>(),
                User.Use<IAuthCenterOAuthSessionStore>(),
                serverOptions,
                _timeProvider);

            var outcome = await handler.HandleAsync(new IntrospectionRequest(token, tokenTypeHint), client, ct);
            if (outcome.Error is not null)
                return MapHandlerError(outcome.Error);
            return new OAuthEndpointResult(200, SerializeIntrospection(outcome.Response!));
        });

    /// <inheritdoc />
    public Task<OAuthEndpointResult> RevokeAsync(
        ClientAuthenticationRequest auth,
        string? token,
        string? tokenTypeHint,
        string? remoteIp,
        CancellationToken ct = default)
        => ExecuteAsync("revoke", async () =>
        {
            var oauth = ResolveOAuthOptions();
            var registry = User.Use<IAuthCenterOAuthClientRegistry>();
            var authOutcome = await OAuthClientAuthenticator.AuthenticateAsync(auth, registry, ct);
            if (!authOutcome.IsAuthenticated || authOutcome.Client is null)
                return await ClientAuthFailedAsync("revoke", auth, remoteIp, "invalid_client", ct);

            var client = authOutcome.Client;
            if (client.ClientType == OAuthClientType.Public)
                return await ClientAuthFailedAsync("revoke", auth, remoteIp, "public_client_rejected", ct, client.ClientId);

            var limited = CheckRateLimit($"oauth:revoke:{client.ClientId}", oauth.RateLimits.RevokePerMinutePerClient);
            if (limited is not null)
                return limited;

            var serverOptions = await CreateServerOptionsAsync(ct);
            var handler = new RevocationHandler(
                _keyRing,
                User.Use<IAuthCenterOAuthRefreshTokenStore>(),
                User.Use<IAuthCenterOAuthTokenStateInspector>(),
                serverOptions,
                _timeProvider);

            var outcome = await handler.HandleAsync(new RevocationRequest(token, tokenTypeHint), client, ct);
            if (!outcome.Succeeded)
                return MapHandlerError(outcome.Error ?? OAuthErrorFactory.InvalidRequest("token is required"));

            await WriteSecurityLogAsync(
                SecurityLogEventTypes.TokenRevoked, "revoke", client.ClientId, SecurityLogEventTypes.ResultSuccess,
                $"endpoint=revoke;client_id={client.ClientId}", remoteIp, ct);
            return new OAuthEndpointResult(200, null);
        });

    /// <inheritdoc />
    public Task<OAuthEndpointResult> EndSessionAsync(
        string? idTokenHint,
        string? postLogoutRedirectUri,
        string? state,
        string? remoteIp,
        CancellationToken ct = default)
        => ExecuteAsync("end_session", async () =>
        {
            var oauth = ResolveOAuthOptions();
            var limited = CheckRateLimit($"oauth:end_session:{Partition(remoteIp)}", oauth.RateLimits.EndSessionPerMinutePerIp);
            if (limited is not null)
                return limited;

            var serverOptions = await CreateServerOptionsAsync(ct);
            var handler = new EndSessionHandler(
                _keyRing,
                User.Use<IAuthCenterOAuthClientRegistry>(),
                User.Use<IAuthCenterOAuthSessionStore>(),
                serverOptions,
                _timeProvider);

            var outcome = await handler.HandleAsync(new EndSessionRequest(idTokenHint, postLogoutRedirectUri, state), ct);
            if (!outcome.Succeeded)
            {
                var error = outcome.Error ?? OAuthErrorFactory.InvalidRequest("id_token_hint is required");
                return new OAuthEndpointResult(400, OAuthProtocolJson.SerializeError(error));
            }

            // P2-1：登出删除会话后写 SessionTerminated 审计（best-effort；hint 已经过框架验签，仅解码非敏感 claims 概要，
            // 严禁记录 token 原文/签名）
            var (auditSub, auditSid, auditClientId) = ReadIdTokenHintAuditClaims(idTokenHint);

            // v0.29.0 2b §3.5：会话删除后显式吊销标准 refresh（有 sid 按会话；无 sid 按 subject；幂等）+ 清 SSO cookie
            var refreshTokens = User.Use<IAuthCenterOAuthRefreshTokenStore>();
            if (!string.IsNullOrWhiteSpace(auditSid))
                await refreshTokens.RevokeBySessionAsync(auditSid, RefreshTokenRevokedReason.SessionTerminated, ct);
            else if (!string.IsNullOrWhiteSpace(auditSub))
                await refreshTokens.RevokeBySubjectAsync(auditSub, null, RefreshTokenRevokedReason.SessionTerminated, ct);

            await WriteSecurityLogAsync(
                SecurityLogEventTypes.SessionTerminated, "end_session", auditSub ?? "", SecurityLogEventTypes.ResultSuccess,
                $"endpoint=end_session;client_id={auditClientId ?? ""};sid={auditSid ?? ""};redirect={(!string.IsNullOrEmpty(outcome.PostLogoutRedirectUri) ? "yes" : "no")}",
                remoteIp, ct);

            var clearSessionCookie = OAuthSessionCookie.BuildClearCookieHeader();
            if (string.IsNullOrEmpty(outcome.PostLogoutRedirectUri))
            {
                return new OAuthEndpointResult(
                    200,
                    "{\"logged_out\":true}",
                    Headers: new Dictionary<string, string>(StringComparer.Ordinal) { ["Set-Cookie"] = clearSessionCookie });
            }

            var location = OAuthProtocolJson.BuildRedirectLocation(outcome.PostLogoutRedirectUri, ("state", outcome.State));
            return new OAuthEndpointResult(
                302,
                null,
                Headers: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["Location"] = location,
                    ["Set-Cookie"] = clearSessionCookie,
                });
        });

    /// <summary>
    /// 解码已验签 <c>id_token_hint</c> 的 payload 概要（sub/sid/aud）供审计 Detail 使用（不校验签名——由框架
    /// <c>EndSessionHandler</c> 已完成验签；解析失败一律返回 null 摘要，不影响主流程；不记录 token 原文）。
    /// </summary>
    private static (string? Sub, string? Sid, string? ClientId) ReadIdTokenHintAuditClaims(string? idTokenHint)
    {
        if (string.IsNullOrWhiteSpace(idTokenHint))
            return (null, null, null);
        try
        {
            var parts = idTokenHint.Split('.');
            if (parts.Length != 3)
                return (null, null, null);
            var payload = Base64Url.Decode(parts[1]);
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            string? sub = root.TryGetProperty("sub", out var subEl) && subEl.ValueKind == JsonValueKind.String ? subEl.GetString() : null;
            string? sid = root.TryGetProperty("sid", out var sidEl) && sidEl.ValueKind == JsonValueKind.String ? sidEl.GetString() : null;
            string? clientId = null;
            if (root.TryGetProperty("aud", out var audEl))
            {
                if (audEl.ValueKind == JsonValueKind.String)
                    clientId = audEl.GetString();
                else if (audEl.ValueKind == JsonValueKind.Array && audEl.GetArrayLength() > 0
                         && audEl[0].ValueKind == JsonValueKind.String)
                    clientId = audEl[0].GetString();
            }
            return (sub, sid, clientId);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
        {
            return (null, null, null);
        }
    }

    /// <summary>
    /// 从领域配置映射 <see cref="OAuthServerOptions"/>（生命周期参数 + 签名算法白名单均显式传入；Issuer 必须绝对 https）。
    /// </summary>
    internal static OAuthServerOptions BuildServerOptions(AuthCenterOptions options, IEnumerable<string>? signingAlgorithms)
    {
        ArgumentNullException.ThrowIfNull(options);
        var oauth = options.OAuth ?? new OAuthProtocolOptions();
        var issuerUri = new Uri(options.Issuer, UriKind.Absolute);
        var algorithms = (signingAlgorithms ?? Array.Empty<string>())
            .Where(a => string.Equals(a, "RS256", StringComparison.Ordinal) || string.Equals(a, "ES256", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (algorithms.Length == 0)
            algorithms = ["RS256"];

        return new OAuthServerOptions(
            issuerUri,
            clockSkew: TimeSpan.FromSeconds(oauth.ClockSkewSeconds),
            signingAlgorithms: algorithms,
            authorizationCodeLifetime: TimeSpan.FromSeconds(oauth.AuthorizationCodeLifetimeSeconds),
            accessTokenLifetime: TimeSpan.FromSeconds(oauth.AccessTokenLifetimeSeconds),
            idTokenLifetime: TimeSpan.FromSeconds(oauth.IdTokenLifetimeSeconds),
            refreshTokenLifetime: TimeSpan.FromDays(oauth.RefreshTokenLifetimeDays),
            refreshTokenFamilyLifetime: TimeSpan.FromDays(oauth.RefreshTokenFamilyLifetimeDays));
    }

    private async Task<OAuthServerOptions> CreateServerOptionsAsync(CancellationToken ct)
    {
        var keys = await _keyRing.GetKeysAsync(ct);
        var algorithms = keys.Select(k => k.Algorithm).Distinct(StringComparer.Ordinal).ToArray();
        return BuildServerOptions(_options.Value, algorithms);
    }

    private OAuthProtocolOptions ResolveOAuthOptions() => _options.Value.OAuth ?? new OAuthProtocolOptions();

    private AuthCenterEndpointOptions ResolveEndpointOptions() => _endpointOptions?.Value ?? new AuthCenterEndpointOptions();

    private async Task<OAuthEndpointResult> ExecuteAsync(string endpoint, Func<Task<OAuthEndpointResult>> action)
    {
        try
        {
            return await action();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // P2-5：异常收敛覆盖全部非取消异常（含 CryptographicException/JsonException/TimeoutException/
            // ServiceNotConfiguredException 等），日志记录 ErrorCode 要点便于排障，响应体只回 server_error 不泄细节
            var errorCode = ex switch
            {
                OAuthProtocolException protocol => protocol.ErrorCode,
                SigningKeyRingException ring => ring.ErrorCode,
                _ => null,
            };
            _logger?.LogError(ex,
                "OAuth 端点 {Endpoint} 处理失败——收敛为 500 server_error（ErrorCode={ErrorCode}）",
                endpoint, errorCode ?? "-");
            return new OAuthEndpointResult(500, OAuthProtocolJson.SerializeError(OAuthErrorFactory.ServerError()));
        }
    }

    private OAuthEndpointResult? CheckRateLimit(string key, int maxAttempts)
    {
        var window = TimeSpan.FromMinutes(1);
        if (_rateLimit.TryAcquire(key, maxAttempts, window, out _))
            return null;

        var retryAfter = RetryAfterSeconds.From(_rateLimit.GetRetryAfter(key, window));
        return new OAuthEndpointResult(
            429,
            OAuthProtocolJson.SerializeError(OAuthErrorFactory.TemporarilyUnavailable(RateLimitExceededDescription)),
            RetryAfterSeconds: retryAfter);
    }

    private async Task<OAuthEndpointResult> ClientAuthFailedAsync(
        string endpoint,
        ClientAuthenticationRequest auth,
        string? remoteIp,
        string reason,
        CancellationToken ct,
        string? clientId = null)
    {
        var oauth = ResolveOAuthOptions();
        var effectiveClientId = clientId ?? ExtractClientId(auth);
        var authKey = $"oauth:auth:{Partition(remoteIp)}";
        var window = TimeSpan.FromMinutes(1);

        if (!_rateLimit.TryAcquire(authKey, oauth.RateLimits.AuthFailurePerMinutePerIp, window, out _))
        {
            await WriteSecurityLogAsync(
                SecurityLogEventTypes.ClientAuthFailed, endpoint, effectiveClientId, SecurityLogEventTypes.ResultFailed,
                $"endpoint={endpoint};reason=rate_limited", remoteIp, ct);
            var retryAfter = RetryAfterSeconds.From(_rateLimit.GetRetryAfter(authKey, window));
            return new OAuthEndpointResult(
                429,
                OAuthProtocolJson.SerializeError(OAuthErrorFactory.TemporarilyUnavailable(RateLimitExceededDescription)),
                RetryAfterSeconds: retryAfter);
        }

        await WriteSecurityLogAsync(
            SecurityLogEventTypes.ClientAuthFailed, endpoint, effectiveClientId, SecurityLogEventTypes.ResultFailed,
            $"endpoint={endpoint};reason={reason}", remoteIp, ct);
        return new OAuthEndpointResult(401, OAuthProtocolJson.SerializeError(OAuthErrorFactory.InvalidClient()), WwwAuthenticate: BasicChallenge);
    }

    private static string ExtractClientId(ClientAuthenticationRequest? auth)
    {
        if (auth is null)
            return "";
        var candidate = auth.HasBasic ? auth.BasicClientId : auth.PostClientId;
        if (string.IsNullOrWhiteSpace(candidate))
            return "";
        return candidate.Length <= 128 ? candidate : candidate[..128];
    }

    private static string Partition(string? partition)
        => string.IsNullOrWhiteSpace(partition) ? "unknown" : partition.Trim();

    private static OAuthEndpointResult MapHandlerError(OAuthError error)
    {
        if (string.Equals(error.Error, OAuthErrorCodes.InvalidClient, StringComparison.Ordinal))
            return new OAuthEndpointResult(401, OAuthProtocolJson.SerializeError(OAuthErrorFactory.InvalidClient()), WwwAuthenticate: BasicChallenge);
        return new OAuthEndpointResult(400, OAuthProtocolJson.SerializeError(error));
    }

    private async Task WriteSecurityLogAsync(
        string eventType,
        string endpoint,
        string userName,
        string result,
        string detail,
        string? remoteIp,
        CancellationToken ct)
    {
        try
        {
            var sink = User.Use<ISecurityLogSink>();
            await sink.SaveAsync(new SecurityLogEntry(
                EventType: eventType,
                EventCategory: SecurityLogEventTypes.CategoryAuthorization,
                UserName: string.IsNullOrWhiteSpace(userName) ? "" : userName,
                UserId: null,
                IpAddress: string.IsNullOrWhiteSpace(remoteIp) ? null : remoteIp,
                UserAgent: null,
                Result: result,
                Detail: detail,
                CorrelationId: null), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex,
                "OAuth 协议面 SecurityLog 写入失败——best-effort 降级（EventType={EventType}, Endpoint={Endpoint}）",
                eventType, endpoint);
        }
    }

    private static string[] MergeScopes(OAuthProtocolOptions oauth)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scope in DefaultScopes.Concat(oauth.ScopesSupported ?? Array.Empty<string>()))
        {
            if (string.IsNullOrWhiteSpace(scope))
                continue;
            var trimmed = scope.Trim();
            if (seen.Add(trimmed))
                result.Add(trimmed);
        }
        return result.ToArray();
    }

    private static string[] MergeClaimsSupported(IReadOnlyDictionary<string, IReadOnlyCollection<string>> mapping)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var claims in mapping.Values)
        {
            if (claims is null)
                continue;
            foreach (var claim in claims)
            {
                if (string.IsNullOrWhiteSpace(claim))
                    continue;
                if (seen.Add(claim))
                    result.Add(claim);
            }
        }
        if (seen.Add(OidcClaimNames.Sub))
            result.Add(OidcClaimNames.Sub);
        return result.ToArray();
    }

    // ─── OAuth 响应体序列化（v0.29.0：错误体/回跳统一复用 OAuthProtocolJson；本类保留 Introspection/claims 序列化） ───

    private static string SerializeIntrospection(IntrospectionResponse response)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("active", response.Active);
            if (!string.IsNullOrEmpty(response.Scope))
                writer.WriteString("scope", response.Scope);
            if (!string.IsNullOrEmpty(response.ClientId))
                writer.WriteString("client_id", response.ClientId);
            if (!string.IsNullOrEmpty(response.Sub))
                writer.WriteString("sub", response.Sub);
            if (!string.IsNullOrEmpty(response.Iss))
                writer.WriteString("iss", response.Iss);
            if (response.Aud is { Count: > 0 })
            {
                writer.WriteStartArray("aud");
                foreach (var audience in response.Aud)
                {
                    if (!string.IsNullOrEmpty(audience))
                        writer.WriteStringValue(audience);
                }
                writer.WriteEndArray();
            }
            if (response.Exp is not null)
                writer.WriteNumber("exp", response.Exp.Value);
            if (response.Iat is not null)
                writer.WriteNumber("iat", response.Iat.Value);
            if (!string.IsNullOrEmpty(response.Jti))
                writer.WriteString("jti", response.Jti);
            if (!string.IsNullOrEmpty(response.TokenType))
                writer.WriteString("token_type", response.TokenType);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string SerializeClaims(IReadOnlyDictionary<string, object?> claims)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var pair in claims)
            {
                writer.WritePropertyName(pair.Key);
                WriteClaimValue(writer, pair.Value);
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteClaimValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string s:
                writer.WriteStringValue(s);
                break;
            case bool b:
                writer.WriteBooleanValue(b);
                break;
            case int i:
                writer.WriteNumberValue(i);
                break;
            case long l:
                writer.WriteNumberValue(l);
                break;
            case short sh:
                writer.WriteNumberValue(sh);
                break;
            case byte by:
                writer.WriteNumberValue(by);
                break;
            case uint ui:
                writer.WriteNumberValue(ui);
                break;
            case ulong ul:
                writer.WriteNumberValue(ul);
                break;
            case float f:
                writer.WriteNumberValue(f);
                break;
            case double d:
                writer.WriteNumberValue(d);
                break;
            case decimal m:
                writer.WriteNumberValue(m);
                break;
            case DateTimeOffset dto:
                writer.WriteStringValue(dto.ToString("O"));
                break;
            case DateTime dt:
                writer.WriteStringValue(dt.ToUniversalTime().ToString("O"));
                break;
            case JsonElement element:
                element.WriteTo(writer);
                break;
            case IEnumerable<string> strings:
                writer.WriteStartArray();
                foreach (var item in strings)
                    writer.WriteStringValue(item);
                writer.WriteEndArray();
                break;
            case IEnumerable<object?> objects:
                writer.WriteStartArray();
                foreach (var item in objects)
                    WriteClaimValue(writer, item);
                writer.WriteEndArray();
                break;
            case IReadOnlyDictionary<string, object?> map:
                writer.WriteStartObject();
                foreach (var pair in map)
                {
                    writer.WritePropertyName(pair.Key);
                    WriteClaimValue(writer, pair.Value);
                }
                writer.WriteEndObject();
                break;
            default:
                throw new InvalidOperationException(
                    $"不支持的 claim 值类型 '{value.GetType().FullName}'（仅支持字符串/布尔/数值/数组/嵌套字典/JsonElement）");
        }
    }
}
