using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心 OAuth 客户端管理 API 端点适配器（v0.28.0 §4.1——公开 sealed，经 MapGenerated 生成端点；转发领域门面）。
/// </summary>
[DiContractIgnore]
[GenerateController]
public sealed class OAuthClientsEndpointAdapter : DomainServiceBase, IOAuthClientsEndpoint
{
    private IOAuthClientAdminService? _service;
    private IOAuthClientAdminService Service => _service ??= User.Use<IOAuthClientAdminService>();

    public OAuthClientsEndpointAdapter(IDomainUser user) : base(user) { }

    public Task<IReadOnlyList<OAuthClientDto>> ListAsync(CancellationToken ct = default)
        => Service.ListAsync(ct);

    public Task<OAuthClientDto?> GetAsync(string clientId, CancellationToken ct = default)
        => Service.GetAsync(clientId, ct);

    public Task<CreateOAuthClientResult> CreateAsync(CreateOAuthClientRequest request, CancellationToken ct = default)
        => Service.CreateAsync(request, ct);

    public Task<OAuthClientDto?> UpdateAsync(string clientId, UpdateOAuthClientRequest request, CancellationToken ct = default)
    {
        if (request is null) throw new System.ArgumentNullException(nameof(request));
        return Service.UpdateAsync(request with { ClientId = clientId }, ct);
    }

    public Task<bool> DeleteAsync(string clientId, CancellationToken ct = default)
        => Service.DeleteAsync(clientId, ct);

    public Task<RotateOAuthClientSecretResult?> RotateSecretAsync(string clientId, CancellationToken ct = default)
        => Service.RotateSecretAsync(clientId, ct);
}
