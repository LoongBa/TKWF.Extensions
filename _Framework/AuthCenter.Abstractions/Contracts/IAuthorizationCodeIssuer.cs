using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>授权码签发端口（v0.26.0 WP-C §1.4.2 冻结签名；2b 实现，WP-C <c>/complete</c> 消费结果原样 302 或映射 ProblemDetails）。
/// <para>2b 实现内部：<c>AuthorizationCodeHandler.IssueAsync(AuthorizationCodeIssueRequest)</c> → 拼装 302 Location
/// （<c>code</c> + <c>state</c> + RFC 9207 <c>iss</c> 由 2b 拼装）/ 客户端未受信任 → <c>unauthorized_client</c>。</para>
/// <para>注册：AuthCenter <c>OAuth</c> 能力组（2b）；未注册时 WP-C <c>complete</c> 运行时 fail-closed
/// （<c>AUTHORIZATION_SERVICE_UNAVAILABLE</c> → 503，不做启动期探测）。</para></summary>
public interface IAuthorizationCodeIssuer : IDomainService
{
    /// <summary>签发授权码并返回完整 302 回跳地址（失败返回 <see cref="AuthorizationCodeIssuance.FailureCode"/>）。</summary>
    Task<AuthorizationCodeIssuance> IssueAsync(AuthorizationCodeIssueInput input, CancellationToken ct = default);
}

/// <summary>授权码签发输入（字段与已认证上下文 1:1 对应）。</summary>
public sealed record AuthorizationCodeIssueInput(
    string ClientId, string Subject, string RedirectUri, string? Scope, string? Nonce,
    string? CodeChallenge, string? CodeChallengeMethod, string? SessionId,
    DateTimeOffset AuthTime, IReadOnlyCollection<string> Amr, string? Acr, string? State);

/// <summary>授权码签发结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="RedirectLocation">完整 302 Location（2b 拼装，WP-C 不解析/不改写）。</param>
/// <param name="FailureCode">失败取值见 <see cref="AuthorizationCodeIssuerFailureCodes"/>。</param>
public sealed record AuthorizationCodeIssuance(bool Succeeded, string? RedirectLocation, string? FailureCode = null);

/// <summary>授权码签发失败码常量（<see cref="AuthorizationCodeIssuance.FailureCode"/> 取值单一源）。</summary>
public static class AuthorizationCodeIssuerFailureCodes
{
    /// <summary>校验失败/会话丢失/客户端被停用或参数失配（WP-C 映射 400 ProblemDetails <c>INVALID_REQUEST</c>）。</summary>
    public const string InvalidRequest = "invalid_request";

    /// <summary><c>client.Trusted=false</c>（与 <c>/authorize</c> 同意语义一致；WP-C 映射 400 ProblemDetails <c>errorCode=unauthorized_client</c>）。</summary>
    public const string UnauthorizedClient = "unauthorized_client";

    /// <summary>内部错误（WP-C 映射 500 ProblemDetails <c>SERVER_ERROR</c>）。</summary>
    public const string ServerError = "server_error";
}
