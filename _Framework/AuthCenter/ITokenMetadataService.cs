using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// v0.20.0 Phase 3 P3-4：令牌签名元数据只读契约（JWKS/Discovery 协议端点数据源）。
/// <para>独立于 <see cref="ITokenService"/>——不向 ITokenService 添加方法，避免破坏消费方测试桩实现。</para>
/// </summary>
public interface ITokenMetadataService : IDomainService
{
    /// <summary>读取当前签名验证公钥元数据（仅公钥参数；绝不含私钥）。</summary>
    TokenMetadataSnapshot GetMetadata();
}

/// <summary>签名元数据快照（Issuer + 全部验证公钥 JWK 条目，按 kid 排序）。</summary>
public sealed record TokenMetadataSnapshot(
    [property: JsonPropertyName("issuer")] string Issuer,
    [property: JsonPropertyName("keys")] IReadOnlyList<TokenSigningKeyMetadata> Keys);

/// <summary>RSA 公钥 JWK（RFC 7517 最小集：kty/use/alg/kid/n/e；n/e 为 base64url 无 padding）。</summary>
public sealed record TokenSigningKeyMetadata(
    [property: JsonPropertyName("kty")] string Kty,
    [property: JsonPropertyName("use")] string Use,
    [property: JsonPropertyName("alg")] string Alg,
    [property: JsonPropertyName("kid")] string Kid,
    [property: JsonPropertyName("n")] string N,
    [property: JsonPropertyName("e")] string E);

/// <summary>OIDC Discovery 最小元数据子集（供框架 OAuthResourceServerOptions.AutoDiscoverJwksUri 消费）。</summary>
public sealed record AuthCenterDiscoveryDocument(
    [property: JsonPropertyName("issuer")] string Issuer,
    [property: JsonPropertyName("jwks_uri")] string JwksUri);
