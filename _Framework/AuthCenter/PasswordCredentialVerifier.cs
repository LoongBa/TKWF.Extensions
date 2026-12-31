using System;
using System.Globalization;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Utility.Cryptography;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 口令凭据校验共享核（v0.25.0 WP-E，Oracle P2-1/P2-2）——<see cref="PasswordAuthenticationProvider"/>（SecurePassword
/// 客户端 hash 比对）、<see cref="PasswordVerificationService"/>（服务端明文校验）与 <see cref="AccountProvisioningService"/>
/// （明文复杂度策略）共用同一份解保护/组装格式预检/常量时间比对/复杂度校验逻辑，禁止并行实现第二份 PBKDF2 或固定时间比较。
/// <para>存储组装格式（<c>{iterations}.{b64salt}.{b64hash}</c>）与 <c>PasswordHasher</c> 契约一致：
/// 迭代数 ∈ [100000, 5000000]、盐长 ∈ {16, 32} 字节（16 = 服务端 <c>PasswordHasher.HashPassword</c> 默认，
/// 32 = SecurePassword 客户端契约）、hash 恰 32 字节。</para>
/// <para>格式预检完整化（P2-1）：先做全量格式预检再比对，畸形/坏 base64/越界迭代/非法盐长一律判
/// <see cref="PasswordVerificationFailureCodes.PasswordFormatInvalid"/>，不再误报 <c>PASSWORD_MISMATCH</c>。</para>
/// </summary>
internal static class PasswordCredentialVerifier
{
    /// <summary>PBKDF2 迭代数下限（与 <c>PasswordHasher</c> 契约一致——低于此拒绝，防弱强度注入）。</summary>
    internal const int MinIterations = 100_000;

    /// <summary>PBKDF2 迭代数上限（与 <c>PasswordHasher</c> 契约一致——防畸形 hash 的迭代数 DoS 注入）。</summary>
    internal const int MaxIterations = 5_000_000;

    /// <summary>hash 长度（PBKDF2-SHA256 输出 32 字节）。</summary>
    internal const int KeySizeBytes = 32;

    /// <summary>允许的盐长集合（16 = 服务端默认 / 32 = SecurePassword 客户端契约）。</summary>
    private static readonly int[] SaltSizes = [16, KeySizeBytes];

    private static readonly int[] HashSizes = [KeySizeBytes];

    /// <summary>
    /// 解保护存储 blob 并做组装格式全量预检（段数/迭代数范围/盐长/hash 长度/严格 base64）。
    /// <para>失败语义：空 blob → <see cref="PasswordVerificationFailureCodes.PasswordNotSet"/>；
    /// 解保护抛 <see cref="CryptographicException"/> 或 protector 不可用（<see cref="InvalidOperationException"/>，
    /// 如未配置密钥时的 <c>NullCredentialProtector</c>）→ <see cref="PasswordVerificationFailureCodes.PasswordDecryptFailed"/>（fail-closed）；
    /// 格式不合法 → <see cref="PasswordVerificationFailureCodes.PasswordFormatInvalid"/>。</para>
    /// </summary>
    internal static AssembledCredentialResult UnprotectAssembled(ICredentialProtector protector, string secretHash)
    {
        ArgumentNullException.ThrowIfNull(protector);
        if (string.IsNullOrEmpty(secretHash))
            return AssembledCredentialResult.Fail(PasswordVerificationFailureCodes.PasswordNotSet);

        string assembled;
        try
        {
            assembled = Encoding.UTF8.GetString(protector.Unprotect(secretHash));
        }
        catch (CryptographicException)
        {
            return AssembledCredentialResult.Fail(PasswordVerificationFailureCodes.PasswordDecryptFailed);   // 密钥变更/非法 blob
        }
        catch (FormatException)
        {
            // 生产 protector（AesGcmCredentialProtector）对非 base64 blob 抛 FormatException——与既有
            // PasswordAuthenticationProvider 语义一致映射为格式错误（不把坏 blob 变成未处理异常）
            return AssembledCredentialResult.Fail(PasswordVerificationFailureCodes.PasswordFormatInvalid);
        }
        catch (InvalidOperationException)
        {
            // protector 不可用/未就绪（如未配置 CredentialProtectionKeyBase64 时的 NullCredentialProtector，
            // 其 Unprotect 抛 InvalidOperationException）→ fail-closed 归一为解密失败，不把异常冒泡到调用方（DMP-Lite 反馈，BR-50）
            return AssembledCredentialResult.Fail(PasswordVerificationFailureCodes.PasswordDecryptFailed);
        }

        if (!TryDecodeAssembled(assembled, out var hash, out var iterations, out var saltLength))
            return AssembledCredentialResult.Fail(PasswordVerificationFailureCodes.PasswordFormatInvalid);

        return AssembledCredentialResult.Ok(assembled, hash!, iterations, saltLength);
    }

    /// <summary>
    /// SecurePassword 客户端 hash 比对（<see cref="PasswordAuthenticationProvider"/> 路径）：解保护 + 全量格式预检后
    /// <c>FixedTimeEquals</c> 比对 <paramref name="submittedClientHashHex"/>（hex 32 字节）。
    /// </summary>
    /// <returns>校验通过返回 null；否则返回 <see cref="PasswordVerificationFailureCodes"/> 之一。</returns>
    internal static string? VerifyClientHash(ICredentialProtector protector, string secretHash, string submittedClientHashHex)
    {
        if (string.IsNullOrWhiteSpace(submittedClientHashHex))
            return PasswordVerificationFailureCodes.PasswordRequired;

        var parsed = UnprotectAssembled(protector, secretHash);
        if (!parsed.Success) return parsed.FailureCode;

        byte[] submitted;
        try
        {
            submitted = Convert.FromHexString(submittedClientHashHex);
        }
        catch (FormatException)
        {
            return PasswordVerificationFailureCodes.PasswordFormatInvalid;   // 非法 hex
        }

        if (submitted.Length != KeySizeBytes || !CryptographicOperations.FixedTimeEquals(submitted, parsed.Hash!))
            return PasswordVerificationFailureCodes.PasswordMismatch;

        return null;
    }

    /// <summary>
    /// 服务端明文校验（D1）：解保护 + 全量格式预检后委托框架 <see cref="PasswordHasher.VerifyPassword"/> 做
    /// PBKDF2-HMAC-SHA256 常量时间比对（既有 SecurePassword 记录与服务端盐哈希记录同格式可验）。
    /// </summary>
    /// <returns>校验通过返回 null；否则返回 <see cref="PasswordVerificationFailureCodes"/> 之一（异常按 fail-closed，不抛）。</returns>
    internal static string? VerifyPlaintext(ICredentialProtector protector, string secretHash, string password)
    {
        if (string.IsNullOrEmpty(password))
            return PasswordVerificationFailureCodes.PasswordRequired;

        var parsed = UnprotectAssembled(protector, secretHash);
        if (!parsed.Success) return parsed.FailureCode;

        try
        {
            return PasswordHasher.VerifyPassword(password, parsed.Assembled!)
                ? null
                : PasswordVerificationFailureCodes.PasswordMismatch;
        }
        catch (CryptographicException)
        {
            return PasswordVerificationFailureCodes.PasswordDecryptFailed;   // fail-closed：不视为通过
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
        {
            return PasswordVerificationFailureCodes.PasswordFormatInvalid;
        }
    }

    /// <summary>
    /// 服务端明文校验 + 升级判定（v0.26.0 WP-C §4.5——rehash-on-login 只读扩展；<b>只读</b>：本方法不写任何存储，
    /// 写回只经 <c>ICredentialWriteCore.UpgradeHashAsync</c>）：校验通过返回 null；需要升级时经
    /// <paramref name="upgradedAssembled"/> 给出升级后的组装串（<see cref="PasswordHasher.HashPassword"/>，盐 16 字节）。
    /// <para>判定 <c>NeedsRehash</c>：<c>iterations &lt; targetIterations</c> 或 <c>saltLength != 16</c>（32 字节盐 =
    /// SecurePassword 客户端契约旧格式 → 升级为 16 盐服务端哈希）。</para>
    /// </summary>
    internal static string? VerifyPlaintextWithUpgrade(
        ICredentialProtector protector, string secretHash, string password, int targetIterations,
        out string? upgradedAssembled)
    {
        upgradedAssembled = null;
        if (string.IsNullOrEmpty(password))
            return PasswordVerificationFailureCodes.PasswordRequired;

        var parsed = UnprotectAssembled(protector, secretHash);
        if (!parsed.Success) return parsed.FailureCode;

        try
        {
            if (!PasswordHasher.VerifyPassword(password, parsed.Assembled!))
                return PasswordVerificationFailureCodes.PasswordMismatch;
        }
        catch (CryptographicException)
        {
            return PasswordVerificationFailureCodes.PasswordDecryptFailed;   // fail-closed：不视为通过
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
        {
            return PasswordVerificationFailureCodes.PasswordFormatInvalid;
        }

        var needsRehash = parsed.Iterations < targetIterations || parsed.SaltLength != 16;
        if (needsRehash)
            upgradedAssembled = PasswordHasher.HashPassword(password, targetIterations);
        return null;
    }

    /// <summary>
    /// 明文口令复杂度策略校验（P2-2——落共享核供 Provisioning 与后续 WP-C 标准登录/重哈希复用）：
    /// <c>EnforcePolicy=false</c> 直接通过；否则按 <see cref="PasswordPolicyOptions.MinLength"/> 与
    /// <see cref="PasswordPolicyOptions.MinCategories"/>（大写/小写/数字/符号 4 类中至少含 N 类）校验。
    /// 不满足抛 <see cref="AuthenticationException"/>（<c>PASSWORD_POLICY_VIOLATION</c>——与既有密码门面同码）。
    /// </summary>
    internal static void ValidatePasswordPolicyComplexity(PasswordPolicyOptions policy, string password)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (!policy.EnforcePolicy) return;

        if (string.IsNullOrEmpty(password) || password.Length < policy.MinLength)
            throw new AuthenticationException("PASSWORD_POLICY_VIOLATION");

        if (policy.MinCategories <= 0) return;

        var hasUpper = false;
        var hasLower = false;
        var hasDigit = false;
        var hasOther = false;
        foreach (var ch in password)
        {
            if (char.IsUpper(ch)) hasUpper = true;
            else if (char.IsLower(ch)) hasLower = true;
            else if (char.IsDigit(ch)) hasDigit = true;
            else if (IsSymbolCategory(ch)) hasOther = true;
        }

        var categories = (hasUpper ? 1 : 0) + (hasLower ? 1 : 0) + (hasDigit ? 1 : 0) + (hasOther ? 1 : 0);
        if (categories < policy.MinCategories)
            throw new AuthenticationException("PASSWORD_POLICY_VIOLATION");
    }

    /// <summary>是否符号类（显式仅标点/符号，不用 catch-all——空白/控制符/非分类字符不计入类别）。</summary>
    private static bool IsSymbolCategory(char ch) => char.IsPunctuation(ch) || char.IsSymbol(ch);

    /// <summary>组装格式全量预检：三段 + 迭代数范围 + 严格 base64 盐（16/32 字节）+ 严格 base64 hash（32 字节）。
    /// 校验通过时带出解析后的 <paramref name="iterations"/> 与 <paramref name="saltLength"/>（WP-C §4.3 Restore 白名单 / §4.5 rehash 判定共用口径）。</summary>
    internal static bool TryDecodeAssembled(string assembled, out byte[]? hash, out int iterations, out int saltLength)
    {
        hash = null;
        iterations = 0;
        saltLength = 0;
        var parts = assembled.Split('.', 3);
        if (parts.Length != 3) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedIterations)) return false;
        if (parsedIterations < MinIterations || parsedIterations > MaxIterations) return false;
        if (!TryDecodeSegment(parts[1], SaltSizes, out var saltBytes)) return false;
        if (!TryDecodeSegment(parts[2], HashSizes, out var hashBytes)) return false;
        iterations = parsedIterations;
        saltLength = saltBytes!.Length;
        hash = hashBytes;
        return true;
    }

    /// <summary>严格 base64 段解码（非法字符/非规范填充/解码长度不符一律失败，不抛）。</summary>
    private static bool TryDecodeSegment(string base64, int[] expectedLengths, out byte[]? bytes)
    {
        bytes = null;
        if (base64.Length == 0) return false;
        foreach (var expectedLength in expectedLengths)
        {
            var buffer = new byte[expectedLength];
            if (Convert.TryFromBase64String(base64, buffer, out var written) && written == expectedLength)
            {
                bytes = buffer;
                return true;
            }
        }
        return false;
    }
}

/// <summary>解保护 + 组装格式预检结果（<see cref="PasswordCredentialVerifier.UnprotectAssembled"/> 返回）。</summary>
/// <param name="Success">是否可用（true 时 <paramref name="Assembled"/> 与 <paramref name="Hash"/> 非空）。</param>
/// <param name="Assembled">解保护后的组装格式串。</param>
/// <param name="Hash">b64hash 段解码后的 32 字节（客户端 hash / 服务端 PBKDF2 输出）。</param>
/// <param name="Iterations">解析出的 PBKDF2 迭代数（成功时；失败为 0）——rehash 判定用。</param>
/// <param name="SaltLength">解析出的盐字节长度（16/32；成功时；失败为 0）——rehash 判定用。</param>
/// <param name="FailureCode">失败码（<see cref="PasswordVerificationFailureCodes"/> 常量）。</param>
internal sealed record AssembledCredentialResult(bool Success, string? Assembled, byte[]? Hash, string? FailureCode, int Iterations, int SaltLength)
{
    public static AssembledCredentialResult Ok(string assembled, byte[] hash, int iterations, int saltLength)
        => new(true, assembled, hash, null, iterations, saltLength);

    public static AssembledCredentialResult Fail(string failureCode) => new(false, null, null, failureCode, 0, 0);
}
