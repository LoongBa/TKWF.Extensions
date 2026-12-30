using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// v0.20.0 Phase 3 P3-4：令牌签名元数据只读契约（JWKS/Discovery 协议端点数据源）。
/// <para>独立于 <see cref="ITokenService"/>——不向 ITokenService 添加方法，避免破坏消费方测试桩实现。</para>
/// <para>v0.28.0（方案 §4.7，P11 断代）：数据源统一为框架 KeyRing（<c>ISigningKeyRing.GetVerificationKeysAsync</c>，
/// 与 <see cref="ITokenService"/> 签发/验签同一实例）；方法改为异步 <see cref="GetMetadataAsync"/>
/// （调用方——legacy Discovery/JWKS handler 与测试桩——须同步改 async，旧同步 <c>GetMetadata()</c> 已删除）。</para>
/// </summary>
public interface ITokenMetadataService : IDomainService
{
    /// <summary>读取当前签名验证公钥元数据（仅公开参数；绝不含私钥）；按 kid 排序。</summary>
    /// <param name="ct">取消令牌。</param>
    Task<TokenMetadataSnapshot> GetMetadataAsync(CancellationToken ct = default);
}

/// <summary>签名元数据快照（Issuer + 全部验证公钥 JWK 条目，按 kid 排序）。</summary>
public sealed record TokenMetadataSnapshot(
    [property: JsonPropertyName("issuer")] string Issuer,
    [property: JsonPropertyName("keys")] IReadOnlyList<TokenSigningKeyMetadata> Keys);

/// <summary>
/// 公钥 JWK（RFC 7517 最小集：kty/use/alg/kid + RSA 的 n/e 或 EC P-256 的 crv/x/y；base64url 无 padding）。
/// <para>v0.28.0：加性增 EC 字段 <see cref="Crv"/>/<see cref="X"/>/<see cref="Y"/>（默认 null，JSON 序列化时省略）；
/// RSA 条目形状不变（kty=RSA + n/e）。</para>
/// </summary>
public sealed record TokenSigningKeyMetadata(
    [property: JsonPropertyName("kty")] string Kty,
    [property: JsonPropertyName("use")] string Use,
    [property: JsonPropertyName("alg")] string Alg,
    [property: JsonPropertyName("kid")] string Kid,
    [property: JsonPropertyName("n")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? N,
    [property: JsonPropertyName("e")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? E,
    [property: JsonPropertyName("crv")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Crv = null,
    [property: JsonPropertyName("x")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? X = null,
    [property: JsonPropertyName("y")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Y = null);

/// <summary>OIDC Discovery 最小元数据子集（供框架 OAuthResourceServerOptions.AutoDiscoverJwksUri 消费）。</summary>
public sealed record AuthCenterDiscoveryDocument(
    [property: JsonPropertyName("issuer")] string Issuer,
    [property: JsonPropertyName("jwks_uri")] string JwksUri);
