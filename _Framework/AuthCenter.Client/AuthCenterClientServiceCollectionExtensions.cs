using System;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace TKWF.Ext.AuthCenter.Client;

/// <summary>
/// 认证中心薄客户端 DI 装配扩展（namespace 同包：消费方 <c>using TKWF.Ext.AuthCenter.Client;</c> 即可发现）。
/// <para><b>注册内容</b>：<see cref="AuthCenterClientOptions"/>（Options + 编程式 configure）+ typed client
/// <c>AddHttpClient&lt;IAuthCenterTicketClient, AuthCenterTicketClient&gt;</c>（<c>IHttpClientFactory</c> 生命周期
/// 托管；构造前把 <see cref="AuthCenterClientOptions.BaseAddress"/> / <see cref="AuthCenterClientOptions.Timeout"/>
/// 写入 <see cref="HttpClient"/>）。</para>
/// <para><b>fail-fast</b>：注册期以一次性探针实例应用 configure 并校验（缺 BaseAddress / 路径非法 / Timeout 不大于 0
/// 立即抛 <see cref="InvalidOperationException"/>，消息指明配置项）；解析期再次校验兜底注册后对选项的覆盖。</para>
/// <para><b>不依赖 DI 的直构</b>：<c>new AuthCenterTicketClient(new HttpClient(handler), Options.Create(options))</c>
/// ——本包同时支持（见 README）。</para>
/// </summary>
public static class AuthCenterClientServiceCollectionExtensions
{
    /// <summary>注册认证中心业务兑票 typed client（<see cref="IAuthCenterTicketClient"/>）。</summary>
    /// <param name="services">服务集合。</param>
    /// <param name="configure">选项配置（必须给出合法 <see cref="AuthCenterClientOptions.BaseAddress"/>；注册期即校验）。</param>
    /// <returns>原 <paramref name="services"/>（便于链式调用）。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> 或 <paramref name="configure"/> 为 null。</exception>
    /// <exception cref="InvalidOperationException">配置不合法（缺 BaseAddress / 路径非法 / Timeout 不大于 0）。</exception>
    public static IServiceCollection AddAuthCenterClient(
        this IServiceCollection services,
        Action<AuthCenterClientOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        // 注册期 fail-fast：探针实例应用配置并校验（配置缺失/非法不等到首次解析才发现）
        var probe = new AuthCenterClientOptions();
        configure(probe);
        AuthCenterClientOptionsValidator.Validate(probe);

        services.AddOptions<AuthCenterClientOptions>().Configure(configure);

        services.AddHttpClient<IAuthCenterTicketClient, AuthCenterTicketClient>((sp, client) =>
        {
            var options = sp.GetRequiredService<IOptions<AuthCenterClientOptions>>().Value;
            AuthCenterClientOptionsValidator.Validate(options);   // 解析期二次校验（兜底注册后的选项覆盖）
            client.BaseAddress = options.BaseAddress;
            client.Timeout = options.Timeout;
        });

        return services;
    }
}
