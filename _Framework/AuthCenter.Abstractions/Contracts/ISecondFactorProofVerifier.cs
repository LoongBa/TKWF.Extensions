using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>第二因素证明校验 SPI（v0.26.0 WP-C §3.3 冻结签名；实现方 = MFA 适配器扩展或消费方登录编排，持有 <c>IMfaService</c>；
/// AuthCenter 不引用 MFA、MFA 不引用 AuthCenter——实现方只引 <c>AuthCenter.Abstractions</c>）。
/// <para>未注册实现 → 任何携带 <c>secondFactorProof</c> 的 verify 一律拒绝（fail-closed，内部码
/// <c>SECOND_FACTOR_VERIFIER_UNAVAILABLE</c>，对外统一 <c>INVALID_CREDENTIALS</c>）。</para></summary>
public interface ISecondFactorProofVerifier : IDomainService
{
    /// <summary>校验不透明第二因素证明（一次性、短 TTL ≤ 120s、绑定 <c>auth_request</c> 句柄 + 账号 UId + 所需 acr/amr 由验证方保证）。</summary>
    Task<SecondFactorProofVerification> VerifyAsync(SecondFactorProofContext context, string secondFactorProof, CancellationToken ct = default);
}

/// <summary>第二因素证明校验上下文（绑定三元组）。</summary>
public sealed record SecondFactorProofContext(
    string AuthRequestId, string UserId, string? RequiredAcr, IReadOnlyList<string> RequiredAmr, string? Identifier);

/// <summary>第二因素证明校验结果。</summary>
/// <param name="Verified">验证方判定是否通过。</param>
/// <param name="Acr">达成 ACR（须覆盖本次需求，如 <c>urn:tk:acr:mfa</c>）。</param>
/// <param name="Amr">达成 AMR（须覆盖本次需求，如 <c>["mfa"]</c>）。</param>
/// <param name="FailReason">内部失败码（仅审计/日志；对外统一 <c>INVALID_CREDENTIALS</c>）。</param>
public sealed record SecondFactorProofVerification(
    bool Verified, string? Acr = null, IReadOnlyList<string>? Amr = null, string? FailReason = null);
