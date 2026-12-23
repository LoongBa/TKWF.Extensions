using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>认证中心管理端 API 端点适配器（V0.21.0——公开 sealed，经 MapGenerated 生成端点；转发领域门面）。</summary>
[DiContractIgnore]
[GenerateController]
public sealed class AdminAccountsEndpointAdapter : DomainServiceBase, IAdminAccountsEndpoint
{
    private IAuthAccountAdminService? _service;
    private IAuthAccountAdminService Service => _service ??= User.Use<IAuthAccountAdminService>();

    public AdminAccountsEndpointAdapter(IDomainUser user) : base(user) { }

    public Task<AdminAccountPageDto> ListAccountsAsync(
        int skip = 0, int take = 20, string? keyword = null, bool? isEnabled = null, CancellationToken ct = default)
        => Service.ListAccountsAsync(skip, take, keyword, isEnabled, ct);

    public Task<AdminAccountDetailDto?> GetAccountAsync(string uid, CancellationToken ct = default)
        => Service.GetAccountAsync(uid, ct);

    public Task<bool> DeleteAccountAsync(string uid, CancellationToken ct = default)
        => Service.DeleteAccountAsync(uid, ct);

    public Task<int> RevokeTokensAsync(string uid, AdminRevokeTokensRequest request, CancellationToken ct = default)
        => Service.RevokeTokensAsync(uid, request?.Reason, ct);

    public Task<IReadOnlyList<AdminFactorViewDto>> ListFactorsAsync(string uid, CancellationToken ct = default)
        => Service.ListFactorsAsync(uid, ct);

    public Task<bool> UnbindFactorAsync(string uid, long factorId, CancellationToken ct = default)
        => Service.UnbindFactorAsync(uid, factorId, ct);
}
