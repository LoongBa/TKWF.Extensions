namespace TKWF.Ext.AuthCenter.Client.Tests;

/// <summary>测试用 wire 载荷（11 字段 + extensions 第 12 键，键名与服务端契约逐字一致 camelCase）。</summary>
internal static class TestPayloads
{
    /// <summary>成功兑票载荷（全部 11 字段 + extensions 两键）。</summary>
    public const string PayloadJson = """
        {
          "provider": "wechat",
          "channelType": "mp_service",
          "channelId": "gh_1234567890",
          "channelAlias": "main-channel",
          "externalUserId": "openid-001",
          "unionId": "union-001",
          "platformUid": "u-1001",
          "assurance": "base",
          "iat": 1767139200,
          "exp": 1767139500,
          "jti": "jti-abcdef0123456789",
          "extensions": { "protocol_type": "wechat_oauth", "is_test": "1" }
        }
        """;
}
