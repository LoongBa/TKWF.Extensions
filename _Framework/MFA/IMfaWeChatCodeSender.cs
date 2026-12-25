using System;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.MFA;

/// <summary>
/// MFA 微信口令发送端口（消费方实现——无默认，TryAdd/AddConstructibleService 语义）。
/// <para>零扩展间依赖（ADR-MFA-独立扩展与零依赖边界）：MFA 不引 AuthCenter / Federation / Federation.WeChat——
/// 口令投递由消费方领域服务实现本接口（负责 UserId→openid 解析、模板 ID/字段映射/通道配置与模板消息出站），
/// MFA 只在自身领域帧内经 <c>User.Use&lt;IMfaWeChatCodeSender&gt;()</c> 解析。</para>
/// <para>实现形态：需要 <c>User.Use&lt;IExternalIdentityService&gt;()</c> 等跨扩展领域依赖时，实现应继承
/// <c>DomainServiceBase</c> 并经 <c>AddConstructibleService&lt;IMfaWeChatCodeSender, 实现&gt;()</c> 注册（守卫工厂供给
/// DomainUser）；无领域依赖的实现用普通 <c>TryAddScoped</c> 亦可被 <c>User.Use&lt;T&gt;()</c> 取出（两种注册形态均支持）。</para>
/// <para>⚠️ 生产未装配/构造失败 → <see cref="MfaMockForbiddenException"/>（503 语义 fail-closed，对齐 IMfaSmsSender）。</para>
/// </summary>
public interface IMfaWeChatCodeSender : IDomainService
{
    /// <summary>发送微信口令（实现方负责 openid 解析、模板组装与出站；失败抛异常由 MFA 方法层清理孤儿挑战行后传播）。</summary>
    Task SendAsync(MfaWeChatCodeMessage message, CancellationToken ct = default);
}

/// <summary>微信口令消息载荷（openid 与模板映射由消费方 sender 按 UserId 解析；MFA 不感知 openid）。
/// <para><see cref="ToString"/> 遮蔽口令，禁止记录明文（口令泄露风险——日志/诊断/异常消息不得输出 Code）。</para></summary>
public sealed record MfaWeChatCodeMessage(string UserId, string Code, int ExpiresInMinutes)
{
    /// <inheritdoc />
    public override string ToString()
        => $"MfaWeChatCodeMessage {{ UserId = {UserId}, Code = ***, ExpiresInMinutes = {ExpiresInMinutes} }}";
}

/// <summary>用户未绑定公众号 openid（业务提示，非 5xx、非频控——消费方 sender 抛出，MFA 层不拦截原样传播）。</summary>
public sealed class MfaWeChatNotBoundException : InvalidOperationException
{
    public MfaWeChatNotBoundException(string message) : base(message) { }
}
