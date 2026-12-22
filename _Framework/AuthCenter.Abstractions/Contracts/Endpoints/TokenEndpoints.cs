using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Interception.Filters;

namespace TKWF.Ext.AuthCenter;

/// <summary>刷新令牌端点契约切片。</summary>
public interface ITokenRefreshEndpoint : IDomainService
{
    [AllowAnonymousFlag]
    [ApiExpose(RestRoute = "/refresh", RestMethod = "POST", AllowAnonymous = true)]
    Task<TokenResponse> RefreshTokenAsync(RefreshRequest request, CancellationToken ct = default);
}

/// <summary>登出当前会话端点契约切片（Bearer 必需）。</summary>
public interface ITokenLogoutEndpoint : IDomainService
{
    [AllowAnonymousFlag]
    [ApiExpose(RestRoute = "/logout", RestMethod = "POST")]
    Task RevokeCurrentSessionAsync(CancellationToken ct = default);
}

/// <summary>令牌验签快照端点契约切片（Bearer 必需）。</summary>
public interface ITokenVerifyEndpoint : IDomainService
{
    [AllowAnonymousFlag]
    [ApiExpose(RestRoute = "/verify", RestMethod = "GET")]
    Task<VerifyResponse> GetCurrentTokenInfoAsync(CancellationToken ct = default);
}
