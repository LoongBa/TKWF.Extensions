using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Domain;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.Cryptography;
using TKWF.Ext.AuthCenter.DTOs;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 内置密码因子（v0.26.0 WP-C §3.2——<see cref="IAuthenticationMethod"/> 实现，Method = <c>password</c>）。
/// <para>复用共享核 <see cref="PasswordCredentialVerifier"/> + <see cref="ICredentialProtector"/> + <see cref="IAuthFactorService"/> +
/// <see cref="IFreezeStateProvider"/>（与 <see cref="PasswordVerificationService"/> /
/// <see cref="PasswordAuthenticationProvider"/> 同序同码）：identifier 为 UId（<c>u-</c> 前缀直查）或手机号（Sms 因素反查）；
/// 账号缺失/禁用/冻结/未设密/格式/解密/比对不符 → 统一失败；账号不存在时执行 dummy 验算
/// （<see cref="PasswordHasher.VerifyPassword"/> 以目标迭代 <c>DomainOptions.Auth.Pbkdf2Iterations</c> 不短路）。</para>
/// <para>rehash-on-login（§4.5）：成功且 <c>VerifyPlaintextWithUpgrade</c> 给出升级串且
/// <c>LoginInteraction.RehashOnLogin</c>（默认 true）→ 经写核 <c>ICredentialWriteCore.UpgradeHashAsync</c> 写回
/// （best-effort：异常只记 Warning，不影响本次登录成功）+ SecurityLog <c>PasswordHashUpgraded</c>（不记哈希）。</para>
/// <para>不写会话、不写审计、不签发（会话/审计/频控归登录交互服务）；DI004：领域依赖经 <c>User.Use&lt;T&gt;()</c> 懒加载。</para>
/// </summary>
[DiContractIgnore]
internal sealed class PasswordFactor : DomainServiceBase, IAuthenticationMethod
{
    private static readonly IReadOnlyList<string> AmrValues = ["pwd"];

    private readonly ICredentialProtector _credentialProtector;
    private readonly IOptions<DomainOptions> _domainOptions;
    private readonly IOptions<AuthCenterOptions> _authOptions;
    private readonly ILogger<PasswordFactor> _logger;

    private AuthAccountEntityDataService? _accountDataService;
    private AuthAccountEntityDataService AccountDataService => _accountDataService ??= User.Use<AuthAccountEntityDataService>();
    private IAuthFactorService? _factors;
    private IAuthFactorService Factors => _factors ??= User.Use<IAuthFactorService>();
    private IFreezeStateProvider? _freezeState;
    private IFreezeStateProvider FreezeState => _freezeState ??= User.Use<IFreezeStateProvider>();

    public PasswordFactor(
        IDomainUser user,
        ICredentialProtector credentialProtector,
        IOptions<DomainOptions> domainOptions,
        IOptions<AuthCenterOptions> authOptions,
        ILogger<PasswordFactor> logger)
        : base(user)
    {
        _credentialProtector = credentialProtector ?? throw new ArgumentNullException(nameof(credentialProtector));
        _domainOptions = domainOptions ?? throw new ArgumentNullException(nameof(domainOptions));
        _authOptions = authOptions ?? throw new ArgumentNullException(nameof(authOptions));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string Method => AuthTypes.Password;

    /// <inheritdoc />
    public string Acr => AuthCenterAcrValues.PasswordAcr;

    /// <inheritdoc />
    public IReadOnlyList<string> Amr => AmrValues;

    /// <inheritdoc />
    public Task<bool> IsAvailableAsync(CancellationToken ct = default)
        => Task.FromResult(_authOptions.Value.EnabledAuthTypes.Contains(Method, StringComparer.Ordinal));

    /// <inheritdoc />
    public Task<AuthMethodChallenge> ChallengeAsync(AuthMethodChallengeContext context, CancellationToken ct = default)
        => Task.FromResult(new AuthMethodChallenge(null, "verify"));

    /// <inheritdoc />
    public async Task<AuthMethodVerifyResult> VerifyAsync(AuthMethodVerifyContext context, CancellationToken ct = default)
    {
        var identifier = context.Identifier;
        var credential = context.Credential;
        if (string.IsNullOrWhiteSpace(identifier) || string.IsNullOrEmpty(credential))
            return Fail(PasswordVerificationFailureCodes.PasswordRequired);

        var account = await ResolveAccountAsync(identifier, ct);
        if (account is null)
        {
            DummyVerify(credential);
            return Fail(PasswordVerificationFailureCodes.AccountNotFound);
        }
        if (!account.IsEnabled)
            return Fail(PasswordVerificationFailureCodes.AccountDisabled);
        if (await FreezeState.IsFrozenAsync(account.UId, ct: ct))
            return Fail(PasswordVerificationFailureCodes.AccountFrozen);

        var passwordFactor = await FindPasswordFactorAsync(account.UId, ct);
        var secretHash = passwordFactor?.SecretHash;
        if (string.IsNullOrEmpty(secretHash))
            return Fail(PasswordVerificationFailureCodes.PasswordNotSet);

        var targetIterations = _domainOptions.Value.Auth.Pbkdf2Iterations;
        var failure = PasswordCredentialVerifier.VerifyPlaintextWithUpgrade(
            _credentialProtector, secretHash, credential, targetIterations, out var upgradedAssembled);
        if (failure is not null)
            return Fail(failure);

        // rehash-on-login（best-effort；写回只经写核 UpgradeHashAsync——不改 TokenVersion/不追加历史/保留 MustChange）
        if (upgradedAssembled is not null && _authOptions.Value.LoginInteraction.RehashOnLogin)
        {
            var before = PasswordCredentialVerifier.UnprotectAssembled(_credentialProtector, secretHash);
            try
            {
                await User.Use<ICredentialWriteCore>().UpgradeHashAsync(account.UId, upgradedAssembled, ct);
                await WriteSecurityLogAsync(SecurityLogEventTypes.PasswordHashUpgraded, account.UId,
                    $"uid={account.UId}；oldIterations={before.Iterations}；oldSaltBytes={before.SaltLength}；newIterations={targetIterations}；newSaltBytes=16", ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "口令 rehash-on-login 写回失败——不影响本次登录成功（UId={UId}）", account.UId);
            }
        }

        return new AuthMethodVerifyResult(true, account.UId, Acr, AmrValues, MustChangePassword: passwordFactor!.MustChange);
    }

    private async Task<AuthAccountEntity?> ResolveAccountAsync(string identifier, CancellationToken ct)
    {
        if (identifier.StartsWith("u-", StringComparison.Ordinal))
            return await AccountDataService.GetByUIdAsync(identifier, ct);

        var factor = await Factors.GetByPhoneAsync(identifier, ct);
        return factor is null ? null : await AccountDataService.GetByUIdAsync(factor.UId, ct);
    }

    private async Task<AuthFactorEntityDto?> FindPasswordFactorAsync(string uid, CancellationToken ct)
    {
        foreach (var factor in await Factors.ListByUIdAsync(uid, ct))
            if (factor.FactorType == (int)AuthFactorTypes.Password) return factor;
        return null;
    }

    /// <summary>账号不存在时的 dummy 验算（目标迭代取 DomainOptions.Auth.Pbkdf2Iterations，不短路——残余时序差方案 §9 显式承认）。</summary>
    private void DummyVerify(string credential)
    {
        var iterations = _domainOptions.Value.Auth.Pbkdf2Iterations;
        var dummy = $"{iterations}.{Convert.ToBase64String(new byte[16])}.{Convert.ToBase64String(new byte[32])}";
        _ = PasswordHasher.VerifyPassword(credential, dummy);
    }

    private async Task WriteSecurityLogAsync(string eventType, string uid, string detail, CancellationToken ct)
    {
        try
        {
            var store = User.Use<ISecurityLogSink>();
            await store.SaveAsync(new SecurityLogEntry(
                EventType: eventType,
                EventCategory: SecurityLogEventTypes.CategoryAuthentication,
                UserName: uid,
                UserId: null,
                IpAddress: null,
                UserAgent: null,
                Result: SecurityLogEventTypes.ResultSuccess,
                Detail: detail,
                CorrelationId: null), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "PasswordHashUpgraded SecurityLog 直写失败——降级不阻断（UId={UId}）", uid);
        }
    }

    private AuthMethodVerifyResult Fail(string failReason)
        => new(false, null, FailReason: failReason);
}
