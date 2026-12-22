using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>应用授权查询端点契约切片（Bearer 必需）。</summary>
public interface IGrantsEndpoint : IDomainService
{
    [ApiExpose(RestRoute = "/grants", RestMethod = "GET")]
    Task<GrantsResponse> GetGrantsAsync(string? appId = null, CancellationToken ct = default);
}
