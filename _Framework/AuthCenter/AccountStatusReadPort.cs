using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 无 AOP 帧只读账号状态端口实现（v0.31.0，<see cref="IAccountStatusReadPort"/> 接线型 Scoped 实现）。
/// <para>数据面：经 DI 注入框架只读 DAC <see cref="IEntityReadOnlyDAC{TEntity}"/>（<see cref="AuthAccountEntity"/> +
/// <see cref="AuthAccountFreezeEntity"/>；实体无租户/软删列，与 DataService 路径结果等价），只读投影两查；
/// 活跃冻结谓词经 <see cref="AccountFreezePredicates.ForUid"/> 与 <see cref="FreezeService"/> 共享单源。
/// 无域帧、无 User.Use、无 IDomainUser、无写入/频控/审计。</para>
/// </summary>
[DiContractIgnore]
internal sealed class AccountStatusReadPort : IAccountStatusReadPort
{
    private readonly IEntityReadOnlyDAC<AuthAccountEntity> _accounts;
    private readonly IEntityReadOnlyDAC<AuthAccountFreezeEntity> _freezes;

    public AccountStatusReadPort(
        IEntityReadOnlyDAC<AuthAccountEntity> accounts,
        IEntityReadOnlyDAC<AuthAccountFreezeEntity> freezes)
    {
        _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        _freezes = freezes ?? throw new ArgumentNullException(nameof(freezes));
    }

    /// <inheritdoc />
    public async Task<AccountStatus> GetStatusAsync(string uid, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uid);

        var account = await _accounts.FirstOrDefaultAsync(
            _accounts.Query.Where(a => a.UId == uid), ct).ConfigureAwait(false);
        if (account is null)
            return new AccountStatus(Exists: false, IsEnabled: false, IsFrozen: false);

        var now = DateTime.UtcNow;
        var frozenRow = await _freezes.FirstOrDefaultAsync(
            _freezes.Query.Where(AccountFreezePredicates.ForUid(uid, now)), ct).ConfigureAwait(false);

        return new AccountStatus(Exists: true, IsEnabled: account.IsEnabled, IsFrozen: frozenRow is not null);
    }
}
