using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthClient;
using TKW.Framework.Utility.OAuthServer;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// <c>/token</c> 领域编排实现（v0.29.0 2b §3）：客户端认证（框架 <see cref="OAuthClientAuthenticator"/>）→
/// 每客户端限流（<c>oauth:token:{clientId}</c>）→ 框架 <see cref="TokenIssuer.IssueAsync"/>（持有
/// <see cref="AuthorizationCodeHandler"/>）→ 成功 JSON（<see cref="OAuthProtocolJson.SerializeTokenResponse"/>，camelCase/snake_case
/// 精确字段）或标准错误映射（§3.3）。
/// <para>客户端认证失败统一折叠 401 <c>invalid_client</c> + <c>WWW-Authenticate: Basic realm="authcenter"</c> +
/// <c>ClientAuthFailed</c> 审计 + <c>oauth:auth:{ip}</c> 限流（与 2a introspect/revoke 同口径）；
/// <c>invalid_client_configuration</c>（Public 配 SecretHash / Confidential 缺 SecretHash）→ ExecuteAsync 收敛 500 fail-loud。</para>
/// <para>审计：成功 <c>TokenIssued</c>；<c>ReuseDetected</c> → 400 <c>invalid_grant</c> + <c>RefreshTokenReuseDetected</c>
/// （Failed）+ <c>LogWarning</c>；<b>严禁记录 code/token/secret 明文</b>。</para>
/// </summary>
[DiContractIgnore]
internal sealed class AuthCenterOAuthTokenService : DomainServiceBase, IAuthCenterOAuthTokenService
{
    private const string BasicChallenge = "Basic realm=\"authcenter\"";
    private const string RateLimitExceededDescription = "rate limit exceeded";

    private readonly IOptions<AuthCenterOptions> _options;
    private readonly ISigningKeyRing _keyRing;
    private readonly IRateLimitCheck _rateLimit;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AuthCenterOAuthTokenService>? _logger;

    public AuthCenterOAuthTokenService(
        IDomainUser user,
        IOptions<AuthCenterOptions> options,
        ISigningKeyRing keyRing,
        IRateLimitCheck rateLimit,
        TimeProvider? timeProvider = null,
        ILogger<AuthCenterOAuthTokenService>? logger = null) : base(user)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _keyRing = keyRing ?? throw new ArgumentNullException(nameof(keyRing));
        _rateLimit = rateLimit ?? throw new ArgumentNullException(nameof(rateLimit));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<OAuthEndpointResult> TokenAsync(
        ClientAuthenticationRequest auth,
        OAuthTokenHttpRequest request,
        string? remoteIp,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteAsync("token", async () =>
        {
            var oauth = ResolveOAuthOptions();
            var registry = User.Use<IAuthCenterOAuthClientRegistry>();

            // 客户端认证（框架语义：Basic 凭据按 RFC 6749 §2.3.1 解码；Post 表单凭据直取不再解码）
            var authOutcome = await OAuthClientAuthenticator.AuthenticateAsync(auth, registry, ct);
            if (!authOutcome.IsAuthenticated || authOutcome.Client is null)
                return await ClientAuthFailedAsync(auth, remoteIp, ct);

            var client = authOutcome.Client;

            // 限流：oauth:token:{clientId}（认证后按客户端维度）
            var limited = CheckRateLimit($"oauth:token:{client.ClientId}", oauth.RateLimits.TokenPerMinutePerClient);
            if (limited is not null)
                return limited;

            var serverOptions = await CreateServerOptionsAsync(ct);
            var codeHandler = new AuthorizationCodeHandler(
                User.Use<IAuthCenterOAuthAuthorizationCodeStore>(), serverOptions, _timeProvider);
            var issuer = new TokenIssuer(
                _keyRing,
                User.Use<IAuthCenterOAuthUserClaimsProvider>(),
                User.Use<IAuthCenterOAuthRefreshTokenStore>(),
                User.Use<IAuthCenterOAuthSessionStore>(),
                codeHandler,
                serverOptions,
                _timeProvider);

            // TokenRequestContext 不含 nonce/sessionId（nonce 只从授权码恢复、会话只从码/refresh 记录恢复）
            var context = new TokenRequestContext(
                GrantType: request.GrantType ?? string.Empty,
                Client: client,
                Code: request.Code,
                RedirectUri: request.RedirectUri,
                CodeVerifier: request.CodeVerifier,
                RefreshToken: request.RefreshToken,
                Scope: request.Scope);

            var result = await issuer.IssueAsync(context, ct);

            if (result.Response is not null)
            {
                var response = result.Response;
                await WriteSecurityLogAsync(
                    SecurityLogEventTypes.TokenIssued, "token", client.ClientId, SecurityLogEventTypes.ResultSuccess,
                    $"grant_type={request.GrantType ?? ""};client_id={client.ClientId};scope={response.Scope ?? ""};refresh={(!string.IsNullOrEmpty(response.RefreshToken) ? "yes" : "no")};id_token={(!string.IsNullOrEmpty(response.IdToken) ? "yes" : "no")}",
                    remoteIp, ct);
                return new OAuthEndpointResult(200, OAuthProtocolJson.SerializeTokenResponse(response));
            }

            if (result.ReuseDetected)
            {
                _logger?.LogWarning(
                    "检测到 refresh token 重用——已整族吊销（ClientId={ClientId}）", client.ClientId);
                await WriteSecurityLogAsync(
                    SecurityLogEventTypes.RefreshTokenReuseDetected, "token", client.ClientId,
                    SecurityLogEventTypes.ResultFailed,
                    $"grant_type=refresh_token;client_id={client.ClientId};family_revoked=yes",
                    remoteIp, ct);
            }

            var error = result.Error ?? OAuthErrorFactory.ServerError();
            return MapTokenError(error);
        });
    }

    private async Task<OAuthServerOptions> CreateServerOptionsAsync(CancellationToken ct)
    {
        var keys = await _keyRing.GetKeysAsync(ct);
        var algorithms = keys.Select(k => k.Algorithm).Distinct(StringComparer.Ordinal).ToArray();
        return AuthCenterOAuthProtocolService.BuildServerOptions(_options.Value, algorithms);
    }

    private OAuthProtocolOptions ResolveOAuthOptions() => _options.Value.OAuth ?? new OAuthProtocolOptions();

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
            // invalid_client_configuration（OAuthProtocolException）/ SigningKeyRingException / 其它非取消异常 → 500 fail-loud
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

    /// <summary>
    /// 客户端认证失败统一出口（与 2a introspect/revoke 同语义）：<c>oauth:auth:{ip}</c> 限流（超限 429 + <c>ClientAuthFailed</c>
    /// 审计 reason=rate_limited；否则 <c>ClientAuthFailed</c> 审计 + 401 <c>invalid_client</c> + Basic 质询）。
    /// </summary>
    private async Task<OAuthEndpointResult> ClientAuthFailedAsync(
        ClientAuthenticationRequest auth, string? remoteIp, CancellationToken ct)
    {
        var oauth = ResolveOAuthOptions();
        var effectiveClientId = ExtractClientId(auth);
        var authKey = $"oauth:auth:{Partition(remoteIp)}";
        var window = TimeSpan.FromMinutes(1);

        if (!_rateLimit.TryAcquire(authKey, oauth.RateLimits.AuthFailurePerMinutePerIp, window, out _))
        {
            await WriteSecurityLogAsync(
                SecurityLogEventTypes.ClientAuthFailed, "token", effectiveClientId, SecurityLogEventTypes.ResultFailed,
                "endpoint=token;reason=rate_limited", remoteIp, ct);
            var retryAfter = RetryAfterSeconds.From(_rateLimit.GetRetryAfter(authKey, window));
            return new OAuthEndpointResult(
                429,
                OAuthProtocolJson.SerializeError(OAuthErrorFactory.TemporarilyUnavailable(RateLimitExceededDescription)),
                RetryAfterSeconds: retryAfter);
        }

        await WriteSecurityLogAsync(
            SecurityLogEventTypes.ClientAuthFailed, "token", effectiveClientId, SecurityLogEventTypes.ResultFailed,
            "endpoint=token;reason=invalid_client", remoteIp, ct);
        return new OAuthEndpointResult(
            401,
            OAuthProtocolJson.SerializeError(OAuthErrorFactory.InvalidClient()),
            WwwAuthenticate: BasicChallenge);
    }

    private static OAuthEndpointResult MapTokenError(OAuthError error)
    {
        if (string.Equals(error.Error, OAuthErrorCodes.InvalidClient, StringComparison.Ordinal))
        {
            return new OAuthEndpointResult(
                401,
                OAuthProtocolJson.SerializeError(OAuthErrorFactory.InvalidClient()),
                WwwAuthenticate: BasicChallenge);
        }

        var status = error.Error switch
        {
            OAuthErrorCodes.ServerError => 500,
            OAuthErrorCodes.TemporarilyUnavailable => 429,
            _ => 400,
        };
        return new OAuthEndpointResult(status, OAuthProtocolJson.SerializeError(error));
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
}
