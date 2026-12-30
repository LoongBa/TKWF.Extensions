using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 联邦登录共享编排门面实现（V0.10.0 P2-2——自 <see cref="ExternalIdpLoginService"/> 抽取的共享子编排）。
/// <para>编排（P1-1 fallback）：UId 非空 → <see cref="IAuthAccountQueryService.GetByUIdAsync"/> 直读复用；
/// 未命中或 UId 空 → <see cref="IExternalIdentityService.GetByExternalIdAsync"/>(ChannelId, ExternalUserId) 映射复用；
/// 无 → 建号（V0.11.0 T6：<c>FederatedProvisioning.AutoProvision</c> 门控，停写 Phone/AuthLevel）
/// + <see cref="IExternalIdentityService.LinkAsync"/>（因素唯一约束冲突 catch 回滚重查幂等）→
/// 回读账号（IsEnabled/IsFrozen 守卫）→ <see cref="ITokenService.IssueTokenAsync"/>
/// （authType=<c>federated</c> + AuthLevel 经 <see cref="IAuthFactorService.GetAuthLevelAsync"/> 派生 +
/// channel_type=identity.ChannelType——null 不写 claim，P2-3）。B3b 返回 <see cref="TokenResponse"/>——
/// 失败分支（原 LoginResult(false,...)）改抛 <see cref="DomainException"/>（400，ErrorCode = 原 FailReason）。</para>
/// <para>v0.26.0 WP-C §3.2：解析/建号/守卫内核抽取为共享 <see cref="FederatedAccountLinker"/>（与 <c>FederatedFactor</c> 共用，
/// 单一实现；本门面行为/输出零变化）。</para>
/// <para>DI004 铁律：领域服务间调用经基类 <c>User.Use&lt;T&gt;()</c> 懒加载（禁构造注入——签发均为守卫工厂门面，帧内解析）。
/// 注册：<c>AddConstructibleService&lt;IFederatedLoginOrchestrator, FederatedLoginOrchestrator&gt;</c>。
/// <c>[DiContractIgnore]</c>：运行时手写注册，豁免 SG1a DI001 误报。</para>
/// </summary>
[DiContractIgnore]
public sealed class FederatedLoginOrchestrator : DomainServiceBase, IFederatedLoginOrchestrator
{
    private readonly ILogger<FederatedLoginOrchestrator> _logger;
    private readonly IOptions<AuthCenterOptions> _options;

    // DI004 铁律：领域服务经 User.Use<T>() 懒加载（守卫工厂帧内解析）
    private ITokenService? _tokenService;
    private ITokenService TokenService => _tokenService ??= User.Use<ITokenService>();
    private IAuthFactorService? _factors;
    private IAuthFactorService Factors => _factors ??= User.Use<IAuthFactorService>();

    public FederatedLoginOrchestrator(IDomainUser user, ILogger<FederatedLoginOrchestrator> logger,
        IOptions<AuthCenterOptions> options) : base(user)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public async Task<TokenResponse> LoginAsync(FederatedIdentity identity, CancellationToken ct = default)
    {
        // 解析/映射/建号/守卫收敛共享内核（与 FederatedFactor 共用，行为零变）
        var account = await new FederatedAccountLinker(User, _options, _logger).ResolveAccountAsync(identity, ct);
        return await IssueAndBuildAsync(account, identity, ct);
    }

    /// <summary>⑤ 签 token1（authType=federated + channel_type=identity.ChannelType——null 不写 claim，P2-3）
    /// → <see cref="TokenResponse"/>（UserId 取回读实体的持久化 UId——对齐既有编排语义；
    /// P2-1 审核收敛：单参数 account——TokenIssueRequest 与返回值统一用 account.UId，消除冗余 uid 参数）。</summary>
    private async Task<TokenResponse> IssueAndBuildAsync(AuthAccountEntity account, FederatedIdentity identity, CancellationToken ct)
    {
        var authLevel = await Factors.GetAuthLevelAsync(account.UId, ct);
        var token = await TokenService.IssueTokenAsync(new TokenIssueRequest(
            account.UId, AuthTypes.Federated, authLevel, ChannelType: identity.ChannelType), ct);
        _logger.LogDebug("联邦登录成功——UId={UId}, ChannelType={ChannelType}", account.UId, identity.ChannelType);
        return new TokenResponse(token.AccessToken, token.RefreshToken, "Bearer", token.ExpiresIn);
    }
}
