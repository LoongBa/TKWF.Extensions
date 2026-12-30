namespace TKWF.Ext.AuthCenter.Client;

/// <summary>
/// 客户端错误码常量（最小集合：只收口本客户端会产出/调用方需要程序化判定的码；不复制认证中心业务错误码全集）。
/// <para><b>服务端码对齐</b>（取自 RFC 9457 ProblemDetails 的 <c>errorCode</c> 扩展字段，见
/// <c>ExternalTicketRedeemService</c> 的 <c>TICKET_INVALID</c>/<c>ACCOUNT_FROZEN</c>/<c>ACCOUNT_DISABLED</c>/
/// <c>TICKET_SERVICE_NOT_CONFIGURED</c> 与频控 <c>RATE_LIMITED</c>）；<see cref="AuthCenterClientException.ErrorCode"/>
/// 始终透传服务端原始码（未知码不折叠），仅在服务端缺 <c>errorCode</c> 时以 <c>HTTP_{statusCode}</c> 兜底。</para>
/// <para><b>客户端侧自产码</b>：<see cref="Unavailable"/>（网络失败/超时）、<see cref="MalformedResponse"/>
/// （2xx 响应缺失/畸形）、<see cref="InvalidRequest"/>（本地入参被拒的语义码，例如未来扩展校验）。</para>
/// </summary>
public static class AuthCenterClientErrorCodes
{
    /// <summary>票据无效/过期/已用/篡改（服务端 400；票单次消费，重试需重新取票）。</summary>
    public const string TicketInvalid = "TICKET_INVALID";

    /// <summary>账号已冻结（服务端 400；票已消费，重试需重新取票）。</summary>
    public const string AccountFrozen = "ACCOUNT_FROZEN";

    /// <summary>账号已禁用（服务端 400；票已消费，重试需重新取票）。</summary>
    public const string AccountDisabled = "ACCOUNT_DISABLED";

    /// <summary>请求过频（服务端 429；参考 <see cref="AuthCenterClientException.RetryAfterSeconds"/> 退避）。</summary>
    public const string RateLimited = "RATE_LIMITED";

    /// <summary>票据服务未装配（服务端 503；运维/装配缺陷，不是重试可解）。</summary>
    public const string TicketServiceNotConfigured = "TICKET_SERVICE_NOT_CONFIGURED";

    /// <summary>客户端侧：网络失败或 HttpClient 超时（<c>InnerException</c> 携带原始异常）。</summary>
    public const string Unavailable = "AUTH_CENTER_UNAVAILABLE";

    /// <summary>客户端侧：2xx 响应缺失、非 JSON、解析失败或关键字段缺失。</summary>
    public const string MalformedResponse = "MALFORMED_RESPONSE";

    /// <summary>请求无效（服务端契约中的通用入参拒绝码语义；本包不产出，供调用方统一判定）。</summary>
    public const string InvalidRequest = "INVALID_REQUEST";
}
