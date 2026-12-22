using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Interception.Filters;

namespace TKWF.Ext.AuthCenter;

/// <summary>短信登录端点契约切片。</summary>
public interface ISmsLoginEndpoint : IDomainService
{
    [AllowAnonymousFlag]
    [ApiExpose(RestRoute = "/login/sms", RestMethod = "POST", AllowAnonymous = true, ExposeGraphQL = false)]
    Task<TokenResponse> LoginAsync(SmsLoginRequest request, CancellationToken ct = default);
}

/// <summary>密码登录端点契约切片。</summary>
public interface IPasswordLoginEndpoint : IDomainService
{
    [AllowAnonymousFlag]
    [ApiExpose(RestRoute = "/login/password", RestMethod = "POST", AllowAnonymous = true)]
    Task<TokenResponse> LoginAsync(PasswordLoginRequest request, CancellationToken ct = default);
}

/// <summary>外部 IdP 登录端点契约切片。</summary>
public interface IExternalIdpLoginEndpoint : IDomainService
{
    [AllowAnonymousFlag]
    [ApiExpose(RestRoute = "/login/external/{channelType}", RestMethod = "POST", AllowAnonymous = true, ExposeGraphQL = false)]
    Task<TokenResponse> LoginAsync(string channelType, IReadOnlyDictionary<string, string?> parameters, CancellationToken ct = default);
}

/// <summary>外部 IdP 票据 SPA 兑现端点契约切片。</summary>
public interface IExternalTicketLoginEndpoint : IDomainService
{
    [AllowAnonymousFlag]
    [ApiExpose(RestRoute = "/login/ticket", RestMethod = "POST", AllowAnonymous = true, ExposeGraphQL = false)]
    Task<TokenResponse> LoginAsync(ExternalTicketLoginRequest request, CancellationToken ct = default);
}
