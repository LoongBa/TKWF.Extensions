namespace TKWF.Ext.WeChatChannels;

/// <summary>
/// 微信通道配置领域错误码常量（单一权威源——`DomainException.ErrorCode` / 连通性测试结果 `ErrorCode` 均引用本类）。
/// </summary>
public static class WeChatChannelErrorCodes
{
    /// <summary>通道不存在。</summary>
    public const string ChannelNotFound = "CHANNEL_NOT_FOUND";

    /// <summary>通道已被引用（禁止物理删除）。</summary>
    public const string ChannelInUse = "CHANNEL_IN_USE";

    /// <summary>Alias 格式非法。</summary>
    public const string ChannelAliasInvalid = "CHANNEL_ALIAS_INVALID";

    /// <summary>Alias 不可修改（含并发冲突）。</summary>
    public const string ChannelAliasImmutable = "CHANNEL_ALIAS_IMMUTABLE";

    /// <summary>Alias 已被其他通道占用。</summary>
    public const string ChannelAliasInUse = "CHANNEL_ALIAS_IN_USE";

    /// <summary>ChannelId 已被其他通道占用。</summary>
    public const string ChannelIdInUse = "CHANNEL_ID_IN_USE";

    /// <summary>AppId 已被其他通道占用。</summary>
    public const string ChannelAppIdInUse = "CHANNEL_APPID_IN_USE";

    /// <summary>非 null 的凭证字段为空白（非法）。</summary>
    public const string ChannelCredentialInvalid = "CHANNEL_CREDENTIAL_INVALID";

    /// <summary>ChannelId 为不变键，更新时禁止修改。</summary>
    public const string ChannelIdImmutable = "CHANNEL_ID_IMMUTABLE";

    /// <summary>AppId 为不变键，更新时禁止修改。</summary>
    public const string ChannelAppIdImmutable = "CHANNEL_APPID_IMMUTABLE";

    /// <summary>通道已停用（业务出站被拒）。</summary>
    public const string ChannelDisabled = "CHANNEL_DISABLED";

    /// <summary>当前生效凭证缺失或解析为空。</summary>
    public const string WeChatCredentialMissing = "WECHAT_CREDENTIAL_MISSING";

    /// <summary>微信上游返回凭证无效（40001/40013/40125 等）。</summary>
    public const string WeChatCredentialInvalid = "WECHAT_CREDENTIAL_INVALID";

    /// <summary>微信上游返回 IP 不在白名单（40164）。</summary>
    public const string WeChatIpNotAllowed = "WECHAT_IP_NOT_ALLOWED";

    /// <summary>微信上游限流（45009/45011 等）。</summary>
    public const string WeChatRateLimited = "WECHAT_RATE_LIMITED";

    /// <summary>连通性探测超时。</summary>
    public const string WeChatUpstreamTimeout = "WECHAT_UPSTREAM_TIMEOUT";

    /// <summary>微信上游网络/HTTP/JSON 等其他错误。</summary>
    public const string WeChatUpstreamError = "WECHAT_UPSTREAM_ERROR";

    /// <summary>平台库微信客户端未装配（AddWeChatFederationChannels 缺失）。</summary>
    public const string WeChatClientNotConfigured = "WECHAT_CLIENT_NOT_CONFIGURED";

    /// <summary>连通性测试本地节流命中（按通道最小间隔）。</summary>
    public const string ConnectivityTestRateLimited = "CONNECTIVITY_TEST_RATE_LIMITED";
}
