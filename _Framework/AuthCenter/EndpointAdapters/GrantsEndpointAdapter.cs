using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>应用授权查询端点适配器。</summary>
[DiContractIgnore]
[GenerateController]
internal sealed class GrantsEndpointAdapter : DomainServiceBase, IGrantsEndpoint
{
    private IAuthGrantQueryService? _service;
    private IAuthGrantQueryService Service => _service ??= User.Use<IAuthGrantQueryService>();

    public GrantsEndpointAdapter(IDomainUser user) : base(user) { }

    public Task<GrantsResponse> GetGrantsAsync(string? appId = null, CancellationToken ct = default)
        => Service.GetGrantsAsync(appId, ct);
}
