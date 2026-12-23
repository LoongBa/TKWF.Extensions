using System.Net;
using System.Text.Json;
using System.ComponentModel.DataAnnotations.Schema;
using FreeSql;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Web.Extensions;
using TKWF.Ext.HealthCheck;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.HealthCheck.Tests;

/// <summary>
/// V0.2.0：DB 连通性探针测试——`AddDatabaseHealthCheck&lt;TEntity&gt;` 注册 + /health 聚合。
/// <para>手写测试实体（Oracle P1-2 选项 B）：<see cref="IDomainEntity"/> 接口极简（long Id + 默认实现），
/// 免测试项目 SG1 Analyzer 接线。SQLite :memory: 建表/删表制造 Healthy/Unhealthy（P2-3）。</para>
/// </summary>
public class DatabaseHealthCheckTests
{
    /// <summary>手写测试实体——映射 HealthCheckProbe 表（探针表级探测目标）。BCL [Table] 兼容 FreeSql。</summary>
    [Table("HealthCheckProbe")]
    private sealed class TestProbeEntity : IDomainEntity
    {
        public long Id { get; set; }
    }

    private static async Task<WebApplication> StartHostAsync(
        Action<IServiceCollection> configureServices,
        string connectionString = "Data Source=:memory:")
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0"); // 临时端口，并行测试互不冲突
        configureServices(builder.Services);

        // FreeSql SQLite :memory: 接线——手动注册 Scoped IEntityReadOnlyDAC<TestProbeEntity>
        // （模拟消费方 UseFreeSqlEntityDAC 的解析路径；对齐其他扩展测试手动 new FreeSqlBuilder 模式）
        var fsql = new FreeSql.FreeSqlBuilder()
            .UseConnectionString(FreeSql.DataType.Sqlite, connectionString)
            .Build();
        fsql.CodeFirst.SyncStructure<TestProbeEntity>();   // 显式建表（FreeSql CodeFirst 不自动建表）
        builder.Services.AddSingleton(fsql);
        builder.Services.AddScoped<IEntityReadOnlyDAC<TestProbeEntity>>(_ =>
            new FreeSqlEntityDAC<TestProbeEntity>(new UnitOfWorkManager(fsql), new DomainScopeConcurrencyGuard()));

        var app = builder.Build();
        // F13 收敛迁移（2026-10-24）：ConfigureEndpoints 删除——端点声明归框架注册表
        // MapInfrastructure(EndpointKind.HealthCheck)；测试宿主自建注册表（真实 WebApplication 取 IEndpointRouteBuilder）
        new HealthCheckWebExtension().DeclareEndpoints(
            new DefaultExtensionEndpointRegistry<TestUserInfo>(app));
        await app.StartAsync();
        return app;
    }

    private static string GetBoundAddress(WebApplication app)
    {
        var server = app.Services.GetRequiredService<IServer>();
        return server.Features.Get<IServerAddressesFeature>()!.Addresses.First();
    }

    private static HttpClient CreateClient(WebApplication app)
        => new() { BaseAddress = new Uri(GetBoundAddress(app)) };

    /// <summary>经 Scoped IEntityReadOnlyDAC&lt;TestProbeEntity&gt; 触发 FreeSql 初始化（连接池预热——:memory: 每连接独立库）。</summary>
    private static void SyncProbeTable(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var dac = scope.ServiceProvider.GetRequiredService<IEntityReadOnlyDAC<TestProbeEntity>>();
        _ = dac.CountAsync(dac.Query).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task AddDatabaseHealthCheck_Healthy_WhenTableExists()
    {
        await using var app = await StartHostAsync(services =>
        {
            // v4.10.45 收敛迁移：旧 AddTkfwHealthChecks 静态方法已删除——fluent 收集收敛为 HealthCheckWebExtension
            new HealthCheckWebExtension()
                .AddDatabaseHealthCheck<TestProbeEntity>("db")
                .ConfigureServices(services);
        });
        SyncProbeTable(app);
        using var client = CreateClient(app);

        var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"Healthy\"", body);
    }

    [Fact]
    public async Task AddDatabaseHealthCheck_Unhealthy_WhenTableDropped()
    {
        await using var app = await StartHostAsync(services =>
        {
            // v4.10.45 收敛迁移：旧 AddTkfwHealthChecks 静态方法已删除——fluent 收集收敛为 HealthCheckWebExtension
            new HealthCheckWebExtension()
                .AddDatabaseHealthCheck<TestProbeEntity>("db")
                .ConfigureServices(services);
        });
        SyncProbeTable(app);

        // 删表 → 查询异常 → Unhealthy（P2-3：SQLite :memory: 关闭连接会破坏隔离，删表不影响其他测试）
        using (var scope = app.Services.CreateScope())
        {
            var fsql = scope.ServiceProvider.GetRequiredService<IFreeSql>();
            fsql.Ado.ExecuteNonQuery("DROP TABLE IF EXISTS HealthCheckProbe");
        }

        using var client = CreateClient(app);
        var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"Unhealthy\"", body);
    }

    [Fact]
    public async Task AddDatabaseHealthCheck_Healthy_ProbeReflectedInSummaryStatus()
    {
        // 方案 A（2026-10-24）：Detailed 组件级输出已随端点映射上移框架注册表删除——探针健康只体现在摘要 status（{"status":"Healthy"}）
        await using var app = await StartHostAsync(services =>
        {
            new HealthCheckWebExtension()
                .AddDatabaseHealthCheck<TestProbeEntity>("db")
                .ConfigureServices(services);
        });
        SyncProbeTable(app);
        using var client = CreateClient(app);

        var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        using var doc = JsonDocument.Parse(body);
        Assert.Equal("Healthy", doc.RootElement.GetProperty("status").GetString());
        Assert.False(doc.RootElement.TryGetProperty("entries", out _));  // 方案 A：摘要 writer 不展开组件明细
    }

    [Fact]
    public void AddDatabaseHealthCheck_Registers_Probe_With_Default_Timeout()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        new HealthCheckWebExtension()
            .AddDatabaseHealthCheck<TestProbeEntity>("db")
            .ConfigureServices(services);

        var sp = services.BuildServiceProvider();
        var options = sp.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;

        var registration = options.Registrations.Single(r => r.Name == "db");
        Assert.NotNull(registration);
        Assert.Equal(typeof(HealthCheckServiceOptions), options.GetType()); // 探针注册于 HealthCheckServiceOptions
        Assert.Equal(TimeSpan.FromSeconds(5), registration.Timeout);        // P1-3：默认超时 5s
    }

    [Fact]
    public void AddDatabaseHealthCheck_CustomTimeout_Is_Respected()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        new HealthCheckWebExtension()
            .AddDatabaseHealthCheck<TestProbeEntity>("db", timeout: TimeSpan.FromSeconds(30))
            .ConfigureServices(services);

        var sp = services.BuildServiceProvider();
        var options = sp.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;
        var registration = options.Registrations.Single(r => r.Name == "db");

        Assert.Equal(TimeSpan.FromSeconds(30), registration.Timeout);
    }
}
