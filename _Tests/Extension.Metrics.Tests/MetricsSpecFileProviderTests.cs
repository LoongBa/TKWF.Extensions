using System.Text;
using Microsoft.Extensions.Options;
using TKW.Framework.Utility.Analytics;

namespace TKWF.Ext.Metrics.Tests;

/// <summary>
/// MetricsSpecFileProvider 测试——SpecRoot 解析、文件缺失、D20 manifest 状态校验（复用框架 AnalyticsSpecValidator）、结构校验透传。
/// </summary>
public class MetricsSpecFileProviderTests : IDisposable
{
    private readonly string _tempDir;

    public MetricsSpecFileProviderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "tkwf-metrics-spec", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private const string ValidSpec = """
        {
          "$schema": "tkwf-metrics-definitions/v1",
          "specKey": "PaymentLogStatView--daily-sales-trend",
          "metrics": [
            { "name": "aov-cny", "calculator": "ratio",
              "parameters": { "numeratorField": "TotalAmount", "numeratorAggregate": "sum",
                              "denominatorField": "PaidCount", "denominatorAggregate": "count" } }
          ]
        }
        """;

    private MetricsSpecFileProvider CreateProvider(string specRoot)
        => new(Options.Create(new MetricsOptions { SpecRoot = specRoot }));

    private const string ValidManifest = """
        {
          "specKey": "PaymentLogStatView--daily-sales-trend",
          "version": "1.0.0",
          "status": "active"
        }
        """;

    private string WriteSpecAt(string domain, string specKey, string manifestJson = ValidManifest)
    {
        var dir = Path.Combine(_tempDir, domain, specKey);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "metric-definitions.json");
        File.WriteAllText(path, ValidSpec, Encoding.UTF8);
        if (manifestJson != null)
            File.WriteAllText(Path.Combine(dir, "manifest.json"), manifestJson, Encoding.UTF8);
        return path;
    }

    private string WriteManifest(string domain, string specKey, string manifestJson)
    {
        var dir = Path.Combine(_tempDir, domain, specKey);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "manifest.json");
        File.WriteAllText(path, manifestJson, Encoding.UTF8);
        return path;
    }

    [Fact]
    public void Load_ResolvesSpecRootAndLoads()
    {
        WriteSpecAt("merchant", "PaymentLogStatView--daily-sales-trend");
        var provider = CreateProvider(_tempDir);

        var definitions = provider.Load("merchant", "PaymentLogStatView--daily-sales-trend");

        var definition = Assert.Single(definitions);
        Assert.Equal("aov-cny", definition.Name);
    }

    [Fact]
    public void Load_MissingFile_Throws()
    {
        var provider = CreateProvider(_tempDir);

        var ex = Assert.Throws<MetricDefinitionException>(() =>
            provider.Load("merchant", "PaymentLogStatView--no-such"));

        Assert.Contains("不存在", ex.Message);
    }

    [Fact]
    public void Load_MissingManifest_ThrowsSpecStale()
    {
        // D20 manifest 状态校验激活：无 manifest.json → SpecStaleException（需重跑 tkwf-analytics-view）
        WriteSpecAt("merchant", "PaymentLogStatView--daily-sales-trend", manifestJson: null!);
        var provider = CreateProvider(_tempDir);

        var ex = Assert.Throws<SpecStaleException>(() =>
            provider.Load("merchant", "PaymentLogStatView--daily-sales-trend"));

        Assert.Contains("manifest.json", ex.Message);
    }

    [Fact]
    public void Load_ManifestStale_ThrowsSpecStale()
    {
        WriteSpecAt("merchant", "PaymentLogStatView--daily-sales-trend",
            """{ "specKey": "PaymentLogStatView--daily-sales-trend", "status": "stale" }""");
        var provider = CreateProvider(_tempDir);

        var ex = Assert.Throws<SpecStaleException>(() =>
            provider.Load("merchant", "PaymentLogStatView--daily-sales-trend"));

        Assert.Contains("stale", ex.Message);
    }

    [Fact]
    public void Load_ManifestStatusMissing_ThrowsSpecStale()
    {
        WriteSpecAt("merchant", "PaymentLogStatView--daily-sales-trend",
            """{ "specKey": "PaymentLogStatView--daily-sales-trend" }""");
        var provider = CreateProvider(_tempDir);

        var ex = Assert.Throws<SpecStaleException>(() =>
            provider.Load("merchant", "PaymentLogStatView--daily-sales-trend"));

        Assert.Contains("status", ex.Message);
    }

    [Fact]
    public void Load_ManifestMalformed_ThrowsSpecStale()
    {
        WriteSpecAt("merchant", "PaymentLogStatView--daily-sales-trend", "{ broken json");
        var provider = CreateProvider(_tempDir);

        var ex = Assert.Throws<SpecStaleException>(() =>
            provider.Load("merchant", "PaymentLogStatView--daily-sales-trend"));

        Assert.Contains("manifest.json", ex.Message);
    }

    [Fact]
    public void Load_ManifestNonObjectRoot_ThrowsSpecStale()
    {
        WriteSpecAt("merchant", "PaymentLogStatView--daily-sales-trend", "[]");
        var provider = CreateProvider(_tempDir);

        Assert.Throws<SpecStaleException>(() =>
            provider.Load("merchant", "PaymentLogStatView--daily-sales-trend"));
    }

    [Fact]
    public void Load_ManifestDeprecated_Passes()
    {
        WriteSpecAt("merchant", "PaymentLogStatView--daily-sales-trend",
            """{ "specKey": "PaymentLogStatView--daily-sales-trend", "status": "deprecated" }""");
        var provider = CreateProvider(_tempDir);

        var definitions = provider.Load("merchant", "PaymentLogStatView--daily-sales-trend");

        Assert.Single(definitions);
    }

    [Fact]
    public void Load_ManifestMismatchedSpecKey_ThrowsSpecStale()
    {
        // 框架 v4.10.191：ValidateSpecStatus 校验 manifest.specKey 与请求 specKey（目录名）Ordinal 一致性
        WriteSpecAt("merchant", "PaymentLogStatView--daily-sales-trend",
            """{ "specKey": "OtherView--other-intent", "status": "active" }""");
        var provider = CreateProvider(_tempDir);

        var ex = Assert.Throws<SpecStaleException>(() =>
            provider.Load("merchant", "PaymentLogStatView--daily-sales-trend"));

        Assert.Contains("specKey", ex.Message);
    }

    [Fact]
    public void Load_ManifestUnknownStatus_ThrowsSpecStale()
    {
        // 框架 v4.10.191：status 白名单收紧为 active|deprecated；draft 等未知值 fail-closed
        WriteSpecAt("merchant", "PaymentLogStatView--daily-sales-trend",
            """{ "specKey": "PaymentLogStatView--daily-sales-trend", "status": "draft" }""");
        var provider = CreateProvider(_tempDir);

        var ex = Assert.Throws<SpecStaleException>(() =>
            provider.Load("merchant", "PaymentLogStatView--daily-sales-trend"));

        Assert.Contains("draft", ex.Message);
    }

    [Theory]
    [InlineData("""{ "status": "active" }""")]
    [InlineData("""{ "specKey": "   ", "status": "active" }""")]
    [InlineData("""{ "specKey": 123, "status": "active" }""")]
    [InlineData("""{ "specKey": "paymentlogstatview--daily-sales-trend", "status": "active" }""")]
    public void Load_ManifestMissingOrInvalidSpecKey_ThrowsSpecStale(string manifestJson)
    {
        // 框架 v4.10.191：manifest.specKey 缺失/非字符串/空白/Ordinal 不等 → SpecStaleException
        WriteSpecAt("merchant", "PaymentLogStatView--daily-sales-trend", manifestJson);
        var provider = CreateProvider(_tempDir);

        var ex = Assert.Throws<SpecStaleException>(() =>
            provider.Load("merchant", "PaymentLogStatView--daily-sales-trend"));

        Assert.Contains("specKey", ex.Message);
    }

    [Fact]
    public void Load_DefinesFileMissing_StillThrowsMetricDefinitionException_BeforeManifest()
    {
        // 顺序锁定：定义文件缺失优先于 manifest 校验（既有异常语义零回归）
        var provider = CreateProvider(_tempDir);

        var ex = Assert.Throws<MetricDefinitionException>(() =>
            provider.Load("merchant", "PaymentLogStatView--no-such"));

        Assert.Contains("不存在", ex.Message);
    }

    [Fact]
    public void Load_MalformedSpec_PropagatesLoaderValidation()
    {
        var dir = Path.Combine(_tempDir, "merchant", "PaymentLogStatView--bad");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "metric-definitions.json"), "{ broken json ", Encoding.UTF8);
        var provider = CreateProvider(_tempDir);

        Assert.Throws<MetricDefinitionException>(() => provider.Load("merchant", "PaymentLogStatView--bad"));
    }

    // ── B 档 M-01：domain/specKey 命名正则校验（对齐 Analytics 先例）——穿越/非法标识符拒绝 ──

    [Theory]
    [InlineData("../x", "PaymentLogStatView--daily-sales-trend")]      // domain 穿越段
    [InlineData("merchant", "../PaymentLogStatView--daily-sales-trend")] // specKey 穿越段
    [InlineData("C:merchant", "PaymentLogStatView--daily-sales-trend")] // domain 冒号（盘符/URI）
    [InlineData("merchant/x", "PaymentLogStatView--daily-sales-trend")] // domain 路径分隔符
    [InlineData("merchant", "PaymentLogStatView--daily-sales-trend/..")] // specKey 绝对路径
    [InlineData("merchant", "PaymentLogStatView--daily-sales-trend\\x")] // specKey 反斜杠
    [InlineData("Merchant", "PaymentLogStatView--daily-sales-trend")]   // domain 大写（非法规范）
    [InlineData("merchant", "paymentlogstatview--daily-sales-trend")]   // specKey 非 PascalCase 首段
    public void Load_IllegalDomainOrSpecKey_Throws(string domain, string specKey)
    {
        var provider = CreateProvider(_tempDir);

        var ex = Assert.Throws<MetricDefinitionException>(() => provider.Load(domain, specKey));

        Assert.Contains("非法", ex.Message);
    }
}
