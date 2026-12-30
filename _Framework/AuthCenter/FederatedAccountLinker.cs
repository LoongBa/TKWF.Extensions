using System;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 联邦账号映射/建号共享内核（v0.26.0 WP-C §3.2——自 <see cref="FederatedLoginOrchestrator"/> 抽取的单一实现）：
/// <c>FederatedIdentity</c> → 账号解析（UId 直读优先 → 映射复用 → <c>AutoProvision</c> 门控建号 + <c>LinkAsync</c> →
/// 回读 IsEnabled/IsFrozen 守卫）；<see cref="FederatedLoginOrchestrator.LoginAsync"/> 与 <c>FederatedFactor</c> 共用本内核
/// （禁止第二份实现；本内核不签发 token、不写会话/审计）。
/// <para>行为零变：与抽取前 <see cref="FederatedLoginOrchestrator"/> 的解析/守卫/异常码（ACCOUNT_DISABLED / ACCOUNT_FROZEN /
/// ACCOUNT_NOT_PROVISIONED / ACCOUNT_NOT_FOUND / ACCOUNT_CREATE_FAILED）逐条一致。</para>
/// <para>非 DI 注册领域服务（内部内核，由调用方直构传帧内 <see cref="IDomainUser"/>）；领域依赖经 <c>User.Use&lt;T&gt;()</c>
/// 懒加载（DI004 零豁免），构造仅注入非域基础设施（Options / 日志）。</para>
/// </summary>
internal sealed class FederatedAccountLinker : DomainServiceBase
{
    private readonly ILogger _logger;
    private readonly IOptions<AuthCenterOptions> _options;

    private IExternalIdentityService? _map;
    private IExternalIdentityService Map => _map ??= User.Use<IExternalIdentityService>();
    private IAuthAccountService? _accountService;
    private IAuthAccountService AccountService => _accountService ??= User.Use<IAuthAccountService>();
    private IAuthAccountQueryService? _accountQuery;
    private IAuthAccountQueryService AccountQuery => _accountQuery ??= User.Use<IAuthAccountQueryService>();
    private IFreezeStateProvider? _freezeState;
    private IFreezeStateProvider FreezeState => _freezeState ??= User.Use<IFreezeStateProvider>();
    private AuthAccountEntityDataService? _accountDataService;
    private AuthAccountEntityDataService AccountDataService => _accountDataService ??= User.Use<AuthAccountEntityDataService>();

    public FederatedAccountLinker(IDomainUser user, IOptions<AuthCenterOptions> options, ILogger logger) : base(user)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>
    /// 解析联邦身份对应账号（行为镜像抽取前 <c>FederatedLoginOrchestrator.LoginAsync</c> 的解析/守卫段）：
    /// ① UId 直读（非空才查询）命中 → 禁用/冻结守卫后返回；② 未命中/空 → <c>GetByExternalIdAsync</c> 映射复用；
    /// ③ 无映射 → <c>AutoProvision</c> 门控（false 抛 <c>ACCOUNT_NOT_PROVISIONED</c>）建号 + <c>LinkAsync</c>
    /// （唯一约束冲突 catch → 删孤儿账号 + 回读胜者映射）；④ 回读账号并做 IsEnabled/IsFrozen 守卫。
    /// </summary>
    public async Task<AuthAccountEntity> ResolveAccountAsync(FederatedIdentity identity, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(identity);

        // ① UId 直读（P1-1 优先——事件链签发载荷含 UId 时免二次映射；非空才查询——空 UId 直读必 miss）
        if (!string.IsNullOrEmpty(identity.UId))
        {
            var direct = await AccountQuery.GetByUIdAsync(identity.UId, ct);
            if (direct != null)
            {
                // V0.11.0：冻结判定改经 IFreezeStateProvider（多原因冻结行集合）——与原单槽语义等价
                //（原：IsEnabled && !IsFrozenEffective → 签发 / !IsEnabled → DISABLED / 冻结 → FROZEN）。
                if (!direct.IsEnabled)
                    throw new DomainException("ACCOUNT_DISABLED") { ErrorCode = "ACCOUNT_DISABLED" };
                if (await FreezeState.IsFrozenAsync(direct.UId, ct: ct))
                    throw new DomainException("ACCOUNT_FROZEN") { ErrorCode = "ACCOUNT_FROZEN" };
                _logger.LogDebug("联邦登录命中 UId 直读——UId={UId}, ChannelType={ChannelType}", identity.UId, identity.ChannelType);
                return direct;
            }
            // direct null → fallthrough 到映射（P1-1：UId 直读未命中不阻断建号/映射路径）
        }

        // ② 映射：(channel_id, external_user_id) → uid（UId 空或 UId 直读未命中）
        var mapped = await Map.GetByExternalIdAsync(identity.ChannelId, identity.ExternalUserId, ct);
        string uid;
        if (mapped != null)
        {
            uid = mapped.UId;
            _logger.LogDebug("联邦登录命中既有映射——UId={UId}, ChannelId={ChannelId}", uid, identity.ChannelId);
        }
        else
        {
            if (!_options.Value.FederatedProvisioning.AutoProvision)
                throw new DomainException("ACCOUNT_NOT_PROVISIONED") { ErrorCode = "ACCOUNT_NOT_PROVISIONED" };

            // ③ 建号 + LinkAsync（V0.11.0 T6：停写 Phone/AuthLevel——手机号与认证强度由 AuthFactor 承载）
            var created = new AuthAccountEntity
            {
                UId = AccountIdGenerator.NewUId(),
                TokenVersion = 0
            };
            await AccountService.CreateAsync(created, ct);
            try
            {
                await Map.LinkAsync(created.UId, identity.ChannelId, identity.ExternalUserId, operatorName: null, ct);
                uid = created.UId;
                _logger.LogDebug("联邦登录建号 + 建立联邦映射——UId={UId}, ChannelId={ChannelId}", uid, identity.ChannelId);
            }
            catch (AuthenticationException ex) when (ex.Message == IAuthFactorService.FACTOR_ALREADY_BOUND)
            {
                // 并发首登——因素唯一约束兜底：回滚空军账号，回读胜者映射（不留不可登录的孤行）
                _logger.LogDebug(ex, "联邦登录建号并发冲突——回滚空军账号并重读映射（AuthFactor 唯一约束兜底）");
                var orphan = await AccountDataService.GetByUIdAsync(created.UId, ct);
                if (orphan != null) await AccountDataService.EntityDeleteBatchAsync(new[] { orphan.Id }, ct);
                var winner = await Map.GetByExternalIdAsync(identity.ChannelId, identity.ExternalUserId, ct);
                if (winner is null) throw new DomainException("ACCOUNT_CREATE_FAILED") { ErrorCode = "ACCOUNT_CREATE_FAILED" };
                uid = winner.UId;
            }
        }

        // ④ 回读账号（IsEnabled/IsFrozen——建号后走查询门面取持久化字段）
        var account = await AccountQuery.GetByUIdAsync(uid, ct);
        if (account is null)
        {
            _logger.LogWarning("联邦登录编排失败——账号查询返回 null（UId={UId}）", uid);
            throw new DomainException("ACCOUNT_NOT_FOUND") { ErrorCode = "ACCOUNT_NOT_FOUND" };
        }
        if (!account.IsEnabled) throw new DomainException("ACCOUNT_DISABLED") { ErrorCode = "ACCOUNT_DISABLED" };
        if (await FreezeState.IsFrozenAsync(account.UId, ct: ct)) throw new DomainException("ACCOUNT_FROZEN") { ErrorCode = "ACCOUNT_FROZEN" };   // V0.11.0 冻结判定（多原因冻结行集合）
        return account;
    }
}
