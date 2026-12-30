using System;

namespace TKWF.Ext.AuthCenter.Client;

/// <summary>
/// 认证中心薄客户端配置（<see cref="AuthCenterClientServiceCollectionExtensions.AddAuthCenterClient"/> 与
/// <see cref="AuthCenterTicketClient"/> 共用；无状态、无凭证字段——ticket 由调用方逐次传入）。
/// <para><b>BaseAddress</b>（必填）：认证中心宿主根地址（绝对 http/https URI）。可含路径前缀（反向代理子路径部署，
/// 如 <c>https://host/authcenter/</c>）——与 <see cref="TicketRedeemPath"/> 拼接时保留该前缀（见
/// <see cref="AuthCenterTicketClient"/> 的 URL 合并语义）；不得含查询串或片段。</para>
/// <para><b>TicketRedeemPath</b>（默认 <c>/api/auth/login/ticket/redeem</c>）：相对宿主根的路径；前导 <c>/</c>
/// 会被规范化为相对拼接（即以 BaseAddress（含路径前缀）为根），不接受绝对 URL 或协议相对 URL（<c>//host/...</c>）。</para>
/// <para><b>Timeout</b>（默认 15 秒，须大于 <see cref="TimeSpan.Zero"/>）：赋给 <see cref="System.Net.Http.HttpClient.Timeout"/>；
/// 超时归并为 <see cref="AuthCenterClientException"/>（ErrorCode = <see cref="AuthCenterClientErrorCodes.Unavailable"/>）。</para>
/// </summary>
public sealed class AuthCenterClientOptions
{
    /// <summary>业务兑票默认路径（私有便捷面路由，<c>POST</c>）。</summary>
    public const string DefaultTicketRedeemPath = "/api/auth/login/ticket/redeem";

    /// <summary>认证中心宿主根地址（必填绝对 http/https URI；可含路径前缀）。</summary>
    public Uri? BaseAddress { get; set; }

    /// <summary>业务兑票路径（相对宿主根；默认 <see cref="DefaultTicketRedeemPath"/>）。</summary>
    public string TicketRedeemPath { get; set; } = DefaultTicketRedeemPath;

    /// <summary>HTTP 超时（默认 15 秒；须大于 <see cref="TimeSpan.Zero"/>）。</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);
}
