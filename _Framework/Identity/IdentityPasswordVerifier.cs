using System;
using System.Globalization;
using System.Security.Cryptography;
using TKW.Framework.Utility.Cryptography;

namespace TKWF.Ext.Identity;

/// <summary>
/// Identity 密码校验器（框架 v4.10.234 适配）——兼容两种<b>现行</b>凭据格式（均非历史兼容垫片）：
/// <list type="number">
/// <item><b>服务端散列格式</b>（<c>PasswordHasher.HashPassword</c> 产出，16 bytes 随机盐 + 32 bytes PBKDF2 哈希）——
/// 委托框架 <see cref="PasswordHasher.VerifyPassword"/>（单一权威，含 100k~5M 迭代/严格 Base64/长度校验）；</item>
/// <item><b>SecurePassword 客户端组装格式</b>（<c>IdentityPasswordManager</c> / <c>IAuthAccountService</c> /
/// <c>DomainUserHelperBase</c> / <c>AuthController.RequestChallengeAsync</c> 契约：客户端 32 bytes 随机盐 +
/// 客户端 PBKDF2(newPassword, salt) 32 bytes 哈希，格式同 <c>{iterations}.{b64salt}.{b64hash}</c>）——
/// 框架 <see cref="PasswordHasher.VerifyPassword"/> v4.10.219 起严格校验盐长度 == 16 bytes，会拒绝 32 bytes
/// SecurePassword 盐（已转达框架组协调；本类按同一 fail-closed 契约校验 32 bytes 盐，其余解析规则与框架同源）。</item>
/// </list>
/// <para>fail-closed：畸形串/非法 Base64/长度不符/迭代越界 [100000, 5000000] 一律 false 不抛；null 参数仍抛
/// <see cref="ArgumentNullException"/>。</para>
/// </summary>
internal static class IdentityPasswordVerifier
{
    private const int MinIterations = 100_000;
    private const int MaxIterations = 5_000_000;
    private const int ClientSaltSize = 32;
    private const int HashSize = 32;

    private static readonly HashAlgorithmName HashAlgorithm = HashAlgorithmName.SHA256;

    public static bool Verify(string password, string hashedPassword)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(hashedPassword);

        // ① 框架服务端散列格式（16 bytes 盐）：委托框架单一权威
        if (PasswordHasher.VerifyPassword(password, hashedPassword)) return true;

        // ② SecurePassword 客户端组装格式（32 bytes 盐）
        return VerifyClientSecurePassword(password, hashedPassword);
    }

    private static bool VerifyClientSecurePassword(string password, string hashedPassword)
    {
        var parts = hashedPassword.Split('.', 3);
        if (parts.Length != 3) return false;

        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations)) return false;
        if (iterations < MinIterations || iterations > MaxIterations) return false;

        if (!TryDecodeBase64Exact(parts[1], ClientSaltSize, out var salt)) return false;
        if (!TryDecodeBase64Exact(parts[2], HashSize, out var expectedHash)) return false;

        var actualHash = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithm, HashSize);
        return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
    }

    private static bool TryDecodeBase64Exact(string base64, int expectedLength, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (base64.Length == 0) return false;

        var buffer = new byte[expectedLength];
        if (!Convert.TryFromBase64String(base64, buffer, out var written) || written != expectedLength)
            return false;
        bytes = buffer;
        return true;
    }
}
