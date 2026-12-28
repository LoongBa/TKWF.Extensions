using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Hosting;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Session;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.WeChatChannels.Tests;

/// <summary>
/// 消费方宿主初始化器——模拟真实消费方的 <see cref="DomainHostInitializerBase{TUserInfo}"/> 子类。
/// <para>ADR47 白名单：WeChatChannels 通道底座（平台模式装配，单扩展）——SG1b 聚合能力清单，
/// [GenerateController] 门面在消费方暴露控制器。</para>
/// </summary>
[TKWFEnabledExtension(typeof(WeChatChannelsExtensionInitializer<>))]
public sealed class ConsumerHostInitializer : DomainHostInitializerBase<TestUserInfo>
{
    /// <summary>v4.10.234 / A-12（D-55）：消费方显式运行期启用（白名单仅编译期聚合；发现≠启用）。</summary>
    protected override void ConfigureExtensions(ITkExtensionRegistry registry, IServiceCollection services)
    {
        // 仅测试宿主：无 SG1 元数据（TestMetaContext/ConsumerMetaContext 空桩）→ Extensions 为空跳过；生产消费方必须直接 registry.Enable（不得复制此守卫）
        if (registry.Extensions.Count == 0) return;
        registry.Enable("WeChatChannels");
    }

    protected override IProjectMetaContext OnRegisterInfrastructureServices(
        IServiceCollection services, IConfiguration? configuration, IDomainHostOptions options)
        => new TestMetaContext();

    protected override DomainUserHelperBase<TestUserInfo> OnRegisterDomainServices(
        IServiceCollection services, IConfiguration? configuration)
        => new TestUserHelper();
}