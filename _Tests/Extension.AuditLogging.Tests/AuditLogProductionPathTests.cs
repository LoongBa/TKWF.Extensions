using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Interception.Auditing;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuditLogging.Tests;

/// <summary>
/// AuditLogging 生产路径集成测试（V4.10.53 领域自治根治，ADR90，正确路线）——经<b>真实 DI</b>
/// （Initializer ConfigureServices + FreeSql SQLite 基础设施 + AddLogging）+ <c>DomainUser&lt;TestUserInfo&gt;.BindScope(provider)</c>
/// + <c>User.Use&lt;接口&gt;()</c>（AOP 路径：设 CurrentAopUser → GetRequiredService → AddConstructibleService 守卫工厂
/// → 经 ActivatorUtilities 直建实现）→ 断言查询/聚合读写落库。
/// <para>对齐 Settings V0.3.0 / Account V0.5.0 生产路径宿主范式；接线型 Store 经普通 DI GetService 解析
/// （主框架 AuditLogFilter 的解析链——修复哨兵：旧 ctor 注入 IDomainUser 致 GetService 构造失败、审计落库静默失效）。</para>
/// </summary>
public class AuditLogProductionPathTests
{
    private static IFreeSql CreateInMemoryFreeSql()
    {
        var fsql = TestFreeSqlFactory.CreateSqlite("Data Source=:memory:", isDevelopment: true);
        fsql.CodeFirst.SyncStructure<AuditLogEntity>();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
        return fsql;
    }

    /// <summary>
    /// 构建消费方生产形态 DI：Initializer ConfigureServices + FreeSql 基础设施。
    /// <para>v0.11.0 领域自治：DataService 经 <c>User.Use&lt;具体类&gt;()</c> NoAop 直建（IEntityDAC 从 DI 解析，红线合规）；
    /// <b>不注册</b> <see cref="IDomainUser"/> / DataService（IDomainUser 永不注册 DI，D01；DataService 生产为 throw-factory）；
    /// 接线型 Store 经普通 DI 解析后在域 AOP 帧内写入（<see cref="TKW.Framework.Domain.Interception.StaticDomainInterceptor.CurrentContext"/>）。</para>
    /// </summary>
    private static ServiceProvider CreateProvider(IFreeSql fsql)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        new AuditLoggingExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        // FreeSql 基础设施（消费方 DomainHost 等价注册）
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        services.AddSingleton<IEntityDAC<AuditLogEntity>, FreeSqlEntityDAC<AuditLogEntity>>();
        services.AddSingleton<IEntityDAC<BusinessAuditEntity>, FreeSqlEntityDAC<BusinessAuditEntity>>();

        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Use_IAuditQueryService_ExposesRegisteredFacets()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("u-1", "测试") };

        var facade = user.Use<IAuditQueryService>();

        Assert.Equal(new[] { AuditFacet.Invocation, AuditFacet.Business }, facade.GetAvailableFacets());
    }

    [Fact]
    public async Task Use_IAuditLogQueryService_ThroughGuardFactory()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };

        // 生产路径：User.Use<IAuditLogQueryService>()——AOP 路径（设 CurrentAopUser → 守卫工厂 → 直建实现）
        var query = user.Use<IAuditLogQueryService>();
        Assert.NotNull(query);

        // 经 DataService NoAop 直建插入数据（审计 CRUD 语义保留）
        var ds = user.Use<AuditLogEntityDataService>();
        for (int i = 0; i < 3; i++)
        {
            await ds.EntityCreateAsync(new AuditLogEntity
            {
                UserName = "alice",
                UserId = "u1",
                ServiceName = "OrderService",
                MethodName = $"CreateOrder{i}",
                ExecutionTime = DateTime.UtcNow.AddMinutes(-10),
                DurationMs = 50,
                Success = true,
                CorrelationId = $"corr-{i}",
                CreateTime = DateTimeOffset.Now
            }, CancellationToken.None);
        }

        var result = await query.GetListAsync(new AuditLogQueryInput { ServiceName = "OrderService" }, CancellationToken.None);
        Assert.Equal(3, result.Total);
        Assert.All(result.Items, item => Assert.Equal("OrderService", item.ServiceName));

        Assert.Equal(3, await query.CountAsync(new AuditLogQueryInput { UserName = "alice" }, CancellationToken.None));
    }

    [Fact]
    public async Task Use_IAuditLogAnalyticsService_ThroughGuardFactory()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };

        var analytics = user.Use<IAuditLogAnalyticsService>();
        Assert.NotNull(analytics);

        var ds = user.Use<AuditLogEntityDataService>();
        await ds.EntityCreateAsync(new AuditLogEntity
        {
            UserName = "alice", UserId = "u1", ServiceName = "OrderService", MethodName = "CreateOrder",
            ExecutionTime = DateTime.UtcNow.AddMinutes(-10), DurationMs = 50, Success = true, CorrelationId = "c1",
            CreateTime = DateTimeOffset.Now
        }, CancellationToken.None);
        await ds.EntityCreateAsync(new AuditLogEntity
        {
            UserName = "bob", UserId = "u2", ServiceName = "OrderService", MethodName = "DeleteOrder",
            ExecutionTime = DateTime.UtcNow.AddMinutes(-10), DurationMs = 30, Success = false, CorrelationId = "c2",
            CreateTime = DateTimeOffset.Now
        }, CancellationToken.None);

        var top = await analytics.GetTopServicesAsync(topN: 10, ct: CancellationToken.None);
        var order = Assert.Single(top);
        Assert.Equal("OrderService", order.Dimension);
        Assert.Equal(2, order.Count);

        var stats = await analytics.GetStatsAsync(ct: CancellationToken.None);
        Assert.Equal(2, stats.Total);
        Assert.Equal(1, stats.Succeeded);
        Assert.Equal(1, stats.Failed);
    }

    /// <summary>接线型生产路径哨兵：Store 经普通 DI 解析（主框架 AuditLogFilter 的 GetService 解析链）且帧内落库生效——
    /// 修复真实生产故障：旧 ctor 注入 IDomainUser（永不注册 DI）致 GetService 构造失败、审计落库静默失效；
    /// v0.11.0 起写入须处域 AOP 帧内（StaticDomainInterceptor.CurrentContext 取当前域用户 → user.Use&lt;DataService&gt;()）。</summary>
    [Fact]
    public async Task Store_From_PlainDi_SavesAuditEntry()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        DomainUser<TestUserInfo>.BindScope(sp);

        // 主框架 AuditLogFilterAttribute 解析链：context.ServiceProvider.GetService<IAuditLogStore>()（普通 DI，非 Use<T>）
        var store = sp.GetService<IAuditLogStore>();
        Assert.NotNull(store);
        Assert.IsType<AuditLogWriter>(store);

        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };
        await AuditLoggingTestHost.RunInFrameAsync(sp, user, () => store!.SaveAsync(new AuditLogEntry(
            UserName: "testuser",
            UserId: "u123",
            ServiceName: "OrderService",
            MethodName: "CreateOrder",
            ArgumentsJson: "{\"id\":1}",
            ExecutionTime: DateTimeOffset.Now,
            DurationMs: 42,
            Success: true,
            Exception: null,
            CorrelationId: "corr-prod-1"), CancellationToken.None));

        // 落库断言（经 DataService 业务方法回查——红线：断言不经裸 fsql.Select）
        var saved = await user.Use<AuditLogEntityDataService>()
            .EntityGetAsync(e => e.CorrelationId == "corr-prod-1", CancellationToken.None);
        Assert.NotNull(saved);
        Assert.Equal("testuser", saved!.UserName);
        Assert.Equal("OrderService", saved.ServiceName);
        Assert.True(saved.Success);
    }

    /// <summary>v0.11.0 业务审计门面生产路径：帧内 <c>user.Use&lt;IBusinessAuditWriter&gt;()</c>（守卫工厂）→
    /// 真实 DataService 落库。</summary>
    [Fact]
    public async Task Use_IBusinessAuditWriter_InFrame_PersistsBusinessAudit()
    {
        using var fsql = CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };

        await AuditLoggingTestHost.RunInFrameAsync(sp, user, async () =>
        {
            var writer = user.Use<IBusinessAuditWriter>();
            await writer.SaveStrictAsync(new BusinessAuditEntry(
                Actor: AuditActor.User("user-42", "测试用户"),
                Target: new AuditTarget("auth", "prod-1"),
                ActionType: AuditActionType.Updated,
                ExecutionTime: DateTimeOffset.UtcNow,
                Summary: "prod path",
                CorrelationId: "corr-business-prod-1"), CancellationToken.None);
        });

        var saved = await user.Use<BusinessAuditEntityDataService>()
            .EntityGetAsync(e => e.CorrelationId == "corr-business-prod-1", CancellationToken.None);
        Assert.NotNull(saved);
        Assert.Equal("User", saved!.ActorType);
        Assert.Equal("user-42", saved.ActorId);
        Assert.Equal("auth", saved.TargetType);
        Assert.Equal("prod-1", saved.TargetId);
    }
}
