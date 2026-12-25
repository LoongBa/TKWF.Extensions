using System.Text.Json.Serialization;

namespace TKWF.Ext.AuthCenter;

/// <summary>令牌响应（标准形态——access_token/refresh_token/token_type/expires_in；单一 snake_case wire 契约）。</summary>
/// <param name="AccessToken">JWT access token（RS256）。</param>
/// <param name="RefreshToken">Refresh token（rotation——SHA256 落库）。</param>
/// <param name="TokenType">固定 Bearer。</param>
/// <param name="ExpiresIn">access token 有效期（秒）。</param>
public sealed record TokenResponse(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("refresh_token")] string RefreshToken,
    [property: JsonPropertyName("token_type")] string TokenType,
    [property: JsonPropertyName("expires_in")] int ExpiresIn);

/// <summary>密码登录请求（SecurePassword 协议：Identifier 为 UId 或 Phone；ClientHash/Salt 为客户端 PBKDF2 产物，服务端零明文）。</summary>
public sealed record PasswordLoginRequest(string Identifier, string ClientHash, string Salt);

/// <summary>外部 IdP 票据 SPA 兑现请求（POST {prefix}/login/ticket；ChannelId 可选——多通道消歧；wire 键 <c>channel_id</c>）。</summary>
/// <param name="Ticket">32B base64url 密封票据。</param>
/// <param name="ChannelId">通道 id（wire 键 channel_id）。</param>
public sealed record ExternalTicketLoginRequest(
    string Ticket,
    [property: JsonPropertyName("channel_id")] string? ChannelId);
