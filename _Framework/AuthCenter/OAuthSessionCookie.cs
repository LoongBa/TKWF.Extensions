using System;
using System.Security.Cryptography;
using System.Text;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Utility.OAuthClient;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// SSO 会话 cookie（<c>__Secure-ac-sess</c>）静态 helper（v0.29.0 2b §2.4/§2.7 冻结签名；无状态、无 DI 注册）。
/// <para>值 = <c>base64url(ICredentialProtector.Protect(UTF8("sso:" + sid)))</c>（框架 AES-256-GCM 认证加密；不含明文 <c>sid</c>，
/// 前缀 <c>"sso:"</c> 作域分离 purpose）。写归 WP-C <c>LoginInteractionService</c>（<c>verify</c> 成功后 1 行调用
/// <see cref="BuildSetCookieHeader"/>），读/清归 2b（<c>/authorize</c> 经 <see cref="TryReadSessionId"/>、<c>/end_session</c> 经
/// <see cref="BuildClearCookieHeader"/>）。</para>
/// <para>加密器可用性由 WP-C <c>AC-DIAG-008</c> 条件 ④ 启动 fail-fast 保障；<c>NullCredentialProtector</c> 的
/// <see cref="InvalidOperationException"/> 属配置缺陷，原样上抛（不静默降级）。</para>
/// </summary>
internal static class OAuthSessionCookie
{
    /// <summary>cookie 名。</summary>
    public const string Name = "__Secure-ac-sess";

    /// <summary>cookie 路径（<c>/authorize</c>、<c>/end_session</c>、<c>/auth/login-interaction/*</c> 均可达；不放 Domain）。</summary>
    public const string Path = "/auth/";

    /// <summary>域分隔前缀（与 WP-C 绑定 cookie 的明文区分）。</summary>
    public const string SsoPrefix = "sso:";

    /// <summary><c>OAuthSessionEntity.SessionId</c> 列宽上限（<c>sid</c> ≤ 64）。</summary>
    private const int MaxSessionIdLength = 64;

    /// <summary>构造 cookie 值：<c>base64url(protector.Protect(UTF8("sso:" + sessionId)))</c>；写路径异常由调用方按 500 处理。</summary>
    public static string CreateValue(ICredentialProtector protector, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(protector);
        if (string.IsNullOrEmpty(sessionId))
            throw new ArgumentException("sessionId 不能为空", nameof(sessionId));

        var plaintext = Encoding.UTF8.GetBytes(SsoPrefix + sessionId);
        var protectedBlob = protector.Protect(plaintext);
        return Base64Url.Encode(Encoding.UTF8.GetBytes(protectedBlob));
    }

    /// <summary>读取 cookie 值 → <c>sid</c>（base64url 解码 → <c>Unprotect</c> → UTF8 → 校验前缀 <c>"sso:"</c> → <c>sid</c> 非空且 ≤ 64）。
    /// 输入型失败（格式/解密/前缀/空）→ <c>null</c>（按无会话，不抛）；<c>NullCredentialProtector</c> 的
    /// <see cref="InvalidOperationException"/> 原样上抛（由端点收敛 500，fail-loud）。</summary>
    public static string? TryReadSessionId(ICredentialProtector protector, string? cookieValue)
    {
        ArgumentNullException.ThrowIfNull(protector);
        if (string.IsNullOrWhiteSpace(cookieValue))
            return null;

        byte[] protectedBlobBytes;
        try
        {
            protectedBlobBytes = Base64Url.Decode(cookieValue.Trim());
        }
        catch (FormatException)
        {
            return null;
        }

        byte[] plaintext;
        try
        {
            plaintext = protector.Unprotect(Encoding.UTF8.GetString(protectedBlobBytes));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            return null;
        }

        var text = Encoding.UTF8.GetString(plaintext);
        if (!text.StartsWith(SsoPrefix, StringComparison.Ordinal))
            return null;

        var sessionId = text[SsoPrefix.Length..];
        if (sessionId.Length == 0 || sessionId.Length > MaxSessionIdLength)
            return null;

        return sessionId;
    }

    /// <summary><c>__Secure-ac-sess=&lt;value&gt;; Path=/auth/; HttpOnly; Secure; SameSite=Lax</c>（含值）。</summary>
    public static string BuildSetCookieHeader(ICredentialProtector protector, string sessionId)
        => $"{Name}={CreateValue(protector, sessionId)}; Path={Path}; HttpOnly; Secure; SameSite=Lax";

    /// <summary><c>__Secure-ac-sess=; Max-Age=0; Path=/auth/; HttpOnly; Secure; SameSite=Lax</c>（清除）。</summary>
    public static string BuildClearCookieHeader()
        => $"{Name}=; Max-Age=0; Path={Path}; HttpOnly; Secure; SameSite=Lax";
}
