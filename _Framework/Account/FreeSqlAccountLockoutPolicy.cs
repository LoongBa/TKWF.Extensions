using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.Core.AuthController;
using TKW.Framework.Domain.Interception;

namespace TKWF.Ext.Account
{
    /// <summary>
    /// 账户锁定策略默认实现——<see cref="IAccountLockoutPolicy"/>（主框架 V4.9.45 扩展点）。
    /// <para>V0.6.0 修复：A5 Store-debt cleanup 后 DataService 由 AddService 注册为 throw-factory，
    /// 帧外 GetRequiredService 必抛守卫异常；改经 <see cref="StaticDomainInterceptor.CurrentContext"/>
    /// 的领域用户在 AOP 帧内 <c>Use&lt;AccountLockoutEntityDataService&gt;()</c>（与 DMP 补偿同型）。
    /// 策略永不吞异常——帧外/查询失败外抛，由框架 LoginPipeline 转 503 fail-closed。</para>
    /// </summary>
    internal sealed class FreeSqlAccountLockoutPolicy : IAccountLockoutPolicy
    {
        private readonly AccountOptions _options;
        private readonly ILogger<FreeSqlAccountLockoutPolicy> _logger;

        private AccountLockoutEntityDataService DataService
        {
            get
            {
                var context = StaticDomainInterceptor.CurrentContext
                    ?? throw new InvalidOperationException(
                        "[AccountLockout] 账户锁定策略必须在领域 AOP 帧内调用（StaticDomainInterceptor.CurrentContext 为空）。");
                var user = context.DomainUser ?? throw new InvalidOperationException("[AccountLockout] AOP 帧内 DomainUser 为空。");
                return user.Use<AccountLockoutEntityDataService>();
            }
        }

        public FreeSqlAccountLockoutPolicy(
            IOptions<AccountOptions> options,
            ILogger<FreeSqlAccountLockoutPolicy> logger)
        {
            _options = options?.Value ?? new AccountOptions();
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>
        /// 检查账户是否锁定（LockoutEnd &gt; UtcNow）。
        /// <para>统一 UTC 语义：生产路径 SQLite DateTimeUtcHandler 以 ISO8601 UTC TEXT 往返，
        /// 本地时间比较会把已写入的 UTC 截止时刻误判为已过期（D-008）。</para>
        /// </summary>
        public async Task<bool> IsLockedAsync(string userName, CancellationToken ct = default)
        {
            var record = await DataService.GetByUserNameAsync(userName, ct);
            return record?.LockoutEnd is { } end && end > DateTime.UtcNow;
        }

        /// <summary>登录失败：递增失败计数，超过阈值设置锁定截止时间（默认锁 15 分钟）。</summary>
        public async Task OnFailedLoginAsync(string userName, CancellationToken ct = default)
        {
            var record = await DataService.GetByUserNameAsync(userName, ct)
                ?? new AccountLockoutEntity { UserName = userName };

            record.FailedCount = record.FailedCount + 1;
            record.LastFailedTime = DateTime.UtcNow;

            if (record.FailedCount >= _options.MaxFailedAttempts)
            {
                record.LockoutEnd = DateTime.UtcNow.AddMinutes(_options.DefaultLockoutMinutes);
                _logger.LogWarning("账户已锁定: UserName={UserName}, 失败次数={Count}, 解锁时间={End}",
                    userName, record.FailedCount, record.LockoutEnd);
            }

            await DataService.UpsertAsync(record, ct);
        }

        /// <summary>登录成功：清除失败计数与锁定状态。</summary>
        public async Task OnSuccessfulLoginAsync(string userName, CancellationToken ct = default)
            => await DataService.DeleteByUserNameAsync(userName, ct);

        /// <summary>管理员手动解锁：删除锁定记录（须在领域 AOP 帧内调用）。</summary>
        public async Task UnlockAsync(string userName, CancellationToken ct = default)
            => await DataService.DeleteByUserNameAsync(userName, ct);
    }
}
