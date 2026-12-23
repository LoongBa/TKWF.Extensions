using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Hosting;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Session;
using TKW.Framework.Enumerations;
using TKWF.Ext.Metrics.Tests.Generated;

namespace TKWF.Ext.Metrics.Tests;

/// <summary>
/// 自定义计算器全链路验证（P12 生产路径）——消费方 DI 覆盖 IMetricCalculatorFactory（包装默认 CalculatorFactory + 自定义
/// IMetricCalculator）→ MetricsExtensionInitializer TryAdd 不覆盖 → IMetricsEngine 全链路计算。
/// </summary>
public class CustomCalculatorChainTests
{
    private static readonly TestPaymentRow[] Rows =
    [
        TestPaymentRow.Order(1, new DateTime(2026, 8, 1), 100m, 1),
        TestPaymentRow.Order(2, new DateTime(2026, 8, 1), 150m, 1),
        TestPaymentRow.Order(1, new DateTime(2026, 8, 2), 50m, 1),
    ];

    private static MetricDefinition[] Definitions =>
    [
        TestHelper.Def("custom-double-sum", "custom-double-sum", ("valueField", "TotalAmount")),
        TestHelper.Def("aov", "ratio",
            ("numeratorField", "TotalAmount"), ("numeratorAggregate", "sum"),
            ("denominatorField", "PaidCount"), ("denominatorAggregate", "count")),
    ];

    [Fact]
    public async Task ConsumerPreRegisteredWrappingFactory_NotOverriddenByTryAdd_FullEngineChain()
    {
        var wrapping = new WrappingCalculatorFactory();
        var services = new ServiceCollection();
        services.AddSingleton<IMetricCalculatorFactory>(wrapping);
        new MetricsExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();

        var resolvedFactory = provider.GetRequiredService<IMetricCalculatorFactory>();
        Assert.Same(wrapping, resolvedFactory);

        var engine = provider.GetRequiredService<IMetricsEngine>();
        var results = await engine.CalculateAsync(Rows, Definitions, TestContext.Current.CancellationToken);

        var custom = Assert.Single(results, r => r.Name == "custom-double-sum");
        Assert.Equal(600m, Assert.IsType<decimal>(custom.Value));
        var builtIn = Assert.Single(results, r => r.Name == "aov");
        Assert.Equal(100m, Assert.IsType<decimal>(builtIn.Value));
        Assert.True(wrapping.TryCreateCalled);
    }

    [Fact]
    public async Task ConsumerRegisteredAfterInitializer_LastWins_FullEngineChain()
    {
        var wrapping = new WrappingCalculatorFactory();
        var services = new ServiceCollection();
        new MetricsExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        services.AddSingleton<IMetricCalculatorFactory>(wrapping);
        using var provider = services.BuildServiceProvider();

        Assert.Same(wrapping, provider.GetRequiredService<IMetricCalculatorFactory>());

        var engine = provider.GetRequiredService<IMetricsEngine>();
        var results = await engine.CalculateAsync(Rows, Definitions, TestContext.Current.CancellationToken);
        Assert.Equal(600m, Assert.IsType<decimal>(Assert.Single(results, r => r.Name == "custom-double-sum").Value));
    }

    [Fact]
    public async Task ProductionHostInitializer_ConfigureExtensionsThenExtensionServices_WrappingFactoryEffective()
    {
        // 生产装配时序（DomainHostInitializerBase.InitializeDiContainer）：ConfigureExtensions（registry.Enable + 消费方工厂注册）
        // 先于 ConfigureExtensionServices（ExtensionInitializer.ConfigureServices 的 TryAdd）——验证真实启动序下自定义工厂生效。
        var wrapping = new WrappingCalculatorFactory();
        var initializer = new CustomCalculatorHostInitializer(wrapping);
        var services = new ServiceCollection();
        services.AddLogging();
        initializer.InitializeDiContainer(services, new ConfigurationBuilder().Build(), new DomainOptions());
        using var provider = services.BuildServiceProvider();

        Assert.Same(wrapping, provider.GetRequiredService<IMetricCalculatorFactory>());

        var engine = provider.GetRequiredService<IMetricsEngine>();
        var results = await engine.CalculateAsync(Rows, Definitions, TestContext.Current.CancellationToken);

        Assert.Equal(600m, Assert.IsType<decimal>(Assert.Single(results, r => r.Name == "custom-double-sum").Value));
        Assert.Equal(100m, Assert.IsType<decimal>(Assert.Single(results, r => r.Name == "aov").Value));
    }

    private sealed class WrappingCalculatorFactory : IMetricCalculatorFactory
    {
        private readonly CalculatorFactory _inner = new();
        private readonly CustomDoubleSumCalculator _custom = new();

        public bool TryCreateCalled { get; private set; }

        public IMetricCalculator? TryCreate(string calculatorName)
        {
            TryCreateCalled = true;
            return calculatorName == _custom.Name ? _custom : _inner.TryCreate(calculatorName);
        }
    }

    /// <summary>自定义计算器：对指定数值字段求和并乘 2（确定性、与内置计算器无关）。</summary>
    private sealed class CustomDoubleSumCalculator : IMetricCalculator
    {
        public string Name => "custom-double-sum";

        public MetricResult Calculate(IReadOnlyList<MetricRow> data, MetricDefinition definition)
        {
            var field = definition.Parameters["valueField"];
            decimal sum = 0m;
            foreach (var row in data)
            {
                var value = row.Get<object>(field);
                if (value is not null)
                    sum += Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            }
            return new MetricResult(definition.Name, sum * 2m);
        }
    }

    /// <summary>测试专用消费方宿主（不改共享 ConsumerHostInitializer；启用 Metrics + 预注册包装计算器工厂）。</summary>
    [TKWFEnabledExtension(typeof(MetricsExtensionInitializer<>))]
    private sealed class CustomCalculatorHostInitializer : DomainHostInitializerBase<TestUserInfo>
    {
        private readonly IMetricCalculatorFactory _factory;

        public CustomCalculatorHostInitializer(IMetricCalculatorFactory factory) => _factory = factory;

        protected override void ConfigureExtensions(ITkExtensionRegistry registry, IServiceCollection services)
        {
            registry.Enable("Metrics");
            services.AddSingleton(_factory);
        }

        protected override IProjectMetaContext OnRegisterInfrastructureServices(
            IServiceCollection services, IConfiguration? configuration, IDomainHostOptions options)
            => ProjectMetaContext.GetOrCreateInstance();

        protected override DomainUserHelperBase<TestUserInfo> OnRegisterDomainServices(
            IServiceCollection services, IConfiguration? configuration)
            => new TestUserHelper();
    }
}
