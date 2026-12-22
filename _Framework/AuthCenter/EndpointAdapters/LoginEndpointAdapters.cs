using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>短信登录端点适配器。</summary>
[DiContractIgnore]
[GenerateController]
internal sealed class SmsLoginEndpointAdapter : DomainServiceBase, ISmsLoginEndpoint
{
    private ISmsLoginService? _service;
    private ISmsLoginService Service => _service ??= User.Use<ISmsLoginService>();

    public SmsLoginEndpointAdapter(IDomainUser user) : base(user) { }

    public Task<TokenResponse> LoginAsync(SmsLoginRequest request, CancellationToken ct = default)
        => Service.LoginAsync(request, ct);
}

/// <summary>密码登录端点适配器。</summary>
[DiContractIgnore]
[GenerateController]
internal sealed class PasswordLoginEndpointAdapter : DomainServiceBase, IPasswordLoginEndpoint
{
    private IPasswordLoginService? _service;
    private IPasswordLoginService Service => _service ??= User.Use<IPasswordLoginService>();

    public PasswordLoginEndpointAdapter(IDomainUser user) : base(user) { }

    public Task<TokenResponse> LoginAsync(PasswordLoginRequest request, CancellationToken ct = default)
        => Service.LoginAsync(request, ct);
}

/// <summary>外部 IdP 登录端点适配器。</summary>
[DiContractIgnore]
[GenerateController]
internal sealed class ExternalIdpLoginEndpointAdapter : DomainServiceBase, IExternalIdpLoginEndpoint
{
    private IExternalIdpLoginService? _service;
    private IExternalIdpLoginService Service => _service ??= User.Use<IExternalIdpLoginService>();

    public ExternalIdpLoginEndpointAdapter(IDomainUser user) : base(user) { }

    public Task<TokenResponse> LoginAsync(string channelType, IReadOnlyDictionary<string, string?> parameters, CancellationToken ct = default)
        => Service.LoginAsync(channelType, parameters, ct);
}

/// <summary>外部 IdP 票据 SPA 兑现端点适配器。</summary>
[DiContractIgnore]
[GenerateController]
internal sealed class ExternalTicketLoginEndpointAdapter : DomainServiceBase, IExternalTicketLoginEndpoint
{
    private IExternalTicketLoginService? _service;
    private IExternalTicketLoginService Service => _service ??= User.Use<IExternalTicketLoginService>();

    public ExternalTicketLoginEndpointAdapter(IDomainUser user) : base(user) { }

    public Task<TokenResponse> LoginAsync(ExternalTicketLoginRequest request, CancellationToken ct = default)
        => Service.LoginAsync(request, ct);
}
