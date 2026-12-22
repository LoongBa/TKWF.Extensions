using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TKWF.Ext.AuthCenter;

// ─────────────────────────── 请求/响应 DTO（B3a/B3b MapGenerated 生成化——自 AuthCenterWebExtension 迁出，
// Web 层协议契约；minimal API handler 删除后由门面接口 [ApiExpose] 生成端点消费，双键 JSON 契约保持） ───────────────────────────

/// <summary>短信验证码发送请求。</summary>
public sealed record SendSmsCodeRequest(string Phone, string Scene, string? CaptchaToken = null);

/// <summary>短信登录请求。</summary>
public sealed record SmsLoginRequest(string Phone, string Code);
/// <summary>刷新请求（V0.10.1 双收：文档契约 body = <c>{refresh_token}</c>；camelCase <c>refreshToken</c> 亦接受，
/// 同传时 camelCase 优先——默认 Web JSON 绑定大小写不敏感但不做下划线归一，别名键保证文档契约可用）。</summary>
public sealed record RefreshRequest(string RefreshToken)
{
    /// <summary>文档契约键 <c>refresh_token</c>。</summary>
    [JsonPropertyName("refresh_token")]
    public string? RefreshTokenSnakeCase { get; init; }

    /// <summary>生效 refresh token（<c>refreshToken</c> 优先，其次 <c>refresh_token</c>）。</summary>
    [JsonIgnore]
    public string EffectiveRefreshToken
        => !string.IsNullOrWhiteSpace(RefreshToken) ? RefreshToken : RefreshTokenSnakeCase ?? string.Empty;
}

/// <summary>业务兑票请求（V0.14.0——POST {prefix}/login/ticket/redeem；DMP ADR05 方案 B 冻结契约 body =
/// <c>{"ticket": "..."}</c>；单键无 snake_case 变体）。</summary>
/// <param name="Ticket">32B base64url 密封票据（空白 → 400 TICKET_INVALID，生产显式校验与测试 Fake 同码）。</param>
public sealed record ExternalTicketRedeemRequest(string Ticket);

/// <summary>票据换令牌请求（PKCE code_verifier 可选——IssueAsync 时若生成则 Exchange 必传；V0.10.1 双收：
/// 文档契约 body = <c>{ticket, code_verifier, app_id, state}</c>；camelCase <c>codeVerifier</c>/<c>appId</c> 亦接受，
/// 同传时 camelCase 优先——别名键保证文档契约可用）。</summary>
public sealed record TicketExchangeRequest(string Ticket, string? CodeVerifier, string AppId, string? State)
{
    /// <summary>文档契约键 <c>code_verifier</c>。</summary>
    [JsonPropertyName("code_verifier")]
    public string? CodeVerifierSnakeCase { get; init; }

    /// <summary>文档契约键 <c>app_id</c>。</summary>
    [JsonPropertyName("app_id")]
    public string? AppIdSnakeCase { get; init; }

    /// <summary>生效 code_verifier（<c>codeVerifier</c> 优先，其次 <c>code_verifier</c>）。</summary>
    [JsonIgnore]
    public string? EffectiveCodeVerifier
        => !string.IsNullOrWhiteSpace(CodeVerifier) ? CodeVerifier : CodeVerifierSnakeCase;

    /// <summary>生效 app id（<c>appId</c> 优先，其次 <c>app_id</c>）。</summary>
    [JsonIgnore]
    public string EffectiveAppId
        => !string.IsNullOrWhiteSpace(AppId) ? AppId : AppIdSnakeCase ?? string.Empty;
}

// ─────────────────────────── V0.8.0 认证 API 补全（Web DTO） ───────────────────────────

/// <summary>令牌验签快照（/verify——已认证内省，非 RFC 7662 fanout；恒 200 于到达后，无效 Bearer → 401）。</summary>
/// <param name="Valid">恒 true（到达即已验签）。</param>
/// <param name="UserId">平台内部 id（JWT sub 同源）。</param>
/// <param name="AuthType">认证方式（sms/federated/password/redeem）。</param>
/// <param name="AuthLevel">认证强度。</param>
/// <param name="Exp">过期时间（unix 秒）。</param>
/// <param name="Jti">令牌唯一 id。</param>
public sealed record VerifyResponse(
    bool Valid,
    string UserId,
    string AuthType,
    [property: System.Text.Json.Serialization.JsonPropertyName("auth_level")] int AuthLevel,  // P1-2：Results.Ok 默认 camelCase（authLevel）与 README snake_case（auth_level）对齐——局部显式指定
    long Exp,
    string Jti);

/// <summary>应用授权视图（/grants 列表项——Scopes 已拆为列表，拆分归 Web 层 Oracle P2-2 部分采纳；
/// B3b 起拆分下沉门面实现——认证语义归契约层，表现层零编排）。</summary>
/// <param name="AppId">授权应用 id。</param>
/// <param name="Scopes">授权范围（逗号串拆分）。</param>
/// <param name="ValidUntil">应用授权有效期（null = 持续至吊销——非会话有效期）。</param>
/// <param name="Source">授权来源（AuthGrantSources：login/redeem）。</param>
/// <param name="Status">授权状态（0 Active / 1 Revoked）。</param>
public sealed record GrantView(
    string AppId,
    IReadOnlyList<string> Scopes,
    System.DateTime? ValidUntil,
    string Source,
    int Status);

/// <summary>应用授权状态响应（/grants）。</summary>
/// <param name="Grants">有效授权列表（app_id 可空 = 全部）。</param>
public sealed record GrantsResponse(IReadOnlyList<GrantView> Grants);

/// <summary>验证码独立校验请求（/sms/verify——匿名端点）。</summary>
/// <param name="Phone">目标手机号。</param>
/// <param name="Code">验证码。</param>
/// <param name="Scene">场景（SmsScenes 白名单：Login/Register/Bind/Reset）。</param>
public sealed record SmsVerifyRequest(string Phone, string Code, string Scene);

/// <summary>验证码独立校验响应（/sms/verify——不返回令牌，独立校验非登录；B3b 起由
/// <see cref="ISmsVerificationService.VerifyCodeAsync"/> 直接返回——单次消费语义）。</summary>
/// <param name="Verified">是否校验通过（单次消费语义）。</param>
public sealed record SmsVerifyResponse(bool Verified);