using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthClient;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 登录交互服务（v0.26.0 WP-C §4/§5——实现冻结端口 <see cref="ILoginInteractionCoordinator"/>（2b <c>/authorize</c> 调
/// <see cref="BeginAsync"/>）与 internal 步骤 API 门面 <see cref="ILoginInteractionStepService"/>（Web 薄层
/// <see cref="AuthCenterLoginInteractionHttpBinding"/> 调 4 个步骤操作））。
/// <para>职责：一次性 <c>auth_request</c> 句柄（仅存 SHA-256 hex）、绑定 cookie <c>__Secure-ac-lr</c>（<see cref="ICredentialProtector"/>
/// 认证加密 + 轮换/清除）、请求指纹复核、频控（<see cref="IRateLimitCheck"/>）、因子委托（<see cref="IAuthenticationMethod"/>）、
/// 第二因素证明（<see cref="ISecondFactorProofVerifier"/>，未注册 fail-closed）、首因素成功建新 <c>sid</c> 写
/// <see cref="ISessionStore"/> 与 SSO cookie <c>__Secure-ac-sess</c>（<see cref="OAuthSessionCookie"/>）、<c>complete</c>
/// 一次性 CAS + <see cref="IAuthorizationCodeIssuer"/>（2b 端口，未注册 fail-closed 503）与 ProblemDetails 映射、审计。</para>
/// <para>DI004 / 数据访问红线：领域服务/DataService 一律经 <c>User.Use&lt;T&gt;()</c> 懒加载；构造只注入非域基础设施
/// （<c>IDomainUser</c> / <c>IOptions&lt;AuthCenterOptions&gt;</c> / <see cref="ICredentialProtector"/> / <see cref="IRateLimitCheck"/> /
/// <c>IEnumerable&lt;IAuthenticationMethod&gt;</c> / 可选 <see cref="TimeProvider"/> / 可选日志）。</para>
/// <para>时间源（Oracle 条件 8/P2）：句柄 TTL、挑战/proof TTL、<c>max_age</c>、<c>auth_time</c>、会话 <c>LastSeenUtc</c>/<c>ExpiresAt</c>、
/// CAS <c>now</c> 一律取注入 <see cref="TimeProvider"/> 的 <c>GetUtcNow()</c>（本文件不调用系统时钟静态属性）。</para>
/// <para><c>[DiContractIgnore]</c>：运行时手写注册（<c>LoginInteraction</c> 能力组 <c>AddConstructibleService</c>）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class LoginInteractionService : DomainServiceBase, ILoginInteractionCoordinator, ILoginInteractionStepService
{
    /// <summary>绑定 cookie 名（<c>__Secure-ac-lr</c>——Web 薄层读取 cookie 与其同源）。</summary>
    internal const string BindingCookieName = "__Secure-ac-lr";

    /// <summary>绑定 cookie 路径（限定步骤 API 路径）。</summary>
    internal const string BindingCookiePath = "/auth/login-interaction";

    /// <summary>第二因素 proof 去重记录 <c>AuthLoginChallenge.Method</c> 取值。</summary>
    internal const string SecondFactorProofRecordMethod = "second_factor_proof";

    /// <summary>多因素 AMR 标记（<see cref="OidcAcrMatcher.MfaAmr"/> 同值）。</summary>
    internal const string MfaAmr = OidcAcrMatcher.MfaAmr;

    private const int HandleByteLength = 32;
    private const int MaxSecondFactorProofLength = 4096;
    private const int MaxHandleLength = 256;
    private const string JsonContentType = "application/json; charset=utf-8";

    private readonly IOptions<AuthCenterOptions> _options;
    private readonly ICredentialProtector _protector;
    private readonly IRateLimitCheck _rateLimit;
    private readonly IReadOnlyList<IAuthenticationMethod> _methods;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<LoginInteractionService>? _logger;

    private AuthRequestEntityDataService? _requests;
    private AuthRequestEntityDataService Requests => _requests ??= User.Use<AuthRequestEntityDataService>();

    private AuthLoginChallengeEntityDataService? _challenges;
    private AuthLoginChallengeEntityDataService Challenges => _challenges ??= User.Use<AuthLoginChallengeEntityDataService>();

    private IAuthCenterOAuthSessionStore? _sessions;
    private IAuthCenterOAuthSessionStore Sessions => _sessions ??= User.Use<IAuthCenterOAuthSessionStore>();

    public LoginInteractionService(
        IDomainUser user,
        IOptions<AuthCenterOptions> options,
        ICredentialProtector protector,
        IRateLimitCheck rateLimit,
        IEnumerable<IAuthenticationMethod> authenticationMethods,
        TimeProvider? timeProvider = null,
        ILogger<LoginInteractionService>? logger = null) : base(user)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _rateLimit = rateLimit ?? throw new ArgumentNullException(nameof(rateLimit));
        _methods = (authenticationMethods ?? throw new ArgumentNullException(nameof(authenticationMethods))).ToArray();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    private LoginInteractionOptions LoginOptions => _options.Value.LoginInteraction ?? new LoginInteractionOptions();

    private int SecondFactorProofTtlSeconds => Math.Clamp(LoginOptions.SecondFactorProofTtlSeconds, 1, 120);

    // ────────────────────────────── ILoginInteractionCoordinator（2b /authorize 端口） ──────────────────────────────

    /// <inheritdoc />
    public async Task<LoginInteractionBeginResult> BeginAsync(LoginInteractionBeginRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // prompt=none 守卫（2b 在调 BeginAsync 前判定；误用时 fail-closed 供 2b 映射 login_required，§4.2）
        if (PromptContainsNone(request.Prompt))
            throw new InvalidOperationException(LoginInteractionFailureCodes.LoginRequired);

        var loginUiUrl = LoginOptions.LoginUiUrl;
        if (string.IsNullOrWhiteSpace(loginUiUrl))
            throw new InvalidOperationException("LOGIN_UI_URL_NOT_CONFIGURED");

        var now = _timeProvider.GetUtcNow();
        var nowUtc = now.UtcDateTime;
        var ttlSeconds = Math.Max(LoginOptions.AuthRequestTtlSeconds, 1);
        var handle = NewSecret();
        var bindingSecret = NewSecret();

        var entity = new AuthRequestEntity
        {
            RequestHash = Sha256Hex(handle),
            ClientId = request.ClientId ?? "",
            RedirectUri = request.RedirectUri ?? "",
            State = request.State,
            Nonce = request.Nonce,
            CodeChallenge = request.CodeChallenge,
            CodeChallengeMethod = request.CodeChallengeMethod,
            Scope = request.Scope,
            Prompt = request.Prompt,
            MaxAge = request.MaxAge,
            AcrValues = request.AcrValues,
            LoginHint = request.LoginHint,
            BindingSecretHash = Sha256Hex(bindingSecret),
            ExpiresAt = nowUtc.AddSeconds(ttlSeconds),
            CreateTime = nowUtc,
            UpdateTime = nowUtc,
        };
        entity.RequestFingerprint = ComputeFingerprint(entity);

        await Requests.EntityCreateAsync(entity, ct).ConfigureAwait(false);

        var redirectUrl = BuildLoginUiRedirectUrl(loginUiUrl, handle, request.LoginHint);
        var cookieHeader = BuildBindingCookieHeader(ProtectBindingSecret(bindingSecret), ttlSeconds);
        return new LoginInteractionBeginResult(handle, redirectUrl, cookieHeader, ttlSeconds);
    }

    /// <inheritdoc />
    public async Task<LoginInteractionCompletion> TryCompleteAsync(
        LoginInteractionCompleteRequest request, CancellationToken ct = default)
    {
        if (request is null)
            return CompletionFailure(LoginInteractionFailureCodes.InvalidRequest);

        var (entity, failureCode) = await LoadValidRequestAsync(request.AuthRequest, request.BindingCookie, ct).ConfigureAwait(false);
        if (entity is null)
            return CompletionFailure(failureCode ?? LoginInteractionFailureCodes.InvalidRequest);

        var now = _timeProvider.GetUtcNow();
        var nowUtc = now.UtcDateTime;

        // ② 一次性 CAS 消费（cookie/指纹校验已在 CAS 之前完成；受影响行 1 = 胜出，0 = 已消费/已过期）
        var consumed = await Requests.EntityUpdateWhereAsync(
            r => r.Id == entity.Id && r.ConsumedAt == null && r.ExpiresAt > nowUtc,
            r => new AuthRequestEntity { ConsumedAt = nowUtc, UpdateTime = nowUtc },
            ct).ConfigureAwait(false);
        if (consumed != 1)
            return CompletionFailure(LoginInteractionFailureCodes.InvalidRequest);

        // ③ 会话存在且 Subject 一致
        if (string.IsNullOrEmpty(entity.SessionId) || string.IsNullOrEmpty(entity.Subject))
            return CompletionFailure(LoginInteractionFailureCodes.InvalidRequest);

        var session = await Sessions.FindAsync(entity.SessionId, ct).ConfigureAwait(false);
        if (session is null || !string.Equals(session.Subject, entity.Subject, StringComparison.Ordinal))
            return CompletionFailure(LoginInteractionFailureCodes.InvalidRequest);

        // ④ max_age 复核（max_age=0 等价强制重新认证：AuthTime 恒为本次 verify 时刻 → 满足）
        if (entity.MaxAge is int maxAge && maxAge > 0 && now - session.AuthTime > TimeSpan.FromSeconds(maxAge))
            return CompletionFailure(LoginInteractionFailureCodes.InvalidRequest);

        // ④ acr_values 复核（单一实现 OidcAcrMatcher，不双源）
        if (!OidcAcrMatcher.IsSatisfied(session.Acr, session.Amr, entity.AcrValues))
            return CompletionFailure(LoginInteractionFailureCodes.UnmetAuthenticationRequirements);

        var amr = session.Amr is { Count: > 0 } ? session.Amr : ParseAmr(entity.Amr);
        var context = new LoginInteractionAuthorizedContext(
            entity.ClientId, entity.RedirectUri, entity.Scope, entity.State, entity.Nonce,
            entity.CodeChallenge, entity.CodeChallengeMethod,
            entity.Subject, entity.SessionId, session.AuthTime, session.Acr, amr);
        return new LoginInteractionCompletion(true, null, context);
    }

    private static LoginInteractionCompletion CompletionFailure(string failureCode)
        => new(false, failureCode, null);

    // ────────────────────────────── ILoginInteractionStepService（步骤 API 内部面） ──────────────────────────────

    /// <inheritdoc />
    public Task<LoginInteractionEndpointResult> GetMetadataAsync(
        string? authRequest, string? bindingCookie, string? remoteIp, string? userAgent, CancellationToken ct = default)
        => ExecuteAsync("metadata", async () =>
        {
            var limited = CheckRateLimit(
                "oauth:li:meta:" + Partition(remoteIp), LoginOptions.RateLimits.MetaPerMinutePerIp, TimeSpan.FromMinutes(1));
            if (limited is not null)
                return limited;

            var (entity, _) = await LoadValidRequestAsync(authRequest, bindingCookie, ct).ConfigureAwait(false);
            if (entity is null)
                return InvalidRequest();

            var methods = new List<IAuthenticationMethod>();
            foreach (var candidate in _methods)
            {
                if (!IsMethodEnabled(candidate.Method))
                    continue;
                if (!await candidate.IsAvailableAsync(ct).ConfigureAwait(false))
                    continue;
                methods.Add(candidate);
            }

            var amr = ParseAmr(entity.Amr);
            var stepUpRequired = IsStepUpRequired(entity.Acr, amr, entity.AcrValues);
            var expiresIn = RemainingSeconds(entity.ExpiresAt, _timeProvider.GetUtcNow());
            return new LoginInteractionEndpointResult(
                200, Body: SerializeMetadata(methods, entity, stepUpRequired, expiresIn), ContentType: JsonContentType);
        });

    /// <inheritdoc />
    public Task<LoginInteractionEndpointResult> ChallengeAsync(
        string? authRequest, string? bindingCookie, LoginInteractionChallengeInput input,
        string? remoteIp, string? userAgent, CancellationToken ct = default)
        => ExecuteAsync("challenge", async () =>
        {
            var limits = LoginOptions.RateLimits;
            var limited = CheckRateLimit(
                "oauth:li:challenge-ip:" + Partition(remoteIp), limits.ChallengePerMinutePerIp, TimeSpan.FromMinutes(1));
            if (limited is not null)
                return limited;

            var (entity, _) = await LoadValidRequestAsync(authRequest, bindingCookie, ct).ConfigureAwait(false);
            if (entity is null)
                return InvalidRequest();

            if (input is null)
                return InvalidRequest();

            // fail-closed 双门：方法名必须在 EnabledAuthTypes 且 IsAvailableAsync()==true；不满足与未知方法不可区分
            var factor = await ResolveMethodAsync(input.Method, ct).ConfigureAwait(false);
            if (factor is null)
                return InvalidRequest();

            var identifierPartition = PartitionIdentifier(input.Identifier, entity.Subject);
            limited = CheckRateLimit(
                $"oauth:li:challenge:{factor.Method}:{identifierPartition}",
                limits.ChallengePerMinutePerIdentifier, TimeSpan.FromMinutes(1));
            if (limited is not null)
                return limited;

            var outcome = await factor.ChallengeAsync(
                new AuthMethodChallengeContext(entity.RequestHash, input.Identifier, input.CaptchaToken, input.Parameters, remoteIp),
                ct).ConfigureAwait(false);

            if (outcome is null)
                return Failure(500, LoginInteractionErrorCodes.ServerError);

            if (!string.IsNullOrEmpty(outcome.FailureCode))
            {
                await WriteSecurityLogAsync(
                    SecurityLogEventTypes.Challenge, SecurityLogEventTypes.CategoryAuthentication,
                    entity.Subject ?? "", SecurityLogEventTypes.ResultFailed,
                    $"method={factor.Method};reason={outcome.FailureCode}", remoteIp, userAgent, ct).ConfigureAwait(false);
                return MapChallengeFailure(outcome);
            }

            return new LoginInteractionEndpointResult(200, Body: SerializeChallenge(outcome), ContentType: JsonContentType);
        });

    /// <inheritdoc />
    public Task<LoginInteractionEndpointResult> VerifyAsync(
        string? authRequest, string? bindingCookie, LoginInteractionVerifyInput input,
        string? remoteIp, string? userAgent, CancellationToken ct = default)
        => ExecuteAsync("verify", async () =>
        {
            var limits = LoginOptions.RateLimits;
            var limited = CheckRateLimit(
                "oauth:li:verify-ip:" + Partition(remoteIp), limits.VerifyPerHourPerIp, TimeSpan.FromHours(1));
            if (limited is not null)
                return limited;

            var (entity, _) = await LoadValidRequestAsync(authRequest, bindingCookie, ct).ConfigureAwait(false);
            if (entity is null)
                return InvalidRequest();

            if (input is null)
                return InvalidRequest();

            if (!string.IsNullOrEmpty(input.SecondFactorProof))
                return await VerifySecondFactorAsync(entity, authRequest, input, input.SecondFactorProof!, remoteIp, userAgent, ct).ConfigureAwait(false);

            // 第二因素次序：已认证后再次无 proof 的 verify → 400 INVALID_REQUEST（不做 AuthCenter 内自有因子串联）
            if (entity.Subject is not null)
                return InvalidRequest();

            var factor = await ResolveMethodAsync(input.Method, ct).ConfigureAwait(false);
            if (factor is null)
                return InvalidRequest();

            var identifierPartition = PartitionIdentifier(input.Identifier, null);
            limited = CheckRateLimit(
                $"oauth:li:verify:{factor.Method}:{identifierPartition}",
                limits.VerifyPerTenMinutesPerIdentifier, TimeSpan.FromMinutes(10));
            if (limited is not null)
                return limited;

            var outcome = await factor.VerifyAsync(
                new AuthMethodVerifyContext(
                    entity.RequestHash, input.ChallengeId, input.Identifier, input.Credential, input.Parameters, remoteIp),
                ct).ConfigureAwait(false);

            var now = _timeProvider.GetUtcNow();
            var nowUtc = now.UtcDateTime;

            if (outcome is null || !outcome.Success || string.IsNullOrWhiteSpace(outcome.UserId))
            {
                var failReason = string.IsNullOrWhiteSpace(outcome?.FailReason)
                    ? LoginInteractionInternalFailureCodes.InvalidCredentials
                    : outcome!.FailReason!;
                await RecordAttemptAsync(
                    input.Identifier, factor.Method, false, failReason, remoteIp, userAgent, nowUtc, ct).ConfigureAwait(false);
                await WriteSecurityLogAsync(
                    SecurityLogEventTypes.Login, SecurityLogEventTypes.CategoryAuthentication,
                    entity.Subject ?? "", SecurityLogEventTypes.ResultFailed,
                    $"method={factor.Method};reason={failReason}", remoteIp, userAgent, ct).ConfigureAwait(false);
                return Unauthorized();
            }

            var subject = outcome.UserId!;
            var acr = string.IsNullOrWhiteSpace(outcome.Acr) ? factor.Acr : outcome.Acr;
            var amr = outcome.Amr is { Count: > 0 } ? outcome.Amr.ToArray() : factor.Amr.ToArray();

            // 恒新建 sid（会话固定防护；prompt=login 亦新建、不复用既有会话）
            var sid = NewSecret();
            await Sessions.SaveAsync(new OidcSession(sid, subject, now, amr, acr, now), ct).ConfigureAwait(false);

            var newBindingSecret = NewSecret();
            var updated = await Requests.EntityUpdateWhereAsync(
                r => r.Id == entity.Id && r.ConsumedAt == null && r.ExpiresAt > nowUtc,
                r => new AuthRequestEntity
                {
                    SessionId = sid,
                    Subject = subject,
                    AuthTime = nowUtc,
                    Acr = acr,
                    Amr = OAuthStoreMapping.SerializeAmr(amr),
                    VerifiedAt = nowUtc,
                    BindingSecretHash = Sha256Hex(newBindingSecret),
                    UpdateTime = nowUtc,
                }, ct).ConfigureAwait(false);
            if (updated != 1)
                return InvalidRequest();

            await RecordAttemptAsync(
                input.Identifier ?? subject, factor.Method, true, null, remoteIp, userAgent, nowUtc, ct).ConfigureAwait(false);
            await WriteSecurityLogAsync(
                SecurityLogEventTypes.Login, SecurityLogEventTypes.CategoryAuthentication,
                subject, SecurityLogEventTypes.ResultSuccess,
                $"method={factor.Method}", remoteIp, userAgent, ct).ConfigureAwait(false);

            var stepUpRequired = IsStepUpRequired(acr, amr, entity.AcrValues);
            var expiresIn = RemainingSeconds(entity.ExpiresAt, now);
            var cookies = new List<string>
            {
                BuildBindingCookieHeader(ProtectBindingSecret(newBindingSecret), expiresIn),
                OAuthSessionCookie.BuildSetCookieHeader(_protector, sid),
            };
            return new LoginInteractionEndpointResult(
                200,
                Body: SerializeVerifySuccess(outcome.MustChangePassword, stepUpRequired, acr, amr, expiresIn),
                ContentType: JsonContentType,
                SetCookieHeaders: cookies);
        });

    /// <inheritdoc />
    public Task<LoginInteractionEndpointResult> CompleteAsync(
        string? authRequest, string? bindingCookie, string? remoteIp, string? userAgent, CancellationToken ct = default)
        => ExecuteAsync("complete", async () =>
        {
            var limited = CheckRateLimit(
                "oauth:li:complete:" + Partition(remoteIp), LoginOptions.RateLimits.CompletePerMinutePerIp, TimeSpan.FromMinutes(1));
            if (limited is not null)
                return limited;

            var completion = await TryCompleteAsync(
                new LoginInteractionCompleteRequest(authRequest ?? "", bindingCookie, remoteIp), ct).ConfigureAwait(false);
            if (!completion.Succeeded || completion.Context is null)
            {
                return completion.FailureCode switch
                {
                    LoginInteractionFailureCodes.UnmetAuthenticationRequirements =>
                        Failure(400, LoginInteractionErrorCodes.UnmetAuthenticationRequirements),
                    LoginInteractionFailureCodes.AuthorizationServiceUnavailable =>
                        Failure(503, LoginInteractionErrorCodes.AuthorizationServiceUnavailable),
                    _ => InvalidRequest(),
                };
            }

            var context = completion.Context;

            // 2b 冻结端口 B：IAuthorizationCodeIssuer 不可解析（2b 未注册）→ 运行时 fail-closed 503（不做启动期探测）
            IAuthorizationCodeIssuer issuer;
            try
            {
                issuer = User.Use<IAuthorizationCodeIssuer>();
            }
            catch (Exception ex) when (ex is DomainGuardException or InvalidOperationException)
            {
                _logger?.LogWarning(ex,
                    "登录交互 complete：IAuthorizationCodeIssuer 不可解析（2b 签发面未注册）——fail-closed 503 AUTHORIZATION_SERVICE_UNAVAILABLE");
                return Failure(503, LoginInteractionErrorCodes.AuthorizationServiceUnavailable);
            }

            var issuance = await issuer.IssueAsync(new AuthorizationCodeIssueInput(
                context.ClientId, context.Subject, context.RedirectUri, context.Scope, context.Nonce,
                context.CodeChallenge, context.CodeChallengeMethod, context.SessionId,
                context.AuthTime, context.Amr, context.Acr, context.State), ct).ConfigureAwait(false);

            if (issuance is null || !issuance.Succeeded || string.IsNullOrEmpty(issuance.RedirectLocation))
            {
                var failureCode = issuance?.FailureCode;
                if (string.Equals(failureCode, AuthorizationCodeIssuerFailureCodes.UnauthorizedClient, StringComparison.Ordinal))
                    return Failure(400, LoginInteractionErrorCodes.UnauthorizedClient);
                if (string.Equals(failureCode, AuthorizationCodeIssuerFailureCodes.InvalidRequest, StringComparison.Ordinal))
                    return InvalidRequest();
                return Failure(500, LoginInteractionErrorCodes.ServerError);
            }

            await WriteSecurityLogAsync(
                SecurityLogEventTypes.LoginInteractionCompleted, SecurityLogEventTypes.CategoryAuthorization,
                context.Subject, SecurityLogEventTypes.ResultSuccess,
                $"client_id={context.ClientId};sid={context.SessionId};acr={context.Acr ?? ""};amr={string.Join(",", context.Amr)}",
                remoteIp, userAgent, ct).ConfigureAwait(false);

            // 302 Location（2b 拼装，原样写出）+ 清绑定 cookie（不清 __Secure-ac-sess——SSO 会话保留）
            return new LoginInteractionEndpointResult(
                302, Location: issuance.RedirectLocation, SetCookieHeaders: new[] { BuildClearBindingCookieHeader() });
        });

    // ────────────────────────────── 第二因素 proof 分支 ──────────────────────────────

    private async Task<LoginInteractionEndpointResult> VerifySecondFactorAsync(
        AuthRequestEntity entity, string? authRequest, LoginInteractionVerifyInput input, string proof,
        string? remoteIp, string? userAgent, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        var nowUtc = now.UtcDateTime;
        var attemptAuthType = Truncate(
            string.IsNullOrWhiteSpace(input.Method) ? SecondFactorProofRecordMethod : input.Method!, 20);

        // 第二因素只能在首因素成功之后提交（无首因素 → 401 统一失败）
        if (string.IsNullOrEmpty(entity.Subject) || string.IsNullOrEmpty(entity.SessionId))
        {
            await RecordAttemptAsync(
                input.Identifier, attemptAuthType, false,
                LoginInteractionInternalFailureCodes.SecondFactorMissingFirstFactor, remoteIp, userAgent, nowUtc, ct).ConfigureAwait(false);
            return Unauthorized();
        }

        var identifierPartition = PartitionIdentifier(input.Identifier, entity.Subject);
        var limited = CheckRateLimit(
            "oauth:li:proof:" + identifierPartition,
            LoginOptions.RateLimits.ProofPerMinutePerIdentifier, TimeSpan.FromMinutes(1));
        if (limited is not null)
            return limited;

        if (proof.Length > MaxSecondFactorProofLength)
            return await SecondFactorFailedAsync(entity, input, attemptAuthType,
                LoginInteractionInternalFailureCodes.SecondFactorProofInvalid, remoteIp, userAgent, now, ct).ConfigureAwait(false);

        // AuthCenter 侧重放防护：首次提交即插唯一锚（ChallengeHash = SHA-256 hex(proof)）；唯一冲突 = 重放（恰一次成功）
        var anchor = new AuthLoginChallengeEntity
        {
            ChallengeHash = Sha256Hex(proof),
            RequestHash = entity.RequestHash,
            Method = SecondFactorProofRecordMethod,
            Identifier = entity.Subject,
            CodeHash = null,
            ExpiresAt = nowUtc.AddSeconds(SecondFactorProofTtlSeconds),
            CreateTime = nowUtc,
            UpdateTime = nowUtc,
        };
        try
        {
            await Challenges.EntityCreateAsync(anchor, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (OAuthStoreMapping.IsUniqueConstraintViolation(ex))
        {
            return await SecondFactorFailedAsync(entity, input, attemptAuthType,
                LoginInteractionInternalFailureCodes.SecondFactorProofReplayed, remoteIp, userAgent, now, ct).ConfigureAwait(false);
        }

        ISecondFactorProofVerifier verifier;
        try
        {
            verifier = User.Use<ISecondFactorProofVerifier>();
        }
        catch (Exception ex) when (ex is DomainGuardException or InvalidOperationException)
        {
            return await SecondFactorFailedAsync(entity, input, attemptAuthType,
                LoginInteractionInternalFailureCodes.SecondFactorVerifierUnavailable, remoteIp, userAgent, now, ct).ConfigureAwait(false);
        }

        SecondFactorProofVerification? verification;
        try
        {
            verification = await verifier.VerifyAsync(
                new SecondFactorProofContext(
                    authRequest ?? "", entity.Subject!, AuthCenterAcrValues.Mfa, new[] { MfaAmr }, input.Identifier),
                proof, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "第二因素证明校验器异常——按未通过处理（不泄露内部原因）");
            verification = null;
        }

        // 双锚之一：验证方结果须 Verified 且 Acr/Amr 覆盖本次需求（RequiredAcr=urn:tk:acr:mfa、RequiredAmr=["mfa"]）
        var covered = verification is not null
            && verification.Verified
            && string.Equals(verification.Acr, AuthCenterAcrValues.Mfa, StringComparison.Ordinal)
            && verification.Amr is not null
            && ContainsOrdinal(verification.Amr, MfaAmr);
        if (!covered)
        {
            var reason = string.IsNullOrWhiteSpace(verification?.FailReason)
                ? LoginInteractionInternalFailureCodes.SecondFactorProofInvalid
                : verification!.FailReason!;
            return await SecondFactorFailedAsync(entity, input, attemptAuthType, reason, remoteIp, userAgent, now, ct).ConfigureAwait(false);
        }

        // 成功：auth_time 刷新为 now、acr=urn:tk:acr:mfa、amr += mfa；同 sid 重写会话（不换 sid）
        var subject = entity.Subject!;
        var sessionId = entity.SessionId!;
        var amr = new List<string>(ParseAmr(entity.Amr));
        if (!ContainsOrdinal(amr, MfaAmr))
            amr.Add(MfaAmr);
        var acr = AuthCenterAcrValues.Mfa;

        await Sessions.SaveAsync(
            new OidcSession(sessionId, subject, now, amr, acr, now), ct).ConfigureAwait(false);

        var newBindingSecret = NewSecret();
        var updated = await Requests.EntityUpdateWhereAsync(
            r => r.Id == entity.Id && r.ConsumedAt == null && r.ExpiresAt > nowUtc,
            r => new AuthRequestEntity
            {
                AuthTime = nowUtc,
                Acr = acr,
                Amr = OAuthStoreMapping.SerializeAmr(amr),
                BindingSecretHash = Sha256Hex(newBindingSecret),
                UpdateTime = nowUtc,
            }, ct).ConfigureAwait(false);
        if (updated != 1)
            return InvalidRequest();

        await RecordAttemptAsync(
            input.Identifier ?? subject, attemptAuthType, true, null, remoteIp, userAgent, nowUtc, ct).ConfigureAwait(false);
        await WriteSecurityLogAsync(
            SecurityLogEventTypes.SecondFactorVerified, SecurityLogEventTypes.CategoryAuthentication,
            subject, SecurityLogEventTypes.ResultSuccess,
            $"uid={subject};acr={acr};amr={string.Join(",", amr)};verified=true", remoteIp, userAgent, ct).ConfigureAwait(false);

        var stepUpRequired = IsStepUpRequired(acr, amr, entity.AcrValues);
        var expiresIn = RemainingSeconds(entity.ExpiresAt, now);
        var cookies = new List<string>
        {
            BuildBindingCookieHeader(ProtectBindingSecret(newBindingSecret), expiresIn),
            OAuthSessionCookie.BuildSetCookieHeader(_protector, sessionId),
        };
        return new LoginInteractionEndpointResult(
            200,
            Body: SerializeVerifySuccess(false, stepUpRequired, acr, amr, expiresIn),
            ContentType: JsonContentType,
            SetCookieHeaders: cookies);
    }

    private async Task<LoginInteractionEndpointResult> SecondFactorFailedAsync(
        AuthRequestEntity entity, LoginInteractionVerifyInput input, string attemptAuthType, string internalReason,
        string? remoteIp, string? userAgent, DateTimeOffset now, CancellationToken ct)
    {
        var nowUtc = now.UtcDateTime;
        await RecordAttemptAsync(
            input.Identifier ?? entity.Subject, attemptAuthType, false, internalReason, remoteIp, userAgent, nowUtc, ct).ConfigureAwait(false);
        await WriteSecurityLogAsync(
            SecurityLogEventTypes.Login, SecurityLogEventTypes.CategoryAuthentication,
            entity.Subject ?? "", SecurityLogEventTypes.ResultFailed,
            $"method=second_factor;reason={internalReason}", remoteIp, userAgent, ct).ConfigureAwait(false);
        return Unauthorized();
    }

    // ────────────────────────────── 句柄/绑定 cookie/指纹校验 ──────────────────────────────

    private async Task<(AuthRequestEntity? Entity, string? FailureCode)> LoadValidRequestAsync(
        string? authRequest, string? bindingCookie, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(authRequest) || authRequest.Length > MaxHandleLength)
            return (null, LoginInteractionFailureCodes.InvalidRequest);

        var hash = Sha256Hex(authRequest);
        var entity = await Requests.EntityGetAsync(r => r.RequestHash == hash, ct).ConfigureAwait(false);
        if (entity is null)
            return (null, LoginInteractionFailureCodes.InvalidRequest);

        var now = _timeProvider.GetUtcNow();
        if (entity.ConsumedAt is not null || OAuthStoreMapping.FromUtc(entity.ExpiresAt) <= now)
            return (null, LoginInteractionFailureCodes.InvalidRequest);

        // 绑定字段不可篡改：逐次重算请求指纹并与落库值常量时间比对
        if (!FixedTimeEquals(ComputeFingerprint(entity), entity.RequestFingerprint))
            return (null, LoginInteractionFailureCodes.InvalidRequest);

        if (!ValidateBindingCookie(bindingCookie, entity.BindingSecretHash))
            return (null, LoginInteractionFailureCodes.InvalidRequest);

        return (entity, null);
    }

    /// <summary>请求指纹：固定顺序绑定字段以 <c>\n</c> 连接的规范化串的 SHA-256 hex（发起时落库，逐次重算比对）。</summary>
    internal static string ComputeFingerprint(AuthRequestEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var builder = new StringBuilder();
        Append(entity.ClientId);
        Append(entity.RedirectUri);
        Append(entity.State);
        Append(entity.Nonce);
        Append(entity.CodeChallenge);
        Append(entity.CodeChallengeMethod);
        Append(entity.Scope);
        Append(entity.Prompt);
        Append(entity.MaxAge?.ToString(CultureInfo.InvariantCulture));
        Append(entity.AcrValues);
        Append(entity.LoginHint);
        return Sha256Hex(builder.ToString());

        void Append(string? value)
        {
            builder.Append(value ?? "");
            builder.Append('\n');
        }
    }

    /// <summary>绑定 cookie 校验：base64url 解码 → <c>Unprotect</c> → UTF8 → SHA-256 hex 与落库 <c>BindingSecretHash</c> 常量时间比对。
    /// 缺/错/解密失败/不匹配 → false（统一 400 INVALID_REQUEST，不区分原因）；<c>NullCredentialProtector</c> 的
    /// <see cref="InvalidOperationException"/> 属配置缺陷，原样上抛（端点收敛 500，fail-loud）。</summary>
    internal bool ValidateBindingCookie(string? cookieValue, string? expectedHash)
    {
        if (string.IsNullOrWhiteSpace(cookieValue) || string.IsNullOrEmpty(expectedHash))
            return false;

        string secret;
        try
        {
            var protectedBlob = Encoding.UTF8.GetString(Base64Url.Decode(cookieValue.Trim()));
            var plaintext = _protector.Unprotect(protectedBlob);
            secret = Encoding.UTF8.GetString(plaintext);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }

        return FixedTimeEquals(Sha256Hex(secret), expectedHash!);
    }

    /// <summary>绑定秘密 → cookie 值：<c>base64url(ICredentialProtector.Protect(UTF8(bindingSecret)))</c>（不含句柄明文）。</summary>
    internal string ProtectBindingSecret(string bindingSecret)
    {
        var protectedBlob = _protector.Protect(Encoding.UTF8.GetBytes(bindingSecret));
        return Base64Url.Encode(Encoding.UTF8.GetBytes(protectedBlob));
    }

    /// <summary><c>__Secure-ac-lr=&lt;value&gt;; Path=/auth/login-interaction; HttpOnly; Secure; SameSite=Lax; Max-Age=…</c>。</summary>
    internal static string BuildBindingCookieHeader(string cookieValue, int maxAgeSeconds)
        => $"{BindingCookieName}={cookieValue}; Path={BindingCookiePath}; HttpOnly; Secure; SameSite=Lax; Max-Age={Math.Max(maxAgeSeconds, 0)}";

    /// <summary><c>__Secure-ac-lr=; Max-Age=0; Path=/auth/login-interaction; HttpOnly; Secure; SameSite=Lax</c>（清除）。</summary>
    internal static string BuildClearBindingCookieHeader()
        => $"{BindingCookieName}=; Max-Age=0; Path={BindingCookiePath}; HttpOnly; Secure; SameSite=Lax";

    // ────────────────────────────── 因子/配置/限流辅助 ──────────────────────────────

    private async Task<IAuthenticationMethod?> ResolveMethodAsync(string? methodName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(methodName))
            return null;

        IAuthenticationMethod? match = null;
        foreach (var candidate in _methods)
        {
            if (string.Equals(candidate.Method, methodName, StringComparison.Ordinal))
            {
                match = candidate;
                break;
            }
        }

        if (match is null)
            return null;
        if (!IsMethodEnabled(match.Method))
            return null;
        if (!await match.IsAvailableAsync(ct).ConfigureAwait(false))
            return null;
        return match;
    }

    private bool IsMethodEnabled(string? method)
    {
        if (string.IsNullOrEmpty(method))
            return false;
        var enabled = _options.Value.EnabledAuthTypes;
        if (enabled is null || enabled.Length == 0)
            return false;
        foreach (var value in enabled)
        {
            if (string.Equals(value, method, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private LoginInteractionEndpointResult? CheckRateLimit(string key, int maxAttempts, TimeSpan window)
    {
        // 启动诊断已校验阈值 >= 1；此处防御性下限（IRateLimitCheck 对 maxAttempts <= 0 fail-closed 会全拒）
        if (maxAttempts < 1)
            maxAttempts = 1;
        if (_rateLimit.TryAcquire(key, maxAttempts, window, out _))
            return null;

        var retryAfter = RetryAfterSeconds.From(_rateLimit.GetRetryAfter(key, window));
        return new LoginInteractionEndpointResult(
            429, ErrorCode: LoginInteractionErrorCodes.RateLimited, RetryAfterSeconds: retryAfter);
    }

    private static string Partition(string? value)
        => string.IsNullOrWhiteSpace(value) ? "unknown" : value.Trim();

    /// <summary>标识分区：SHA-256 hex 前 32 位（避免把邮箱/手机号明文写进计数键）。</summary>
    private static string PartitionIdentifier(string? identifier, string? fallback)
    {
        var raw = !string.IsNullOrWhiteSpace(identifier) ? identifier!.Trim() : (fallback ?? "");
        if (raw.Length == 0)
            return "anonymous";
        return Sha256Hex(raw)[..32];
    }

    private static bool PromptContainsNone(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            return false;
        foreach (var token in prompt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(token, "none", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string BuildLoginUiRedirectUrl(string loginUiUrl, string handle, string? loginHint)
    {
        var baseUrl = loginUiUrl.Trim();
        var separator = baseUrl.Contains('?') ? '&' : '?';
        var url = baseUrl + separator + "auth_request=" + Uri.EscapeDataString(handle);
        if (!string.IsNullOrEmpty(loginHint))
            url += "&login_hint=" + Uri.EscapeDataString(loginHint);
        return url;
    }

    private static bool IsStepUpRequired(string? acr, IReadOnlyCollection<string>? amr, string? acrValues)
        => !string.IsNullOrWhiteSpace(acrValues) && !OidcAcrMatcher.IsSatisfied(acr, amr, acrValues);

    private static bool ContainsOrdinal(IEnumerable<string>? values, string expected)
    {
        if (values is null)
            return false;
        foreach (var value in values)
        {
            if (string.Equals(value, expected, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static IReadOnlyCollection<string> ParseAmr(string? json)
        => string.IsNullOrWhiteSpace(json) ? Array.Empty<string>() : OAuthStoreMapping.DeserializeAmr(json);

    private static int RemainingSeconds(DateTime expiresAtUtc, DateTimeOffset now)
    {
        var remaining = OAuthStoreMapping.FromUtc(expiresAtUtc) - now;
        if (remaining <= TimeSpan.Zero)
            return 0;
        var seconds = Math.Ceiling(remaining.TotalSeconds);
        return seconds >= int.MaxValue ? int.MaxValue : (int)seconds;
    }

    private static string NewSecret() => Base64Url.Encode(RandomNumberGenerator.GetBytes(HandleByteLength));

    internal static string Sha256Hex(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static bool FixedTimeEquals(string? left, string? right)
    {
        if (left is null || right is null)
            return false;
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length && CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static string Truncate(string? value, int maxLength)
    {
        var text = value ?? "";
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    // ────────────────────────────── 结果工厂 / 序列化 ──────────────────────────────

    private static LoginInteractionEndpointResult Failure(int statusCode, string errorCode, int? retryAfterSeconds = null)
        => new(statusCode, ErrorCode: errorCode, RetryAfterSeconds: retryAfterSeconds);

    private static LoginInteractionEndpointResult InvalidRequest()
        => Failure(400, LoginInteractionErrorCodes.InvalidRequest);

    private static LoginInteractionEndpointResult Unauthorized()
        => Failure(401, LoginInteractionErrorCodes.InvalidCredentials);

    private static LoginInteractionEndpointResult MapChallengeFailure(AuthMethodChallenge outcome)
        => outcome.FailureCode switch
        {
            "CAPTCHA_FAILED" => Failure(400, LoginInteractionErrorCodes.CaptchaFailed),
            "RATE_LIMITED" => Failure(
                429, LoginInteractionErrorCodes.RateLimited, Math.Max(outcome.RetryAfterSeconds ?? 1, 1)),
            "EMAIL_SENDER_NOT_CONFIGURED" => Failure(503, LoginInteractionErrorCodes.EmailSenderNotConfigured),
            "SMS_CODE_ENGINE_NOT_ENABLED" => Failure(503, LoginInteractionErrorCodes.SmsCodeEngineNotEnabled),
            "SMS_SENDER_UNAVAILABLE" => Failure(503, LoginInteractionErrorCodes.SmsSenderUnavailable),
            _ => InvalidRequest(),
        };

    private static string SerializeMetadata(
        IReadOnlyList<IAuthenticationMethod> methods, AuthRequestEntity entity, bool stepUpRequired, int expiresInSeconds)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("methods");
            foreach (var method in methods)
            {
                writer.WriteStartObject();
                writer.WriteString("method", method.Method);
                writer.WriteString("acr", method.Acr);
                writer.WriteStartArray("amr");
                foreach (var value in method.Amr ?? Array.Empty<string>())
                    writer.WriteStringValue(value);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            WriteNullableString(writer, "prompt", entity.Prompt);
            if (entity.MaxAge is int maxAge)
                writer.WriteNumber("maxAge", maxAge);
            else
                writer.WriteNull("maxAge");
            WriteNullableString(writer, "acrValues", entity.AcrValues);
            writer.WriteBoolean("stepUpRequired", stepUpRequired);
            WriteNullableString(writer, "loginHint", entity.LoginHint);
            writer.WriteNumber("expiresInSeconds", expiresInSeconds);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string SerializeChallenge(AuthMethodChallenge outcome)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            if (!string.IsNullOrEmpty(outcome.ChallengeId))
                writer.WriteString("challengeId", outcome.ChallengeId);
            writer.WriteString("nextAction", string.IsNullOrEmpty(outcome.NextAction) ? "verify" : outcome.NextAction);
            if (outcome.ExpiresInSeconds is int expiresIn)
                writer.WriteNumber("expiresInSeconds", expiresIn);
            if (outcome.RetryAfterSeconds is int retryAfter)
                writer.WriteNumber("retryAfterSeconds", retryAfter);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string SerializeVerifySuccess(
        bool mustChangePassword, bool stepUpRequired, string? acr, IReadOnlyCollection<string>? amr, int expiresInSeconds)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("success", true);
            writer.WriteBoolean("mustChangePassword", mustChangePassword);
            writer.WriteBoolean("stepUpRequired", stepUpRequired);
            WriteNullableString(writer, "acr", acr);
            writer.WriteStartArray("amr");
            if (amr is not null)
            {
                foreach (var value in amr)
                    writer.WriteStringValue(value);
            }
            writer.WriteEndArray();
            writer.WriteNumber("expiresInSeconds", expiresInSeconds);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
            writer.WriteNull(name);
        else
            writer.WriteString(name, value);
    }

    // ────────────────────────────── 审计 / 异常收敛 ──────────────────────────────

    private async Task RecordAttemptAsync(
        string? identity, string authType, bool success, string? failReason,
        string? remoteIp, string? userAgent, DateTime attemptTimeUtc, CancellationToken ct)
    {
        try
        {
            await User.Use<IAuthLoginAttemptService>().RecordAttemptAsync(new AuthLoginAttemptEntity
            {
                UserIdentity = Truncate(identity, 100),
                AuthType = Truncate(authType, 20),
                IsSuccess = success,
                IpAddress = string.IsNullOrWhiteSpace(remoteIp) ? null : Truncate(remoteIp, 45),
                UserAgent = string.IsNullOrWhiteSpace(userAgent) ? null : Truncate(userAgent, 500),
                FailReason = failReason is null ? null : Truncate(failReason, 100),
                AttemptTime = attemptTimeUtc,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "登录尝试记录写入失败——best-effort 降级（AuthType={AuthType}）", authType);
        }
    }

    private async Task WriteSecurityLogAsync(
        string eventType, string category, string userName, string result, string detail,
        string? remoteIp, string? userAgent, CancellationToken ct)
    {
        try
        {
            var sink = User.Use<ISecurityLogSink>();
            await sink.SaveAsync(new SecurityLogEntry(
                EventType: eventType,
                EventCategory: category,
                UserName: string.IsNullOrWhiteSpace(userName) ? "" : Truncate(userName, 100),
                UserId: null,
                IpAddress: string.IsNullOrWhiteSpace(remoteIp) ? null : remoteIp,
                UserAgent: string.IsNullOrWhiteSpace(userAgent) ? null : Truncate(userAgent, 500),
                Result: result,
                Detail: detail,
                CorrelationId: null), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "登录交互 SecurityLog 写入失败——best-effort 降级（EventType={EventType}）", eventType);
        }
    }

    private async Task<LoginInteractionEndpointResult> ExecuteAsync(string step, Func<Task<LoginInteractionEndpointResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 非取消异常统一收敛 500 SERVER_ERROR（不泄内部细节；日志留排障要点）
            _logger?.LogError(ex, "登录交互步骤 {Step} 处理失败——收敛为 500 SERVER_ERROR", step);
            return Failure(500, LoginInteractionErrorCodes.ServerError);
        }
    }
}
