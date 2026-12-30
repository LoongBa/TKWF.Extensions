using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthClient;
using TKW.Framework.Utility.OAuthServer;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter;

/// <summary>SCIM 服务主体（v0.27.0 WP-D §2.2.2——静态 Secret Token 校验通过后的已验证上下文；
/// <see cref="Scopes"/> 来自 client 注册表 <c>IOAuthClient.Scopes</c>，scope 权威 = 注册表）。</summary>
internal sealed record ScimServicePrincipal(string ClientId, IReadOnlyCollection<string> Scopes);

/// <summary>SCIM 端点领域结果（Web 薄层只做 HTTP 绑定/状态码/头；SCIM 专用错误体不混用 RFC 9457）。</summary>
internal sealed record ScimEndpointResult(
    int StatusCode,
    string? Body,
    string? WwwAuthenticate = null,
    int? RetryAfterSeconds = null,
    IReadOnlyDictionary<string, string>? Headers = null);

/// <summary>SCIM 错误体序列化（RFC 7644 §3.12：<c>{"schemas":["urn:ietf:params:scim:api:messages:2.0:Error"],"status":"400","scimType":"...","detail":"..."}</c>）。</summary>
internal static class ScimErrorBodies
{
    internal const string ErrorSchema = "urn:ietf:params:scim:api:messages:2.0:Error";

    internal static string Build(int statusCode, string? scimType, string? detail)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("schemas");
            writer.WriteStringValue(ErrorSchema);
            writer.WriteEndArray();
            writer.WriteString("status", statusCode.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(scimType))
                writer.WriteString("scimType", scimType);
            if (!string.IsNullOrEmpty(detail))
                writer.WriteString("detail", detail);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    internal static ScimEndpointResult Result(int statusCode, string? scimType, string? detail)
        => new(statusCode, Build(statusCode, scimType, detail));
}

/// <summary>
/// SCIM 2.0 服务端协议门面（internal 领域服务，v0.27.0 WP-D §2.2.4/§2.9——Web 薄 / 领域厚）：
/// <list type="bullet">
/// <item>服务令牌验证：<c>Authorization: Bearer {client_id}:{client_secret}</c>（首个 <c>:</c> 切分；复用 client 注册表
/// <see cref="IAuthCenterOAuthClientRegistry"/> + 框架 <see cref="OAuthClientSecretHasher.Verify"/> 常量时间单源；
/// 只接受静态 Secret Token，不接受 <c>client_credentials</c> access token）；失败统一 401 + <c>WWW-Authenticate: Bearer</c> +
/// SCIM Error，写 <c>ClientAuthFailed</c> 安全审计（<c>surface=scim</c>，禁记 token/secret）。</item>
/// <item>限流三桶：<c>scim:auth:{ip}</c>（认证前，默认 600/min）、<c>scim:req:{clientId}</c>（全部请求，默认 600/min）、
/// <c>scim:mutate:{clientId}</c>（写操作，默认 120/min）；阈值单源 = 领域 <see cref="ScimOptions"/>。</item>
/// <item>把已验证 <see cref="ScimServicePrincipal"/> 交 <see cref="IScimUserService"/>（首行 fail-closed 允许列表 + scope 判定）。</item>
/// </list>
/// </summary>
[DiContractIgnore]
internal sealed class AuthCenterScimProtocolService : DomainServiceBase, IAuthCenterScimProtocolService
{
    private const int MaxTokenLength = 256;
    private const int MaxClientIdLength = 64;
    private const string BearerChallenge = "Bearer realm=\"authcenter\", error=\"invalid_token\"";

    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);

    private readonly IOptions<AuthCenterOptions> _options;
    private readonly IRateLimitCheck _rateLimit;
    private readonly ILogger<AuthCenterScimProtocolService>? _logger;

    private IScimUserService? _users;
    private IScimUserService Users => _users ??= User.Use<IScimUserService>();

    public AuthCenterScimProtocolService(
        IDomainUser user,
        IOptions<AuthCenterOptions> options,
        IRateLimitCheck rateLimit,
        ILogger<AuthCenterScimProtocolService>? logger = null) : base(user)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _rateLimit = rateLimit ?? throw new ArgumentNullException(nameof(rateLimit));
        _logger = logger;
    }

    /// <inheritdoc />
    public int MaxRequestBodyBytes => Math.Max(1, ResolveScimOptions().MaxRequestBodyBytes);

    /// <inheritdoc />
    public Task<ScimEndpointResult> ListUsersAsync(
        string? bearerToken, string? filter, string? startIndex, string? count, string? remoteIp, CancellationToken ct = default)
        => ExecuteAsync(isWrite: false, bearerToken, remoteIp,
            (principal, token) => Users.ListUsersAsync(principal, filter, startIndex, count, token), ct);

    /// <inheritdoc />
    public Task<ScimEndpointResult> GetUserAsync(
        string? bearerToken, string? id, string? remoteIp, CancellationToken ct = default)
        => ExecuteAsync(isWrite: false, bearerToken, remoteIp,
            (principal, token) => Users.GetUserAsync(principal, id, token), ct);

    /// <inheritdoc />
    public Task<ScimEndpointResult> CreateUserAsync(
        string? bearerToken, string? body, string? remoteIp, CancellationToken ct = default)
        => ExecuteAsync(isWrite: true, bearerToken, remoteIp,
            (principal, token) => Users.CreateUserAsync(principal, body, token), ct);

    /// <inheritdoc />
    public Task<ScimEndpointResult> ReplaceUserAsync(
        string? bearerToken, string? id, string? body, string? remoteIp, CancellationToken ct = default)
        => ExecuteAsync(isWrite: true, bearerToken, remoteIp,
            (principal, token) => Users.ReplaceUserAsync(principal, id, body, token), ct);

    /// <inheritdoc />
    public Task<ScimEndpointResult> PatchUserAsync(
        string? bearerToken, string? id, string? body, string? remoteIp, CancellationToken ct = default)
        => ExecuteAsync(isWrite: true, bearerToken, remoteIp,
            (principal, token) => Users.PatchUserAsync(principal, id, body, token), ct);

    /// <inheritdoc />
    public Task<ScimEndpointResult> DeleteUserAsync(
        string? bearerToken, string? id, string? remoteIp, CancellationToken ct = default)
        => ExecuteAsync(isWrite: true, bearerToken, remoteIp,
            (principal, token) => Users.DeleteUserAsync(principal, id, token), ct);

    /// <inheritdoc />
    public Task<ScimEndpointResult> GetServiceProviderConfigAsync(
        string? bearerToken, string? remoteIp, CancellationToken ct = default)
        => ExecuteAsync(isWrite: false, bearerToken, remoteIp,
            (principal, token) => Users.GetServiceProviderConfigAsync(principal, token), ct);

    /// <inheritdoc />
    public Task<ScimEndpointResult> GetResourceTypesAsync(
        string? bearerToken, string? remoteIp, CancellationToken ct = default)
        => ExecuteAsync(isWrite: false, bearerToken, remoteIp,
            (principal, token) => Users.GetResourceTypesAsync(principal, token), ct);

    /// <inheritdoc />
    public Task<ScimEndpointResult> GetSchemasAsync(
        string? bearerToken, string? remoteIp, CancellationToken ct = default)
        => ExecuteAsync(isWrite: false, bearerToken, remoteIp,
            (principal, token) => Users.GetSchemasAsync(principal, token), ct);

    private async Task<ScimEndpointResult> ExecuteAsync(
        bool isWrite,
        string? bearerToken,
        string? remoteIp,
        Func<ScimServicePrincipal, CancellationToken, Task<ScimEndpointResult>> action,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(action);
        var scim = ResolveScimOptions();

        // ① 认证前 IP 桶限流（防枚举/爆破）
        var authKey = $"scim:auth:{Partition(remoteIp)}";
        if (!_rateLimit.TryAcquire(authKey, scim.AuthAttemptsPerMinutePerIp, OneMinute, out _))
        {
            await WriteClientAuthFailedAsync(ExtractClientIdSafe(bearerToken), "rate_limited", remoteIp, ct).ConfigureAwait(false);
            return RateLimitedResult(authKey);
        }

        // ② 静态 Secret Token 验证（{client_id}:{client_secret}）
        var auth = await AuthenticateAsync(bearerToken, ct).ConfigureAwait(false);
        if (auth.Principal is null)
        {
            await WriteClientAuthFailedAsync(auth.ClientId, auth.FailureReason ?? "invalid_token", remoteIp, ct).ConfigureAwait(false);
            return new ScimEndpointResult(
                401,
                ScimErrorBodies.Build(401, null, "authentication failed"),
                WwwAuthenticate: BearerChallenge);
        }

        // ③ 每 client 限流（全部请求 / 写操作）
        var principal = auth.Principal;
        var requestKey = $"scim:req:{principal.ClientId}";
        if (!_rateLimit.TryAcquire(requestKey, scim.RequestsPerMinutePerClient, OneMinute, out _))
            return RateLimitedResult(requestKey);

        if (isWrite)
        {
            var mutateKey = $"scim:mutate:{principal.ClientId}";
            if (!_rateLimit.TryAcquire(mutateKey, scim.WritesPerMinutePerClient, OneMinute, out _))
                return RateLimitedResult(mutateKey);
        }

        // ④ 交领域业务层（首行 fail-closed 允许列表 + scope 判定）
        try
        {
            return await action(principal, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "SCIM 领域调用失败——收敛为 500 SCIM Error（ClientId={ClientId}）", principal.ClientId);
            return ScimErrorBodies.Result(500, null, "server error");
        }
    }

    private sealed record AuthOutcome(ScimServicePrincipal? Principal, string? FailureReason, string? ClientId);

    /// <summary>
    /// 静态 Secret Token 验证（§2.2.2 顺序固定）：① 切分/长度/字符守卫；② 注册表查得且非 null（不存在/停用 → null）；
    /// ③ <see cref="OAuthClientType.Confidential"/>；④ <c>Credential.SecretHash</c> 非空；⑤ <see cref="OAuthClientSecretHasher.Verify"/>；
    /// ⑥ 畸形 hash 抛 <see cref="OAuthProtocolException"/> → 捕获按 401 fail-closed + Error 日志（不 500）。
    /// 未知/停用 client 不执行 Verify（时序差按方案披露，不做 dummy 补偿）。
    /// </summary>
    private async Task<AuthOutcome> AuthenticateAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token) || string.IsNullOrWhiteSpace(token))
            return new AuthOutcome(null, "invalid_bearer", null);
        if (token.Length > MaxTokenLength)
            return new AuthOutcome(null, "invalid_bearer", null);
        if (token.Any(char.IsWhiteSpace))
            return new AuthOutcome(null, "invalid_bearer", null);

        var separator = token.IndexOf(':');
        if (separator <= 0 || separator >= token.Length - 1)
            return new AuthOutcome(null, "invalid_bearer", null);

        var clientId = token[..separator];
        var secret = token[(separator + 1)..];
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(secret) || clientId.Length > MaxClientIdLength)
            return new AuthOutcome(null, "invalid_bearer", null);

        IOAuthClient? client;
        try
        {
            var registry = User.Use<IAuthCenterOAuthClientRegistry>();
            client = await registry.FindAsync(clientId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 注册表畸形配置/解析失败 → fail-closed 401（不 500、不泄露）
            _logger?.LogError(ex, "SCIM 客户端注册表查询失败——fail-closed 401（ClientId={ClientId}）", clientId);
            return new AuthOutcome(null, "unknown_client", clientId);
        }

        if (client is null)
            return new AuthOutcome(null, "unknown_client", clientId);
        if (client.ClientType != OAuthClientType.Confidential)
            return new AuthOutcome(null, "public_client", clientId);

        var secretHash = client.Credential?.SecretHash;
        if (string.IsNullOrWhiteSpace(secretHash))
            return new AuthOutcome(null, "secret_mismatch", clientId);

        bool verified;
        try
        {
            verified = OAuthClientSecretHasher.Verify(secret, secretHash);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 畸形 hash（OAuthProtocolException invalid_client_configuration）→ 401 fail-closed + Error 日志（不泄露）
            _logger?.LogError(ex, "SCIM 客户端 SecretHash 畸形或校验异常——fail-closed 401（ClientId={ClientId}）", clientId);
            return new AuthOutcome(null, "secret_mismatch", clientId);
        }

        if (!verified)
            return new AuthOutcome(null, "secret_mismatch", clientId);

        var principal = new ScimServicePrincipal(clientId, client.Scopes ?? Array.Empty<string>());
        return new AuthOutcome(principal, null, clientId);
    }

    private ScimEndpointResult RateLimitedResult(string key)
    {
        var retryAfter = RetryAfterSeconds.From(_rateLimit.GetRetryAfter(key, OneMinute));
        return new ScimEndpointResult(
            429,
            ScimErrorBodies.Build(429, null, "rate limit exceeded"),
            RetryAfterSeconds: retryAfter);
    }

    private ScimOptions ResolveScimOptions() => _options.Value.Scim ?? new ScimOptions();

    private static string Partition(string? remoteIp)
        => string.IsNullOrWhiteSpace(remoteIp) ? "unknown" : remoteIp.Trim();

    /// <summary>从畸形 Bearer 原文安全提取 client_id 前缀（仅审计用；绝不含 secret/完整 token；不可解析返回 null）。</summary>
    private static string? ExtractClientIdSafe(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > MaxTokenLength)
            return null;
        var separator = token.IndexOf(':');
        if (separator <= 0)
            return null;
        var candidate = token[..separator];
        if (candidate.Length > MaxClientIdLength)
            return null;
        return candidate;
    }

    private async Task WriteClientAuthFailedAsync(string? clientId, string reason, string? remoteIp, CancellationToken ct)
    {
        try
        {
            var sink = User.Use<ISecurityLogSink>();
            await sink.SaveAsync(new SecurityLogEntry(
                EventType: SecurityLogEventTypes.ClientAuthFailed,
                EventCategory: SecurityLogEventTypes.CategoryAuthorization,
                UserName: string.IsNullOrWhiteSpace(clientId) ? "" : clientId!,
                UserId: null,
                IpAddress: string.IsNullOrWhiteSpace(remoteIp) ? null : remoteIp,
                UserAgent: null,
                Result: SecurityLogEventTypes.ResultFailed,
                Detail: $"operation=scim;surface=scim;reason={reason}",
                CorrelationId: null), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "SCIM 认证失败安全审计写入失败——best-effort 降级（Reason={Reason}）", reason);
        }
    }
}

/// <summary>
/// SCIM 2.0 服务端点协议门面（internal 冻结签名，供 Web 绑定 <c>AuthCenterScimHttpBinding</c> 对接）。
/// </summary>
internal interface IAuthCenterScimProtocolService : IDomainService
{
    /// <summary>SCIM 请求体上限（字节）——Web 薄层有界读体的唯一阈值来源（领域 <c>ScimOptions.MaxRequestBodyBytes</c>）。</summary>
    int MaxRequestBodyBytes { get; }

    Task<ScimEndpointResult> ListUsersAsync(string? bearerToken, string? filter, string? startIndex, string? count, string? remoteIp, CancellationToken ct = default);

    Task<ScimEndpointResult> GetUserAsync(string? bearerToken, string? id, string? remoteIp, CancellationToken ct = default);

    Task<ScimEndpointResult> CreateUserAsync(string? bearerToken, string? body, string? remoteIp, CancellationToken ct = default);

    Task<ScimEndpointResult> ReplaceUserAsync(string? bearerToken, string? id, string? body, string? remoteIp, CancellationToken ct = default);

    Task<ScimEndpointResult> PatchUserAsync(string? bearerToken, string? id, string? body, string? remoteIp, CancellationToken ct = default);

    Task<ScimEndpointResult> DeleteUserAsync(string? bearerToken, string? id, string? remoteIp, CancellationToken ct = default);

    Task<ScimEndpointResult> GetServiceProviderConfigAsync(string? bearerToken, string? remoteIp, CancellationToken ct = default);

    Task<ScimEndpointResult> GetResourceTypesAsync(string? bearerToken, string? remoteIp, CancellationToken ct = default);

    Task<ScimEndpointResult> GetSchemasAsync(string? bearerToken, string? remoteIp, CancellationToken ct = default);
}
