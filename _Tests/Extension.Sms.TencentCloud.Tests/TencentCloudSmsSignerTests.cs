using System.Text;

namespace TKWF.Sms.TencentCloud.Tests;

public sealed class TencentCloudSmsSignerTests
{
    private const string OfficialPayload =
        "{\"Limit\": 1, \"Filters\": [{\"Values\": [\"\\u672a\\u547d\\u540d\"], \"Name\": \"instance-name\"}]}";

    [Fact]
    public void BuildCanonicalRequest_OfficialSample_MatchesPublishedHash()
    {
        var canonical = TencentCloudSmsSigner.BuildCanonicalRequest(
            action: "DescribeInstances",
            host: "cvm.tencentcloudapi.com",
            contentType: "application/json; charset=utf-8",
            payload: OfficialPayload);

        Assert.Equal(
            "7019a55be8395899b900fb5564e4200d984910f34794a27cb3fb7d10ff6a1e84",
            TencentCloudSmsSigner.Sha256Hex(canonical));
    }

    [Fact]
    public void BuildSignature_FixedVector_MatchesCrossRuntimeReference()
    {
        // 向量由 Node.js crypto（独立运行时）按官方算法产出：
        // https://cloud.tencent.com/document/api/1124/51865
        const string secretId = "AKIDTESTONLY0000000000000000000000";
        const string secretKey = "test-secret-key-for-vector-only";
        const string timestamp = "1551113065";
        const string date = "2019-02-25";
        const string payload =
            "{\"PhoneNumberSet\":[\"+8613800138000\"],\"SmsSdkAppId\":\"1400000000\",\"SignName\":\"TestSign\",\"TemplateId\":\"1234567\",\"TemplateParamSet\":[\"123456\"]}";

        var canonical = TencentCloudSmsSigner.BuildCanonicalRequest(
            "SendSms", "sms.tencentcloudapi.com", "application/json; charset=utf-8", payload);
        Assert.Equal(
            "4e034d83825fd0a7704d1b0ef8c1f3071444d68e11c62791a32687d656f53ca6",
            TencentCloudSmsSigner.Sha256Hex(canonical));

        var stringToSign = TencentCloudSmsSigner.BuildStringToSign(timestamp, date, canonical);
        var signature = TencentCloudSmsSigner.BuildSignature(secretKey, date, stringToSign);

        Assert.Equal("e3ba78f550ee7e8d555a5611f1c5698401f98706d796c182f4cd7471123f2966", signature);
        Assert.Equal(
            $"TC3-HMAC-SHA256 Credential={secretId}/{date}/sms/tc3_request, SignedHeaders=content-type;host;x-tc-action, Signature={signature}",
            TencentCloudSmsSigner.BuildAuthorization(secretId, date, signature));
    }

    [Fact]
    public void Sha256Hex_UsesLowerCaseHex()
    {
        Assert.Equal(
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            TencentCloudSmsSigner.Sha256Hex(string.Empty));
    }
}
