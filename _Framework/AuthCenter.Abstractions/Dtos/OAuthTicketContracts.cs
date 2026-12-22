namespace TKWF.Ext.AuthCenter;

/// <summary>票据签发请求（方案 §5.7）。</summary>
public sealed record OAuthTicketIssueRequest(
    string AppId,
    string RedirectUri,
    string? State = null,
    string? CodeVerifier = null,
    string TicketType = "login",
    string? UserId = null,
    string? AuthType = null);

/// <summary>票据换取请求（方案 §5.7）。</summary>
public sealed record OAuthTicketExchangeRequest(string Ticket, string? CodeVerifier, string AppId, string? State);

/// <summary>票据换取结果（方案 §5.7——校验通过后签发 JWT 对）。</summary>
public sealed record OAuthTicketExchangeResult(string AccessToken, string RefreshToken, int ExpiresIn);

/// <summary>票据类型常量（登录 vs 绑定隔离）。</summary>
public static class OAuthTicketTypes
{
    /// <summary>登录票据。</summary>
    public const string Login = "login";

    /// <summary>绑定票据。</summary>
    public const string Bind = "bind";
}

/// <summary>票据换取错误码。</summary>
public static class OAuthTicketErrorCodes
{
    /// <summary>票据过期（400）。</summary>
    public const string TicketExpired = "TICKET_EXPIRED";

    /// <summary>票据已消费（400）。</summary>
    public const string TicketConsumed = "TICKET_CONSUMED";

    /// <summary>票据已绑定（400）。</summary>
    public const string TicketAlreadyBound = "TICKET_ALREADY_BOUND";

    /// <summary>state/verifier/app_id 不匹配（400）。</summary>
    public const string TicketStateMismatch = "TICKET_STATE_MISMATCH";
}
