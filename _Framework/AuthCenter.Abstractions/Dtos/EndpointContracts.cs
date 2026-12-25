using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TKWF.Ext.AuthCenter;

// ─────────────────────────── 请求/响应 DTO（v0.20.0 Phase 3 P3-1：wire 契约归 Abstractions；
// Web 层协议契约；端点切片 [ApiExpose] 消费，单一 snake_case JSON 契约） ───────────────────────────

/// <summary>短信验证码发送请求。</summary>
public sealed record SendSmsCodeRequest(string Phone, string Scene, string? CaptchaToken = null);

/// <summary>短信登录请求。</summary>
public sealed record SmsLoginRequest(string Phone, string Code);

/// <summary>刷新请求（wire 契约单一键 <c>refresh_token</c>）。</summary>
public sealed record RefreshRequest(
    [property: JsonPropertyName("refresh_token")] string RefreshToken);

/// <summary>业务兑票请求（V0.14.0——POST {prefix}/login/ticket/redeem；DMP ADR05 方案 B 冻结契约 body =
/// <c>{"ticket": "..."}</c>；单键无 snake_case 变体）。</summary>
public sealed record ExternalTicketRedeemRequest(string Ticket);

/// <summary>票据换令牌请求（PKCE code_verifier 可选——IssueAsync 时若生成则 Exchange 必传；wire 契约单一键
/// <c>{ticket, code_verifier, app_id, state}</c>）。</summary>
public sealed record TicketExchangeRequest(
    string Ticket,
    [property: JsonPropertyName("code_verifier")] string? CodeVerifier,
    [property: JsonPropertyName("app_id")] string AppId,
    string? State);

// ─────────────────────────── V0.8.0 认证 API 补全（Web DTO） ───────────────────────────

/// <summary>令牌验签快照（/verify——已认证内省，非 RFC 7662 fanout；恒 200 于到达后，无效 Bearer → 401）。</summary>
public sealed record VerifyResponse(
    bool Valid,
    string UserId,
    string AuthType,
    [property: JsonPropertyName("auth_level")] int AuthLevel,
    long Exp,
    string Jti);

/// <summary>应用授权视图（/grants 列表项——Scopes 已拆为列表）。</summary>
public sealed record GrantView(
    string AppId,
    IReadOnlyList<string> Scopes,
    System.DateTime? ValidUntil,
    string Source,
    int Status);

/// <summary>应用授权状态响应（/grants）。</summary>
public sealed record GrantsResponse(IReadOnlyList<GrantView> Grants);

/// <summary>验证码独立校验请求（/sms/verify——匿名端点）。</summary>
public sealed record SmsVerifyRequest(string Phone, string Code, string Scene);

/// <summary>验证码独立校验响应（/sms/verify——不返回令牌，独立校验非登录）。</summary>
public sealed record SmsVerifyResponse(bool Verified);
