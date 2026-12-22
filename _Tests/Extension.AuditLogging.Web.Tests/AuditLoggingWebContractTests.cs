using System.Reflection;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuditLogging.Web.Tests;

/// <summary>
/// AuditLogging.Web 契约测试（HK-A7 补缺）——验证本程序集的 REST 契约形状与 Web 装配面：
/// 3 个 [ApiExpose] 路由/动词锁定 + 实现与契约同程序集（v4.10.178 CTRL009 调用点语义下零参 MapGenerated 同程序集成立）+ 扩展实现 IWebExtension。
/// 不启真实 HTTP 宿主（装配面由主框架 Web 测试域覆盖，本测试聚焦契约存在性）。
/// </summary>
public class AuditLoggingWebContractTests
{
    [Theory]
    [InlineData("QueryAsync", "/business-audit/query", "POST")]
    [InlineData("GetDetailAsync", "/business-audit/{id}", "GET")]
    [InlineData("GetDetailWithPayloadAsync", "/business-audit/{id}/detail", "GET")]
    public void WebApi_HasRestRoute_AndVerb(string name, string route, string verb)
    {
        var method = typeof(IBusinessAuditWebApiService).GetMethod(name, BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(method);

        var expose = method!.GetCustomAttribute<ApiExposeAttribute>();
        Assert.NotNull(expose);
        Assert.Equal(route, expose!.RestRoute);
        Assert.Equal(verb, expose.RestMethod);
    }

    [Fact]
    public void Contract_Implementation_InSameAssembly_AsWebExtension()
    {
        // 门面契约与其实现同程序集（v4.10.178 F3-1 起跨程序集门面需显式 MapGenerated<TFacade>(registrationAssembly)；本扩展走零参同程序集形态）
        var contractAssembly = typeof(IBusinessAuditWebApiService).Assembly;
        Assert.Contains(contractAssembly.GetTypes(),
            t => t.Name == "BusinessAuditWebApiService" && typeof(IBusinessAuditWebApiService).IsAssignableFrom(t));
    }

    [Fact]
    public void WebExtension_ImplementsIWebExtension()
    {
        Assert.Contains(typeof(AuditLoggingWebExtension).GetInterfaces(),
            i => i.Name == "IWebExtension");
    }
}
