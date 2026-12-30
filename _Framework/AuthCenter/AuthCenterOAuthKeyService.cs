using System;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 标准协议面签名密钥运维门面实现（v0.28.0 §4.7）。
/// <para>不重复实现 metadata 映射：<see cref="GetKeysAsync"/> 直接委托
/// <c>User.Use&lt;ITokenMetadataService&gt;().GetMetadataAsync(ct)</c>（与 legacy JWKS/Discovery 同一导出路径，
/// 数据源同为 <c>AuthCenterSigningKeyRingProvider</c> 唯一 KeyRing）；<see cref="ReloadKeysAsync"/> 调
/// <see cref="AuthCenterSigningKeyRingProvider.ReloadFromManifest"/>（manifest 原子换钥；失败保留旧快照并抛
/// <see cref="TKW.Framework.Utility.OAuthServer.KeyRing.SigningKeyRingException"/>）。</para>
/// <para>构造仅注入非域基础设施（<see cref="IDomainUser"/> 经基类 + 单例 provider）；provider 由 Token 组
/// <c>TokenInfrastructure</c> 注册，生产 OAuth 组装配必然可解析（未注册即 DI 失败，fail-loud）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class AuthCenterOAuthKeyService : DomainServiceBase, IAuthCenterOAuthKeyService
{
    private readonly AuthCenterSigningKeyRingProvider _provider;

    public AuthCenterOAuthKeyService(IDomainUser user, AuthCenterSigningKeyRingProvider provider)
        : base(user)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    /// <summary>密钥环单例提供者（测试可注入/核验同源实例）。</summary>
    internal AuthCenterSigningKeyRingProvider Provider => _provider;

    /// <inheritdoc />
    public Task<TokenMetadataSnapshot> GetKeysAsync(CancellationToken ct = default)
        => User.Use<ITokenMetadataService>().GetMetadataAsync(ct);

    /// <inheritdoc />
    public Task ReloadKeysAsync(CancellationToken ct = default)
    {
        _provider.ReloadFromManifest();
        return Task.CompletedTask;
    }
}
