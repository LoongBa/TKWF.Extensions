using System;
using System.Collections.Generic;
using System.Linq;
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
/// 内置联邦因子（v0.26.0 WP-C §3.2——<see cref="IAuthenticationMethod"/> 实现，Method = <c>federated</c>）。
/// <para>Challenge 无状态（<c>NextAction="verify"</c>；外部 IdP 跳转由登录 UI 按既有 Federation 入口发起，AuthCenter 不构造授权 URL）；
/// Verify 经 <c>parameters</c> 的 <c>channelType</c> + <c>channel_id</c>（缺任一 → 内部 <c>INVALID_REQUEST</c>）委托
/// <see cref="IExternalIdpAuthenticator"/>（<c>AuthenticateAsync</c>），成功后复用共享内核 <see cref="FederatedAccountLinker"/> 解析/按
/// <c>AutoProvision</c> 建号（<b>不调用</b> <c>IFederatedLoginOrchestrator.LoginAsync</c>——该门面会签旧 token）；
/// <see cref="IExternalIdpAuthenticator"/> 未装配或 Method 不在 EnabledAuthTypes → <see cref="IsAvailableAsync"/> = false。</para>
/// </summary>
[DiContractIgnore]
internal sealed class FederatedFactor : DomainServiceBase, IAuthenticationMethod
{
    private const string ChannelTypeKey = "channelType";
    private const string ChannelIdKey = "channel_id";

    private static readonly IReadOnlyList<string> AmrValues = ["swk"];

    private readonly IOptions<AuthCenterOptions> _options;
    private readonly ILogger<FederatedFactor> _logger;

    public FederatedFactor(IDomainUser user, IOptions<AuthCenterOptions> options, ILogger<FederatedFactor> logger) : base(user)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string Method => AuthTypes.Federated;

    /// <inheritdoc />
    public string Acr => AuthCenterAcrValues.Federated;

    /// <inheritdoc />
    public IReadOnlyList<string> Amr => AmrValues;

    /// <inheritdoc />
    public Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        if (!_options.Value.EnabledAuthTypes.Contains(Method, StringComparer.Ordinal))
            return Task.FromResult(false);
        try
        {
            _ = User.Use<IExternalIdpAuthenticator>();
            return Task.FromResult(true);
        }
        catch (InvalidOperationException)
        {
            // 领域守卫异常 / Federation 未装配（IExternalIdpAuthenticator 未注册）——不列出、不受理（fail-closed）
            return Task.FromResult(false);
        }
    }

    /// <inheritdoc />
    public Task<AuthMethodChallenge> ChallengeAsync(AuthMethodChallengeContext context, CancellationToken ct = default)
        => Task.FromResult(new AuthMethodChallenge(null, "verify"));

    /// <inheritdoc />
    public async Task<AuthMethodVerifyResult> VerifyAsync(AuthMethodVerifyContext context, CancellationToken ct = default)
    {
        var parameters = context.Parameters;
        if (parameters is null
            || !parameters.TryGetValue(ChannelTypeKey, out var channelType) || string.IsNullOrWhiteSpace(channelType)
            || !parameters.TryGetValue(ChannelIdKey, out var channelId) || string.IsNullOrWhiteSpace(channelId))
            return Fail("INVALID_REQUEST");

        IExternalIdpAuthenticator authenticator;
        try
        {
            authenticator = User.Use<IExternalIdpAuthenticator>();
        }
        catch (InvalidOperationException)
        {
            return Fail("EXTERNAL_IDP_NOT_CONFIGURED");
        }

        var auth = await authenticator.AuthenticateAsync(channelType!, parameters, ct);
        if (!auth.Success || string.IsNullOrEmpty(auth.ExternalUserId))
        {
            _logger.LogDebug("联邦因子外部 IdP 认证失败——{FailReason}（ChannelType={ChannelType}）", auth.FailReason, channelType);
            return Fail(auth.FailReason ?? "INVALID_CREDENTIALS");
        }

        var identity = new FederatedIdentity(
            UId: string.Empty,
            ChannelId: channelId!,
            ExternalUserId: auth.ExternalUserId!,
            ChannelType: channelType,
            AuthLevel: auth.AuthLevel);

        try
        {
            var account = await new FederatedAccountLinker(User, _options, _logger).ResolveAccountAsync(identity, ct);
            return new AuthMethodVerifyResult(true, account.UId, Acr, AmrValues);
        }
        catch (DomainException ex)
        {
            _logger.LogDebug(ex, "联邦因子账号解析失败——{ErrorCode}", ex.ErrorCode ?? ex.Message);
            return Fail(ex.ErrorCode ?? ex.Message ?? "INVALID_CREDENTIALS");
        }
    }

    private static AuthMethodVerifyResult Fail(string failReason)
        => new(false, null, FailReason: failReason);
}
