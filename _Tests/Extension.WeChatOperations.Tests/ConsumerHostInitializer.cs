using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Hosting;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Session;
using TKWF.Ext.Testing.Shared;
using TKWF.Ext.WeChatChannels;

namespace TKWF.Ext.WeChatOperations.Tests;

/// <summary>
/// 消费方宿主初始化器——模拟真实消费方的 <see cref="DomainHostInitializerBase{TUserInfo}"/> 子类。
/// <para>作用（对齐 Extension.Settings.Tests ConsumerHostInitializer 形态）：
/// ① SG1b 经 <c>ScanHostInitializerUserType</c> 从此类闭合泛型参数推断具体 TUser（<see cref="TestUserInfo"/>），
///    从而为扩展的 <c>[GenerateController(FromDataService=true)]</c> DataService 在消费方生成控制器；
/// ② 消费方侧启动接线（本测试不真正跑宿主，仅借其类型存在供 SG1 编译期识别）。</para>
/// <para>ADR47 白名单：<see cref="TKWFEnabledExtensionAttribute"/> 声明后，SG1b 将 WeChatOperations 的能力清单
/// 聚合进本消费方的领域权威注册（GeneratedControllerRegistrations），扩展服务接口才能在消费方暴露。
/// V0.9.0 拆分（2026-11-05）：双白名单——WeChatChannels（通道底座，keyed 密钥/门面/两源并存注册方）
/// + WeChatOperations（消费方）——白名单无传递语义（S1/O4），漏声明 WeChatChannels → 运行时解析失败。</para>
/// </summary>
[TKWFEnabledExtension(typeof(WeChatChannelsExtensionInitializer<>))]
[TKWFEnabledExtension(typeof(WeChatOperationsExtensionInitializer<>))]
public sealed class ConsumerHostInitializer : DomainHostInitializerBase<TestUserInfo>
{
    /// <summary>v4.10.234 / A-12（D-55）：消费方显式运行期启用（白名单仅编译期聚合；发现≠启用）。</summary>
    protected override void ConfigureExtensions(ITkExtensionRegistry registry, IServiceCollection services)
    {
        // 仅测试宿主：无 SG1 元数据（TestMetaContext/ConsumerMetaContext 空桩）→ Extensions 为空跳过；生产消费方必须直接 registry.Enable（不得复制此守卫）
        if (registry.Extensions.Count == 0) return;
        registry.Enable("WeChatChannels");
        registry.Enable("WeChatOperations");
    }

    protected override IProjectMetaContext OnRegisterInfrastructureServices(
        IServiceCollection services, IConfiguration? configuration, IDomainHostOptions options)
        => new TestMetaContext();

    protected override DomainUserHelperBase<TestUserInfo> OnRegisterDomainServices(
        IServiceCollection services, IConfiguration? configuration)
        => new TestUserHelper();
}
