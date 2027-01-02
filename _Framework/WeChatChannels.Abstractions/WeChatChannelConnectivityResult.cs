using System;

namespace TKWF.Ext.WeChatChannels;

/// <summary>
/// 通道连通性测试结果（<see cref="IChannelConfigService.TestConnectivityAsync"/> 返回——结构化结果，不含任何凭证明文/密文/access_token 或含密钥 URL）。
/// </summary>
/// <param name="Success">是否成功通过微信上游凭证校验。</param>
/// <param name="ErrorCode">失败错误码（<see cref="WeChatChannelErrorCodes"/> 常量；成功为 null）。</param>
/// <param name="Message">脱敏短消息（不含密钥/token/URL）。</param>
/// <param name="UpstreamErrCode">微信上游 errcode（上游返回时携带，可空）。</param>
/// <param name="LatencyMs">探测耗时（毫秒）。</param>
/// <param name="CheckedAtUtc">测试时间（UTC）。</param>
public sealed record WeChatChannelConnectivityResult(
    bool Success,
    string? ErrorCode,
    string? Message,
    int? UpstreamErrCode,
    long LatencyMs,
    DateTime CheckedAtUtc);
