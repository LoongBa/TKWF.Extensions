using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Web.Authentication;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// AuthCenter Bearer 验签器（框架通用 Bearer 管线端口 <see cref="IBearerTokenVerifier"/> 实现，v0.18.0 Phase 1）。
/// <para>域钩子注册（<see cref="AuthCenterExtensionInitializer{TUserInfo}"/>.ConfigureServices）：
/// <c>TryAddScoped&lt;IBearerTokenVerifier, AuthCenterBearerTokenVerifier&gt;()</c>——接线型适配器归 Domain 钩子
/// （Web 钩子注册扩展普通类型会撞 <c>TKWF_SG1b_WEBEXT_001</c> Error，Oracle P0-1）。</para>
/// <para>验签：游客帧存在（<c>UseWebSession</c> 装配）→ <c>actor.Use&lt;ITokenVerifier&gt;()</c>（AOP 帧内供给守卫工厂）；
/// 无游客帧 → 回落 <c>services.GetRequiredService&lt;ITokenVerifier&gt;()</c>（仅当消费方手工注册普通实现时可用，如隔离测试；
/// 生产宿主未装配 UseWebSession 时该回落会撞守卫工厂，故生产须装配 UseWebSession——ADR160 定 actor 可为游客帧/无帧回落解析，本注为守卫工厂机制推论）。
/// 无效令牌由 <see cref="ITokenVerifier"/> 抛 <see cref="System.Security.Authentication.AuthenticationException"/>。</para>
/// <para>结果映射：<see cref="TokenValidationResult"/> → <see cref="BearerTokenVerificationResult"/>——顶层
/// <c>UserId/Jti/ExpiresAtUtc</c> 与 <see cref="AuthCenterTokenClaimKeys"/> 规范键按同规则构建（Claims 补齐规范化值）。</para>
/// </summary>
internal sealed class AuthCenterBearerTokenVerifier : IBearerTokenVerifier
{
    public async Task<BearerTokenVerificationResult> VerifyAsync(
        IDomainUser? actor,
        IServiceProvider services,
        string token,
        CancellationToken ct = default)
    {
        var verifier = actor is not null
            ? actor.Use<ITokenVerifier>()
            : services.GetRequiredService<ITokenVerifier>();

        var result = await verifier.VerifyAsync(token, ct).ConfigureAwait(false);

        var expiresAtUtc = new DateTimeOffset(DateTime.SpecifyKind(result.ExpiresAtUtc, DateTimeKind.Utc));
        var claims = new Dictionary<string, string>(result.Claims, StringComparer.Ordinal)
        {
            [AuthCenterTokenClaimKeys.UserId] = result.UserId,
            [AuthCenterTokenClaimKeys.Jti] = result.Jti,
            [AuthCenterTokenClaimKeys.Exp] = expiresAtUtc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            [AuthCenterTokenClaimKeys.AuthType] = result.AuthType,
            [AuthCenterTokenClaimKeys.AuthLevel] = result.AuthLevel.ToString(CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrEmpty(result.ChannelType))
            claims[AuthCenterTokenClaimKeys.ChannelType] = result.ChannelType;
        else
            claims.Remove(AuthCenterTokenClaimKeys.ChannelType);

        return new BearerTokenVerificationResult(result.UserId, result.Jti, expiresAtUtc, claims);
    }
}
