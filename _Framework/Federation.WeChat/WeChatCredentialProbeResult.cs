namespace TKWF.Federation.WeChat;

/// <summary>
/// 微信凭证连通性探测结果（<see cref="WeChatApiClient.ProbeCredentialsAsync"/> 返回——结构化、脱敏，不含任何凭证明文/密文/access_token 或含密钥 URL）。
/// </summary>
/// <param name="Success">是否通过微信上游凭证校验。</param>
/// <param name="ErrorCode">失败错误码（与 <c>WeChatChannels.Abstractions</c> 的 <c>WeChatChannelErrorCodes</c> 同名同值；成功为 null）。</param>
/// <param name="Message">脱敏短消息。</param>
/// <param name="UpstreamErrCode">微信上游 errcode（可空）。</param>
/// <param name="LatencyMs">探测耗时（毫秒）。</param>
public sealed record WeChatCredentialProbeResult(
    bool Success,
    string? ErrorCode,
    string? Message,
    int? UpstreamErrCode,
    long LatencyMs);
