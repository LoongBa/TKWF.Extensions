using System;
using System.Security.Cryptography;
using System.Text;

namespace TKWF.Sms.TencentCloud;

/// <summary>
/// 腾讯云 API 3.0 签名（TC3-HMAC-SHA256）——零第三方依赖。
/// <para>官方文档：https://cloud.tencent.com/document/api/1124/51865（签名方法 v3）。</para>
/// <para>CanonicalHeaders 固定 <c>content-type;host;x-tc-action</c>（content-type 必须与实际发送逐字节一致）。</para>
/// <para>CredentialScope 固定 <c>{date}/sms/tc3_request</c>（service=sms）；date 必须取 timestamp 的 <b>UTC</b> 日历日。</para>
/// </summary>
internal static class TencentCloudSmsSigner
{
    internal const string Algorithm = "TC3-HMAC-SHA256";
    internal const string Service = "sms";
    internal const string SignedHeaders = "content-type;host;x-tc-action";

    /// <summary>小写 hex SHA-256。</summary>
    internal static string Sha256Hex(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    /// <summary>HMAC-SHA256（key 在前，data 在后）。</summary>
    internal static byte[] HmacSha256(byte[] key, string message)
        => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(message));

    /// <summary>拼接规范请求串（POST + 固定 URI / + 空 query）。</summary>
    internal static string BuildCanonicalRequest(string action, string host, string contentType, string payload)
    {
        var canonicalHeaders =
            $"content-type:{contentType}\n" +
            $"host:{host}\n" +
            $"x-tc-action:{action.ToLowerInvariant()}\n";
        var hashedPayload = Sha256Hex(payload);
        return $"POST\n/\n\n{canonicalHeaders}\n{SignedHeaders}\n{hashedPayload}";
    }

    /// <summary>拼接待签名字符串。</summary>
    internal static string BuildStringToSign(string timestamp, string date, string canonicalRequest)
    {
        var hashedCanonicalRequest = Sha256Hex(canonicalRequest);
        return $"{Algorithm}\n{timestamp}\n{date}/{Service}/tc3_request\n{hashedCanonicalRequest}";
    }

    /// <summary>计算签名（派生密钥链："TC3"+SecretKey → date → service → tc3_request）。</summary>
    internal static string BuildSignature(string secretKey, string date, string stringToSign)
    {
        var secretDate = HmacSha256(Encoding.UTF8.GetBytes("TC3" + secretKey), date);
        var secretService = HmacSha256(secretDate, Service);
        var secretSigning = HmacSha256(secretService, "tc3_request");
        return Convert.ToHexString(HmacSha256(secretSigning, stringToSign)).ToLowerInvariant();
    }

    /// <summary>拼接 Authorization 头值。</summary>
    internal static string BuildAuthorization(string secretId, string date, string signature)
        => $"{Algorithm} Credential={secretId}/{date}/{Service}/tc3_request, SignedHeaders={SignedHeaders}, Signature={signature}";
}
