using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthClient;
using TKW.Framework.Utility.OAuthServer;
using TKW.Framework.Utility.RateLimitChecks;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// <c>/authorize</c> 领域编排实现（v0.29.0 2b §2）+ WP-C 冻结端口 <see cref="IAuthorizationCodeIssuer"/> 实现（§2.8）。
/// <para>校验顺序（§2.2）：限流 → 框架 <see cref="AuthorizationRequestValidator"/> → 2b 语义
/// （<c>max_age</c>/<c>response_mode</c>/<c>prompt</c>/<c>acr_values</c>）→ <c>Trusted</c> 政策（<c>!Trusted</c> →
/// 302 <c>unauthorized_client</c>）→ SSO 会话判定（<c>__Secure-ac-sess</c> cookie 经 <see cref="OAuthSessionCookie"/> 读取）→
/// 直发码 302 或委托 WP-C <see cref="ILoginInteractionCoordinator.BeginAsync"/>。</para>
/// <para>错误映射：不可回跳 → 400 最小 HTML（<see cref="OAuthAuthorizeErrorPage"/>，零入参回显）；可回跳 → 302
/// <c>error/error_description/state/iss</c>；限流 → 429 HTML + <c>Retry-After</c>；异常 → 500 JSON <c>server_error</c>。</para>
/// <para>DI004：组合接口经 <c>User.Use&lt;IAuthCenterOAuth...&gt;()</c> 懒加载；构造只注入非域基础设施
/// （<c>IDomainUser</c>/<c>IOptions&lt;AuthCenterOptions&gt;</c>/<c>ISigningKeyRing</c>/<c>IRateLimitCheck</c>/
/// 框架既有 <see cref="ICredentialProtector"/>（SSO cookie 加密器，AC-DIAG-008 ④ 保障可用）/可选 <c>TimeProvider</c>/可选日志）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class AuthCenterOAuthAuthorizeService : DomainServiceBase, IAuthCenterOAuthAuthorizeService, IAuthorizationCodeIssuer
{
    private const string NonePrompt = "none";
    private const string LoginPrompt = "login";
    private const string ConsentPrompt = "consent";
    private const int MaxAcrValueLength = 128;
    private const string LoginRequiredGuardMessage = "LOGIN_REQUIRED";

    private readonly IOptions<AuthCenterOptions> _options;
    private readonly ISigningKeyRing _keyRing;
    private readonly IRateLimitCheck _rateLimit;
    private readonly ICredentialProtector _credentialProtector;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AuthCenterOAuthAuthorizeService>? _logger;

    public AuthCenterOAuthAuthorizeService(
        IDomainUser user,
        IOptions<AuthCenterOptions> options,
        ISigningKeyRing keyRing,
        IRateLimitCheck rateLimit,
        ICredentialProtector credentialProtector,
        TimeProvider? timeProvider = null,
        ILogger<AuthCenterOAuthAuthorizeService>? logger = null) : base(user)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _keyRing = keyRing ?? throw new ArgumentNullException(nameof(keyRing));
        _rateLimit = rateLimit ?? throw new ArgumentNullException(nameof(rateLimit));
        _credentialProtector = credentialProtector ?? throw new ArgumentNullException(nameof(credentialProtector));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<OAuthEndpointResult> AuthorizeAsync(
        OAuthAuthorizeHttpRequest request, string? remoteIp, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteAsync("authorize", async () =>
        {
            var oauth = ResolveOAuthOptions();
            var limited = CheckRateLimit($"oauth:authorize:{Partition(remoteIp)}", oauth.RateLimits.AuthorizePerMinutePerIp);
            if (limited is not null)
                return limited;

            var issuerString = IssuerString();
            var serverOptions = await CreateServerOptionsAsync(ct);
            var registry = User.Use<IAuthCenterOAuthClientRegistry>();

            // §2.2 步骤 2：框架校验
            var frameworkRequest = new AuthorizationRequest(
                request.ClientId ?? string.Empty,
                request.RedirectUri ?? string.Empty,
                request.ResponseType ?? string.Empty,
                request.Scope,
                request.State,
                request.Nonce,
                request.CodeChallenge,
                request.CodeChallengeMethod);
            var validation = await AuthorizationRequestValidator.ValidateAsync(frameworkRequest, registry, serverOptions, ct);

            if (!validation.RedirectAllowed)
            {
                // 不可回跳：最小 HTML 错误页（固定文案、零入参回显）
                return OAuthAuthorizeErrorPage.BadRequest(validation.Error?.Error ?? OAuthErrorCodes.InvalidRequest);
            }

            if (!validation.IsValid || validation.Client is null)
            {
                var error = validation.Error ?? OAuthErrorFactory.InvalidRequest();
                return RedirectError(request.RedirectUri!, request.State, error, issuerString);
            }

            var client = validation.Client;
            var redirectUri = request.RedirectUri!;

            // §2.2 步骤 3：2b 语义校验（失败 → 302 invalid_request）
            if (!TryValidateSemantics(request, out var semantics, out var semanticError))
                return RedirectError(redirectUri, request.State, OAuthErrorFactory.InvalidRequest(semanticError), issuerString);

            // §2.2 步骤 4：Trusted 政策（未受信任客户端一律 302 unauthorized_client，不建 auth_request、不发码）
            if (!client.Trusted)
            {
                return RedirectError(
                    redirectUri, request.State,
                    OAuthErrorFactory.UnauthorizedClient("client is not trusted for the authorization code flow"),
                    issuerString);
            }

            // §2.2 步骤 5：SSO 会话判定（§2.4）
            var prompt = semantics.Prompt;
            var maxAge = semantics.MaxAge;
            var acrValues = semantics.AcrValues;
            var forceReInteraction = prompt.Contains(LoginPrompt) || maxAge == 0;

            OidcSession? session = null;
            if (!forceReInteraction)
            {
                var sid = OAuthSessionCookie.TryReadSessionId(_credentialProtector, request.SsoCookieValue);
                if (sid is not null)
                    session = await User.Use<IAuthCenterOAuthSessionStore>().FindAsync(sid, ct);
            }

            var now = _timeProvider.GetUtcNow();
            var ageExceeded = session is not null
                && maxAge.HasValue
                && now - session.AuthTime > TimeSpan.FromSeconds(maxAge.Value);
            var sessionEligible = session is not null && !ageExceeded;
            var acrUnmet = sessionEligible
                && !OidcAcrMatcher.IsSatisfied(session!.Acr, session.Amr, acrValues);
            var sessionUsable = sessionEligible && !acrUnmet;

            if (prompt.Contains(NonePrompt))
            {
                if (acrUnmet)
                {
                    return RedirectError(
                        redirectUri, request.State,
                        new OAuthError(OidcAuthorizeErrorCodes.UnmetAuthenticationRequirements,
                            "authentication requirements are not met"),
                        issuerString);
                }

                if (!sessionUsable)
                {
                    return RedirectError(
                        redirectUri, request.State,
                        new OAuthError(OidcAuthorizeErrorCodes.LoginRequired, "login is required"),
                        issuerString);
                }

                var location = await IssueCodeAsync(
                    serverOptions, client.ClientId, session!.Subject, redirectUri, request.Scope, request.Nonce,
                    request.CodeChallenge, request.CodeChallengeMethod, session.SessionId, session.AuthTime,
                    session.Amr, session.Acr, request.State, "sso", remoteIp, ct);
                await TouchSessionQuietlyAsync(session.SessionId, now, ct);
                return RedirectLocation(location);
            }

            if (sessionUsable)
            {
                var location = await IssueCodeAsync(
                    serverOptions, client.ClientId, session!.Subject, redirectUri, request.Scope, request.Nonce,
                    request.CodeChallenge, request.CodeChallengeMethod, session.SessionId, session.AuthTime,
                    session.Amr, session.Acr, request.State, "sso", remoteIp, ct);
                await TouchSessionQuietlyAsync(session.SessionId, now, ct);
                return RedirectLocation(location);
            }

            // 需登录交互 → WP-C 冻结端口 A（§2.6；Prompt/AcrValues 原样传入，MaxAge 已由 2b 解析）
            var beginRequest = new LoginInteractionBeginRequest(
                client.ClientId,
                redirectUri,
                request.Scope,
                request.State,
                request.Nonce,
                request.CodeChallenge,
                request.CodeChallengeMethod,
                request.Prompt,
                maxAge,
                request.LoginHint,
                request.AcrValues);

            LoginInteractionBeginResult begin;
            try
            {
                begin = await User.Use<ILoginInteractionCoordinator>().BeginAsync(beginRequest, ct);
            }
            catch (InvalidOperationException ex) when (string.Equals(ex.Message, LoginRequiredGuardMessage, StringComparison.Ordinal))
            {
                return RedirectError(
                    redirectUri, request.State,
                    new OAuthError(OidcAuthorizeErrorCodes.LoginRequired, "login is required"),
                    issuerString);
            }

            return new OAuthEndpointResult(
                302,
                null,
                Headers: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["Location"] = begin.LoginUiRedirectUrl,
                    ["Set-Cookie"] = begin.BindingCookieHeader,
                });
        });
    }

    /// <inheritdoc />
    public async Task<AuthorizationCodeIssuance> IssueAsync(AuthorizationCodeIssueInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        try
        {
            // §2.8 步骤 1：重建 serverOptions/registry + 当前状态复验（客户端可能已停用/改 redirect_uri/取消 Trusted/改 scope）
            var serverOptions = await CreateServerOptionsAsync(ct);
            var registry = User.Use<IAuthCenterOAuthClientRegistry>();
            var authRequest = new AuthorizationRequest(
                input.ClientId,
                input.RedirectUri,
                "code",
                input.Scope,
                input.State,
                input.Nonce,
                input.CodeChallenge,
                input.CodeChallengeMethod);
            var validation = await AuthorizationRequestValidator.ValidateAsync(authRequest, registry, serverOptions, ct);
            if (!validation.IsValid || validation.Client is null)
                return new AuthorizationCodeIssuance(false, null, AuthorizationCodeIssuerFailureCodes.InvalidRequest);

            var client = validation.Client;
            if (!client.Trusted)
                return new AuthorizationCodeIssuance(false, null, AuthorizationCodeIssuerFailureCodes.UnauthorizedClient);

            // §2.8 步骤 2：会话复核（防御性——WP-C complete 已做）
            if (string.IsNullOrWhiteSpace(input.SessionId))
                return new AuthorizationCodeIssuance(false, null, AuthorizationCodeIssuerFailureCodes.InvalidRequest);

            var session = await User.Use<IAuthCenterOAuthSessionStore>().FindAsync(input.SessionId, ct);
            if (session is null || !string.Equals(session.Subject, input.Subject, StringComparison.Ordinal))
                return new AuthorizationCodeIssuance(false, null, AuthorizationCodeIssuerFailureCodes.InvalidRequest);

            // §2.8 步骤 3：签发（码记录 SessionId/Amr/Acr/AuthTime 自 input；via=login_interaction）
            var location = await IssueCodeAsync(
                serverOptions,
                client.ClientId,
                input.Subject,
                input.RedirectUri,
                input.Scope,
                input.Nonce,
                input.CodeChallenge,
                input.CodeChallengeMethod,
                input.SessionId,
                input.AuthTime,
                input.Amr ?? Array.Empty<string>(),
                input.Acr,
                input.State,
                "login_interaction",
                remoteIp: null,
                ct: ct);
            return new AuthorizationCodeIssuance(true, location);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var errorCode = ex switch
            {
                OAuthProtocolException protocol => protocol.ErrorCode,
                SigningKeyRingException ring => ring.ErrorCode,
                _ => null,
            };
            _logger?.LogError(ex,
                "授权码签发（登录交互完成）失败——返回 server_error（ErrorCode={ErrorCode}）",
                errorCode ?? "-");
            return new AuthorizationCodeIssuance(false, null, AuthorizationCodeIssuerFailureCodes.ServerError);
        }
    }

    // ─── 内部编排 ───

    private async Task<string> IssueCodeAsync(
        OAuthServerOptions serverOptions,
        string clientId,
        string subject,
        string redirectUri,
        string? scope,
        string? nonce,
        string? codeChallenge,
        string? codeChallengeMethod,
        string sessionId,
        DateTimeOffset authTime,
        IReadOnlyCollection<string> amr,
        string? acr,
        string? state,
        string via,
        string? remoteIp,
        CancellationToken ct)
    {
        var handler = new AuthorizationCodeHandler(
            User.Use<IAuthCenterOAuthAuthorizationCodeStore>(), serverOptions, _timeProvider);
        var issued = await handler.IssueAsync(new AuthorizationCodeIssueRequest(
            ClientId: clientId,
            Subject: subject,
            RedirectUri: redirectUri,
            Scope: scope,
            Nonce: nonce,
            CodeChallenge: codeChallenge,
            CodeChallengeMethod: codeChallengeMethod,
            SessionId: sessionId,
            AuthTime: authTime,
            Amr: amr ?? Array.Empty<string>(),
            Acr: acr), ct);

        var location = OAuthProtocolJson.BuildRedirectLocation(
            redirectUri,
            ("code", issued.Code),
            ("state", state),
            ("iss", IssuerString()));

        await WriteSecurityLogAsync(
            SecurityLogEventTypes.AuthorizationCodeIssued,
            via == "sso" ? "authorize" : "login_interaction",
            subject,
            SecurityLogEventTypes.ResultSuccess,
            $"client_id={clientId};sid={sessionId};scope={scope ?? ""};via={via}",
            remoteIp, ct);
        return location;
    }

    private static bool TryValidateSemantics(
        OAuthAuthorizeHttpRequest request,
        out AuthorizeSemantics semantics,
        out string? errorDescription)
    {
        semantics = default;
        errorDescription = null;

        // P1-1：绑定字段长度上限与 AuthRequestEntity 列宽单源对齐（框架 validator 不校验这些字段；超长须在落库前
        // fail-closed → 302 invalid_request，避免 PG 22001 截断异常 → 500 与日志噪音）
        if (request.State is { Length: > 512 })
        {
            errorDescription = "state is too long (max 512)";
            return false;
        }
        if (request.Nonce is { Length: > 256 })
        {
            errorDescription = "nonce is too long (max 256)";
            return false;
        }
        if (request.Prompt is { Length: > 64 })
        {
            errorDescription = "prompt is too long (max 64)";
            return false;
        }
        if (request.AcrValues is { Length: > 256 })
        {
            errorDescription = "acr_values is too long (max 256)";
            return false;
        }
        if (request.LoginHint is { Length: > 256 })
        {
            errorDescription = "login_hint is too long (max 256)";
            return false;
        }
        if (request.Scope is { Length: > 1024 })
        {
            errorDescription = "scope is too long (max 1024)";
            return false;
        }
        if (request.RedirectUri is { Length: > 512 })
        {
            errorDescription = "redirect_uri is too long (max 512)";
            return false;
        }

        int? maxAge = null;
        if (request.MaxAge is not null)
        {
            if (!int.TryParse(request.MaxAge, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedMaxAge)
                || parsedMaxAge < 0)
            {
                errorDescription = "max_age must be a non-negative integer";
                return false;
            }
            maxAge = parsedMaxAge;
        }

        if (!string.IsNullOrWhiteSpace(request.ResponseMode)
            && !string.Equals(request.ResponseMode, "query", StringComparison.Ordinal))
        {
            errorDescription = "response_mode must be query";
            return false;
        }

        var promptTokens = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(request.Prompt))
        {
            foreach (var token in request.Prompt.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (token is not (NonePrompt or LoginPrompt or ConsentPrompt))
                {
                    errorDescription = "prompt contains an unsupported value";
                    return false;
                }
                promptTokens.Add(token);
            }

            if (promptTokens.Contains(NonePrompt) && promptTokens.Count > 1)
            {
                errorDescription = "prompt=none must not be combined with other prompt values";
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(request.AcrValues))
        {
            foreach (var token in request.AcrValues.Split(
                         (char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (token.Length > MaxAcrValueLength)
                {
                    errorDescription = "acr_values contains a value longer than 128 characters";
                    return false;
                }
            }
        }

        semantics = new AuthorizeSemantics(promptTokens, maxAge, request.AcrValues);
        return true;
    }

    private async Task<OAuthServerOptions> CreateServerOptionsAsync(CancellationToken ct)
    {
        var keys = await _keyRing.GetKeysAsync(ct);
        var algorithms = keys.Select(k => k.Algorithm).Distinct(StringComparer.Ordinal).ToArray();
        return AuthCenterOAuthProtocolService.BuildServerOptions(_options.Value, algorithms);
    }

    private async Task TouchSessionQuietlyAsync(string sessionId, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            await User.Use<IAuthCenterOAuthSessionStore>().TouchAsync(sessionId, now, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex,
                "SSO 会话 TouchAsync 失败——best-effort 忽略（不阻断授权码签发，SessionId={SessionId}）", sessionId);
        }
    }

    private OAuthProtocolOptions ResolveOAuthOptions() => _options.Value.OAuth ?? new OAuthProtocolOptions();

    private string IssuerString() => new Uri(_options.Value.Issuer, UriKind.Absolute).AbsoluteUri;

    private static OAuthEndpointResult RedirectLocation(string location)
        => new(302, null, Headers: new Dictionary<string, string>(StringComparer.Ordinal) { ["Location"] = location });

    private static OAuthEndpointResult RedirectError(
        string redirectUri, string? state, OAuthError error, string issuerString)
    {
        var location = OAuthProtocolJson.BuildRedirectLocation(
            redirectUri,
            ("error", error.Error),
            ("error_description", error.ErrorDescription),
            ("state", state),
            ("iss", issuerString));
        return RedirectLocation(location);
    }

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
        return OAuthAuthorizeErrorPage.RateLimited(retryAfter);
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

    private readonly record struct AuthorizeSemantics(
        IReadOnlySet<string> Prompt,
        int? MaxAge,
        string? AcrValues);
}
