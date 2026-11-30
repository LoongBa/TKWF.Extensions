using System.Reflection;
using TKW.Framework.CodeGeneration;

namespace TKWF.Ext.AuditLogging.Web.Tests;

/// <summary>
/// AuditLogging.Web 契约测试（HK-A7 补缺）——验证本程序集的 REST 契约形状与 Web 装配面：
/// 3 个 [ApiExpose] 路由/动词锁定 + 实现与契约同程序集（CTRL009）+ 扩展实现 IWebExtension。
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
        // CTRL009：门面契约与其 [GenerateController] 实现必须同程序集（避免生成控制器装配面错位）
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
