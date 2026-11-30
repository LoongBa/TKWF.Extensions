using System;
using System.Linq;
using System.Reflection;
using TKW.Framework.CodeGeneration;
using TKWF.Ext.WeChatChannels;
using TKWF.Ext.WeChatOperations;

namespace TKWF.Ext.WeChatOperations.Consumer.Tests;

/// <summary>
/// V0.10.0（WARN009 契约形状纠正）消费方集成验证——P11 载体断言（C3 硬条件）。
/// <para>验证目标：<c>RouteAsync</c> 撤出 <see cref="IMessageGatewayService"/> 后——
/// ① 管理契约 <c>IMessageGatewayService</c> 仍在 SG1b catalog（10 管理端点/DTO 面不消失）；
/// ② 进程内路由接口 <c>IWeChatMessageRouter</c> <b>逃逸</b> catalog（非 [GenerateController] 契约面，
/// SG2a 不再枚举其签名 → 运行库/平台库类型退出 DTO 图 → WARN009 根除）；
/// ③ 契约签名反射断言（机制级防回归门——SG2a 收集输入 = 契约签名，签名无运行库类型 = 不可能再触发
/// WARN009；仓库内无 Web SDK 观察点（SG2a 需 DMP WebApi 形态才运行），变异实弹的 "WARN009 复燃"
/// 现象级观测委托 DMP 复验——其 WebApi.csproj 即现成观察点）。</para>
/// </summary>
[Collection("SharedProjectMetaContextInstance")]
public class ConsumerContractShapeTests
{
    /// <summary>
    /// SG1b 编译期发现：管理契约接口名在消费方记录——<c>IMessageGatewayService</c> 必须仍在 catalog。
    /// </summary>
    [Fact]
    public void Sg1b_InterfaceNames_IncludesMessageGatewayService()
    {
        const string expectedIface = "TKWF.Ext.WeChatOperations.IMessageGatewayService";

        Assert.Contains(expectedIface, TKW.Framework.SourceGen.GeneratedControllerRegistrations.InterfaceNames);
        Assert.DoesNotContain("TKWF.Ext.WeChatOperations.Controllers.", TKW.Framework.SourceGen.GeneratedControllerRegistrations.InterfaceNames);
    }

    /// <summary>
    /// 进程内路由接口必须【不在】catalog——IWeChatMessageRouter 非 [GenerateController] 契约面
    /// （声明顺序契约锚定的消费方视角断言：catalog 只记录 IMessageGatewayService）。
    /// </summary>
    [Fact]
    public void Sg1b_InterfaceNames_ExcludesWeChatMessageRouter()
    {
        const string routerIface = "TKWF.Ext.WeChatOperations.IWeChatMessageRouter";

        Assert.DoesNotContain(routerIface, TKW.Framework.SourceGen.GeneratedControllerRegistrations.InterfaceNames);
    }

    /// <summary>
    /// 契约签名反射断言（机制级防回归门）：SG2a 收集输入 = 契约接口签名——签名无运行库类型
    /// （ForwardAction/ForwardDegradeStage/MessageRouteRuleDescriptor）即从机制上不可能再触发 WARN009
    /// （DLL 模式缺 MessageGateway.dll 引用集下符号解析需求不存在）。管理契约 = 9 管理方法，无 RouteAsync。
    /// </summary>
    [Fact]
    public void Contract_ManagementInterface_HasNoRouteAsync()
    {
        var methods = typeof(IMessageGatewayService).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Select(m => m.Name).ToArray();

        Assert.DoesNotContain("RouteAsync", methods);
        Assert.Contains("ListRouteRulesAsync", methods);
        Assert.Contains("ListEndpointsAsync", methods);
        Assert.Contains("ListForwardLogsAsync", methods);
        Assert.Equal(9, methods.Length);
    }

    /// <summary>进程内路由接口契约存在且承载 RouteAsync（handler 消费面不换方法只换接口，返回编排结果类型）。</summary>
    [Fact]
    public void Contract_RouterInterface_CarriesRouteAsync()
    {
        var router = typeof(IWeChatMessageRouter);
        var route = router.GetMethod("RouteAsync", BindingFlags.Public | BindingFlags.Instance);

        Assert.NotNull(route);
        Assert.Equal(
            "TKWF.Ext.WeChatOperations.GatewayRouteResult",
            route!.ReturnType.IsGenericType ? route.ReturnType.GetGenericArguments()[0].FullName : route.ReturnType.FullName);
        Assert.Equal("TKWF.Federation.WeChat.WechatEventContext", route.GetParameters()[0].ParameterType.FullName);
    }

    /// <summary>V0.10.1 反向治理（oracle-pro6 裁决）：3 争议方法（DMP AdminUI 真实业务消费）REST 面恢复——
    /// [ApiExpose] RestRoute 非空（SG3/REST 客户端可生成）+ ExposeGraphQL 显式保持 false（最小暴露面——
    /// 只开 REST 通道，GraphQL 无消费需求不开）。契约级防回归：未来若再关闭/误改，断言即红。</summary>
    [Fact]
    public void Contract_DisputedMethods_HaveRestRoutes_GraphQLClosed()
    {
        var cases = new (System.Reflection.MethodInfo Method, string Route, string Verb)[]
        {
            (typeof(IMenuService).GetMethod("GetClickKeysAsync")!, "/channels/{channelId}/menu/click-keys", "GET"),
            (typeof(IMaterialService).GetMethod("GetReferencesAsync")!, "/materials/{materialId}/references", "GET"),
            (typeof(IMaterialService).GetMethod("DeleteMaterialAsync")!, "/materials/{materialId}", "DELETE"),
        };

        foreach (var (method, route, verb) in cases)
        {
            var expose = method.GetCustomAttributes()
                .OfType<TKW.Framework.CodeGeneration.ApiExposeAttribute>()
                .SingleOrDefault();

            Assert.NotNull(expose);
            Assert.True(expose!.RestRoute == route, $"{method.Name} RestRoute 应为 {route}");
            Assert.Equal(verb, expose.RestMethod);
            Assert.False(expose.ExposeGraphQL, $"{method.Name} ExposeGraphQL 应保持 false（最小暴露面）");
        }
    }

    /// <summary>2026-11-27 通道治理面三端点补暴露（WeChatChannels.Abstractions）——GetByChannelId/GetByAppId/Delete
    /// 显式 RestRoute + RestMethod + ExposeGraphQL=false。契约级防回归：消费方视角锁定 3 方法 REST 面，
    /// 未来误关/误改即红（对齐 <see cref="Contract_DisputedMethods_HaveRestRoutes_GraphQLClosed"/> 模式）。</summary>
    [Fact]
    public void WeChatChannels_GovernanceEndpoints_HaveRestRoutes_GraphQLClosed()
    {
        var cases = new (MethodInfo Method, string Route, string Verb)[]
        {
            (typeof(IChannelConfigService).GetMethod("GetAsync")!, "/wechat-channels/channels/by-app/{appId}", "GET"),
            (typeof(IChannelConfigService).GetMethod("GetByChannelIdAsync")!, "/wechat-channels/channels/{channelId}", "GET"),
            (typeof(IChannelConfigService).GetMethod("DeleteChannelAsync")!, "/wechat-channels/channels/{id}", "DELETE"),
        };

        foreach (var (method, route, verb) in cases)
        {
            var expose = method.GetCustomAttributes()
                .OfType<TKW.Framework.CodeGeneration.ApiExposeAttribute>()
                .SingleOrDefault();

            Assert.NotNull(expose);
            Assert.True(expose!.ExposeRest, $"{method.Name} 应暴露 REST");
            Assert.Equal(route, expose.RestRoute);
            Assert.Equal(verb, expose.RestMethod);
            Assert.False(expose.ExposeGraphQL, $"{method.Name} ExposeGraphQL 应保持 false（最小暴露面）");
        }
    }

    /// <summary>V0.11.0 T40：规则删除进 wire 面（AdminUI 真实删除消费）——DELETE /rules/{ruleId}，
    /// GraphQL 保持关闭，权限键 WeChatOperations.Manage。</summary>
    [Fact]
    public void Contract_DeleteReplyRule_HasRestRoute_GraphQLClosed()
    {
        var method = typeof(IReplyRuleService).GetMethod("DeleteReplyRuleAsync")!;
        var expose = method.GetCustomAttributes()
            .OfType<TKW.Framework.CodeGeneration.ApiExposeAttribute>()
            .SingleOrDefault();

        Assert.NotNull(expose);
        Assert.True(expose!.ExposeRest);
        Assert.Equal("/rules/{ruleId}", expose.RestRoute);
        Assert.Equal("DELETE", expose.RestMethod);
        Assert.False(expose.ExposeGraphQL);
        Assert.Equal(new[] { "WeChatOperations.Manage" }, PermissionKeys(method));
    }

    /// <summary>V0.11.0 T40：消息业务总开关受控读写端点——GET/POST /message-business，GraphQL 关闭，
    /// Query/Manage 权限键（页面经 SG3 生成代理读写）。</summary>
    [Fact]
    public void Contract_MessageBusiness_Endpoints_HaveRestRoutes_GraphQLClosed()
    {
        var cases = new (System.Reflection.MethodInfo Method, string Verb, string Permission)[]
        {
            (typeof(IMessageBusinessService).GetMethod("GetMessageBusinessAsync")!, "GET", "WeChatOperations.Query"),
            (typeof(IMessageBusinessService).GetMethod("SetMessageBusinessEnabledAsync")!, "POST", "WeChatOperations.Manage"),
        };

        foreach (var (method, verb, permission) in cases)
        {
            var expose = method.GetCustomAttributes()
                .OfType<TKW.Framework.CodeGeneration.ApiExposeAttribute>()
                .SingleOrDefault();

            Assert.NotNull(expose);
            Assert.True(expose!.ExposeRest);
            Assert.Equal("/message-business", expose.RestRoute);
            Assert.Equal(verb, expose.RestMethod);
            Assert.False(expose.ExposeGraphQL);
            Assert.Equal(new[] { permission }, PermissionKeys(method));
        }
    }

    private static string[] PermissionKeys(MethodInfo method)
        => method.GetCustomAttributes()
            .Where(a => a.GetType().FullName == "TKWF.Ext.Permissions.Abstractions.RequirePermissionAttribute")
            .SelectMany(a => (string[]?)a.GetType().GetProperty("Permissions")?.GetValue(a) ?? Array.Empty<string>())
            .ToArray();

    /// <summary>V0.11.0 T40：新门面进 SG1b catalog（消费方生成 MessageBusinessController 的前提）。</summary>
    [Fact]
    public void Sg1b_InterfaceNames_IncludesMessageBusinessService()
    {
        const string expectedIface = "TKWF.Ext.WeChatOperations.IMessageBusinessService";

        Assert.Contains(expectedIface, TKW.Framework.SourceGen.GeneratedControllerRegistrations.InterfaceNames);
    }
}