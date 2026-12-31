using System;
using System.Globalization;
using System.Security.Authentication;
using TKW.Framework.Domain.Web.Authentication;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 框架 Bearer 验签产物 → AuthCenter <see cref="TokenValidationResult"/> 的公开转换（v0.31.0；消费方 A″ restorer 直接复用）。
/// <para>规范键经公开 <see cref="AuthCenterTokenClaimKeys"/> 单源读取；缺 <c>authType</c>/<c>auth_level</c> 或
/// <c>auth_level</c> 非整数 → fail-closed 抛 <see cref="AuthenticationException"/>（<see cref="AuthCenterTokenClaimKeys.InvalidClaimsCode"/>
/// ——框架中间件 restorer 域恒 401）。</para>
/// </summary>
public static class AuthCenterBearerClaimMapper
{
    /// <summary>把框架 <see cref="BearerTokenVerificationResult"/> 转换为 AuthCenter typed 验签结果（fail-closed）。</summary>
    public static TokenValidationResult ToTokenValidationResult(BearerTokenVerificationResult verification)
    {
        ArgumentNullException.ThrowIfNull(verification);

        var claims = verification.Claims;
        if (!claims.TryGetValue(AuthCenterTokenClaimKeys.AuthType, out var authType) || string.IsNullOrWhiteSpace(authType))
            throw new AuthenticationException(AuthCenterTokenClaimKeys.InvalidClaimsCode);
        if (!claims.TryGetValue(AuthCenterTokenClaimKeys.AuthLevel, out var authLevelText)
            || string.IsNullOrWhiteSpace(authLevelText)
            || !int.TryParse(authLevelText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var authLevel))
            throw new AuthenticationException(AuthCenterTokenClaimKeys.InvalidClaimsCode);
        var channelType = claims.TryGetValue(AuthCenterTokenClaimKeys.ChannelType, out var rawChannelType)
            ? rawChannelType
            : null;
        return new TokenValidationResult(
            verification.UserId,
            authType,
            authLevel,
            verification.Jti,
            verification.ExpiresAtUtc.UtcDateTime,
            claims,
            channelType);
    }
}