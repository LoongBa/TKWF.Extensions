using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>刷新令牌端点适配器。</summary>
[DiContractIgnore]
[GenerateController]
internal sealed class TokenRefreshEndpointAdapter : DomainServiceBase, ITokenRefreshEndpoint
{
    private ITokenService? _service;
    private ITokenService Service => _service ??= User.Use<ITokenService>();

    public TokenRefreshEndpointAdapter(IDomainUser user) : base(user) { }

    public Task<TokenResponse> RefreshTokenAsync(RefreshRequest request, CancellationToken ct = default)
        => Service.RefreshTokenAsync(request, ct);
}

/// <summary>登出当前会话端点适配器。</summary>
[DiContractIgnore]
[GenerateController]
internal sealed class TokenLogoutEndpointAdapter : DomainServiceBase, ITokenLogoutEndpoint
{
    private ITokenService? _service;
    private ITokenService Service => _service ??= User.Use<ITokenService>();

    public TokenLogoutEndpointAdapter(IDomainUser user) : base(user) { }

    public Task RevokeCurrentSessionAsync(CancellationToken ct = default)
        => Service.RevokeCurrentSessionAsync(ct);
}

/// <summary>令牌验签快照端点适配器。</summary>
[DiContractIgnore]
[GenerateController]
internal sealed class TokenVerifyEndpointAdapter : DomainServiceBase, ITokenVerifyEndpoint
{
    private ITokenService? _service;
    private ITokenService Service => _service ??= User.Use<ITokenService>();

    public TokenVerifyEndpointAdapter(IDomainUser user) : base(user) { }

    public Task<VerifyResponse> GetCurrentTokenInfoAsync(CancellationToken ct = default)
        => Service.GetCurrentTokenInfoAsync(ct);
}
