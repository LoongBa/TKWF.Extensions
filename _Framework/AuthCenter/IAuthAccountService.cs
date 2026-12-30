using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Domain;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKWF.Ext.AuthCenter.DTOs;

namespace TKWF.Ext.AuthCenter;

/// <summary>账号管理服务——对外写契约（DMP 渐进替换影子账号 upsert / 装配实例 / 内部复用）。
/// <para>写路径暴露裁定（ADR-Authentication-账号写契约）：v0.2.0 方案 C1「写路径不暴露」因 DMP P1 令牌替换
/// 真实消费需求反转——平台管理员影子 AuthAccount 必须可由消费端创建/更新/失效（TokenService.RefreshTokenAsync
/// 强依赖 AuthAccount 存在 + IsEnabled + TokenVersion，L196-200）。</para></summary>
public interface IAuthAccountService : IDomainService
{
    /// <summary>按平台内部 id 查询账号（upsert 流 read 前置；与 <see cref="IAuthAccountQueryService"/> 重复委托同一 DataService——单注入便利）。</summary>
    Task<AuthAccountEntity?> GetByUIdAsync(string uid, CancellationToken ct = default);

    /// <summary>创建账号（回写自增 Id；CreateTime/UpdateTime UTC——影子账号 Phone 可空：唯一索引对 NULL 放行）。</summary>
    Task CreateAsync(AuthAccountEntity account, CancellationToken ct = default);

    /// <summary>更新账号（先设 UpdateTime；IsEnabled 禁用/回用由此路）。</summary>
    Task UpdateAsync(AuthAccountEntity account, CancellationToken ct = default);

    /// <summary>TokenVersion 自增——密码/绑定变更后旧 Refresh Token 失效（DMP 改密 → 影子账号 bump → 旧 refresh REFRESH_STALE）。</summary>
    Task<int> IncrementTokenVersionAsync(string uid, CancellationToken ct = default);

    /// <summary>设置密码（V0.9.0 ADR-密码策略与口令协议 决策 1——SecurePassword 协议：客户端算 clientHash+salt，
    /// 服务端<b>只存不算</b>（对齐 IdentityPasswordManager 组装格式 <c>{iterations}.{b64salt}.{b64hash}</c>，经
    /// <c>ICredentialProtector</c> AES-GCM 加密落库——DB 泄露不可解密，服务端零明文）；TokenVersion++ +
    /// 密码历史追加 + 口令因素写入（V0.11.0 T5：MustChange 由调用方经 <c>WritePasswordAsync</c> 传入）；
    /// 影响行数 0 = UId 不存在。
    /// <para><b>过渡面（B-014）</b>：v0.26.0 WP-C §4.6 起内部委托单一写核 <c>ICredentialWriteCore.WriteLegacyClientHashAsync</c>
    /// （历史/策略/TokenVersion/因素写全在写核）；新接入禁止走客户端派生哈希路径，请使用服务端写核
    /// <see cref="IAccountCredentialService"/>（服务端写核 <c>SetPasswordAsync</c>）。</para>
    /// <paramref name="newClientHash"/> 为 hex(PBKDF2(newPassword, salt, iterations, 32bytes))——客户端算；
    /// <paramref name="salt"/> 为 hex(salt 32bytes)。</summary>
    Task<int> SetPasswordAsync(string uid, string newClientHash, string salt, CancellationToken ct = default);

    /// <summary>设置密码并显式指定强制改密标记（v0.25.0 新增重载——供应/管理侧写初始口令时无需回读 SecretHash 做 Reset 变通）。
    /// <para>与 3 参 <see cref="SetPasswordAsync(string, string, string, CancellationToken)"/> 的关系：旧 3 参恒等于本重载
    /// <paramref name="mustChange"/> = false（保留原语义不变）；两者共用同一写入口（组装 + 策略 + 历史 + TokenVersion++）。</para>
    /// <paramref name="mustChange"/> 写入密码因素的 MustChange 标记（true = 首次登录认证成功后须改密）。</summary>
    Task<int> SetPasswordAsync(string uid, string newClientHash, string salt, bool mustChange, CancellationToken ct = default);

    /// <summary>设置密码并标注因素事件审计来源（v0.28.0 补全——<see cref="AuthFactorSources"/> 位于主包，供应路径传
    /// <see cref="AuthFactorSources.Provisioning"/>，不再把供应写口令记成手动操作）。
    /// <para>与 <see cref="SetPasswordAsync(string, string, string, bool, CancellationToken)"/> 共用同一写入口（组装 + 策略 +
    /// 历史 + TokenVersion++），仅把 <paramref name="source"/> 透传至口令因素的 Bind/Reset 事件与 SecurityLog 副本。</para></summary>
    Task<int> SetPasswordAsync(string uid, string newClientHash, string salt, bool mustChange, AuthFactorSources source, CancellationToken ct = default);

    /// <summary>修改密码（V0.9.0 ADR-密码策略与口令协议 决策 1——验旧零明文）：服务端解保护存储 → 解析组装格式 →
    /// <c>FixedTimeEquals</c> 比对 <paramref name="oldClientHash"/>（持有旧 clientHash 才能产生匹配值，等价 HMAC 绑定安全）；
    /// 成功设新（同 <see cref="SetPasswordAsync(string, string, string, CancellationToken)"/> 语义）+ TokenVersion++；验旧失败抛 <c>PASSWORD_MISMATCH</c>。
    /// <para><b>过渡面（B-014）</b>：v0.26.0 WP-C §4.6 起写路径委托单一写核 <c>ICredentialWriteCore.WriteLegacyClientHashAsync</c>；
    /// 新接入请使用服务端写核 <see cref="IAccountCredentialService"/>（<c>ChangePasswordAsync</c>）。</para></summary>
    Task ChangePasswordAsync(string uid, string oldClientHash, string oldSalt, string newClientHash, string newSalt, CancellationToken ct = default);
}

/// <summary>账号管理服务实现——委托 AuthAccountEntityDataService（红线合规）。
/// <para>internal sealed——与 <see cref="AuthAccountQueryService"/> 先例一致（public 契约 + internal 实现 + TryAddScoped 注册）。
/// V4.10.53（领域自治根治，ADR90）：继承 <see cref="DomainServiceBase"/>——经基类 <c>User</c> 获取用户上下文；
/// DataService 经 <c>User.Use&lt;具体类&gt;()</c> NoAop 懒加载；注册改
/// <c>AddConstructibleService&lt;IAuthAccountService, AuthAccountService&gt;</c>。
/// <c>[DiContractIgnore]</c>：运行时手写注册，豁免 SG1a DI001 误报。</para>
/// <para>v0.26.0 WP-C §4.6：口令写路径（SetPasswordAsync/ChangePasswordAsync）内部委托单一写核
/// <see cref="ICredentialWriteCore"/>（B-014 过渡面；历史/策略/TokenVersion/因素写全在写核，本类不再并行实现）。</para></summary>
[DiContractIgnore]
internal sealed class AuthAccountService : DomainServiceBase, IAuthAccountService
{
    private readonly ICredentialProtector _credentialProtector;
    private AuthAccountEntityDataService? _dataService;
    private AuthAccountEntityDataService DataService => _dataService ??= User.Use<AuthAccountEntityDataService>();
    private ICredentialWriteCore? _writeCore;
    private ICredentialWriteCore WriteCore => _writeCore ??= User.Use<ICredentialWriteCore>();
    private IAuthFactorService? _factors;
    private IAuthFactorService Factors => _factors ??= User.Use<IAuthFactorService>();

    /// <summary>构造（签名保持既有 4 参——Options 仍由组合根供给以兼容既有消费方；写核经 <c>User.Use&lt;ICredentialWriteCore&gt;()</c> 懒加载）。</summary>
    public AuthAccountService(
        IDomainUser user,
        IOptions<DomainOptions> domainOptions,
        IOptions<AuthCenterOptions> authOptions,
        ICredentialProtector credentialProtector)
        : base(user)
    {
        ArgumentNullException.ThrowIfNull(domainOptions);
        ArgumentNullException.ThrowIfNull(authOptions);
        _credentialProtector = credentialProtector ?? throw new ArgumentNullException(nameof(credentialProtector));
    }

    public Task<AuthAccountEntity?> GetByUIdAsync(string uid, CancellationToken ct = default)
        => DataService.GetByUIdAsync(uid, ct);
    public Task CreateAsync(AuthAccountEntity account, CancellationToken ct = default)
        => DataService.CreateAsync(account, ct);
    public async Task UpdateAsync(AuthAccountEntity account, CancellationToken ct = default)
    {
        await DataService.UpdateAsync(account, ct);
        // v0.28.0 §4.6 撤销联动：账号被停用（IsEnabled=false）时撤销标准协议面会话与 refresh 族（SubjectDisabled）
        if (!account.IsEnabled)
            await OAuthSubjectRevocation.RevokeAsync(User, account.UId, RefreshTokenRevokedReason.SubjectDisabled, ct: ct);
    }
    public Task<int> IncrementTokenVersionAsync(string uid, CancellationToken ct = default)
        => DataService.IncrementTokenVersionAsync(uid, ct);

    /// <inheritdoc cref="IAuthAccountService.SetPasswordAsync(string, string, string, bool, CancellationToken)"/>
    public Task<int> SetPasswordAsync(string uid, string newClientHash, string salt, bool mustChange, CancellationToken ct = default)
        => WriteCore.WriteLegacyClientHashAsync(uid, newClientHash, salt, mustChange, AuthFactorSources.Manual, ct);

    /// <inheritdoc />
    public Task<int> SetPasswordAsync(string uid, string newClientHash, string salt, bool mustChange, AuthFactorSources source, CancellationToken ct = default)
        => WriteCore.WriteLegacyClientHashAsync(uid, newClientHash, salt, mustChange, source, ct);

    /// <inheritdoc cref="IAuthAccountService.SetPasswordAsync(string, string, string, CancellationToken)"/>
    public Task<int> SetPasswordAsync(string uid, string newClientHash, string salt, CancellationToken ct = default)
        => SetPasswordAsync(uid, newClientHash, salt, mustChange: false, ct);

    /// <inheritdoc cref="IAuthAccountService.ChangePasswordAsync"/>
    public async Task ChangePasswordAsync(string uid, string oldClientHash, string oldSalt, string newClientHash, string newSalt, CancellationToken ct = default)
    {
        // ① 验旧零明文（SecurePassword 过渡协议）：解保护 → 组装格式预检 → FixedTimeEquals 比对 oldClientHash
        //    （失败码语义保持既有：PASSWORD_NOT_SET / PASSWORD_MISMATCH / PASSWORD_DECRYPT_FAILED / PASSWORD_FORMAT_INVALID）
        var passwordFactor = await FindPasswordFactorAsync(uid, ct)
            ?? throw new System.Security.Authentication.AuthenticationException(PasswordVerificationFailureCodes.PasswordNotSet);
        if (string.IsNullOrEmpty(passwordFactor.SecretHash))
            throw new System.Security.Authentication.AuthenticationException(PasswordVerificationFailureCodes.PasswordNotSet);

        var failure = PasswordCredentialVerifier.VerifyClientHash(_credentialProtector, passwordFactor.SecretHash, oldClientHash);
        if (failure is not null)
            throw new System.Security.Authentication.AuthenticationException(failure);

        // ② 写新（策略/历史/TokenVersion/因素写全在单一写核）
        await WriteCore.WriteLegacyClientHashAsync(uid, newClientHash, newSalt, mustChange: false, AuthFactorSources.Manual, ct);
    }

    /// <summary>取账号的 Password 因素（标识恒为 UId——一账号一密码）。</summary>
    private async Task<AuthFactorEntityDto?> FindPasswordFactorAsync(string uid, CancellationToken ct)
    {
        foreach (var factor in await Factors.ListByUIdAsync(uid, ct))
            if (factor.FactorType == (int)AuthFactorTypes.Password) return factor;
        return null;
    }
}
