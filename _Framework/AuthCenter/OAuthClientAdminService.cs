using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthServer;
using TKWF.Ext.Permissions.Abstractions;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// OAuth 客户端管理领域门面实现（v0.28.0 §4.1——DB 权威单源 <see cref="OAuthClientEntity"/>；DI004 合规：
/// 数据服务经 <c>User.Use&lt;OAuthClientEntityDataService&gt;()</c> 懒加载，零构造注入域服务）。
/// <para>权限守卫：每管理方法首行 <see cref="EnsureManageAsync"/>——可选 <c>IPermissionChecker</c> 缺失或未授予
/// <c>AuthCenter.Clients.Manage</c> → <c>DomainException FORBIDDEN</c> fail-closed。</para>
/// <para>一次性 secret：Confidential 创建/轮换时服务端 <see cref="RandomNumberGenerator"/> 生成 32B base64url，仅响应返回明文，
/// 库中只存 <see cref="OAuthClientSecretHasher.Hash"/>；审计/日志不记明文。</para>
/// </summary>
[DiContractIgnore]
internal sealed class OAuthClientAdminService : DomainServiceBase, IOAuthClientAdminService
{
    private const int MaxClientIdLength = 64;
    private const int ClientTypeConfidential = 1;
    private const int ClientTypePublic = 2;

    private static readonly string[] ConfidentialSecretMethods = ["client_secret_basic", "client_secret_post"];
    private static readonly string[] PublicAuthMethods = ["none"];
    private static readonly string[] AllowedGrantTypes = ["authorization_code", "refresh_token", "client_credentials"];
    private static readonly string[] DefaultConfidentialAuthMethods = ["client_secret_post"];

    private readonly ILogger<OAuthClientAdminService>? _logger;
    private OAuthClientEntityDataService? _clients;
    private OAuthClientEntityDataService Clients => _clients ??= User.Use<OAuthClientEntityDataService>();

    public OAuthClientAdminService(IDomainUser user, ILogger<OAuthClientAdminService>? logger = null) : base(user)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OAuthClientDto>> ListAsync(CancellationToken ct = default)
    {
        await EnsureManageAsync(ct);
        var entities = await Clients.EntitySelectAsync(null, 0, int.MaxValue, q => q.OrderBy(c => c.ClientId), ct);
        return entities.Select(ToDto).ToList();
    }

    /// <inheritdoc />
    public async Task<OAuthClientDto?> GetAsync(string clientId, CancellationToken ct = default)
    {
        await EnsureManageAsync(ct);
        RequireClientId(clientId);
        var entity = await Clients.EntityGetAsync(c => c.ClientId == clientId, ct);
        return entity is null ? null : ToDto(entity);
    }

    /// <inheritdoc />
    public async Task<CreateOAuthClientResult> CreateAsync(CreateOAuthClientRequest request, CancellationToken ct = default)
    {
        await EnsureManageAsync(ct);
        if (request is null) throw new ArgumentNullException(nameof(request));

        var validated = ValidateClientConfiguration(
            request.ClientId, request.ClientType, request.AuthMethods,
            request.RedirectUris, request.PostLogoutRedirectUris, request.GrantTypes,
            request.Scopes, request.Audiences);

        var existing = await Clients.EntityGetAsync(c => c.ClientId == validated.ClientId, ct);
        if (existing is not null)
            throw new DomainException($"OAuth 客户端已存在：{validated.ClientId}")
            {
                ErrorCode = "OAUTH_CLIENT_ALREADY_EXISTS",
            };

        string? secret = null;
        string? secretHash = null;
        if (validated.ClientType == ClientTypeConfidential)
        {
            secret = GenerateSecret();
            secretHash = OAuthClientSecretHasher.Hash(secret);
        }

        var now = DateTime.UtcNow;
        var entity = new OAuthClientEntity
        {
            ClientId = validated.ClientId,
            ClientType = validated.ClientType,
            SecretHash = secretHash,
            AuthMethods = OAuthClientJson.Serialize(validated.AuthMethods),
            RedirectUris = OAuthClientJson.Serialize(validated.RedirectUris),
            PostLogoutRedirectUris = OAuthClientJson.Serialize(validated.PostLogoutRedirectUris),
            GrantTypes = OAuthClientJson.Serialize(validated.GrantTypes),
            Scopes = OAuthClientJson.Serialize(validated.Scopes),
            Audiences = OAuthClientJson.Serialize(validated.Audiences),
            RequirePkce = request.RequirePkce,
            Trusted = request.Trusted,
            IsEnabled = request.IsEnabled,
            CreateTime = now,
            UpdateTime = now,
        };

        var created = await Clients.EntityCreateAsync(entity, ct);
        await WriteSecurityLogAsync(SecurityLogEventTypes.ClientRegistered, created.ClientId, ct);
        return new CreateOAuthClientResult(ToDto(created), secret);
    }

    /// <inheritdoc />
    public async Task<OAuthClientDto?> UpdateAsync(UpdateOAuthClientRequest request, CancellationToken ct = default)
    {
        await EnsureManageAsync(ct);
        if (request is null) throw new ArgumentNullException(nameof(request));

        var validated = ValidateClientConfiguration(
            request.ClientId, request.ClientType, request.AuthMethods,
            request.RedirectUris, request.PostLogoutRedirectUris, request.GrantTypes,
            request.Scopes, request.Audiences);

        var existing = await Clients.EntityGetAsync(c => c.ClientId == validated.ClientId, ct);
        if (existing is null)
            return null;

        if (existing.ClientType != validated.ClientType)
            throw new ArgumentException("ClientType 不可修改（如需变更请删除后重建）", nameof(request));

        existing.AuthMethods = OAuthClientJson.Serialize(validated.AuthMethods);
        existing.RedirectUris = OAuthClientJson.Serialize(validated.RedirectUris);
        existing.PostLogoutRedirectUris = OAuthClientJson.Serialize(validated.PostLogoutRedirectUris);
        existing.GrantTypes = OAuthClientJson.Serialize(validated.GrantTypes);
        existing.Scopes = OAuthClientJson.Serialize(validated.Scopes);
        existing.Audiences = OAuthClientJson.Serialize(validated.Audiences);
        existing.RequirePkce = request.RequirePkce;
        existing.Trusted = request.Trusted;
        existing.IsEnabled = request.IsEnabled;
        existing.UpdateTime = DateTime.UtcNow;

        var updated = await Clients.EntityUpdateAsync(existing, ct);
        await WriteSecurityLogAsync(SecurityLogEventTypes.ClientUpdated, updated.ClientId, ct);
        return ToDto(updated);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(string clientId, CancellationToken ct = default)
    {
        await EnsureManageAsync(ct);
        RequireClientId(clientId);

        var existing = await Clients.EntityGetAsync(c => c.ClientId == clientId, ct);
        if (existing is null)
            return false;

        var deleted = await Clients.AdminDeleteAsync(existing.Id, ct);
        if (deleted)
            await WriteSecurityLogAsync(SecurityLogEventTypes.ClientDeleted, existing.ClientId, ct);
        return deleted;
    }

    /// <inheritdoc />
    public async Task<RotateOAuthClientSecretResult?> RotateSecretAsync(string clientId, CancellationToken ct = default)
    {
        await EnsureManageAsync(ct);
        RequireClientId(clientId);

        var existing = await Clients.EntityGetAsync(c => c.ClientId == clientId, ct);
        if (existing is null)
            return null;

        if (existing.ClientType == ClientTypePublic)
            throw new ArgumentException("Public 客户端不支持 secret 轮换", nameof(clientId));
        if (existing.ClientType != ClientTypeConfidential)
            throw new InvalidOperationException(
                $"OAuthClientEntity '{existing.ClientId}' 的 ClientType 非法：{existing.ClientType}（仅允许 1=Confidential / 2=Public）");

        var secret = GenerateSecret();
        existing.SecretHash = OAuthClientSecretHasher.Hash(secret);
        existing.UpdateTime = DateTime.UtcNow;
        await Clients.EntityUpdateAsync(existing, ct);
        await WriteSecurityLogAsync(SecurityLogEventTypes.ClientSecretRotated, existing.ClientId, ct);
        return new RotateOAuthClientSecretResult(existing.ClientId, secret);
    }

    private sealed record ValidatedClientConfiguration(
        string ClientId,
        int ClientType,
        string[] AuthMethods,
        string[] RedirectUris,
        string[] PostLogoutRedirectUris,
        string[] GrantTypes,
        string[] Scopes,
        string[] Audiences);

    private static ValidatedClientConfiguration ValidateClientConfiguration(
        string clientId,
        int clientType,
        string[]? authMethods,
        string[]? redirectUris,
        string[]? postLogoutRedirectUris,
        string[]? grantTypes,
        string[]? scopes,
        string[]? audiences)
    {
        RequireClientId(clientId);

        if (clientType is not (ClientTypeConfidential or ClientTypePublic))
            throw new ArgumentException($"ClientType 非法：{clientType}（仅允许 1=Confidential / 2=Public）", nameof(clientType));

        var normalizedAuthMethods = NormalizeAuthMethods(clientType, authMethods);
        var normalizedRedirectUris = NormalizeArray(redirectUris, nameof(redirectUris));
        var normalizedPostLogout = NormalizeArray(postLogoutRedirectUris, nameof(postLogoutRedirectUris));
        var normalizedGrantTypes = NormalizeArray(grantTypes, nameof(grantTypes));
        var normalizedScopes = NormalizeArray(scopes, nameof(scopes));
        var normalizedAudiences = NormalizeArray(audiences, nameof(audiences));

        ValidateAbsoluteUris(normalizedRedirectUris, nameof(redirectUris));
        ValidateAbsoluteUris(normalizedPostLogout, nameof(postLogoutRedirectUris));

        foreach (var grantType in normalizedGrantTypes)
        {
            if (!AllowedGrantTypes.Contains(grantType, StringComparer.Ordinal))
                throw new ArgumentException($"GrantTypes 含未知授权类型 '{grantType}'（仅允许 {string.Join("/", AllowedGrantTypes)}）", nameof(grantTypes));
        }
        if (normalizedGrantTypes.Contains("client_credentials", StringComparer.Ordinal) && normalizedAudiences.Length == 0)
            throw new ArgumentException("client_credentials 客户端必须显式配置 Audiences（Access JWT aud 来源）", nameof(audiences));

        return new ValidatedClientConfiguration(
            clientId, clientType, normalizedAuthMethods, normalizedRedirectUris, normalizedPostLogout,
            normalizedGrantTypes, normalizedScopes, normalizedAudiences);
    }

    private static string[] NormalizeAuthMethods(int clientType, string[]? authMethods)
    {
        var cleaned = NormalizeArray(authMethods, nameof(authMethods));

        if (clientType == ClientTypePublic)
        {
            var effective = cleaned.Length == 0 ? PublicAuthMethods : cleaned;
            if (effective.Length != 1 || !string.Equals(effective[0], "none", StringComparison.Ordinal))
                throw new ArgumentException("Public 客户端 AuthMethods 必须为 [\"none\"]（禁止 secret 方法）", nameof(authMethods));
            return PublicAuthMethods;
        }

        var confidential = cleaned.Length == 0 ? DefaultConfidentialAuthMethods : cleaned;
        foreach (var method in confidential)
        {
            if (!ConfidentialSecretMethods.Contains(method, StringComparer.Ordinal))
                throw new ArgumentException(
                    $"Confidential 客户端 AuthMethods 仅允许 client_secret_basic/client_secret_post（实际含 '{method}'）", nameof(authMethods));
        }
        if (confidential.Length == 0)
            throw new ArgumentException("Confidential 客户端至少需要一种 secret 认证方法", nameof(authMethods));
        return confidential;
    }

    private static string[] NormalizeArray(string[]? values, string paramName)
    {
        if (values is null)
            return [];
        var result = new string[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var value = values[i];
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException($"{paramName} 不得包含空值", paramName);
            result[i] = value.Trim();
        }
        return result.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static void ValidateAbsoluteUris(string[] values, string paramName)
    {
        foreach (var value in values)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out _))
                throw new ArgumentException($"{paramName} 含非法绝对 URI：'{value}'", paramName);
        }
    }

    private static void RequireClientId(string clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            throw new ArgumentException("ClientId 不能为空", nameof(clientId));
        if (clientId.Length > MaxClientIdLength)
            throw new ArgumentException($"ClientId 长度不能超过 {MaxClientIdLength}", nameof(clientId));
        // v0.27.0 WP-D §2.2.2：ClientId 不得含 ':'——SCIM 静态 Secret Token 形态 {client_id}:{client_secret} 按首个 ':' 切分
        if (clientId.Contains(':', StringComparison.Ordinal))
            throw new ArgumentException("ClientId 不得包含 ':'（SCIM 静态 Secret Token 格式 {client_id}:{client_secret} 依赖首个冒号切分）", nameof(clientId));
    }

    private static string GenerateSecret()
        => TokenService.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    private static OAuthClientDto ToDto(OAuthClientEntity entity)
    {
        var clientType = entity.ClientType is ClientTypeConfidential or ClientTypePublic
            ? entity.ClientType
            : throw new InvalidOperationException(
                $"OAuthClientEntity '{entity.ClientId}' 的 ClientType 非法：{entity.ClientType}（仅允许 1=Confidential / 2=Public）");
        return new OAuthClientDto(
            ClientId: entity.ClientId,
            ClientType: clientType,
            AuthMethods: OAuthClientJson.Parse(entity.AuthMethods, nameof(OAuthClientEntity.AuthMethods), entity.ClientId),
            RedirectUris: OAuthClientJson.Parse(entity.RedirectUris, nameof(OAuthClientEntity.RedirectUris), entity.ClientId),
            PostLogoutRedirectUris: OAuthClientJson.Parse(entity.PostLogoutRedirectUris, nameof(OAuthClientEntity.PostLogoutRedirectUris), entity.ClientId),
            GrantTypes: OAuthClientJson.Parse(entity.GrantTypes, nameof(OAuthClientEntity.GrantTypes), entity.ClientId),
            Scopes: OAuthClientJson.Parse(entity.Scopes, nameof(OAuthClientEntity.Scopes), entity.ClientId),
            Audiences: OAuthClientJson.Parse(entity.Audiences, nameof(OAuthClientEntity.Audiences), entity.ClientId),
            RequirePkce: entity.RequirePkce,
            Trusted: entity.Trusted,
            IsEnabled: entity.IsEnabled,
            CreateTime: entity.CreateTime,
            UpdateTime: entity.UpdateTime);
    }

    private async Task WriteSecurityLogAsync(string eventType, string clientId, CancellationToken ct)
    {
        try
        {
            var sink = User.Use<ISecurityLogSink>();
            await sink.SaveAsync(new SecurityLogEntry(
                EventType: eventType,
                EventCategory: SecurityLogEventTypes.CategoryAuthorization,
                UserName: clientId,
                UserId: null,
                IpAddress: null,
                UserAgent: null,
                Result: SecurityLogEventTypes.ResultSuccess,
                Detail: $"client_id={clientId}",
                CorrelationId: null), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "OAuth 客户端审计 SecurityLog 写入失败——best-effort 降级（EventType={EventType}, ClientId={ClientId}）",
                eventType, clientId);
        }
    }

    private async Task EnsureManageAsync(CancellationToken ct)
    {
        // 生产装配路径：IPermissionChecker 由 Permissions 扩展经 AddConstructibleService 注册——必须经 User.Use<T>() 解析
        // （GetOptionalService 不设 CurrentAopUser → 守卫工厂抛 DomainGuardException → 生产已授权也恒 FORBIDDEN——P1-A）。
        IPermissionChecker checker;
        try
        {
            checker = User.Use<IPermissionChecker>();
        }
        catch (Exception ex) when (ex is DomainGuardException or InvalidOperationException)
        {
            throw new DomainException("认证中心 OAuth 客户端管理权限未启用（Permissions 未装配 / IPermissionChecker 不可用），fail-closed 拒绝")
            {
                ErrorCode = DomainException.ErrorCodes.Forbidden,
            };
        }

        bool granted;
        try
        {
            granted = await checker.IsGrantedAsync(AuthCenterPermissionNames.ClientsManage);
        }
        catch (DomainException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new DomainException($"权限判定异常（{ex.GetType().Name}），fail-closed 拒绝")
            {
                ErrorCode = DomainException.ErrorCodes.Forbidden,
            };
        }

        if (!granted)
            throw new DomainException($"未获得所需权限（All 策略）: {AuthCenterPermissionNames.ClientsManage}")
            {
                ErrorCode = DomainException.ErrorCodes.Forbidden,
            };
    }
}
