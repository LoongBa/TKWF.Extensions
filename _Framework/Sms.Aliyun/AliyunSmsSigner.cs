using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace TKWF.Sms.Aliyun;

/// <summary>
/// 阿里云 OpenAPI V3 签名（ACS3-HMAC-SHA256）——零第三方依赖。
/// <para>官方文档：https://help.aliyun.com/zh/sdk/product-overview/v3-request-structure-and-signature（V3 签名机制）。</para>
/// <para>RFC3986 编码：仅 <c>A-Za-z0-9-_.~</c> 不编码；空格 → <c>%20</c>、<c>*</c> → <c>%2A</c>。
/// <c>Signature = Hex(HMAC-SHA256(AccessKeySecret, "ACS3-HMAC-SHA256\n" + Hex(SHA256(CanonicalRequest))))</c>（无 <c>&amp;</c> 后缀）。</para>
/// </summary>
internal static class AliyunSmsSigner
{
    internal const string Algorithm = "ACS3-HMAC-SHA256";

    /// <summary>小写 hex SHA-256。</summary>
    internal static string Sha256Hex(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    /// <summary>HMAC-SHA256（key 在前，data 在后）。</summary>
    internal static byte[] HmacSha256(byte[] key, string message)
        => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(message));

    /// <summary>RFC3986 百分号编码（Aliyun 规则：仅 URL 非保留字符保留）。</summary>
    internal static string PercentEncode(string value)
    {
        // .NET Uri.EscapeDataString 按 RFC3986 保留 A-Z a-z 0-9 - . _ ~，空格 %20、* %2A。
        return Uri.EscapeDataString(value);
    }

    /// <summary>规范化查询串（参数名 ASCII 升序，名/值分别编码，<c>&amp;</c> 连接）。</summary>
    internal static string BuildCanonicalQueryString(IReadOnlyDictionary<string, string> parameters)
        => string.Join("&", parameters
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{PercentEncode(kv.Key)}={PercentEncode(kv.Value)}"));

    /// <summary>规范化请求头（键小写、ASCII 升序、值 trim、<c>key:value\n</c> 拼接）。</summary>
    internal static string BuildCanonicalHeaders(IReadOnlyDictionary<string, string> headers)
    {
        var builder = new StringBuilder();
        foreach (var (key, value) in headers.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            builder.Append(key.ToLowerInvariant())
                .Append(':')
                .Append(value.Trim())
                .Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>已签名头列表（键小写、ASCII 升序、<c>;</c> 连接）。</summary>
    internal static string BuildSignedHeaders(IEnumerable<string> headerNames)
        => string.Join(";", headerNames
            .Select(name => name.ToLowerInvariant())
            .OrderBy(name => name, StringComparer.Ordinal));

    /// <summary>拼接规范请求串。</summary>
    internal static string BuildCanonicalRequest(
        string method, string canonicalUri, string canonicalQuery,
        string canonicalHeaders, string signedHeaders, string payloadHash)
        => $"{method}\n{canonicalUri}\n{canonicalQuery}\n{canonicalHeaders}\n{signedHeaders}\n{payloadHash}";

    /// <summary>拼接待签名字符串。</summary>
    internal static string BuildStringToSign(string canonicalRequest)
        => $"{Algorithm}\n{Sha256Hex(canonicalRequest)}";

    /// <summary>计算签名。</summary>
    internal static string BuildSignature(string accessKeySecret, string stringToSign)
        => Convert.ToHexString(HmacSha256(Encoding.UTF8.GetBytes(accessKeySecret), stringToSign)).ToLowerInvariant();

    /// <summary>拼接 Authorization 头值。</summary>
    internal static string BuildAuthorization(string accessKeyId, string signedHeaders, string signature)
        => $"{Algorithm} Credential={accessKeyId},SignedHeaders={signedHeaders},Signature={signature}";
}
