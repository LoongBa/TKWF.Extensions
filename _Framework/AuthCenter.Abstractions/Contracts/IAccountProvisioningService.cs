using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 账号供应门面（v0.25.0 WP-E）——单 UoW 幂等供应：建号 + 绑手机（Sms 因素）+ 服务端哈希初始口令（Password 因素）。
/// <para>定位：<b>进程内领域门面</b>——<b>不是跨进程端点</b>；跨进程供应统一走标准 SCIM 2.0 端点（WP-D），本门面是
/// 其实现层与进程内直用面（同一授权模型下由宿主/消费方域在帧内调用，不新增对外 HTTP 契约）。</para>
/// <para>⚠️ <b>不接收预计算客户端哈希</b>（D1）：<see cref="ProvisionAccountRequest.InitialPassword"/> 为明文口令，
/// 由服务端按 <c>PasswordHasher</c>（PBKDF2-SHA256，迭代数取 <c>DomainOptions.Auth.Pbkdf2Iterations</c> 单一来源）哈希后落库，
/// 并受 <c>AuthCenterOptions.PasswordPolicy</c> 复杂度策略约束（<c>EnforcePolicy</c> 开启时违反抛
/// <c>AuthenticationException("PASSWORD_POLICY_VIOLATION")</c>）。</para>
/// <para>幂等 / 不静默覆盖：UId 已存在或手机号已绑定其他账号 → 返回 <see cref="ProvisionAccountResult.Created"/> = false +
/// <see cref="ProvisionAccountResult.ConflictReason"/>（<b>不修改</b>既有数据；无 <c>ITransactionManager</c> 的降级宿主下为尽力语义，
/// 生产宿主须装配事务管理器）；同一请求重复调用稳定返回同一冲突结果。</para>
/// <para>不建激活令牌表：<see cref="ProvisionAccountRequest.InitialPassword"/> 为空则仅建号/绑手机（<see cref="ProvisionAccountResult.PasswordSet"/> = false），
/// 口令由后续重置流设置；不改 AuthAccount / AuthFactor 实体 schema；不负责多租户路由（宿主/消费方域负责）。</para>
/// <para>持久门面：进入标准 SCIM 实现层（WP-D 落地后本契约为其领域实现内核，不另起第二套供应路径）。</para>
/// <para>注册：<c>AddConstructibleService&lt;IAccountProvisioningService, AccountProvisioningService&gt;()</c>（AuthCenter Account 能力组）——
/// 消费方帧内经 <c>User.Use&lt;IAccountProvisioningService&gt;()</c> 解析。</para>
/// </summary>
public interface IAccountProvisioningService : IDomainService
{
    /// <summary>
    /// 供应账号（单 UoW：建号 → 可选绑手机 → 可选设初始口令）。
    /// <para>输入校验：<paramref name="request"/> 非空、Uid trim 后非空白且长度 ≤ 128、提供的 Phone/InitialPassword 不得为空白
    /// （违反抛 <see cref="System.ArgumentException"/>）；口令复杂度不满足抛
    /// <see cref="System.Security.Authentication.AuthenticationException"/>（<c>PASSWORD_POLICY_VIOLATION</c>）。</para>
    /// <para>冲突（不抛、不改数据，返回 <see cref="ProvisionAccountResult"/>）：账号已存在 →
    /// <see cref="AccountProvisioningConflictCodes.AccountExists"/>；手机号已绑定其他账号 →
    /// <see cref="AccountProvisioningConflictCodes.PhoneAlreadyBound"/>。</para>
    /// </summary>
    Task<ProvisionAccountResult> ProvisionAsync(ProvisionAccountRequest request, CancellationToken ct = default);
}

/// <summary>账号供应请求。</summary>
/// <param name="Uid">平台内部 id（trim 后使用，须非空白且 ≤ 128 字符）。</param>
/// <param name="Phone">手机号（可选——提供则绑定 Sms 因素，规范化交 <c>IAuthFactorService</c> 单点）。</param>
/// <param name="InitialPassword">初始明文口令（可选——提供则服务端哈希写入；不得为空白字符串）。</param>
/// <param name="MustChangePassword">初始口令是否标记首次登录强制改密（默认 true；仅在有初始口令时生效）。</param>
public sealed record ProvisionAccountRequest(
    string Uid,
    string? Phone = null,
    string? InitialPassword = null,
    bool MustChangePassword = true);

/// <summary>账号供应结果。</summary>
/// <param name="Created">是否本次新建（false = 冲突未修改，原因见 <paramref name="ConflictReason"/>）。</param>
/// <param name="Uid">供应目标 UId（trim 后）。</param>
/// <param name="PasswordSet">是否写入了初始口令（Password 因素已设）。</param>
/// <param name="PhoneBound">是否绑定了手机号（Sms 因素已绑）。</param>
/// <param name="ConflictReason">冲突原因（<see cref="AccountProvisioningConflictCodes"/>；成功为 null）。</param>
public sealed record ProvisionAccountResult(
    bool Created,
    string Uid,
    bool PasswordSet = false,
    bool PhoneBound = false,
    string? ConflictReason = null);

/// <summary>账号供应冲突码常量（单一权威源）。</summary>
public static class AccountProvisioningConflictCodes
{
    /// <summary>账号已存在（UId 占用——幂等返回，不覆盖）。</summary>
    public const string AccountExists = "ACCOUNT_EXISTS";

    /// <summary>手机号已绑定其他账号（唯一约束兜底——幂等返回，不覆盖）。</summary>
    public const string PhoneAlreadyBound = "PHONE_ALREADY_BOUND";
}
