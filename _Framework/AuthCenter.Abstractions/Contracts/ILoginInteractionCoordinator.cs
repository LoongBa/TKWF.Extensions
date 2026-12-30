using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>登录交互协调端口（v0.26.0 WP-C §1.4.1 冻结签名；WP-C 实现，2b <c>/authorize</c> 调用）。
/// <para>一次性 <c>auth_request</c> 句柄（哈希落库）、绑定 cookie、步骤 API 与超时均由本端口实现持有。</para>
/// <para>注册：AuthCenter <c>LoginInteraction</c> 能力组 <c>AddConstructibleService&lt;ILoginInteractionCoordinator, LoginInteractionService&gt;()</c>；
/// 仅 AuthCenter 主包内部签发域消费（消费方不得直调）。</para></summary>
public interface ILoginInteractionCoordinator : IDomainService
{
    /// <summary><c>/authorize</c> 侧调用：落 <c>AuthRequest</c> 并返回 302 目标（<c>LoginUiUrl?auth_request=...</c>）与绑定 cookie 头。</summary>
    Task<LoginInteractionBeginResult> BeginAsync(LoginInteractionBeginRequest request, CancellationToken ct = default);

    /// <summary><c>complete</c> 侧调用：一次性 CAS 消费句柄并校验 cookie/句柄/AuthRequest 参数/<c>max_age</c>/<c>acr</c>，
    /// 返回已认证上下文（未签授权码；签码由 2b <see cref="IAuthorizationCodeIssuer"/> 完成）。</summary>
    Task<LoginInteractionCompletion> TryCompleteAsync(LoginInteractionCompleteRequest request, CancellationToken ct = default);
}

/// <summary>登录交互发起请求（字段来自已校验的 <c>AuthorizationRequest</c>）。</summary>
public sealed record LoginInteractionBeginRequest(
    string ClientId, string RedirectUri, string? Scope, string? State, string? Nonce,
    string? CodeChallenge, string? CodeChallengeMethod,
    string? Prompt, int? MaxAge, string? LoginHint, string? AcrValues);

/// <summary>登录交互发起结果。</summary>
/// <param name="AuthRequest">高熵句柄明文（256-bit base64url，43 字符；库中仅存 SHA-256 hex）——仅本次返回。</param>
/// <param name="LoginUiRedirectUrl">302 目标（<c>LoginUiUrl</c> + <c>?auth_request=...</c> [+ <c>&amp;login_hint=...</c> 可选透传]）。</param>
/// <param name="BindingCookieHeader">完整 <c>Set-Cookie</c> 头值（<c>__Secure-ac-lr=...; Path=/auth/login-interaction; HttpOnly; Secure; SameSite=Lax; Max-Age=...</c>）——2b 在 302 响应原样写入。</param>
/// <param name="ExpiresInSeconds">句柄剩余有效期（秒）。</param>
public sealed record LoginInteractionBeginResult(string AuthRequest, string LoginUiRedirectUrl, string BindingCookieHeader, int ExpiresInSeconds);

/// <summary>登录完成请求（<c>complete</c> 步骤）。</summary>
public sealed record LoginInteractionCompleteRequest(string AuthRequest, string? BindingCookie, string? RemoteIp);

/// <summary>登录完成结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="FailureCode">失败时取值见 <see cref="LoginInteractionFailureCodes"/>。</param>
/// <param name="Context">成功时的已认证上下文；失败为 null。</param>
public sealed record LoginInteractionCompletion(bool Succeeded, string? FailureCode, LoginInteractionAuthorizedContext? Context);

/// <summary>交 2b 签授权码的已认证上下文（字段与框架 <c>AuthorizationCodeIssueRequest</c> 1:1 对应）。</summary>
public sealed record LoginInteractionAuthorizedContext(
    string ClientId, string RedirectUri, string? Scope, string? State, string? Nonce,
    string? CodeChallenge, string? CodeChallengeMethod,
    string Subject, string SessionId, DateTimeOffset AuthTime, string? Acr, IReadOnlyCollection<string> Amr);

/// <summary>登录交互失败码常量（<see cref="LoginInteractionCompletion.FailureCode"/> 取值单一源）。</summary>
public static class LoginInteractionFailureCodes
{
    /// <summary>句柄无效/已消费/已过期/cookie 不匹配/会话不存在/绑定参数不一致（对外 400 <c>INVALID_REQUEST</c>）。</summary>
    public const string InvalidRequest = "INVALID_REQUEST";

    /// <summary>acr/amr 未满足（对外 400 <c>UNMET_AUTHENTICATION_REQUIREMENTS</c>）。</summary>
    public const string UnmetAuthenticationRequirements = "UNMET_AUTHENTICATION_REQUIREMENTS";

    /// <summary><c>prompt=none</c> 被调用（对外 302 <c>error=login_required</c>）。</summary>
    public const string LoginRequired = "LOGIN_REQUIRED";

    /// <summary>2b 授权码签发端口不可解析（对外 503 <c>AUTHORIZATION_SERVICE_UNAVAILABLE</c>）。</summary>
    public const string AuthorizationServiceUnavailable = "AUTHORIZATION_SERVICE_UNAVAILABLE";
}
