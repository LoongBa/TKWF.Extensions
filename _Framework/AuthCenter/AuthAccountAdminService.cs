using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Transactions;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKWF.Ext.Permissions.Abstractions;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心管理端领域门面实现（V0.21.0——委托 SG1 DataService 门面组合；DI004 合规：数据服务/域门面均经
/// <c>User.Use&lt;T&gt;()</c> 懒加载，零构造注入域服务）。
/// <para>权限守卫：每方法首行 <see cref="EnsureAdminAsync"/>——可选 <c>IPermissionChecker</c> 缺失或未授予
/// <c>AuthCenter.Admin</c> → <c>DomainException FORBIDDEN</c>（与 <c>[RequirePermission]</c> 同 ErrorCode/同映射）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class AuthAccountAdminService : DomainServiceBase, IAuthAccountAdminService
{
    private const int MaxTake = 200;
    private const int MaxReasonLength = 50;

    private AuthAccountEntityDataService? _accounts;
    private AuthAccountEntityDataService Accounts => _accounts ??= User.Use<AuthAccountEntityDataService>();
    private UserProfileEntityDataService? _profiles;
    private UserProfileEntityDataService Profiles => _profiles ??= User.Use<UserProfileEntityDataService>();
    private AuthFactorEntityDataService? _factorRows;
    private AuthFactorEntityDataService FactorRows => _factorRows ??= User.Use<AuthFactorEntityDataService>();
    private IAuthFactorService? _factors;
    private IAuthFactorService Factors => _factors ??= User.Use<IAuthFactorService>();
    private ITokenService? _tokens;
    private ITokenService Tokens => _tokens ??= User.Use<ITokenService>();

    public AuthAccountAdminService(IDomainUser user) : base(user) { }

    /// <inheritdoc />
    public async Task<AdminAccountPageDto> ListAccountsAsync(int skip = 0, int take = 20, string? keyword = null, bool? isEnabled = null, CancellationToken ct = default)
    {
        await EnsureAdminAsync(ct);
        if (skip < 0) throw new ArgumentOutOfRangeException(nameof(skip), skip, "skip 必须 >= 0");
        if (take is < 1 or > MaxTake) throw new ArgumentOutOfRangeException(nameof(take), take, $"take 必须在 1..{MaxTake} 之间");
        if (keyword is not null && keyword.Length > 128) throw new ArgumentException("keyword 长度不能超过 128", nameof(keyword));

        var (total, items) = await Accounts.GetAdminPagedAsync(skip, take, keyword, isEnabled, ct);
        return new AdminAccountPageDto(total, items.Select(a => new AdminAccountItemDto(
            a.UId, a.IsEnabled, a.TokenVersion, a.CreateTime, a.UpdateTime)).ToList());
    }

    /// <inheritdoc />
    public async Task<AdminAccountDetailDto?> GetAccountAsync(string uid, CancellationToken ct = default)
    {
        await EnsureAdminAsync(ct);
        RequireUid(uid);
        var account = await Accounts.GetByUIdAsync(uid, ct);
        if (account is null) return null;
        var profile = await Profiles.GetByUIdAsync(uid, ct);
        var authLevel = await Factors.GetAuthLevelAsync(uid, ct);
        var factors = await Factors.ListByUIdAsync(uid, ct);
        return new AdminAccountDetailDto(
            account.UId, account.IsEnabled, account.TokenVersion, account.CreateTime, account.UpdateTime,
            authLevel, profile?.Nickname, profile?.Avatar, profile?.Email,
            factors.Select(ToFactorView).ToList());
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAccountAsync(string uid, CancellationToken ct = default)
    {
        await EnsureAdminAsync(ct);
        RequireUid(uid);
        var account = await Accounts.GetByUIdAsync(uid, ct);
        if (account is null) return false;

        var tm = User.GetOptionalService<ITransactionManager>();
        using var tx = tm is null ? null : await tm.BeginAsync(ct: ct);
        try
        {
            // ① 先撤销全部令牌（黑名单/refresh 撤销/TokenVersion++）——立即失效优先；
            //    v0.28.0 §4.6 撤销联动：删除账号前先以 SubjectDisabled 原因撤销标准面会话与 refresh 族
            //    （先于 TokenService 的 SessionTerminated 联动，原因语义保持 SubjectDisabled）
            await OAuthSubjectRevocation.RevokeAsync(User, uid, RefreshTokenRevokedReason.SubjectDisabled, ct: ct);
            await Tokens.RevokeAllForUserAsync(uid, "admin-delete", ct);
            // ② 删因素行（释放 Identifier 唯一索引——手机号/邮箱可重新绑定；因素事件留痕保留）
            var factorRows = await FactorRows.EntitySelectAsync(f => f.UId == uid, 0, int.MaxValue, null, ct);
            if (factorRows.Count > 0)
                await FactorRows.EntityDeleteBatchAsync(factorRows.Select(f => f.Id), ct);
            // ③ 级联清理身份附属行（防孤儿：资料/冻结/密码历史/重置码/业务映射/refresh 行）
            var profile = await Profiles.GetByUIdAsync(uid, ct);
            if (profile is not null)
                await Profiles.EntityDeleteBatchAsync(new[] { profile.Id }, ct);

            var mapDs = User.Use<PlatformAccountMapEntityDataService>();
            var mapRows = await mapDs.EntitySelectAsync(m => m.PlatformAccountId == uid, 0, int.MaxValue, null, ct);
            if (mapRows.Count > 0)
                await mapDs.EntityDeleteBatchAsync(mapRows.Select(m => m.Id), ct);

            var freezeDs = User.Use<AuthAccountFreezeEntityDataService>();
            var freezeRows = await freezeDs.EntitySelectAsync(f => f.UId == uid, 0, int.MaxValue, null, ct);
            if (freezeRows.Count > 0)
                await freezeDs.EntityDeleteBatchAsync(freezeRows.Select(f => f.Id), ct);

            var historyDs = User.Use<PasswordHistoryEntityDataService>();
            var historyRows = await historyDs.EntitySelectAsync(h => h.UId == uid, 0, int.MaxValue, null, ct);
            if (historyRows.Count > 0)
                await historyDs.EntityDeleteBatchAsync(historyRows.Select(h => h.Id), ct);

            var resetDs = User.Use<PasswordResetCodeEntityDataService>();
            var resetRows = await resetDs.EntitySelectAsync(r => r.UId == uid, 0, int.MaxValue, null, ct);
            if (resetRows.Count > 0)
                await resetDs.EntityDeleteBatchAsync(resetRows.Select(r => r.Id), ct);

            var refreshDs = User.Use<AuthRefreshTokenEntityDataService>();
            var refreshRows = await refreshDs.EntitySelectAsync(r => r.UserId == uid, 0, int.MaxValue, null, ct);
            if (refreshRows.Count > 0)
                await refreshDs.EntityDeleteBatchAsync(refreshRows.Select(r => r.Id), ct);

            // ④ 删账号
            var deleted = await Accounts.AdminDeleteAsync(account.Id, ct);
            // v4.10.234 / A-14：加入式（IsActive=false）scope 也须显式 Commit（否则外层事务 rollback-only）
            if (tx is not null) await tx.CommitAsync(ct);
            return deleted;
        }
        catch
        {
            if (tx is not null) await tx.RollbackAsync(ct);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<int> RevokeTokensAsync(string uid, string? reason = null, CancellationToken ct = default)
    {
        await EnsureAdminAsync(ct);
        RequireUid(uid);
        var effectiveReason = string.IsNullOrWhiteSpace(reason) ? "admin-revoke" : reason.Trim();
        if (effectiveReason.Length > MaxReasonLength)
            throw new ArgumentException($"reason 长度不能超过 {MaxReasonLength}", nameof(reason));
        return await Tokens.RevokeAllForUserAsync(uid, effectiveReason, ct);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AdminFactorViewDto>> ListFactorsAsync(string uid, CancellationToken ct = default)
    {
        await EnsureAdminAsync(ct);
        RequireUid(uid);
        var factors = await Factors.ListByUIdAsync(uid, ct);
        return factors.Select(ToFactorView).ToList();
    }

    /// <inheritdoc />
    public async Task<bool> UnbindFactorAsync(string uid, long factorId, CancellationToken ct = default)
    {
        await EnsureAdminAsync(ct);
        RequireUid(uid);
        if (factorId <= 0) throw new ArgumentOutOfRangeException(nameof(factorId), factorId, "factorId 必须 > 0");
        try
        {
            await Factors.UnbindAsync(uid, factorId, User.UserName, ct);
            return true;
        }
        catch (AuthenticationException ex)
        {
            // 领域业务失败（FACTOR_NOT_FOUND / LAST_FACTOR_CANNOT_UNBIND）转类型化 DomainException（400 + ErrorCode），
            // 防中间件将 AuthenticationException 误映射 401 AUTH_REQUIRED
            throw new DomainException(ex.Message, ex.Message, ex) { ErrorCode = ex.Message };
        }
    }

    private static AdminFactorViewDto ToFactorView(DTOs.AuthFactorEntityDto f)
        => new(f.Id, f.FactorType, f.Identifier, f.State, f.MustChange, f.BoundAt, f.VerifiedAt, f.LastUsedAt, f.SecretUpdatedAt);

    private static void RequireUid(string uid)
    {
        if (string.IsNullOrWhiteSpace(uid))
            throw new ArgumentException("uid 不能为空", nameof(uid));
        if (uid.Length > 128)
            throw new ArgumentException("uid 长度不能超过 128", nameof(uid));
    }

    private async Task EnsureAdminAsync(CancellationToken ct)
    {
        // 生产装配路径：IPermissionChecker 由 Permissions 扩展经 AddConstructibleService 注册——必须经 User.Use<T>() 解析
        // （GetOptionalService 不设 CurrentAopUser → 守卫工厂抛 DomainGuardException → 生产已授权也恒 FORBIDDEN——P1-A）。
        IPermissionChecker checker;
        try
        {
            checker = User.Use<IPermissionChecker>();
        }
        catch (Exception ex) when (ex is DomainGuardException or InvalidOperationException)
        {
            throw new DomainException("认证中心管理权限未启用（Permissions 未装配 / IPermissionChecker 不可用），fail-closed 拒绝")
            {
                ErrorCode = DomainException.ErrorCodes.Forbidden,
            };
        }

        bool granted;
        try
        {
            granted = await checker.IsGrantedAsync(AuthCenterPermissionNames.Admin);
        }
        catch (DomainException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new DomainException($"权限判定异常（{ex.GetType().Name}），fail-closed 拒绝")
            {
                ErrorCode = DomainException.ErrorCodes.Forbidden,
            };
        }

        if (!granted)
            throw new DomainException($"未获得所需权限（All 策略）: {AuthCenterPermissionNames.Admin}")
            {
                ErrorCode = DomainException.ErrorCodes.Forbidden,
            };
    }
}
