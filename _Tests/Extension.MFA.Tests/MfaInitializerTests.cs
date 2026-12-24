using System;
using System.Linq;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.MFA;

namespace TKWF.Ext.MFA.Tests;

/// <summary>
/// MFAExtensionInitializer 接线测试——[TKWFExtension("MFA")] 特性声明、DI 注册完整
/// （IMfaService AddConstructibleService 守卫工厂 + 实现类 throw-factory + 域外解析抛、
/// 三 IMfaMethod TryAddEnumerable——Oracle C5 防 SMS 静默丢失、Options 绑定）、白名单声明（V4.9.85 ADR47）。
/// <para>V4.10.53（领域自治根治）：注册形态由 TryAddScoped 改为 <c>AddConstructibleService</c>——
/// 消费方统一经 <c>User.Use&lt;IMfaService&gt;()</c> 解析（AOP 路径先设 CurrentAopUser 再 GetRequiredService）。</para>
/// </summary>
public class MfaInitializerTests
{
    [Fact]
    public void ExtensionAttribute_Declared()
    {
        var attr = typeof(MFAExtensionInitializer<MfaUserInfo>)
            .GetCustomAttributes(typeof(TKWFExtensionAttribute), false)
            .Cast<TKWFExtensionAttribute>()
            .FirstOrDefault();

        Assert.NotNull(attr);
        Assert.Equal("MFA", attr!.Name);
    }

    [Fact]
    public void ConfigureServices_Registers_IMfaService_FactoryDescriptor()
    {
        var services = new ServiceCollection();
        new MFAExtensionInitializer<MfaUserInfo>().ConfigureServices(services);

        // V4.10.53：AddConstructibleService——接口注册为构造工厂（非实现映射），Scoped 生命周期
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IMfaService));

        Assert.NotNull(descriptor);
        Assert.Null(descriptor!.ImplementationType);
        Assert.NotNull(descriptor.ImplementationFactory);
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
    }

    [Fact]
    public void ConfigureServices_Registers_MfaService_ThrowFactory()
    {
        var services = new ServiceCollection();
        new MFAExtensionInitializer<MfaUserInfo>().ConfigureServices(services);

        // 实现类注册为 throw-factory——禁止直接 DI 解析，必须经 User.Use<IMfaService>() 创建
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(MfaService));
        Assert.NotNull(descriptor);
        Assert.NotNull(descriptor!.ImplementationFactory);

        var provider = services.BuildServiceProvider();
        Assert.Throws<DomainGuardException>(() => provider.GetRequiredService<MfaService>());
    }

    [Fact]
    public void InterfaceFactory_OutsideUseScope_Throws()
    {
        // V4.10.53：接口构造工厂的 CurrentAopUser 守卫——非 User.Use<T>() 调用链内解析即抛（DI004 运行期兜底）
        var services = new ServiceCollection();
        new MFAExtensionInitializer<MfaUserInfo>().ConfigureServices(services);
        services.AddLogging();
        var provider = services.BuildServiceProvider();

        var ex = Assert.Throws<DomainGuardException>(() => provider.GetRequiredService<IMfaService>());
        Assert.Contains("领域架构守卫", ex.Message);
        Assert.Contains("IMfaService", ex.Message);
    }

    [Fact]
    public void ConfigureServices_Registers_ThreeMfaMethods_TryAddEnumerableConstructible()
    {
        var services = new ServiceCollection();
        new MFAExtensionInitializer<MfaUserInfo>().ConfigureServices(services);

        // 三 IMfaMethod 实现（V4.10.55 ADR92：TryAddEnumerableConstructible——集合版守卫工厂，
        // 工厂委托形态：ImplementationType=null + ImplementationFactory 非空；Oracle C5 防 SMS 静默丢失；
        // v0.4.0 增 WechatCodeMfaMethod——集合守卫工厂同型）
        var descriptors = services.Where(d => d.ServiceType == typeof(IMfaMethod)).ToList();

        Assert.Equal(3, descriptors.Count);
        Assert.All(descriptors, d => Assert.Null(d.ImplementationType));
        Assert.All(descriptors, d => Assert.NotNull(d.ImplementationFactory));
        Assert.All(descriptors, d => Assert.Equal(ServiceLifetime.Scoped, d.Lifetime));
    }

    [Fact]
    public void ConfigureServices_TryAddEnumerableConstructible_DoesNotOverrideConsumerMethod()
    {
        var services = new ServiceCollection();
        services.AddScoped<IMfaMethod>(_ => throw new NotSupportedException("consumer marker"));
        new MFAExtensionInitializer<MfaUserInfo>().ConfigureServices(services);

        // TryAddEnumerableConstructible 不覆盖不同实现——消费方自定义方法 + 内置三方法共存
        // （实现类 throw-factory + 集合守卫工厂均以工厂委托形态；消费方 marker 亦工厂委托）
        var descriptors = services.Where(d => d.ServiceType == typeof(IMfaMethod)).ToList();

        Assert.Equal(4, descriptors.Count);
        Assert.All(descriptors, d => Assert.NotNull(d.ImplementationFactory));
    }

    [Fact]
    public void ConfigureServices_Registers_Options_Binding()
    {
        var services = new ServiceCollection();
        new MFAExtensionInitializer<MfaUserInfo>().ConfigureServices(services);

        // AddOptions<MfaOptions>() 注册开放式泛型 IOptions<>（UnnamedOptionsManager）+ IConfigureOptions
        // （BindConfiguration 的配置动作）；闭合 IOptions<MfaOptions> 由 Options 解析时物化。
        var openDescriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IOptions<>));
        Assert.NotNull(openDescriptor);
        var configureDescriptor = services.FirstOrDefault(d =>
            d.ServiceType == typeof(IConfigureOptions<MfaOptions>));
        Assert.NotNull(configureDescriptor);
    }

    [Fact]
    public void ConfigureServices_Registers_RateLimitCheck_Fallback_MemoryRateLimitCheck()
    {
        var services = new ServiceCollection();
        new MFAExtensionInitializer<MfaUserInfo>().ConfigureServices(services);

        // V4.10.67 R3（IRateLimitCheck 迁移，Oracle7 C1 方案 B + RC1 排序裁定）：TryAddSingleton fallback——
        // 首注册胜出——消费方显式注册 SqlCountRateLimitCheck 时静默替换；依赖扩展自动注册序不可靠，
        // 消费方显式注册为确定性路径；未启用 RateLimiting 扩展时频控"始终在"（安全语义不降级）
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IRateLimitCheck));
        Assert.NotNull(descriptor);
        Assert.Equal(typeof(MemoryRateLimitCheck), descriptor!.ImplementationType);
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);

        // 真实 DI 下 ctor 注入自动解析（MfaService/SmsMfaMethod 均注入 IRateLimitCheck）
        var provider = services.BuildServiceProvider();
        Assert.IsType<MemoryRateLimitCheck>(provider.GetRequiredService<IRateLimitCheck>());
    }

    [Fact]
    public void ConfigureServices_TryAdd_RateLimitCheck_ConsumerExplicitWins()
    {
        var services = new ServiceCollection();

        // 消费方显式注册在先（如 SqlCountRateLimitCheck 跨实例 DB 频控）→ TryAddSingleton 不覆盖（首注册胜出）
        var sentinel = new SentinelRateLimitCheck();
        services.AddSingleton<IRateLimitCheck>(sentinel);
        new MFAExtensionInitializer<MfaUserInfo>().ConfigureServices(services);

        var provider = services.BuildServiceProvider();
        Assert.Same(sentinel, provider.GetRequiredService<IRateLimitCheck>());
    }

    [Fact]
    public async Task Host_Di_Resolves_MfaService_WithTwoListedMethods_GateClosed_And_DefaultOptions()
    {
        using var host = MfaTestHost.Create();

        // IMfaService 可经生产 AOP 路径解析（守卫工厂——CurrentAopUser = 真实 DomainUser）；
        // MfaService ctor 注入 IEnumerable<IMfaMethod> 在 Use 帧内枚举（TryAddEnumerableConstructible 守卫工厂供给）
        Assert.NotNull(host.Mfa);

        // 集合在 MfaService 构造时已帧内枚举——经 GetEnabledMethodsAsync 验证默认门控关闭下列出 2 方法（C5 防 SMS 静默丢失）
        var enabledMethods = await host.Mfa.GetEnabledMethodsAsync("probe-user", ct: TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "totp", "sms" }, enabledMethods.Select(m => m.Method).ToArray());

        // Options 默认值（方案 §四决策 7 全表 + v0.4.0 WeChatCode 门控默认 false）
        var options = host.GetRequiredService<IOptions<MfaOptions>>().Value;
        Assert.Equal(300, options.ChallengeTtlSeconds);
        Assert.Equal(30, options.TotpTimeStepSeconds);
        Assert.Equal(6, options.TotpDigits);
        Assert.Equal(1, options.TotpClockSkewWindows);
        Assert.Equal(5, options.MaxVerifyAttemptsPerWindow);
        Assert.Equal(5, options.VerifyAttemptWindowMinutes);
        Assert.Equal(5, options.SmsMaxPerHour);
        Assert.Equal(8, options.RecoveryCodeCount);
        Assert.False(options.WeChatCode.Enabled);
        Assert.Equal(5, options.WeChatCode.MaxPerHour);
    }

    [Fact]
    public void Host_Registers_RecordingSmsSender_ByDefault()
    {
        using var host = MfaTestHost.Create();

        // 测试宿主默认注册记录型 IMfaSmsSender——SMS 方法惰性解析不抛 MfaMockForbiddenException
        var sender = host.GetRequiredService<IMfaSmsSender>();
        Assert.IsType<RecordingMfaSmsSender>(sender);
    }

    [Fact]
    public void Host_Registers_RecordingWeChatCodeSender_ByDefault()
    {
        using var host = MfaTestHost.Create();

        // 测试宿主默认注册记录型 IMfaWeChatCodeSender——微信口令方法 User.Use<IMfaWeChatCodeSender>() 可解析
        var sender = host.GetRequiredService<IMfaWeChatCodeSender>();
        Assert.IsType<RecordingMfaWeChatCodeSender>(sender);
    }

    [Fact]
    public void ConsumerHostInitializer_Declares_EnabledExtensionWhitelist()
    {
        var attr = typeof(ConsumerHostInitializer)
            .GetCustomAttributes(typeof(TKWFEnabledExtensionAttribute), false)
            .Cast<TKWFEnabledExtensionAttribute>()
            .FirstOrDefault();

        // V4.9.85 (ADR47)：消费方白名单声明——发现不自动启用，须显式声明三钩子才接线
        Assert.NotNull(attr);
        Assert.Equal(typeof(MFAExtensionInitializer<>), attr!.InitializerType);
    }

    [Fact]
    public void MfaChallengeContext_Phone_IsObsolete_CompileTimeWarning()
    {
        // MF-03（P2-2/P2-3）：MfaChallengeContext.Phone 带 [property: Obsolete]——故意使用已废弃槽位得 CS0618 编译警示
        //（静态导出调用面违约——消费方赋值/读取即见警告）；pragma disable/restore 对夹紧用例体：
        // 文档性用例不阻断编译、CI 保持 0 警告卫生（警示效果以本注记锚定，xunit 无法断言编译警告）
#pragma warning disable CS0618   // 故意使用已废弃 Phone 槽位——验证 [property: Obsolete] 生效
        var ctx = new MfaChallengeContext("13900000104");
        var phone = ctx.Phone;
#pragma warning restore CS0618
        Assert.Equal("13900000104", phone);
    }
}

/// <summary>
/// 消费方显式注册哨兵实现——验证 TryAddSingleton 首注册胜出（消费方显式注册为确定性路径）。
/// </summary>
internal sealed class SentinelRateLimitCheck : IRateLimitCheck
{
    public bool TryAcquire(string key, int maxAttempts, TimeSpan window, out int remaining)
    {
        remaining = maxAttempts;
        return true;
    }

    public TimeSpan GetRetryAfter(string key, TimeSpan window) => TimeSpan.Zero;

    public int GetRemaining(string key, int maxAttempts, TimeSpan window) => maxAttempts;
}
