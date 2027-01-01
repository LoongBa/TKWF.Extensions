using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.SmsCode;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 找回密码服务（V0.9.0 B.10/B.11——AuthCenter 自建多通道链路，UId-keyed，**不实现 <c>IAccountPasswordManager</c> 第二实现**）。
/// <para>ADR B.10 边界：<c>IAccountPasswordManager</c>（TKWF.Ext.Account.Abstractions）按 userName 写 IdentityUser，
/// 与 AuthAccount UId/Phone 模型平行不互认——本服务面向 AuthAccount 凭据（UId-keyed + 多通道 + 自带投递）。</para>
/// <para>三通道层级（B.10）：SMS = 通道可达证明（<see cref="SmsScenes.Reset"/> 现成）；Email = 通道可达（<c>IEmailSender</c> 可空降级）；
/// 扫码 = 身份持有证明（前置条件，改密前证明持有微信——OAuthTicket 链路设计，通道编排归消费方/装配层）。</para>
/// <para>自带投递（B.11）：<see cref="InitiateSmsResetAsync"/>/<see cref="InitiateEmailResetAsync"/> 生成码后**自行投递**（SMS 经 <see cref="ISmsVerificationService.SendCodeAsync"/> Reset 场景；
/// Email 经 Emailing 投递；修复 Account <c>DefaultPasswordResetFlow</c> 生成码不投递缺口）。</para>
/// <para>v0.32.0（BD-014，断代替换）：三个完成方法改**服务端明文** <c>newPassword</c>——设密统一委托单一服务端写核
/// <see cref="IAccountCredentialService.SetPasswordAsync"/>（服务端 PBKDF2 哈希 + 复杂度策略 + 历史防重用 + TokenVersion++ + 审计）；
/// 删除 legacy <c>newClientHash + newSalt</c> 完成重载（B-014 过渡面收窄；无 Obsolete/双轨）。</para>
/// </summary>
public interface IPasswordResetService : IDomainService
{
    /// <summary>发起找回（SMS 通道）——发送验证码（SmsScenes.Reset 现成，自带投递；幂等生成 + 落库重置码记录）；
    /// 返回发送结果（已发送 / 通道未配置降级语义码）。</summary>
    Task<string> InitiateSmsResetAsync(string identifier, CancellationToken ct = default);

    /// <summary>发起找回（Email 通道）——查 UserProfile.Email → Emailing 投递重置码（可空依赖降级：
    /// 未接 Emailing → 返回 EMAIL_SENDER_NOT_CONFIGURED；接 → 已发送）。</summary>
    Task<string> InitiateEmailResetAsync(string identifier, CancellationToken ct = default);

    /// <summary>完成找回（Email/验证码通道）——账号解析 → 冻结互斥 → 校验 Email 重置码（定时散列比对 + CAS 单次消费）→ 服务端明文设密
    /// （委托 <see cref="IAccountCredentialService.SetPasswordAsync"/>：复杂度/历史防重用/服务端哈希/TokenVersion++/审计）。
    /// <para>失败语义：账号不存在/冻结/重置码问题 → <see cref="System.Security.Authentication.AuthenticationException"/>
    /// （<c>ACCOUNT_NOT_FOUND</c> / <c>ACCOUNT_FROZEN</c> / <c>RESET_CODE_NOT_FOUND</c> / <c>RESET_CODE_EXPIRED</c> /
    /// <c>RESET_CODE_INVALID</c> / <c>RESET_CODE_CONSUMED</c>）；凭据写核拒绝 → <see cref="System.Security.Authentication.AuthenticationException"/>
    /// （复用 <see cref="CredentialWriteFailureCodes"/>：<c>PASSWORD_REQUIRED</c> / <c>PASSWORD_POLICY_VIOLATION</c> /
    /// <c>PASSWORD_REUSE_REJECTED</c>）；校验尝试超频控上限（15min 窗按账号 UId，默认 5 次，<c>PasswordPolicyOptions.ResetEmailVerifyAttemptsPerWindow</c>）→
    /// <c>RateLimitedException</c>（<c>RATE_LIMITED</c>，<c>Scope=pwd:reset-email-verify:{uid}</c>）。
    /// 重置码在校验通过即消费（自动提交，不因后续设密失败回退）。</para></summary>
    Task CompleteResetWithCodeAsync(string identifier, string resetCode, string newPassword, CancellationToken ct = default);

    /// <summary>完成找回（SMS 通道统一方法）——账号解析 → 冻结互斥 → 服务端按账号主手机派生验码目标
    /// （<c>IAuthFactorService.GetPrimaryPhoneAsync</c>；**不接受客户端自报 phone**，防跨账号接管）→ 校验短信验证码
    /// （<c>SmsScenes.Reset</c> 单次消费）→ 服务端明文设密（委托 <see cref="IAccountCredentialService.SetPasswordAsync"/>）。
    /// <para>失败语义：账号/冻结/未绑手机 → <see cref="System.Security.Authentication.AuthenticationException"/>
    /// （<c>ACCOUNT_NOT_FOUND</c> / <c>ACCOUNT_FROZEN</c> / <c>PHONE_NOT_BOUND</c>）；验证码失败 → 框架
    /// <see cref="TKW.Framework.Domain.Exceptions.DomainException"/>（<c>ErrorCode</c> = <c>SMS_CODE_MISMATCH</c> /
    /// <c>SMS_CODE_EXPIRED</c> / <c>SMS_CODE_NOT_FOUND</c> / <c>INVALID_SCENE</c> 等，由验证码服务透传）或
    /// <c>RateLimitedException</c>（<c>RATE_LIMITED</c>）；凭据写核拒绝 → <see cref="System.Security.Authentication.AuthenticationException"/>
    /// （<c>PASSWORD_REQUIRED</c> / <c>PASSWORD_POLICY_VIOLATION</c> / <c>PASSWORD_REUSE_REJECTED</c>）。</para></summary>
    Task CompleteResetSmsAsync(string identifier, string code, string newPassword, CancellationToken ct = default);

    /// <summary>完成找回（扫码通道前置——已证明身份持有微信）——冻结互斥检查 → 服务端明文设密（委托
    /// <see cref="IAccountCredentialService.SetPasswordAsync"/>）；OAuthTicket 链路证明归装配层编排。
    /// <para>失败语义：<see cref="System.Security.Authentication.AuthenticationException"/>（<c>ACCOUNT_NOT_FOUND</c> /
    /// <c>ACCOUNT_FROZEN</c> / 凭据写核失败码 <c>PASSWORD_REQUIRED</c> / <c>PASSWORD_POLICY_VIOLATION</c> /
    /// <c>PASSWORD_REUSE_REJECTED</c>）。</para></summary>
    Task CompleteResetVerifiedAsync(string uid, string newPassword, CancellationToken ct = default);
}
