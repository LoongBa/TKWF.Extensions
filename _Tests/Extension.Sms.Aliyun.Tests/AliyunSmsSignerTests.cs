namespace TKWF.Sms.Aliyun.Tests;

public sealed class AliyunSmsSignerTests
{
    [Fact]
    public void OfficialFixedSample_ProducesPublishedCanonicalHashAndSignature()
    {
        // 官方「固定参数示例」：https://help.aliyun.com/zh/sdk/product-overview/v3-request-structure-and-signature
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ImageId"] = "win2019_1809_x64_dtc_zh-cn_40G_alibase_20230811.vhd",
            ["RegionId"] = "cn-shanghai"
        };
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = "ecs.cn-shanghai.aliyuncs.com",
            ["x-acs-action"] = "RunInstances",
            ["x-acs-content-sha256"] = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            ["x-acs-date"] = "2023-10-26T10:22:32Z",
            ["x-acs-signature-nonce"] = "3156853299f313e23d1673dc12e1703d",
            ["x-acs-version"] = "2014-05-26"
        };

        var query = AliyunSmsSigner.BuildCanonicalQueryString(parameters);
        Assert.Equal(
            "ImageId=win2019_1809_x64_dtc_zh-cn_40G_alibase_20230811.vhd&RegionId=cn-shanghai",
            query);

        var canonicalHeaders = AliyunSmsSigner.BuildCanonicalHeaders(headers);
        var signedHeaders = AliyunSmsSigner.BuildSignedHeaders(headers.Keys);
        Assert.Equal(
            "host;x-acs-action;x-acs-content-sha256;x-acs-date;x-acs-signature-nonce;x-acs-version",
            signedHeaders);

        var canonical = AliyunSmsSigner.BuildCanonicalRequest(
            "POST", "/", query, canonicalHeaders, signedHeaders, headers["x-acs-content-sha256"]);
        Assert.Equal(
            "7ea06492da5221eba5297e897ce16e55f964061054b7695beedaac1145b1e259",
            AliyunSmsSigner.Sha256Hex(canonical));

        var stringToSign = AliyunSmsSigner.BuildStringToSign(canonical);
        var signature = AliyunSmsSigner.BuildSignature("YourAccessKeySecret", stringToSign);
        Assert.Equal("06563a9e1b43f5dfe96b81484da74bceab24a1d853912eee15083a6f0f3283c0", signature);

        Assert.Equal(
            "ACS3-HMAC-SHA256 Credential=YourAccessKeyId,SignedHeaders=host;x-acs-action;x-acs-content-sha256;x-acs-date;x-acs-signature-nonce;x-acs-version,Signature=06563a9e1b43f5dfe96b81484da74bceab24a1d853912eee15083a6f0f3283c0",
            AliyunSmsSigner.BuildAuthorization("YourAccessKeyId", signedHeaders, signature));
    }

    [Theory]
    [InlineData("你好 世界", "%E4%BD%A0%E5%A5%BD%20%E4%B8%96%E7%95%8C")]
    [InlineData("a*b", "a%2Ab")]
    [InlineData("a~b", "a~b")]
    [InlineData("a+b", "a%2Bb")]
    public void PercentEncode_FollowsRfc3986(string value, string expected)
        => Assert.Equal(expected, AliyunSmsSigner.PercentEncode(value));
}
