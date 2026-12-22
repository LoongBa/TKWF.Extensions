using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Interception.Filters;
using TKWF.Ext.Federation;

namespace TKWF.Ext.AuthCenter;

/// <summary>业务兑票端点契约切片（服务间调用，返回票据载荷明文，不建会话不发 token）。</summary>
public interface IExternalTicketRedeemEndpoint : IDomainService
{
    [AllowAnonymousFlag]
    [ApiExpose(RestRoute = "/login/ticket/redeem", RestMethod = "POST", AllowAnonymous = true)]
    Task<FederatedTicketPayload> RedeemAsync(ExternalTicketRedeemRequest request, CancellationToken ct = default);
}

/// <summary>票据换取令牌端点契约切片（PKCE 兑换）。</summary>
public interface IOAuthTicketExchangeEndpoint : IDomainService
{
    [AllowAnonymousFlag]
    [ApiExpose(RestRoute = "/ticket/exchange", RestMethod = "POST", AllowAnonymous = true)]
    Task<TokenResponse> ExchangeAsync(TicketExchangeRequest request, CancellationToken ct = default);
}
