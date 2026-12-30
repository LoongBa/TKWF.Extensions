using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>账号凭据（口令）单一服务端写核（v0.26.0 WP-C §4.3 冻结签名 / D1）——唯一允许写 Password 因素 <c>SecretHash</c> 的领域端口。
/// <para>实现：AuthCenter 主包 <c>AccountCredentialService</c>（<c>Account</c> 能力组；内部再实现 <c>ICredentialWriteCore</c>
/// 供因子/既有入口委托）。</para>
/// <para>暴露面：<b>不下沉 HTTP</b>（无 <c>[ApiExpose]</c>、无端点切片、不生成 REST/GraphQL）；仅 WP-D
/// <c>IAccountMigrationService.ImportAsync</c> 与宿主/管理员帧内直调。</para></summary>
public interface IAccountCredentialService : IDomainService
{
    /// <summary>服务端明文设密（明文 + 策略复杂度 + 历史防重用 + 服务端 PBKDF2 哈希 + 历史追加 + TokenVersion++ + 审计）。</summary>
    Task<CredentialWriteResult> SetPasswordAsync(SetPasswordRequest request, CancellationToken ct = default);

    /// <summary>服务端验旧（明文）→ 写新（同 SetPassword；清 MustChange）。</summary>
    Task<CredentialWriteResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default);

    /// <summary>预哈希恢复原语（WP-D 迁移导入 / 合规预哈希供应）——服务端不接触明文；格式白名单；跳过复杂度；记历史；
    /// TokenVersion 默认不变、<c>MustChangePassword=true</c> 时递增。无 HTTP 面（不得下沉为 REST/GraphQL）。</summary>
    Task<CredentialWriteResult> RestorePasswordHashAsync(RestorePasswordHashRequest request, CancellationToken ct = default);
}

/// <summary>服务端明文设密请求。</summary>
public sealed record SetPasswordRequest(
    string Uid, string NewPassword, bool MustChangePassword = false,
    AuthFactorSources Source = AuthFactorSources.Manual, string? ActorUid = null);

/// <summary>改密请求（验旧明文 → 写新）。</summary>
public sealed record ChangePasswordRequest(
    string Uid, string CurrentPassword, string NewPassword, string? ActorUid = null);

/// <summary>预哈希恢复请求。</summary>
/// <param name="Uid">目标账号 UId。</param>
/// <param name="AssembledHash">自描述格式 <c>{iterations}.{b64salt}.{b64hash}</c>（PBKDF2-SHA256；迭代 [100k,5M]；盐 16/32B；hash 32B）。</param>
/// <param name="MustChangePassword">是否标记首次登录强制改密（true 时 TokenVersion 递增一次）。</param>
/// <param name="Source">仅允许 <see cref="AuthFactorSources.Migration"/>（WP-D 导入）或 <see cref="AuthFactorSources.Provisioning"/>（供应预哈希）；其他 → <c>INVALID_SOURCE</c>。</param>
/// <param name="ActorUid">操作者 UId（审计用，可空）。</param>
public sealed record RestorePasswordHashRequest(
    string Uid, string AssembledHash, bool MustChangePassword = false,
    AuthFactorSources Source = AuthFactorSources.Provisioning, string? ActorUid = null);

/// <summary>凭据写核结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="FailureCode">失败码（<see cref="CredentialWriteFailureCodes"/>；成功为 null）。</param>
public sealed record CredentialWriteResult(bool Succeeded, string? FailureCode = null);

/// <summary>写核失败码（复用既有字面值，不新造同义码）。</summary>
public static class CredentialWriteFailureCodes
{
    /// <summary>账号不存在。</summary>
    public const string AccountNotFound = "ACCOUNT_NOT_FOUND";

    /// <summary>口令空白/缺失。</summary>
    public const string PasswordRequired = "PASSWORD_REQUIRED";

    /// <summary>账号未设置口令因素或 <c>SecretHash</c> 为空。</summary>
    public const string PasswordNotSet = "PASSWORD_NOT_SET";

    /// <summary>当前口令不匹配（不暴露细码）。</summary>
    public const string PasswordMismatch = "PASSWORD_MISMATCH";

    /// <summary>口令复杂度策略不满足。</summary>
    public const string PasswordPolicyViolation = "PASSWORD_POLICY_VIOLATION";

    /// <summary>命中历史密码防重用。</summary>
    public const string PasswordReuseRejected = "PASSWORD_REUSE_REJECTED";

    /// <summary>Restore 格式白名单拒绝（零入库）。</summary>
    public const string PasswordHashFormatInvalid = "PASSWORD_HASH_FORMAT_INVALID";

    /// <summary>Restore 来源不在 {Migration, Provisioning}。</summary>
    public const string InvalidSource = "INVALID_SOURCE";
}
