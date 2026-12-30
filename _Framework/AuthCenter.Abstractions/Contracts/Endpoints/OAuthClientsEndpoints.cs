using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.Permissions.Abstractions;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心 OAuth 客户端管理 API 契约切片（v0.28.0 §4.1——最小管理面：CRUD + secret 轮换）。
/// <para>安全边界：全部端点 <c>[RequirePermission(AuthCenterPermissionNames.ClientsManage)]</c> + <c>ExposeGraphQL=false</c>
/// （最小暴露面）；Web 暴露开关 <c>TKWF:AuthCenter:Web:ClientsAdminEndpointsEnabled</c> 默认 <b>false</b>（opt-in）；
/// 领域门面 <see cref="IOAuthClientAdminService"/> 另做显式 IPermissionChecker fail-closed 双保险。</para>
/// <para>响应 DTO 均为安全投影（无 SecretHash）；创建/轮换的一次性明文 secret 仅在响应体出现一次。</para>
/// </summary>
public interface IOAuthClientsEndpoint : IDomainService
{
    /// <summary>客户端列表（安全投影，无 SecretHash）。</summary>
    [RequirePermission(AuthCenterPermissionNames.ClientsManage)]
    [ApiExpose(RestRoute = "/admin/clients", RestMethod = "GET", ExposeGraphQL = false)]
    Task<IReadOnlyList<OAuthClientDto>> ListAsync(CancellationToken ct = default);

    /// <summary>客户端详情（不存在返回 null）。</summary>
    [RequirePermission(AuthCenterPermissionNames.ClientsManage)]
    [ApiExpose(RestRoute = "/admin/clients/{clientId}", RestMethod = "GET", ExposeGraphQL = false)]
    Task<OAuthClientDto?> GetAsync(string clientId, CancellationToken ct = default);

    /// <summary>创建客户端（Confidential 一次性返回明文 secret；Public 返回 null）。</summary>
    [RequirePermission(AuthCenterPermissionNames.ClientsManage)]
    [ApiExpose(RestRoute = "/admin/clients", RestMethod = "POST", ExposeGraphQL = false)]
    Task<CreateOAuthClientResult> CreateAsync(CreateOAuthClientRequest request, CancellationToken ct = default);

    /// <summary>更新客户端（路由 <c>clientId</c> 为准；不存在返回 null）。</summary>
    [RequirePermission(AuthCenterPermissionNames.ClientsManage)]
    [ApiExpose(RestRoute = "/admin/clients/{clientId}", RestMethod = "PUT", ExposeGraphQL = false)]
    Task<OAuthClientDto?> UpdateAsync(string clientId, UpdateOAuthClientRequest request, CancellationToken ct = default);

    /// <summary>删除客户端（不存在返回 false）。</summary>
    [RequirePermission(AuthCenterPermissionNames.ClientsManage)]
    [ApiExpose(RestRoute = "/admin/clients/{clientId}", RestMethod = "DELETE", ExposeGraphQL = false)]
    Task<bool> DeleteAsync(string clientId, CancellationToken ct = default);

    /// <summary>轮换客户端 secret（一次性返回新明文；不存在返回 null；Public 客户端拒绝）。</summary>
    [RequirePermission(AuthCenterPermissionNames.ClientsManage)]
    [ApiExpose(RestRoute = "/admin/clients/{clientId}/secret:rotate", RestMethod = "POST", ExposeGraphQL = false)]
    Task<RotateOAuthClientSecretResult?> RotateSecretAsync(string clientId, CancellationToken ct = default);
}
