using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 口令校验门面（v0.25.0 WP-E）——<b>服务端校验明文口令</b>，不接收、不返回 <c>SecretHash</c> 或存储组装格式
/// （<c>{iterations}.{b64salt}.{b64hash}</c> 属实现细节，存储形态不进入契约）。
/// <para>定位：<b>过渡 / 内部门面</b>（B-014）——为尚未切到标准协议的现有消费方与后续 WP-C 标准登录流提供单一校验核；
/// <b>退出节点</b>：标准协议登录（OIDC/OAuth2 /authorize + /token，WP-C）落地后，登录侧校验统一归标准登录流，
/// 本门面仅保留为内部/迁移期复用面，消费方按适配通知迁移后退出。</para>
/// <para>⚠️ 不含频控与审计：本门面是纯校验（账号状态 → 密码因素 → 服务端 PBKDF2 比对），
/// <b>不</b>写登录尝试、不占用登录限流桶——频控与审计由调用方（登录编排/端点层）负责，避免与本门面双源计数。</para>
/// <para>注册：<c>AddConstructibleService&lt;IPasswordVerificationService, PasswordVerificationService&gt;()</c>（AuthCenter Account 能力组）——
/// 消费方帧内经 <c>User.Use&lt;IPasswordVerificationService&gt;()</c> 解析。</para>
/// <para>兼容性（D1）：既有 SecurePassword 记录（客户端派生 hash 的组装格式）与后续服务端盐哈希记录均可服务端校验
/// （同一格式契约），既有数据无需迁移即可经本门面验证。</para>
/// </summary>
public interface IPasswordVerificationService : IDomainService
{
    /// <summary>
    /// 校验 <paramref name="password"/> 是否为 <paramref name="uid"/> 的当前口令。
    /// <para>流程：空白输入 → <see cref="PasswordVerificationFailureCodes.PasswordRequired"/>；账号缺失 →
    /// <see cref="PasswordVerificationFailureCodes.AccountNotFound"/>；禁用 → <see cref="PasswordVerificationFailureCodes.AccountDisabled"/>；
    /// 冻结 → <see cref="PasswordVerificationFailureCodes.AccountFrozen"/>；未设密（密码因素缺失/空）→
    /// <see cref="PasswordVerificationFailureCodes.PasswordNotSet"/>；解保护/格式预检/比对失败 →
    /// <see cref="PasswordVerificationFailureCodes.PasswordDecryptFailed"/> /
    /// <see cref="PasswordVerificationFailureCodes.PasswordFormatInvalid"/> /
    /// <see cref="PasswordVerificationFailureCodes.PasswordMismatch"/>。</para>
    /// <para><b>不抛业务异常</b>（校验结论经 <see cref="PasswordVerificationResult"/> 返回，避免异常泄信息/强制调用方捕获）；
    /// 不修改存储、不递增 TokenVersion、不发令牌、不写审计。</para>
    /// </summary>
    Task<PasswordVerificationResult> VerifyAsync(string uid, string password, CancellationToken ct = default);
}

/// <summary>口令校验结果（<see cref="IPasswordVerificationService.VerifyAsync"/> 返回值）。</summary>
/// <param name="Verified">是否校验通过（true 时 <paramref name="FailureCode"/> 恒为 null）。</param>
/// <param name="FailureCode">失败码（<see cref="PasswordVerificationFailureCodes"/> 常量；成功为 null）。</param>
public sealed record PasswordVerificationResult(bool Verified, string? FailureCode = null);

/// <summary>
/// 口令校验失败码常量（单一权威源——与登录/密码门面既有错误码字面值一致，不新造同义码）。
/// <para>调用方按码映射（如 ACCOUNT_FROZEN → 拒绝原因），本门面只给语义不给传输层状态。</para>
/// </summary>
public static class PasswordVerificationFailureCodes
{
    /// <summary>账号不存在（<c>ACCOUNT_NOT_FOUND</c>）。</summary>
    public const string AccountNotFound = "ACCOUNT_NOT_FOUND";

    /// <summary>账号已禁用（<c>ACCOUNT_DISABLED</c>）。</summary>
    public const string AccountDisabled = "ACCOUNT_DISABLED";

    /// <summary>账号已冻结（<c>ACCOUNT_FROZEN</c>）。</summary>
    public const string AccountFrozen = "ACCOUNT_FROZEN";

    /// <summary>未设密——密码因素缺失或 SecretHash 为空（<c>PASSWORD_NOT_SET</c>）。</summary>
    public const string PasswordNotSet = "PASSWORD_NOT_SET";

    /// <summary>口令不匹配（<c>PASSWORD_MISMATCH</c>）。</summary>
    public const string PasswordMismatch = "PASSWORD_MISMATCH";

    /// <summary>存储密文解保护失败（密钥变更/非法 blob/protector 不可用如 <c>NullCredentialProtector</c> 一律 fail-closed——<c>PASSWORD_DECRYPT_FAILED</c>）。</summary>
    public const string PasswordDecryptFailed = "PASSWORD_DECRYPT_FAILED";

    /// <summary>组装格式畸形（段数/迭代数越界/非法盐长/hash 长度不符/非法 base64——<c>PASSWORD_FORMAT_INVALID</c>）。</summary>
    public const string PasswordFormatInvalid = "PASSWORD_FORMAT_INVALID";

    /// <summary>输入缺失（uid 或 password 空白——<c>PASSWORD_REQUIRED</c>）。</summary>
    public const string PasswordRequired = "PASSWORD_REQUIRED";
}
