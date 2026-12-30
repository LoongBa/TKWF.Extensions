using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthServer.Spi;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 组合接口（v0.28.0 §4.0 定式）：框架 <see cref="IOAuthClientRegistry"/>（纯 BCL 接口）：
/// <see cref="IDomainService"/> → 可经 <c>User.Use&lt;IAuthCenterOAuthClientRegistry&gt;()</c> 解析（DI004 领域自治）。
/// </summary>
internal interface IAuthCenterOAuthClientRegistry : IOAuthClientRegistry, IDomainService
{
}

/// <summary>
/// OAuth 客户端注册表适配器（v0.28.0 §4.1）——DB 权威单源（<see cref="OAuthClientEntity"/>）→ 框架 <see cref="IOAuthClient"/>。
/// <para>映射规则：停用/不存在 → null（内核映射 <c>invalid_client</c>）；<c>ClientType</c> 固定 int 1/2（非法值 fail-loud
/// <see cref="InvalidOperationException"/>）；JSON 数组列显式解析（非法/非法 URI 行 fail-loud）；SecretHash 校验不在此处
/// （由框架 <c>OAuthClientAuthenticator</c> 调 <c>OAuthClientSecretHasher.Verify</c> 单源）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class OAuthClientRegistryAdapter : DomainServiceBase, IAuthCenterOAuthClientRegistry
{
    private OAuthClientEntityDataService? _clients;
    private OAuthClientEntityDataService Clients => _clients ??= User.Use<OAuthClientEntityDataService>();

    public OAuthClientRegistryAdapter(IDomainUser user) : base(user) { }

    /// <inheritdoc />
    public async Task<IOAuthClient?> FindAsync(string clientId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return null;

        var entity = await Clients.EntityGetAsync(c => c.ClientId == clientId, ct);
        if (entity is null || !entity.IsEnabled)
            return null;

        return Map(entity);
    }

    internal static IOAuthClient Map(OAuthClientEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        var clientType = entity.ClientType switch
        {
            1 => OAuthClientType.Confidential,
            2 => OAuthClientType.Public,
            _ => throw new InvalidOperationException(
                $"OAuthClientEntity '{entity.ClientId}' 的 ClientType 非法：{entity.ClientType}（仅允许 1=Confidential / 2=Public）")
        };

        var authMethods = OAuthClientJson.Parse(entity.AuthMethods, nameof(OAuthClientEntity.AuthMethods), entity.ClientId)
            .Select(m => m switch
            {
                "client_secret_basic" => OAuthClientAuthMethod.ClientSecretBasic,
                "client_secret_post" => OAuthClientAuthMethod.ClientSecretPost,
                "none" => OAuthClientAuthMethod.None,
                _ => throw new InvalidOperationException(
                    $"OAuthClientEntity '{entity.ClientId}' 的 AuthMethods 含未知认证方法 '{m}'")
            })
            .ToArray();

        var redirectUris = ParseUris(
            OAuthClientJson.Parse(entity.RedirectUris, nameof(OAuthClientEntity.RedirectUris), entity.ClientId),
            entity.ClientId, nameof(OAuthClientEntity.RedirectUris));
        var postLogoutRedirectUris = ParseUris(
            OAuthClientJson.Parse(entity.PostLogoutRedirectUris, nameof(OAuthClientEntity.PostLogoutRedirectUris), entity.ClientId),
            entity.ClientId, nameof(OAuthClientEntity.PostLogoutRedirectUris));

        return new MappedOAuthClient(
            ClientId: entity.ClientId,
            ClientType: clientType,
            Credential: new OAuthClientCredential(authMethods, entity.SecretHash),
            RedirectUris: redirectUris,
            PostLogoutRedirectUris: postLogoutRedirectUris,
            GrantTypes: OAuthClientJson.Parse(entity.GrantTypes, nameof(OAuthClientEntity.GrantTypes), entity.ClientId),
            Scopes: OAuthClientJson.Parse(entity.Scopes, nameof(OAuthClientEntity.Scopes), entity.ClientId),
            Audiences: OAuthClientJson.Parse(entity.Audiences, nameof(OAuthClientEntity.Audiences), entity.ClientId),
            RequirePkce: entity.RequirePkce,
            IsEnabled: entity.IsEnabled,
            Trusted: entity.Trusted);
    }

    private static IReadOnlyCollection<Uri> ParseUris(string[] values, string clientId, string field)
    {
        var result = new List<Uri>(values.Length);
        foreach (var value in values)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
                throw new InvalidOperationException(
                    $"OAuthClientEntity '{clientId}' 的 {field} 含非法 URI：'{value}'");
            result.Add(uri);
        }
        return result;
    }

    private sealed class MappedOAuthClient : IOAuthClient
    {
        public MappedOAuthClient(
            string ClientId,
            OAuthClientType ClientType,
            OAuthClientCredential Credential,
            IReadOnlyCollection<Uri> RedirectUris,
            IReadOnlyCollection<Uri> PostLogoutRedirectUris,
            IReadOnlyCollection<string> GrantTypes,
            IReadOnlyCollection<string> Scopes,
            IReadOnlyCollection<string> Audiences,
            bool RequirePkce,
            bool IsEnabled,
            bool Trusted)
        {
            this.ClientId = ClientId;
            this.ClientType = ClientType;
            this.Credential = Credential;
            this.RedirectUris = RedirectUris;
            this.PostLogoutRedirectUris = PostLogoutRedirectUris;
            this.GrantTypes = GrantTypes;
            this.Scopes = Scopes;
            this.Audiences = Audiences;
            this.RequirePkce = RequirePkce;
            this.IsEnabled = IsEnabled;
            this.Trusted = Trusted;
        }

        public string ClientId { get; }
        public OAuthClientType ClientType { get; }
        public OAuthClientCredential Credential { get; }
        public IReadOnlyCollection<Uri> RedirectUris { get; }
        public IReadOnlyCollection<Uri> PostLogoutRedirectUris { get; }
        public IReadOnlyCollection<string> GrantTypes { get; }
        public IReadOnlyCollection<string> Scopes { get; }
        public IReadOnlyCollection<string> Audiences { get; }
        public bool RequirePkce { get; }
        public bool IsEnabled { get; }
        public bool Trusted { get; }
    }
}

/// <summary>
/// OAuthClientEntity JSON 字符串数组列显式固定编解码（AOT 安全；空数组存 <c>[]</c>；反序列化失败/非字符串元素 fail-loud
/// <see cref="InvalidOperationException"/>，不当空数组吞）。
/// </summary>
internal static class OAuthClientJson
{
    public static string Serialize(IEnumerable<string>? values)
    {
        var list = values?.ToList() ?? new List<string>();
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var value in list)
                writer.WriteStringValue(value);
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string[] Parse(string? json, string field, string clientId)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException(
                $"OAuthClientEntity '{clientId}' 的 {field} 为空（须为 JSON 字符串数组）");

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException(
                    $"OAuthClientEntity '{clientId}' 的 {field} 不是 JSON 字符串数组");

            var result = new List<string>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.String)
                    throw new InvalidOperationException(
                        $"OAuthClientEntity '{clientId}' 的 {field} 数组元素必须为字符串");
                var value = element.GetString();
                if (value is null)
                    throw new InvalidOperationException(
                        $"OAuthClientEntity '{clientId}' 的 {field} 数组元素不得为 null");
                result.Add(value);
            }
            return result.ToArray();
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"OAuthClientEntity '{clientId}' 的 {field} 不是合法 JSON：{ex.Message}", ex);
        }
    }
}
