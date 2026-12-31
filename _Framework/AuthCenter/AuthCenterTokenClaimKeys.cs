namespace TKWF.Ext.AuthCenter;

/// <summary>
/// AuthCenter JWT 规范 claim 键单源（v0.18.0 Phase 1，v4.10.176 边界收敛；v0.31.0 公开——消费方 restorer/校验可直接引用，禁字面量散写）。
/// <para>单源四处共用：<see cref="AuthCenterBearerTokenVerifier"/> 写入 / <see cref="AuthCenterBearerClaimMapper"/>（v0.31.0 起，原
/// <see cref="AuthCenterWebExtension{TUserInfo}"/> 私有 restorer 转换上移）读取 / <see cref="TokenService"/>（<c>ValidateTokenAsync</c> 与
/// <c>GetCurrentTokenInfoAsync</c>）读写——禁止字面量散写，防键漂移。</para>
/// <para>顶层字段与 Claims 规范键按同规则构建：<c>userId</c>/<c>jti</c>/<c>exp</c>/<c>authType</c>/<c>auth_level</c> 必填；
/// <c>channel_type</c> 仅外部 IdP 登录 token 写入（可缺省）。</para>
/// </summary>
public static class AuthCenterTokenClaimKeys
{
    public const string UserId = "userId";
    public const string Jti = "jti";
    public const string Exp = "exp";
    public const string AuthType = "authType";
    public const string AuthLevel = "auth_level";
    public const string ChannelType = "channel_type";

    /// <summary>claims 缺规范键（或键形态非法）的统一 fail-closed 错误码（AuthenticationException 消息）。</summary>
    public const string InvalidClaimsCode = "TOKEN_CLAIMS_INVALID";
}
