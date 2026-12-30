using System;

namespace TKWF.Ext.AuthCenter.Client;

/// <summary>
/// 配置校验（DI 注册期与客户端构造期共用的单一判据；失败即 fail-fast，异常消息指明出错配置项）。
/// </summary>
internal static class AuthCenterClientOptionsValidator
{
    /// <summary>校验 <paramref name="options"/>；不合法即抛出 <see cref="InvalidOperationException"/>（null → <see cref="ArgumentNullException"/>）。</summary>
    internal static void Validate(AuthCenterClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.BaseAddress is null)
        {
            throw new InvalidOperationException(
                "AuthCenterClientOptions.BaseAddress 必填：请配置认证中心宿主根地址（绝对 http/https URI，如 https://auth.example.com）。");
        }

        if (!options.BaseAddress.IsAbsoluteUri
            || (options.BaseAddress.Scheme != Uri.UriSchemeHttp && options.BaseAddress.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                $"AuthCenterClientOptions.BaseAddress 须为绝对 http/https URI，实际：{options.BaseAddress}。");
        }

        if (!string.IsNullOrEmpty(options.BaseAddress.Query) || !string.IsNullOrEmpty(options.BaseAddress.Fragment))
        {
            throw new InvalidOperationException(
                "AuthCenterClientOptions.BaseAddress 不得包含查询串或片段（须为纯宿主根地址，路径前缀可保留）。");
        }

        if (string.IsNullOrWhiteSpace(options.TicketRedeemPath))
        {
            throw new InvalidOperationException(
                $"AuthCenterClientOptions.TicketRedeemPath 不能为空或空白（默认 {AuthCenterClientOptions.DefaultTicketRedeemPath}）。");
        }

        if (options.TicketRedeemPath.Contains("://", StringComparison.Ordinal)
            || options.TicketRedeemPath.StartsWith("//", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"AuthCenterClientOptions.TicketRedeemPath 须为相对路径（不得是绝对 URL 或协议相对 URL），实际：{options.TicketRedeemPath}。");
        }

        if (options.Timeout <= TimeSpan.Zero)
        {
            throw new InvalidOperationException(
                $"AuthCenterClientOptions.Timeout 须大于 0（默认 15 秒），实际：{options.Timeout}。");
        }
    }
}
