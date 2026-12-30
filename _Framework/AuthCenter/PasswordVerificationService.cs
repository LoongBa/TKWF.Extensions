using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.AuthCenter.DTOs;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 口令校验门面实现（v0.25.0 WP-E）——服务端校验明文口令，<b>不</b>暴露存储格式、<b>不</b>做频控/审计/令牌签发。
/// <para>流程：空白输入 → <c>PASSWORD_REQUIRED</c>（不在异常泄露信息）→ <see cref="IAuthAccountQueryService.GetByUIdAsync"/>
/// （缺失 <c>ACCOUNT_NOT_FOUND</c>；<c>!IsEnabled</c> → <c>ACCOUNT_DISABLED</c>）→ <see cref="IFreezeStateProvider.IsFrozenAsync"/>
/// （<c>ACCOUNT_FROZEN</c>）→ 密码因素（缺失/空 SecretHash → <c>PASSWORD_NOT_SET</c>）→ 共享核
/// <see cref="PasswordCredentialVerifier.VerifyPlaintext"/>（解保护 + 组装格式全量预检 + <c>PasswordHasher.VerifyPassword</c>）。</para>
/// <para>纯读写分离：只读账号/因素/冻结状态，不修改任何行、不递增 TokenVersion（只读语义由单测锁定）。</para>
/// <para>DI004：领域依赖经基类 <c>User.Use&lt;T&gt;()</c> 懒加载；<see cref="ICredentialProtector"/>/<see cref="ILogger{T}"/>
/// 为非域基础设施，构造注入（对齐 <see cref="PasswordAuthenticationProvider"/> 先例）。
/// 注册：<c>AddConstructibleService&lt;IPasswordVerificationService, PasswordVerificationService&gt;()</c>（Account 能力组）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class PasswordVerificationService : DomainServiceBase, IPasswordVerificationService
{
    private readonly ICredentialProtector _credentialProtector;
    private readonly ILogger<PasswordVerificationService> _logger;

    private IAuthAccountQueryService? _accounts;
    private IAuthAccountQueryService Accounts => _accounts ??= User.Use<IAuthAccountQueryService>();
    private IAuthFactorService? _factors;
    private IAuthFactorService Factors => _factors ??= User.Use<IAuthFactorService>();
    private IFreezeStateProvider? _freezeState;
    private IFreezeStateProvider FreezeState => _freezeState ??= User.Use<IFreezeStateProvider>();

    public PasswordVerificationService(
        IDomainUser user,
        ICredentialProtector credentialProtector,
        ILogger<PasswordVerificationService> logger)
        : base(user)
    {
        _credentialProtector = credentialProtector ?? throw new ArgumentNullException(nameof(credentialProtector));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<PasswordVerificationResult> VerifyAsync(string uid, string password, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(uid) || string.IsNullOrWhiteSpace(password))
            return new PasswordVerificationResult(false, PasswordVerificationFailureCodes.PasswordRequired);

        var account = await Accounts.GetByUIdAsync(uid, ct);
        if (account is null)
            return new PasswordVerificationResult(false, PasswordVerificationFailureCodes.AccountNotFound);
        if (!account.IsEnabled)
            return new PasswordVerificationResult(false, PasswordVerificationFailureCodes.AccountDisabled);
        if (await FreezeState.IsFrozenAsync(account.UId, ct: ct))
            return new PasswordVerificationResult(false, PasswordVerificationFailureCodes.AccountFrozen);

        var passwordFactor = await FindPasswordFactorAsync(account.UId, ct);
        var secretHash = passwordFactor?.SecretHash;
        if (string.IsNullOrEmpty(secretHash))
            return new PasswordVerificationResult(false, PasswordVerificationFailureCodes.PasswordNotSet);

        var failure = PasswordCredentialVerifier.VerifyPlaintext(_credentialProtector, secretHash, password);
        if (failure is not null)
        {
            _logger.LogDebug("口令校验未通过——{FailureCode}（UId={UId}）", failure, account.UId);
            return new PasswordVerificationResult(false, failure);
        }

        _logger.LogDebug("口令校验通过——UId={UId}（MustChange={MustChange}）", account.UId, passwordFactor!.MustChange);
        return new PasswordVerificationResult(true, null);
    }

    /// <summary>取账号的 Password 因素（Password 标识恒为 UId——一账号一密码）。</summary>
    private async Task<AuthFactorEntityDto?> FindPasswordFactorAsync(string uid, CancellationToken ct)
    {
        foreach (var factor in await Factors.ListByUIdAsync(uid, ct))
            if (factor.FactorType == (int)AuthFactorTypes.Password) return factor;
        return null;
    }
}
