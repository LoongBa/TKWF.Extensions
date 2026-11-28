using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace TKWF.Ext.Notifications.SignalR.Tests;

/// <summary>
/// v4.10.45 Web 装配钩子（ADR87/D22/G18）：<see cref="NotificationsHubWebExtension"/> 宿主注册验收——
/// D6 边界内聚（消费方 → 扩展）：ConfigureServices 内 AddSignalR + Options 绑定。
/// </summary>
public class NotificationsHubWebExtensionTests
{
    [Fact]
    public void ConfigureServices_Registers_SignalR_And_Options()
    {
        var services = new ServiceCollection();
        // AddSignalR 解析 IHubContext 需要 ILogger<>（DefaultHubLifetimeManager 依赖）；Options 绑定需 IConfiguration——裸集合补齐
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        new NotificationsHubWebExtension().ConfigureServices(services);

        // AddSignalR 展开：IHubContext<NotificationsHub> 可解析（D6 边界内聚——消费方零宿主注册负担；
        // AddSignalR 经开放式泛型注册，运行时解析验证）
        var sp = services.BuildServiceProvider();
        Assert.NotNull(sp.GetService<IHubContext<NotificationsHub>>());

        // Options 绑定：TKWF:Notifications:SignalR 节默认值
        var options = sp.GetRequiredService<IOptions<NotificationsSignalROptions>>().Value;
        Assert.Equal("/hubs/notifications", options.Path);
        Assert.Equal("notificationReceived", options.MethodName);
        Assert.False(options.AllowAnonymous);
    }

    // ═══════════════════ T3 配置分层护栏（2026-11-29）═══════════════════
    // 判据 T4 反镜像：Hub 暴露面 Options 不得镜像 notifications 领域行为（防双源）。

    [Fact]
    public void ConfigLayering_WebOptions_DoNotMirrorDomainConfig()
    {
        // 暴露面节 TKWF:Notifications:SignalR 只含 Hub 端点路径/客户端方法名/认证元数据。
        var actual = typeof(NotificationsSignalROptions)
            .GetProperties()
            .Select(p => p.Name)
            .ToHashSet(StringComparer.Ordinal);
        var exposureOnly = new HashSet<string>(StringComparer.Ordinal)
        {
            "MethodName",     // 客户端订阅方法名（wire 约定，非领域决策）
            "Path",           // Hub 端点路径（HTTP 暴露面）
            "AllowAnonymous"  // 仅端点 AllowAnonymous 元数据（N3：默认 false fail-closed）
        };
        Assert.Equal(exposureOnly, actual);

        // 领域 Options（TKWF:Notifications）不得含 Hub 暴露面属性。测试项目已引用 Notifications 主包，
        // 直接类型引用即可（无需新增项目引用）。
        var domainProps = typeof(TKWF.Ext.Notifications.NotificationsOptions)
            .GetProperties()
            .Select(p => p.Name)
            .ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("Path", domainProps);
        Assert.DoesNotContain("AllowAnonymous", domainProps);
        Assert.DoesNotContain("MethodName", domainProps);

        // N3 fail-closed 默认（与上方 ConfigureServices 经 DI 的断言互补——此处为纯 POCO 默认值，零宿主）
        Assert.False(new NotificationsSignalROptions().AllowAnonymous);
    }
}
