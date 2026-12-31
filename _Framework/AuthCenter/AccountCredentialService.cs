using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Domain;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.Cryptography;
using TKWF.Ext.AuditLogging;
using TKWF.Ext.AuthCenter.DTOs;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 内部写核接口（v0.26.0 WP-C §4.3——主包 internal，不进 Abstractions / 不进 API 基线）：
/// 唯一允许写 Password 因素 <c>SecretHash</c> 的实现面，供 <see cref="IAccountCredentialService"/>、
/// <see cref="PasswordFactor"/>（rehash-on-login）与 <see cref="IAuthAccountService"/>（B-014 过渡面）委托。
/// </summary>
internal interface ICredentialWriteCore : IDomainService
{
    /// <summary>明文写核（SetPassword / ChangePassword / Provisioning 共用唯一实现）。</summary>
    Task<CredentialWriteResult> WritePlaintextAsync(string uid, string plaintext, bool mustChange, AuthFactorSources source, string? actorUid, CancellationToken ct);

    /// <summary>预哈希恢复写核（RestorePasswordHashAsync 唯一实现）。</summary>
    Task<CredentialWriteResult> WritePreHashedAsync(string uid, string assembledHash, bool mustChange, AuthFactorSources source, string? actorUid, CancellationToken ct);

    /// <summary>SecurePassword 过渡写核（IAuthAccountService.SetPasswordAsync(clientHash…)/ChangePasswordAsync 内部委托；B-014 过渡）。</summary>
    Task<int> WriteLegacyClientHashAsync(string uid, string newClientHashHex, string saltHex, bool mustChange, AuthFactorSources source, CancellationToken ct);

    /// <summary>rehash-on-login 唯一写回路径（不追加历史、不递增 TokenVersion、保留 MustChange）。</summary>
    Task UpgradeHashAsync(string uid, string newAssembledHash, CancellationToken ct);
}

/// <summary>
/// 账号凭据（口令）单一服务端写核（v0.26.0 WP-C §4.3 / D1）——<see cref="IAccountCredentialService"/> 与
/// <see cref="ICredentialWriteCore"/> 同一实现（<c>AddConstructibleService</c> 双注册）。
/// <para>语义：服务端明文哈希（<see cref="PasswordHasher"/> + <c>DomainOptions.Auth.Pbkdf2Iterations</c> 单一来源）/
/// 策略复杂度 + 历史防重用 + 历史追加与裁剪 / 预哈希恢复格式白名单（零明文、零入库非法、记历史、TokenVersion 语义）/
/// 因素落库经 <see cref="IAuthFactorService"/>（Bind/Reset；Reset 显式 <c>incrementTokenVersion</c>）/
/// rehash-on-login 经 <see cref="UpgradeHashAsync"/>（唯一写回路径）。</para>
/// <para>审计：SecurityLog 直写（<c>ISecurityLogSink</c> 最佳努力，失败降级日志）/ 业务审计 <see cref="IBusinessAuditWriter"/>
/// 可用性经 <c>User.GetOptionalService&lt;IBusinessAuditWriterAvailability&gt;()</c> 投影判定，装配后经 <c>User.Use&lt;IBusinessAuditWriter&gt;()</c> 解析（v0.11.0 IBusinessAuditWriter : IDomainService）；未装配跳过，装配时 <c>SaveStrictAsync</c> 失败即传播并由调用方 UoW 回滚——不记哈希/盐/明文。</para>
/// <para>DI004：领域依赖经基类 <c>User.Use&lt;T&gt;()</c> 懒加载；构造仅注入非域基础设施（Options / 保护器 / 时间源 / 日志）。
/// <c>[DiContractIgnore]</c>：运行时手写注册，豁免 SG1a DI001 误报。</para>
/// </summary>
[DiContractIgnore]
internal sealed class AccountCredentialService : DomainServiceBase, IAccountCredentialService, ICredentialWriteCore
{
    private const string WriteLegacyHashLengthInvalid = "PASSWORD_HASH_LENGTH_INVALID";

    private readonly IOptions<DomainOptions> _domainOptions;
    private readonly IOptions<AuthCenterOptions> _authOptions;
    private readonly ICredentialProtector _credentialProtector;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AccountCredentialService> _logger;

    private AuthAccountEntityDataService? _accountDataService;
    private AuthAccountEntityDataService AccountDataService => _accountDataService ??= User.Use<AuthAccountEntityDataService>();
    private IAuthFactorService? _factors;
    private IAuthFactorService Factors => _factors ??= User.Use<IAuthFactorService>();
    private IAuthAccountService? _accounts;
    private IAuthAccountService Accounts => _accounts ??= User.Use<IAuthAccountService>();
    private PasswordHistoryEntityDataService? _historyDataService;
    private PasswordHistoryEntityDataService HistoryDataService => _historyDataService ??= User.Use<PasswordHistoryEntityDataService>();

    public AccountCredentialService(
        IDomainUser user,
        IOptions<DomainOptions> domainOptions,
        IOptions<AuthCenterOptions> authOptions,
        ICredentialProtector credentialProtector,
        ILogger<AccountCredentialService> logger,
        TimeProvider? timeProvider = null)
        : base(user)
    {
        _domainOptions = domainOptions ?? throw new ArgumentNullException(nameof(domainOptions));
        _authOptions = authOptions ?? throw new ArgumentNullException(nameof(authOptions));
        _credentialProtector = credentialProtector ?? throw new ArgumentNullException(nameof(credentialProtector));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    // ── IAccountCredentialService ──

    /// <inheritdoc />
    public Task<CredentialWriteResult> SetPasswordAsync(SetPasswordRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return WritePlaintextAsync(request.Uid, request.NewPassword, request.MustChangePassword, request.Source, request.ActorUid, ct);
    }

    /// <inheritdoc />
    public async Task<CredentialWriteResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var uid = request.Uid;

        if (string.IsNullOrWhiteSpace(request.NewPassword))
            return new CredentialWriteResult(false, CredentialWriteFailureCodes.PasswordRequired);

        if (await AccountDataService.GetByUIdAsync(uid, ct) is null)
            return new CredentialWriteResult(false, CredentialWriteFailureCodes.AccountNotFound);

        var passwordFactor = await FindPasswordFactorAsync(uid, ct);
        if (passwordFactor is null || string.IsNullOrEmpty(passwordFactor.SecretHash))
            return new CredentialWriteResult(false, CredentialWriteFailureCodes.PasswordNotSet);

        // 验旧：失败一律 PASSWORD_MISMATCH（不暴露细码）
        var failure = PasswordCredentialVerifier.VerifyPlaintext(_credentialProtector, passwordFactor.SecretHash, request.CurrentPassword);
        if (failure is not null)
            return new CredentialWriteResult(false, CredentialWriteFailureCodes.PasswordMismatch);

        return await WritePlaintextAsync(uid, request.NewPassword, false, AuthFactorSources.Manual, request.ActorUid, ct);
    }

    /// <inheritdoc />
    public Task<CredentialWriteResult> RestorePasswordHashAsync(RestorePasswordHashRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return WritePreHashedAsync(request.Uid, request.AssembledHash, request.MustChangePassword, request.Source, request.ActorUid, ct);
    }

    // ── ICredentialWriteCore ──

    /// <inheritdoc />
    public async Task<CredentialWriteResult> WritePlaintextAsync(
        string uid, string plaintext, bool mustChange, AuthFactorSources source, string? actorUid, CancellationToken ct)
    {
        // ① 输入与复杂度策略（EnforcePolicy=false 跳过复杂度/历史，但仍记历史）
        if (string.IsNullOrWhiteSpace(plaintext))
            return new CredentialWriteResult(false, CredentialWriteFailureCodes.PasswordRequired);

        var policy = _authOptions.Value.PasswordPolicy;
        if (policy.EnforcePolicy)
        {
            try
            {
                PasswordCredentialVerifier.ValidatePasswordPolicyComplexity(policy, plaintext);
            }
            catch (System.Security.Authentication.AuthenticationException)
            {
                return new CredentialWriteResult(false, CredentialWriteFailureCodes.PasswordPolicyViolation);
            }
        }

        // ② 账号存在性
        if (await AccountDataService.GetByUIdAsync(uid, ct) is null)
            return new CredentialWriteResult(false, CredentialWriteFailureCodes.AccountNotFound);

        // ③ 服务端 PBKDF2 哈希（迭代数取 DomainOptions.Auth.Pbkdf2Iterations 单一来源）
        var iterations = _domainOptions.Value.Auth.Pbkdf2Iterations;
        var assembled = PasswordHasher.HashPassword(plaintext, iterations);

        // ④ 历史防重用（EnforcePolicy=false 跳过）——服务端随机盐下须用历史条目自身盐验证明文（不能比较新组装 hash 段）
        if (policy.EnforcePolicy && await IsReusedPlaintextHistoryAsync(uid, plaintext, policy, ct))
            return new CredentialWriteResult(false, CredentialWriteFailureCodes.PasswordReuseRejected);

        // ⑤ 保护落库 blob → ⑥ 因素写（Bind/Reset；TokenVersion++ 恰一次）
        var protectedBlob = _credentialProtector.Protect(Encoding.UTF8.GetBytes(assembled));
        await WritePasswordFactorAsync(uid, protectedBlob, mustChange, source, incrementTokenVersion: true, ct);

        // ⑦ 历史追加 + 裁剪
        await AppendHistoryAndTrimAsync(uid, assembled, ct);

        // ⑧ 审计（SecurityLog 最佳努力 + 可空业务审计严格）
        await WriteSecurityLogAsync(SecurityLogEventTypes.PasswordChange, uid,
            $"uid={uid}；source={source}；mustChange={mustChange}；tokenVersionBumped=true", ct);
        await WriteBusinessAuditAsync(uid, actorUid, "PasswordChange", new Dictionary<string, object?>
        {
            ["source"] = source.ToString(),
            ["mustChange"] = mustChange,
            ["tokenVersionBumped"] = true,
        }, ct);

        return new CredentialWriteResult(true);
    }

    /// <inheritdoc />
    public async Task<CredentialWriteResult> WritePreHashedAsync(
        string uid, string assembledHash, bool mustChange, AuthFactorSources source, string? actorUid, CancellationToken ct)
    {
        // ① 来源白名单：仅 Migration（WP-D 导入）或 Provisioning（供应预哈希）
        if (source is not (AuthFactorSources.Migration or AuthFactorSources.Provisioning))
            return new CredentialWriteResult(false, CredentialWriteFailureCodes.InvalidSource);

        // ② 格式白名单（零入库非法）：3 段；iterations ∈ [100k, 5M]；盐 16/32B；hash 32B；严格 base64
        if (string.IsNullOrEmpty(assembledHash)
            || !PasswordCredentialVerifier.TryDecodeAssembled(assembledHash, out _, out _, out _))
            return new CredentialWriteResult(false, CredentialWriteFailureCodes.PasswordHashFormatInvalid);

        // ③ 账号存在性
        if (await AccountDataService.GetByUIdAsync(uid, ct) is null)
            return new CredentialWriteResult(false, CredentialWriteFailureCodes.AccountNotFound);

        // ④ 落库（保留组装格式不变，经保护器 AES-GCM）→ 因素写
        //    TokenVersion：默认不变；MustChangePassword=true 时恰递增一次（Reset 显式 incrementTokenVersion=mustChange）
        var protectedBlob = _credentialProtector.Protect(Encoding.UTF8.GetBytes(assembledHash));
        await WritePasswordFactorAsync(uid, protectedBlob, mustChange, source, incrementTokenVersion: mustChange, ct);

        // ⑤ 恒追加历史 + 裁剪（导入口令不可复用为新口令）
        await AppendHistoryAndTrimAsync(uid, assembledHash, ct);

        // ⑥ 审计：SecurityLog PasswordRestored + 可空业务审计（装配时 SaveStrictAsync 失败即传播；不记哈希/盐）
        var tokenVersionBumped = mustChange;
        await WriteSecurityLogAsync(SecurityLogEventTypes.PasswordRestored, uid,
            $"uid={uid}；source={source}；mustChange={mustChange}；tokenVersionBumped={tokenVersionBumped}", ct);
        await WriteBusinessAuditAsync(uid, actorUid, "PasswordRestored", new Dictionary<string, object?>
        {
            ["source"] = source.ToString(),
            ["mustChange"] = mustChange,
            ["tokenVersionBumped"] = tokenVersionBumped,
        }, ct);

        return new CredentialWriteResult(true);
    }

    /// <inheritdoc />
    public async Task<int> WriteLegacyClientHashAsync(
        string uid, string newClientHashHex, string saltHex, bool mustChange, AuthFactorSources source, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(newClientHashHex) || string.IsNullOrEmpty(saltHex))
            throw new ArgumentException("PASSWORD_CREDENTIALS_REQUIRED", nameof(newClientHashHex));

        if (await AccountDataService.GetByUIdAsync(uid, ct) is null)
            return 0;   // 影响行数 0 = UId 不存在

        var iterations = _domainOptions.Value.Auth.Pbkdf2Iterations;
        var clientHashBytes = Convert.FromHexString(newClientHashHex);
        if (clientHashBytes.Length != 32)
            throw new ArgumentException(WriteLegacyHashLengthInvalid, nameof(newClientHashHex));
        var saltBytes = Convert.FromHexString(saltHex);
        var assembled = $"{iterations}.{Convert.ToBase64String(saltBytes)}.{Convert.ToBase64String(clientHashBytes)}";

        var policy = _authOptions.Value.PasswordPolicy;
        if (policy.EnforcePolicy && await IsReusedHistoryAsync(uid, assembled, policy, ct))
            throw new System.Security.Authentication.AuthenticationException(CredentialWriteFailureCodes.PasswordReuseRejected);

        var protectedBlob = _credentialProtector.Protect(Encoding.UTF8.GetBytes(assembled));
        await WritePasswordFactorAsync(uid, protectedBlob, mustChange, source, incrementTokenVersion: true, ct);
        await AppendHistoryAndTrimAsync(uid, assembled, ct);

        await WriteSecurityLogAsync(SecurityLogEventTypes.PasswordChange, uid,
            $"uid={uid}；source={source}；mustChange={mustChange}；tokenVersionBumped=true", ct);
        return 1;
    }

    /// <inheritdoc />
    public async Task UpgradeHashAsync(string uid, string newAssembledHash, CancellationToken ct)
    {
        var factor = await FindPasswordFactorEntityAsync(uid, ct);
        if (factor is null) return;

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        factor.SecretHash = _credentialProtector.Protect(Encoding.UTF8.GetBytes(newAssembledHash));
        factor.SecretUpdatedAt = now;
        factor.UpdateTime = now;
        await User.Use<AuthFactorEntityDataService>().EntityUpdateAsync(factor, ct);
        // 不追加历史、不递增 TokenVersion、保留 MustChange（rehash-on-login 语义）
    }

    // ── 内部辅助 ──

    /// <summary>因素写：无 Password 因素 → Bind +（需要时）TokenVersion++；既有 → Reset（显式 incrementTokenVersion）。</summary>
    private async Task WritePasswordFactorAsync(
        string uid, string protectedBlob, bool mustChange, AuthFactorSources source, bool incrementTokenVersion, CancellationToken ct)
    {
        var existing = await FindPasswordFactorAsync(uid, ct);
        if (existing is null)
        {
            await Factors.BindAsync(uid, AuthFactorTypes.Password, uid, protectedBlob, mustChange, source, ct);
            if (incrementTokenVersion)
                await Accounts.IncrementTokenVersionAsync(uid, ct);
        }
        else
        {
            await Factors.ResetAsync(uid, existing.Id, protectedBlob, mustChange, source, ct, incrementTokenVersion);
        }
    }

    private async Task<AuthFactorEntityDto?> FindPasswordFactorAsync(string uid, CancellationToken ct)
    {
        foreach (var factor in await Factors.ListByUIdAsync(uid, ct))
            if (factor.FactorType == (int)AuthFactorTypes.Password) return factor;
        return null;
    }

    private async Task<AuthFactorEntity?> FindPasswordFactorEntityAsync(string uid, CancellationToken ct)
        => await User.Use<AuthFactorEntityDataService>().EntityGetAsync(
            f => f.UId == uid && f.FactorType == (int)AuthFactorTypes.Password, ct);

    /// <summary>历史防重用（明文路径）：用每条历史组装格式自身迭代数/盐验证明文（随机盐下 hash 段不可直接比对；畸形历史跳过）。</summary>
    private async Task<bool> IsReusedPlaintextHistoryAsync(string uid, string plaintext, PasswordPolicyOptions policy, CancellationToken ct)
    {
        var recent = await HistoryDataService.GetRecentAsync(uid, Math.Max(policy.HistoryRetentionCount, 1), ct);
        foreach (var hist in recent)
        {
            try
            {
                if (PasswordHasher.VerifyPassword(plaintext, hist.ClientHash))
                    return true;
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                // 历史行畸形跳过（不因历史脏数据阻断正常改密）
            }
        }
        return false;
    }

    /// <summary>历史防重用比对（legacy clientHash 路径：b64hash 段 FixedTimeEquals；历史行畸形跳过）。</summary>
    private async Task<bool> IsReusedHistoryAsync(string uid, string assembled, PasswordPolicyOptions policy, CancellationToken ct)
    {
        var recent = await HistoryDataService.GetRecentAsync(uid, Math.Max(policy.HistoryRetentionCount, 1), ct);
        foreach (var hist in recent)
        {
            if (SameHashSegment(assembled, hist.ClientHash))
                return true;
        }
        return false;
    }

    private static bool SameHashSegment(string assembledA, string assembledB)
    {
        var partsA = assembledA.Split('.', 3);
        var partsB = assembledB.Split('.', 3);
        if (partsA.Length != 3 || partsB.Length != 3) return false;
        try
        {
            var a = Convert.FromBase64String(partsA[2]);
            var b = Convert.FromBase64String(partsB[2]);
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>历史追加（只增表）+ 裁剪（保留最近 <c>max(HistoryRetentionCount,1)</c> 代，按 Id 降序偏移批删）。</summary>
    private async Task AppendHistoryAndTrimAsync(string uid, string assembled, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        await HistoryDataService.EntityCreateAsync(new PasswordHistoryEntity
        {
            UId = uid,
            ClientHash = assembled,
            CreateTime = now,
        }, ct);

        var keep = Math.Max(_authOptions.Value.PasswordPolicy.HistoryRetentionCount, 1);
        var recent = await HistoryDataService.EntitySelectAsync(
            h => h.UId == uid, 0, keep + 1, q => q.OrderByDescending(h => h.Id), ct);
        if (recent.Count <= keep) return;

        var cutoffId = recent[keep].Id;
        while (true)
        {
            var stale = await HistoryDataService.EntitySelectAsync(
                h => h.UId == uid && h.Id <= cutoffId,
                0, 100,
                q => q.OrderByDescending(h => h.Id), ct);
            if (stale.Count == 0) break;
            await HistoryDataService.EntityDeleteBatchAsync(stale.Select(h => h.Id), ct);
        }
    }

    /// <summary>SecurityLog 直写（最佳努力：失败降级日志不阻断写核；不记哈希/盐/明文）。</summary>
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
            _logger.LogWarning(ex, "口令写核 SecurityLog 直写失败——降级不阻断（EventType={EventType}, UId={UId}）", eventType, uid);
        }
    }

    /// <summary>可空业务审计（可用性经非守卫投影 <see cref="IBusinessAuditWriterAvailability"/> 判定；装配后经
    /// <c>User.Use&lt;IBusinessAuditWriter&gt;()</c> 解析——守卫工厂不得裸 DI 解析；严格写入失败即传播）。</summary>
    private async Task WriteBusinessAuditAsync(
        string uid, string? actorUid, string actionType, IReadOnlyDictionary<string, object?> attributes, CancellationToken ct)
    {
        if (User.GetOptionalService<IBusinessAuditWriterAvailability>() is null) return;
        var writer = User.Use<IBusinessAuditWriter>();

        var entry = new BusinessAuditEntry(
            Actor: AuditActor.User(string.IsNullOrWhiteSpace(actorUid) ? uid : actorUid),
            Target: new AuditTarget("AuthAccount", uid),
            ActionType: actionType,
            ExecutionTime: _timeProvider.GetUtcNow(),
            Attributes: attributes);
        await writer.SaveStrictAsync(entry, ct);
    }
}
