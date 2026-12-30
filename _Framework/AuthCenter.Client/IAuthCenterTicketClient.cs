using System.Threading;
using System.Threading.Tasks;
using TKWF.Ext.Federation;

namespace TKWF.Ext.AuthCenter.Client;

/// <summary>
/// 认证中心业务兑票客户端（私有便捷面 · 无状态薄客户端）。
/// <para>向认证中心私有便捷业务兑票端点发起 <c>POST</c>（默认 <c>/api/auth/login/ticket/redeem</c>）：
/// 请求体为 <see cref="TKWF.Ext.AuthCenter.ExternalTicketRedeemRequest"/>（JSON 单键 <c>ticket</c>），
/// 成功返回票据载荷 <see cref="FederatedTicketPayload"/> 明文（不建会话、不发令牌）。</para>
/// <para><b>语义边界</b>：<b>不自动重试</b>（票据单次消费，重试 = 重新取票）；<b>不签发认证凭据 / token</b>、
/// 不做登录编排与令牌缓存（登录侧归认证中心登录面 / 后续标准登录流）；<b>标准 OIDC/OAuth2 协议接入</b>不走本接口
/// （走标准 OIDC 库或框架 <c>Utility.OAuthClient</c>，WP-B 后）。</para>
/// </summary>
public interface IAuthCenterTicketClient
{
    /// <summary>兑付单次业务票据并返回票据载荷（<c>POST</c>；不自动重试）。</summary>
    /// <param name="ticket">票据（必填非空白；不记录到日志）。</param>
    /// <param name="ct">取消令牌（调用方取消原样透传 <see cref="System.OperationCanceledException"/>）。</param>
    /// <returns>票据载荷。</returns>
    /// <exception cref="System.ArgumentException"><paramref name="ticket"/> 为空或空白。</exception>
    /// <exception cref="AuthCenterClientException">网络失败 / 超时（<see cref="AuthCenterClientErrorCodes.Unavailable"/>）、
    /// 非 2xx（服务端 <c>errorCode</c> 或 <c>HTTP_{statusCode}</c> 兜底）、2xx 响应畸形（<see cref="AuthCenterClientErrorCodes.MalformedResponse"/>）。</exception>
    Task<FederatedTicketPayload> RedeemTicketAsync(string ticket, CancellationToken ct = default);
}
