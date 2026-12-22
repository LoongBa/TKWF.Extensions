using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.Federation;

namespace TKWF.Ext.AuthCenter;

/// <summary>业务兑票端点适配器。</summary>
[DiContractIgnore]
[GenerateController]
internal sealed class ExternalTicketRedeemEndpointAdapter : DomainServiceBase, IExternalTicketRedeemEndpoint
{
    private IExternalTicketRedeemService? _service;
    private IExternalTicketRedeemService Service => _service ??= User.Use<IExternalTicketRedeemService>();

    public ExternalTicketRedeemEndpointAdapter(IDomainUser user) : base(user) { }

    public Task<FederatedTicketPayload> RedeemAsync(ExternalTicketRedeemRequest request, CancellationToken ct = default)
        => Service.RedeemAsync(request, ct);
}

/// <summary>票据换取令牌端点适配器。</summary>
[DiContractIgnore]
[GenerateController]
internal sealed class OAuthTicketExchangeEndpointAdapter : DomainServiceBase, IOAuthTicketExchangeEndpoint
{
    private IOAuthTicketService? _service;
    private IOAuthTicketService Service => _service ??= User.Use<IOAuthTicketService>();

    public OAuthTicketExchangeEndpointAdapter(IDomainUser user) : base(user) { }

    public Task<TokenResponse> ExchangeAsync(TicketExchangeRequest request, CancellationToken ct = default)
        => Service.ExchangeAsync(request, ct);
}
