using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 标准协议面签名密钥运维门面（v0.28.0 方案 §4.7——运维/健康探针用；仅领域调用，不默认开 REST 面）。
/// <para><see cref="GetKeysAsync"/> 与 <see cref="ITokenMetadataService.GetMetadataAsync"/> 同源 KeyRing
/// （<c>AuthCenterSigningKeyRingProvider</c> 唯一 <c>SigningKeyRing</c> 实例）——仅公开验签元数据（JWK 公开参数），
/// 绝不含私钥材料。</para>
/// <para><see cref="ReloadKeysAsync"/> 仅 manifest 模式（<c>AuthCenterOptions.OAuth.SigningKeyManifestPath</c> 非空）有效：
/// 原子换钥（新旧公钥并存直至 <c>RetireAfter</c>），manifest 加载/校验失败保留旧快照并抛
/// <see cref="TKW.Framework.Utility.OAuthServer.KeyRing.SigningKeyRingException"/>；非 manifest 模式（配置/dev）轮换 = 改配置重启。</para>
/// <para>审计/暴露边界：不默认开 REST 端点，仅经 <c>User.Use&lt;IAuthCenterOAuthKeyService&gt;()</c> 领域调用
/// （宿主自建运维端点时自行叠加认证/权限守卫）。</para>
/// </summary>
public interface IAuthCenterOAuthKeyService : IDomainService
{
    /// <summary>
    /// 读取当前公开验签密钥元数据快照（Issuer + 按 kid 排序的 JWK 公开参数；与
    /// <see cref="ITokenMetadataService.GetMetadataAsync"/> 同源 KeyRing，仅公开元数据、无私钥材料）。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    Task<TokenMetadataSnapshot> GetKeysAsync(CancellationToken ct = default);

    /// <summary>
    /// 从 manifest 原子重载签名密钥（仅 manifest 模式有效；新旧公钥并存，下一次调用即生效）。
    /// 校验/加载失败保留旧快照并抛
    /// <see cref="TKW.Framework.Utility.OAuthServer.KeyRing.SigningKeyRingException"/>（非 manifest 模式抛
    /// <c>signing_key_load_failed</c>）。
    /// </summary>
    /// <param name="ct">取消令牌（当前实现为重载后完成的同步语义，不涉及取消）。</param>
    Task ReloadKeysAsync(CancellationToken ct = default);
}
