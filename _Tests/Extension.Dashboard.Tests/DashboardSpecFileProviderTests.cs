using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using TKW.Framework.Utility.Analytics;
using TKWF.Ext.Dashboard;

namespace TKWF.Ext.Dashboard.Tests;

/// <summary>
/// DashboardSpecFileProvider 测试——Dashboard 定义加载（JSON 反序列化 + 契约校验）+ Metrics 规格加载（IConfiguration 直读）。
/// </summary>
public class DashboardSpecFileProviderTests
{
    [Fact]
    public void LoadDashboard_LoadsDefinition()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteDashboard(root.Path, "overview", DashboardTestInfra.DashboardJson());
        var provider = CreateProvider(root.Path, root.Path);

        var definition = provider.LoadDashboard("overview");

        Assert.Equal("overview", definition.Name);
        Assert.Equal("经营总览", definition.Title);
        Assert.Equal(2, definition.Widgets!.Count);
        var metricWidget = definition.Widgets[0];
        Assert.Equal(DashboardWidgetType.NumberContainer, metricWidget.Type);
        Assert.Equal("merchant/payment-metrics:total-revenue", metricWidget.MetricRef);
        Assert.Equal("test-ds", metricWidget.DataSource);
    }

    [Fact]
    public void LoadDashboard_MissingFile_Throws()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        var provider = CreateProvider(root.Path, root.Path);

        var ex = Assert.Throws<DashboardDefinitionException>(() => provider.LoadDashboard("nope"));
        Assert.Contains("读取失败", ex.Message);
    }

    [Fact]
    public void LoadDashboard_InvalidJson_Throws()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteDashboard(root.Path, "bad", "{ not-json !!");
        var provider = CreateProvider(root.Path, root.Path);

        Assert.Throws<DashboardDefinitionException>(() => provider.LoadDashboard("bad"));
    }

    [Fact]
    public void LoadDashboard_MissingWidgets_Throws()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteDashboard(root.Path, "empty", """{ "name": "empty", "title": "空" }""");
        var provider = CreateProvider(root.Path, root.Path);

        var ex = Assert.Throws<DashboardDefinitionException>(() => provider.LoadDashboard("empty"));
        Assert.Contains("widgets", ex.Message);
    }

    [Fact]
    public void LoadDashboard_DuplicateWidget_Throws()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteDashboard(root.Path, "dup", """
            {
              "name": "dup", "title": "重复",
              "widgets": [
                { "name": "w1", "type": "list", "row": 0, "order": 0, "width": 1, "dataSource": "test-ds" },
                { "name": "w1", "type": "list", "row": 0, "order": 1, "width": 1, "dataSource": "test-ds" }
              ]
            }
            """);
        var provider = CreateProvider(root.Path, root.Path);

        var ex = Assert.Throws<DashboardDefinitionException>(() => provider.LoadDashboard("dup"));
        Assert.Contains("重复", ex.Message);
    }

    [Fact]
    public void LoadDashboard_MissingDataSource_Throws()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteDashboard(root.Path, "nodatasrc", """
            {
              "name": "nodatasrc", "title": "缺数据源",
              "widgets": [
                { "name": "w1", "type": "list", "row": 0, "order": 0, "width": 1 }
              ]
            }
            """);
        var provider = CreateProvider(root.Path, root.Path);

        var ex = Assert.Throws<DashboardDefinitionException>(() => provider.LoadDashboard("nodatasrc"));
        Assert.Contains("dataSource", ex.Message);
    }

    [Fact]
    public void LoadDashboard_GroupPath_Resolves()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteDashboard(root.Path, "overview", DashboardTestInfra.DashboardJson(), group: "operations");
        var provider = CreateProvider(root.Path, root.Path);

        var definition = provider.LoadDashboard("operations/overview");

        Assert.Equal("overview", definition.Name);
    }

    [Fact]
    public void LoadDashboard_PathTraversal_Throws()
    {
        // Oracle Major#2 修复验证：dashKey 含路径穿越段（./..）→ 拒绝
        using var root = DashboardTestInfra.CreateTempRoot();
        var provider = CreateProvider(root.Path, root.Path);

        var ex = Assert.Throws<DashboardDefinitionException>(() => provider.LoadDashboard("../secret"));
        Assert.Contains("非法", ex.Message);
    }

    /// <summary>B 档 D-01 回归锁：盘符冒号出现在**中间段**也必须拒绝——旧校验只查首尾段会放行。</summary>
    [Fact]
    public void LoadDashboard_MiddleSegmentColon_Rejected()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        var provider = CreateProvider(root.Path, root.Path);

        var ex = Assert.Throws<DashboardDefinitionException>(() => provider.LoadDashboard("x/C:evil/y"));
        Assert.Contains("非法", ex.Message);
    }

    [Fact]
    public void LoadMetricsSpec_PathTraversal_Throws()
    {
        // Oracle Major#2 修复验证：domain/specKey 含穿越段或分隔符 → 拒绝
        using var root = DashboardTestInfra.CreateTempRoot();
        var provider = CreateProvider(root.Path, root.Path);

        var ex = Assert.Throws<DashboardDefinitionException>(() => provider.LoadMetricsSpec("..", "payment-metrics"));
        Assert.Contains("非法", ex.Message);
        Assert.Throws<DashboardDefinitionException>(() => provider.LoadMetricsSpec("merchant", "../x"));
    }

    [Fact]
    public void LoadMetricsSpec_LoadsDefinitions()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteMetricsSpec(root.Path, "merchant", "payment-metrics", DashboardTestInfra.MetricsSpecJson());
        var provider = CreateProvider(root.Path, root.Path);

        var definitions = provider.LoadMetricsSpec("merchant", "payment-metrics");

        Assert.Equal(2, definitions.Count);
        Assert.Contains(definitions, d => d.Name == "total-revenue");
        Assert.Contains(definitions, d => d.Name == "daily-trend");
    }

    [Fact]
    public void LoadMetricsSpec_MissingFile_Throws()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        var provider = CreateProvider(root.Path, root.Path);

        Assert.Throws<MetricDefinitionException>(() => provider.LoadMetricsSpec("merchant", "nope"));
    }

    [Fact]
    public void LoadMetricsSpec_MissingManifest_ThrowsSpecStale()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteMetricsSpec(root.Path, "merchant", "payment-metrics",
            DashboardTestInfra.MetricsSpecJson(), manifestJson: null);
        var provider = CreateProvider(root.Path, root.Path);

        var ex = Assert.Throws<SpecStaleException>(() => provider.LoadMetricsSpec("merchant", "payment-metrics"));
        Assert.Contains("manifest.json", ex.Message);
    }

    [Fact]
    public void LoadMetricsSpec_ManifestStale_ThrowsSpecStale()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteMetricsSpec(root.Path, "merchant", "payment-metrics",
            DashboardTestInfra.MetricsSpecJson(),
            manifestJson: """{"specKey":"payment-metrics","status":"stale"}""");
        var provider = CreateProvider(root.Path, root.Path);

        var ex = Assert.Throws<SpecStaleException>(() => provider.LoadMetricsSpec("merchant", "payment-metrics"));
        Assert.Contains("stale", ex.Message);
    }

    [Fact]
    public void LoadMetricsSpec_ManifestMalformed_ThrowsSpecStale()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteMetricsSpec(root.Path, "merchant", "payment-metrics",
            DashboardTestInfra.MetricsSpecJson(), manifestJson: "{ broken");
        var provider = CreateProvider(root.Path, root.Path);

        Assert.Throws<SpecStaleException>(() => provider.LoadMetricsSpec("merchant", "payment-metrics"));
    }

    [Fact]
    public void LoadMetricsSpec_ManifestStatusMissing_ThrowsSpecStale()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteMetricsSpec(root.Path, "merchant", "payment-metrics",
            DashboardTestInfra.MetricsSpecJson(),
            manifestJson: """{"specKey":"payment-metrics"}""");
        var provider = CreateProvider(root.Path, root.Path);

        var ex = Assert.Throws<SpecStaleException>(() => provider.LoadMetricsSpec("merchant", "payment-metrics"));
        Assert.Contains("status", ex.Message);
    }

    [Fact]
    public void LoadMetricsSpec_ManifestNonObjectRoot_ThrowsSpecStale()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteMetricsSpec(root.Path, "merchant", "payment-metrics",
            DashboardTestInfra.MetricsSpecJson(), manifestJson: "[]");
        var provider = CreateProvider(root.Path, root.Path);

        Assert.Throws<SpecStaleException>(() => provider.LoadMetricsSpec("merchant", "payment-metrics"));
    }

    [Fact]
    public void LoadMetricsSpec_ManifestDeprecated_Passes()
    {
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteMetricsSpec(root.Path, "merchant", "payment-metrics",
            DashboardTestInfra.MetricsSpecJson(),
            manifestJson: """{"specKey":"payment-metrics","status":"deprecated"}""");
        var provider = CreateProvider(root.Path, root.Path);

        var definitions = provider.LoadMetricsSpec("merchant", "payment-metrics");
        Assert.Equal(2, definitions.Count);
    }

    [Theory]
    [InlineData("""{"specKey":"payment-metrics","status":"draft"}""")]
    [InlineData("""{"specKey":"payment-metrics","status":"bogus"}""")]
    [InlineData("""{"specKey":"other-spec","status":"active"}""")]
    [InlineData("""{"status":"active"}""")]
    public void LoadMetricsSpec_ManifestUnknownStatusOrMismatchedSpecKey_ThrowsSpecStale(string manifest)
    {
        // 框架 v4.10.191：status 白名单仅 active|deprecated；manifest.specKey 缺失/不一致 → SpecStaleException
        using var root = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteMetricsSpec(root.Path, "merchant", "payment-metrics",
            DashboardTestInfra.MetricsSpecJson(), manifestJson: manifest);
        var provider = CreateProvider(root.Path, root.Path);

        Assert.Throws<SpecStaleException>(() => provider.LoadMetricsSpec("merchant", "payment-metrics"));
    }

    [Fact]
    public void LoadMetricsSpec_ReadsMetricsSpecRoot_FromConfiguration()
    {
        // 验证 Oracle C1：Metrics SpecRoot 经 IConfiguration 直读 TKWF:Metrics:SpecRoot（Dashboard 不引 Metrics 扩展）
        using var dashboardRoot = DashboardTestInfra.CreateTempRoot();
        using var metricsRoot = DashboardTestInfra.CreateTempRoot();
        DashboardTestInfra.WriteMetricsSpec(metricsRoot.Path, "merchant", "payment-metrics", DashboardTestInfra.MetricsSpecJson());
        var provider = CreateProvider(dashboardRoot.Path, metricsRoot.Path);

        var definitions = provider.LoadMetricsSpec("merchant", "payment-metrics");

        Assert.Equal(2, definitions.Count);
    }

    private static DashboardSpecFileProvider CreateProvider(string dashboardSpecRoot, string metricsSpecRoot)
    {
        var options = new DashboardOptions { SpecRoot = dashboardSpecRoot };
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TKWF:Metrics:SpecRoot"] = metricsSpecRoot
            })
            .Build();
        return new DashboardSpecFileProvider(Options.Create(options), configuration);
    }
}
