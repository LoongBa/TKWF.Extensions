using System;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Transactions;
using TKW.Framework.Utility.Cryptography;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 账号供应门面实现（v0.25.0 WP-E）——进程内单 UoW 幂等供应：建号 + 可选绑手机（Sms 因素）+ 可选服务端哈希初始口令（Password 因素）。
/// <para>流程：输入校验（Uid/Phone/InitialPassword 空白拒绝；口令复杂度经共享核
/// <see cref="PasswordCredentialVerifier.ValidatePasswordPolicyComplexity"/> 开事务前 fail-fast）→ 幂等/冲突前置
/// （Uid 已存在 → <c>ACCOUNT_EXISTS</c>；手机号已绑其他账号 → <c>PHONE_ALREADY_BOUND</c>，均不修改数据）→
/// <see cref="ITransactionManager"/> 单 UoW（缺失时 LogWarning 明示无事务保护，退化为自动提交顺序执行）→
/// <see cref="IAuthAccountService.CreateAsync"/> → <see cref="IAuthFactorService.BindAsync"/>(Sms/Provisioning) →
/// 服务端哈希 <c>{iterations}.{b64salt}.{b64hash}</c>（<see cref="PasswordHasher.HashPassword"/>，迭代数取
/// <c>DomainOptions.Auth.Pbkdf2Iterations</c> 单一来源）→ 拆出 hash/salt 的 hex 调
/// <see cref="IAuthAccountService.SetPasswordAsync(string, string, string, bool, CancellationToken)"/>（复用策略/历史/TokenVersion++/因素绑定）
/// → 显式 CommitAsync（A-14 纪律：加入式 scope 也须显式提交）/异常 RollbackAsync。</para>
/// <para>并发兜底：同 Uid 唯一索引冲突 → <c>ACCOUNT_EXISTS</c>；手机号唯一索引冲突（或 <see cref="IAuthFactorService.BindAsync"/>
/// 已映射的 <c>FACTOR_ALREADY_BOUND</c>）→ <c>PHONE_ALREADY_BOUND</c>；两者均回滚后返回冲突结果，不吞其它异常。
/// 不做冲突后重查：唯一索引语义已确定冲突归属，且唯一冲突后事务在 PG 上已 aborted，重查只会二次失败。</para>
/// <para>DI004：领域服务经基类 <c>User.Use&lt;T&gt;()</c> 懒加载；<c>IOptions&lt;T&gt;</c>/<see cref="ILogger{T}"/> 非域基础设施，
/// 构造注入。注册：<c>AddConstructibleService&lt;IAccountProvisioningService, AccountProvisioningService&gt;()</c>（Account 能力组）。</para>
/// </summary>
[DiContractIgnore]
internal sealed class AccountProvisioningService : DomainServiceBase, IAccountProvisioningService
{
    /// <summary>UId 列上限（<see cref="AuthAccountEntity.UId"/> MaxLength 32——超长在建库前拒绝）。</summary>
    private const int UidMaxLength = 32;

    private readonly IOptions<DomainOptions> _domainOptions;
    private readonly IOptions<AuthCenterOptions> _authOptions;
    private readonly ILogger<AccountProvisioningService> _logger;

    private IAuthAccountService? _accounts;
    private IAuthAccountService Accounts => _accounts ??= User.Use<IAuthAccountService>();
    private IAuthFactorService? _factors;
    private IAuthFactorService Factors => _factors ??= User.Use<IAuthFactorService>();

    public AccountProvisioningService(
        IDomainUser user,
        IOptions<DomainOptions> domainOptions,
        IOptions<AuthCenterOptions> authOptions,
        ILogger<AccountProvisioningService> logger)
        : base(user)
    {
        _domainOptions = domainOptions ?? throw new ArgumentNullException(nameof(domainOptions));
        _authOptions = authOptions ?? throw new ArgumentNullException(nameof(authOptions));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<ProvisionAccountResult> ProvisionAsync(ProvisionAccountRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Uid))
            throw new ArgumentException("Uid 不能为空", nameof(request));
        var uid = request.Uid.Trim();
        if (uid.Length > UidMaxLength)
            throw new ArgumentException($"Uid 长度不能超过 {UidMaxLength}", nameof(request));

        string? phone = null;
        if (request.Phone is not null)
        {
            if (string.IsNullOrWhiteSpace(request.Phone))
                throw new ArgumentException("Phone 提供时不能为空白", nameof(request));
            phone = request.Phone.Trim();
        }

        var initialPassword = request.InitialPassword;
        if (initialPassword is not null)
        {
            if (string.IsNullOrWhiteSpace(initialPassword))
                throw new ArgumentException("InitialPassword 提供时不能为空白", nameof(request));
            // 复杂度策略是纯输入校验——开事务前 fail-fast（不留需要回滚的副作用；Provisioning 与 WP-C 共用共享核）
            PasswordCredentialVerifier.ValidatePasswordPolicyComplexity(_authOptions.Value.PasswordPolicy, initialPassword);
        }

        // 幂等/冲突前置（不修改既有数据——重复调用稳定返回同一冲突结果）
        if (await Accounts.GetByUIdAsync(uid, ct) is not null)
            return new ProvisionAccountResult(false, uid, ConflictReason: AccountProvisioningConflictCodes.AccountExists);
        if (phone is not null)
        {
            var bound = await Factors.GetByPhoneAsync(phone, ct);
            if (bound is not null && !string.Equals(bound.UId, uid, StringComparison.Ordinal))
                return new ProvisionAccountResult(false, uid, ConflictReason: AccountProvisioningConflictCodes.PhoneAlreadyBound);
        }

        var transactionManager = User.GetOptionalService<ITransactionManager>();
        if (transactionManager is null)
            _logger.LogWarning(
                "账号供应未解析到 ITransactionManager——建号/绑手机/设密将以自动提交顺序执行，无事务原子性保护（生产宿主须装配事务管理器；UId={UId}）",
                uid);

        using var scope = transactionManager is null ? null : await transactionManager.BeginAsync(ct: ct);
        try
        {
            var conflict = (string?)null;
            var phoneBound = false;
            var passwordSet = false;
            var now = DateTime.UtcNow;

            // ① 建号
            try
            {
                await Accounts.CreateAsync(new AuthAccountEntity
                {
                    UId = uid,
                    IsEnabled = true,
                    TokenVersion = 0,
                    CreateTime = now,
                    UpdateTime = now,
                }, ct);
            }
            catch (Exception ex) when (IsUniqueConstraintViolation(ex))
            {
                conflict = AccountProvisioningConflictCodes.AccountExists;   // 唯一索引 TKWFIX_AuthAccount_UId 兜底
            }

            // ② 绑手机（Sms 因素——规范化由 IAuthFactorService 单点）
            if (conflict is null && phone is not null)
            {
                try
                {
                    await Factors.BindAsync(uid, AuthFactorTypes.Sms, phone, null, false, AuthFactorSources.Provisioning, ct);
                    phoneBound = true;
                }
                catch (AuthenticationException ex) when (ex.Message == IAuthFactorService.FACTOR_ALREADY_BOUND)
                {
                    conflict = AccountProvisioningConflictCodes.PhoneAlreadyBound;
                }
                catch (Exception ex) when (IsUniqueConstraintViolation(ex))
                {
                    conflict = AccountProvisioningConflictCodes.PhoneAlreadyBound;   // 唯一索引 TKWFIX_AuthFactor_Type_Identifier 兜底
                }
            }

            // ③ 服务端哈希初始口令（D1——不接收预计算客户端哈希）
            if (conflict is null && initialPassword is not null)
            {
                var (hashHex, saltHex) = HashPasswordOnServer(initialPassword);
                // 审计来源如实标注 Provisioning（P2-4——不再把供应写口令记作 Manual）
                var affected = await Accounts.SetPasswordAsync(uid, hashHex, saltHex, request.MustChangePassword, AuthFactorSources.Provisioning, ct);
                if (affected == 0)
                    throw new InvalidOperationException($"账号已创建但初始口令写入未生效（UId={uid}）");
                passwordSet = true;
            }

            if (conflict is not null)
            {
                if (scope is not null) await scope.RollbackAsync(CancellationToken.None);
                return new ProvisionAccountResult(false, uid, ConflictReason: conflict);
            }

            // A-14：加入式（IsActive=false）scope 也须显式 Commit（否则外层事务 rollback-only）
            if (scope is not null) await scope.CommitAsync(ct);
            return new ProvisionAccountResult(true, uid, passwordSet, phoneBound, null);
        }
        catch
        {
            if (scope is not null) await scope.RollbackAsync(CancellationToken.None);   // 取消场景不掩盖原始异常
            throw;
        }
    }

    /// <summary>
    /// 服务端口令哈希（D1）——<see cref="PasswordHasher.HashPassword"/> 产出 <c>{iterations}.{b64salt}.{b64hash}</c>，
    /// 拆出 hash/salt 的 hex 供 <see cref="IAuthAccountService.SetPasswordAsync(string, string, string, bool, CancellationToken)"/>
    /// 按既有组装格式落库（同一格式契约：既有 SecurePassword 记录与本次服务端哈希记录均可经 <see cref="PasswordHasher.VerifyPassword"/> 验证）。
    /// </summary>
    private (string HashHex, string SaltHex) HashPasswordOnServer(string password)
    {
        var iterations = _domainOptions.Value.Auth.Pbkdf2Iterations;   // 单一来源（600000），不硬编码
        var assembled = PasswordHasher.HashPassword(password, iterations);
        var parts = assembled.Split('.', 3);
        if (parts.Length != 3)
            throw new InvalidOperationException("PasswordHasher 输出不符合 {iterations}.{b64salt}.{b64hash} 组装格式");
        return (Convert.ToHexString(Convert.FromBase64String(parts[2])), Convert.ToHexString(Convert.FromBase64String(parts[1])));
    }

    /// <summary>
    /// 判定异常链是否含数据库唯一约束冲突（多方言——对齐 <see cref="AuthFactorService"/> 既有模式）。
    /// </summary>
    private static bool IsUniqueConstraintViolation(Exception ex)
    {
        for (var current = ex; current != null; current = current.InnerException)
        {
            var message = current.Message;
            if (message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)) return true;
            if (message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase)) return true;
            if (message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
