using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.Permissions.Abstractions;

namespace TKWF.Ext.WeChatChannels.Tests;

/// <summary>
/// 通道底座契约形态测试（2026-11-05 拆分下沉——契约在 WeChatChannels.Abstractions）。
/// <para>覆盖：契约接口身份（IDomainService——User.Use 帧内解析准入）、权限键（WeChatChannels.Query/Manage——
/// 与运营扩展 WeChatOperations.* 独立授权，D6）、[ApiExpose] 相对路由常量（D5——REST 前缀归
/// ExtensionModule 单一真源，RestRoute 应为相对路径）、新增 GetByChannelIdAsync（O2——按 channelId 查询入口）。</para>
/// <para>通道 CRUD 行为/凭证两源并存/alias 守卫/加密往返等生产路径断言随运营宿主（双扩展装配——
/// WeChatChannels + WeChatOperations，镜像 Merchant 消费方真实形态）运行于 Extension.WeChatOperations.Tests。</para>
/// </summary>
public class IChannelConfigServiceContractTests
{
    private static readonly Type Contract = typeof(IChannelConfigService);

    /// <summary>契约身份：继承 IDomainService（消费方 User.Use&lt;T&gt;() 编译期约束 + DI005 契约缺口门控）。</summary>
    [Fact]
    public void Interface_Inherits_IDomainService()
        => Assert.True(typeof(IDomainService).IsAssignableFrom(Contract));

    /// <summary>契约在 Abstractions 包（L2 扩展间只引契约；namespace TKWF.Ext.WeChatChannels——O5 跨程序集同）。</summary>
    [Fact]
    public void Interface_Lives_In_Abstractions_Assembly()
    {
        Assert.NotNull(Contract.Assembly.GetName().Name);
        Assert.Contains("WeChatChannels.Abstractions", Contract.Assembly.GetName().Name!);
    }

    /// <summary>权限键：读操作 WeChatChannels.Query / 写操作 WeChatChannels.Manage（D6 独立授权——不复用运营键）。</summary>
    [Fact]
    public void PermissionKeys_ChannelScoped()
    {
        var read = Contract.GetMethod(nameof(IChannelConfigService.ListChannelsAsync))!;
        var write = Contract.GetMethod(nameof(IChannelConfigService.SaveChannelAsync))!;

        Assert.NotNull(read.GetCustomAttribute<RequirePermissionAttribute>());
        Assert.Equal("WeChatChannels.Query", read.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions[0]);
        Assert.NotNull(write.GetCustomAttribute<RequirePermissionAttribute>());
        Assert.Equal("WeChatChannels.Manage", write.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions[0]);
    }

    /// <summary>REST 路由：非 Web 扩展形态（对齐 Identity `/identity/user-roles` 先例）——RestRoute 为**全段**
    /// （含模块段，不含 RestBasePath /api）；URL = RestBasePath + RestRoute = /api/wechat-channels/channels（D5）。</summary>
    [Fact]
    public void RestRoutes_Are_FullSegment()
    {
        var list = Contract.GetMethod(nameof(IChannelConfigService.ListChannelsAsync))!
            .GetCustomAttribute<ApiExposeAttribute>();
        Assert.NotNull(list);
        Assert.Equal("/wechat-channels/channels", list!.RestRoute);
        Assert.Equal("GET", list.RestMethod);

        var save = Contract.GetMethod(nameof(IChannelConfigService.SaveChannelAsync))!
            .GetCustomAttribute<ApiExposeAttribute>();
        Assert.NotNull(save);
        Assert.Equal("/wechat-channels/channels", save!.RestRoute);
        Assert.Equal("POST", save.RestMethod);
    }

    /// <summary>O2 新增：GetByChannelIdAsync（MenuService 门面化 channelId 查询入口）——契约存在 + 读权限键
    /// （REST 形态由 <see cref="GovernanceEndpoints_ExposeRest_GraphQLClosed"/> 断言）。</summary>
    [Fact]
    public void GetByChannelIdAsync_Contract_Declared()
    {
        var m = Contract.GetMethod(nameof(IChannelConfigService.GetByChannelIdAsync));
        Assert.NotNull(m);
        Assert.Equal(typeof(Task<WeChatChannelConfigDto?>), m!.ReturnType);
        Assert.Equal(typeof(string), m.GetParameters()[0].ParameterType);
        Assert.Equal("WeChatChannels.Query", m.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions[0]);
    }

    /// <summary>通道治理面三端点补暴露（2026-11-27）——GetAsync/GetByChannelIdAsync/DeleteChannelAsync
    /// 显式 RestRoute + RestMethod + ExposeGraphQL=false（ADR 纪律：ExposeRest=false ≠ 不暴露，
    /// GraphQL 默认开须显式关闭；by-app 段避免与 {channelId} 路由撞形）。</summary>
    [Theory]
    [InlineData(nameof(IChannelConfigService.GetAsync), "/wechat-channels/channels/by-app/{appId}", "GET")]
    [InlineData(nameof(IChannelConfigService.GetByChannelIdAsync), "/wechat-channels/channels/{channelId}", "GET")]
    [InlineData(nameof(IChannelConfigService.DeleteChannelAsync), "/wechat-channels/channels/{id}", "DELETE")]
    [InlineData(nameof(IChannelConfigService.GetUsageAsync), "/wechat-channels/channels/{id}/usage", "GET")]
    [InlineData(nameof(IChannelConfigService.TestConnectivityAsync), "/wechat-channels/channels/{id}/connectivity-test", "POST")]
    public void GovernanceEndpoints_ExposeRest_GraphQLClosed(string methodName, string route, string verb)
    {
        var m = Contract.GetMethod(methodName)!;
        var expose = m.GetCustomAttribute<ApiExposeAttribute>();
        Assert.NotNull(expose);
        Assert.True(expose!.ExposeRest);
        Assert.Equal(route, expose.RestRoute);
        Assert.Equal(verb, expose.RestMethod);
        Assert.False(expose.ExposeGraphQL);
    }

    /// <summary>V0.3.0 新增契约：GetUsageAsync（Query 权限，返回 ChannelUsageReport?）/ TestConnectivityAsync（Manage 权限，返回结构化结果）。</summary>
    [Fact]
    public void Governance_Usage_And_Connectivity_Contract_Declared()
    {
        var usage = Contract.GetMethod(nameof(IChannelConfigService.GetUsageAsync));
        Assert.NotNull(usage);
        Assert.Equal(typeof(Task<ChannelUsageReport?>), usage!.ReturnType);
        Assert.Equal("WeChatChannels.Query", usage.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions[0]);

        var test = Contract.GetMethod(nameof(IChannelConfigService.TestConnectivityAsync));
        Assert.NotNull(test);
        Assert.Equal(typeof(Task<WeChatChannelConnectivityResult>), test!.ReturnType);
        Assert.Equal("WeChatChannels.Manage", test.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions[0]);
    }

    /// <summary>V0.3.0 错误码常量单源：关键错误码取值稳定（供消费方错误映射）。</summary>
    [Fact]
    public void ErrorCodes_Constants_Values_Stable()
    {
        Assert.Equal("CHANNEL_IN_USE", WeChatChannelErrorCodes.ChannelInUse);
        Assert.Equal("CHANNEL_ALIAS_IN_USE", WeChatChannelErrorCodes.ChannelAliasInUse);
        Assert.Equal("CHANNEL_ID_IN_USE", WeChatChannelErrorCodes.ChannelIdInUse);
        Assert.Equal("CHANNEL_APPID_IN_USE", WeChatChannelErrorCodes.ChannelAppIdInUse);
        Assert.Equal("CHANNEL_CREDENTIAL_INVALID", WeChatChannelErrorCodes.ChannelCredentialInvalid);
        Assert.Equal("CHANNEL_ID_IMMUTABLE", WeChatChannelErrorCodes.ChannelIdImmutable);
        Assert.Equal("CHANNEL_APPID_IMMUTABLE", WeChatChannelErrorCodes.ChannelAppIdImmutable);
        Assert.Equal("CHANNEL_DISABLED", WeChatChannelErrorCodes.ChannelDisabled);
        Assert.Equal("WECHAT_CREDENTIAL_MISSING", WeChatChannelErrorCodes.WeChatCredentialMissing);
        Assert.Equal("WECHAT_CLIENT_NOT_CONFIGURED", WeChatChannelErrorCodes.WeChatClientNotConfigured);
        Assert.Equal("CONNECTIVITY_TEST_RATE_LIMITED", WeChatChannelErrorCodes.ConnectivityTestRateLimited);
    }

    /// <summary>V0.3.0 权限定义贡献者：扩展自身声明 WeChatChannels.Query/Manage（消费方不再重复定义）。</summary>
    [Fact]
    public void PermissionContributor_Declares_ChannelPermissions()
    {
        var context = new PermissionDefinitionContext();
        new WeChatChannelsPermissionDefinitionContributor().Define(context);
        var names = context.Definitions.Select(d => d.Name).ToArray();
        Assert.Contains("WeChatChannels.Query", names);
        Assert.Contains("WeChatChannels.Manage", names);
    }

    /// <summary>wire DTO：SaveChannelRequest 承载凭证明文可选（null = 保持既有密文）；同契约包（消费方零传输层漂移）。</summary>
    [Fact]
    public void WireDtos_CoLocated_With_Contract()
    {
        Assert.Equal(Contract.Assembly, typeof(SaveChannelRequest).Assembly);
        Assert.Equal(Contract.Assembly, typeof(WeChatChannelConfigDto).Assembly);
        Assert.NotNull(typeof(SaveChannelRequest).GetProperty(nameof(SaveChannelRequest.AppSecret)));
        Assert.NotNull(typeof(SaveChannelRequest).GetProperty(nameof(SaveChannelRequest.Token)));
        Assert.NotNull(typeof(SaveChannelRequest).GetProperty(nameof(SaveChannelRequest.EncodingAesKey)));
    }

    /// <summary>投影 DTO 不含凭证字段（Oracle P1 安全——密文/明文均不回显）。</summary>
    [Fact]
    public void ProjectionDto_No_Credential_Fields()
    {
        Assert.Null(typeof(WeChatChannelConfigDto).GetProperty("AppSecretCipher"));
        Assert.Null(typeof(WeChatChannelConfigDto).GetProperty("TokenCipher"));
        Assert.Null(typeof(WeChatChannelConfigDto).GetProperty("EncodingAESKeyCipher"));
        Assert.Null(typeof(WeChatChannelConfigDto).GetProperty("AppSecret"));
        Assert.NotNull(typeof(WeChatChannelConfigDto).GetProperty("HasCredentials"));
    }

    /// <summary>模块前缀声明（[assembly: ExtensionModule("WeChatChannels","wechat-channels")]——D5 新段，供 WebExtension 组路径；
/// 声明于主包 AssemblyInfo——用实现类型程序集反射读取，校验 Key/DefaultPrefix。</summary>
    [Fact]
    public void ExtensionModule_Declared_With_NewSegment()
    {
        var attr = typeof(ChannelConfigService).Assembly.GetCustomAttributes()
            .FirstOrDefault(a => a.GetType().Name == "ExtensionModuleAttribute");
        Assert.NotNull(attr);

        var type = attr!.GetType();
        var key = type.GetProperty("Key")?.GetValue(attr) as string;
        var prefix = type.GetProperty("DefaultPrefix")?.GetValue(attr) as string;
        Assert.Equal("WeChatChannels", key);
        Assert.Equal("wechat-channels", prefix);
    }
}