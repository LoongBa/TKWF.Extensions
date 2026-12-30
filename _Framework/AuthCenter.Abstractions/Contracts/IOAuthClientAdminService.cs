using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// OAuth 客户端管理安全投影（v0.28.0 §4.1——**不含 SecretHash/明文 secret**；仅返回配置元数据）。
/// <para>ClientType 固定 int 枚举：<c>1=Confidential</c> / <c>2=Public</c>。</para>
/// </summary>
public sealed record OAuthClientDto(
    string ClientId,
    int ClientType,
    string[] AuthMethods,
    string[] RedirectUris,
    string[] PostLogoutRedirectUris,
    string[] GrantTypes,
    string[] Scopes,
    string[] Audiences,
    bool RequirePkce,
    bool Trusted,
    bool IsEnabled,
    DateTime CreateTime,
    DateTime UpdateTime);

/// <summary>创建 OAuth 客户端请求（v0.28.0 §4.1——Confidential 的 secret 由服务端一次性生成并仅响应返回明文；不接受调用方 hash）。</summary>
public sealed record CreateOAuthClientRequest(
    string ClientId,
    int ClientType,
    string[]? AuthMethods = null,
    string[]? RedirectUris = null,
    string[]? PostLogoutRedirectUris = null,
    string[]? GrantTypes = null,
    string[]? Scopes = null,
    string[]? Audiences = null,
    bool RequirePkce = true,
    bool Trusted = false,
    bool IsEnabled = true);

/// <summary>更新 OAuth 客户端请求（v0.28.0 §4.1——ClientType 不可变更；secret 不含在此，轮换走 RotateSecretAsync）。</summary>
public sealed record UpdateOAuthClientRequest(
    string ClientId,
    int ClientType,
    string[]? AuthMethods = null,
    string[]? RedirectUris = null,
    string[]? PostLogoutRedirectUris = null,
    string[]? GrantTypes = null,
    string[]? Scopes = null,
    string[]? Audiences = null,
    bool RequirePkce = true,
    bool Trusted = false,
    bool IsEnabled = true);

/// <summary>创建结果（Confidential 携带一次性明文 <see cref="Secret"/>；Public 为 null）。</summary>
public sealed record CreateOAuthClientResult(OAuthClientDto Client, string? Secret);

/// <summary>secret 轮换结果（一次性明文 <see cref="Secret"/>；库中仅存哈希，旧 secret 立即失效）。</summary>
public sealed record RotateOAuthClientSecretResult(string ClientId, string Secret);

/// <summary>
/// OAuth 客户端管理领域门面（v0.28.0 §4.1——最小管理面：CRUD + secret 轮换）。
/// <para>权限守卫：全部方法首行显式 <c>AuthCenter.Clients.Manage</c> 判定（可选 <c>IPermissionChecker</c> 缺失或未授予 →
/// <c>DomainException FORBIDDEN</c> fail-closed，与 <c>[RequirePermission]</c> 双保险）。</para>
/// <para>只读 seed（<c>OAuth.SeedClients</c>）由 Initializer 启动期直写 DB（仅补缺；不接受明文 secret，仅 SecretHash）。</para>
/// <para>校验：ClientId 非空 ≤64、ClientType 1/2、Public 禁止 secret 且 AuthMethods 必须 <c>["none"]</c>、
/// Confidential 至少一种 secret 方法（client_secret_basic/post）、<c>client_credentials</c> 必须配置 Audiences。</para>
/// </summary>
public interface IOAuthClientAdminService : IDomainService
{
    /// <summary>客户端列表（按 ClientId 升序；安全投影，无 SecretHash）。</summary>
    Task<IReadOnlyList<OAuthClientDto>> ListAsync(CancellationToken ct = default);

    /// <summary>客户端详情（不存在返回 null）。</summary>
    Task<OAuthClientDto?> GetAsync(string clientId, CancellationToken ct = default);

    /// <summary>创建客户端（Confidential 一次性返回明文 secret；库中仅存 <c>sha256:&lt;hex&gt;</c>）。</summary>
    Task<CreateOAuthClientResult> CreateAsync(CreateOAuthClientRequest request, CancellationToken ct = default);

    /// <summary>更新客户端（不存在返回 null；ClientType 不可变更）。</summary>
    Task<OAuthClientDto?> UpdateAsync(UpdateOAuthClientRequest request, CancellationToken ct = default);

    /// <summary>删除客户端（不存在返回 false）。</summary>
    Task<bool> DeleteAsync(string clientId, CancellationToken ct = default);

    /// <summary>轮换客户端 secret（一次性返回新明文；不存在返回 null；Public 客户端拒绝）。</summary>
    Task<RotateOAuthClientSecretResult?> RotateSecretAsync(string clientId, CancellationToken ct = default);
}
