using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Interception.Auditing;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuditLogging.Tests;

/// <summary>
/// 生产 DI 解析形态验证（v4.10.11 缺口回归锁 + v0.11.0 领域自治）：
/// <para>
/// 缺口 3（扩展控制器暴露 DataService）：扩展内 <c>[GenerateController(FromDataService=true)]</c> 的 DataService
/// 在 SG1a RemoveAll 后不再进入扩展生成上下文 <c>GetServiceRegistrations()</c> → 生产 DI 无其注册。
/// 本测试直接读取扩展 DLL 生成的 ProjectMetaContext（生产消费方聚合的唯一来源），断言 DataService 注册存在。</para>
/// <para>v0.11.0：DataService 生产注册形态为 throw-factory（<c>AddService(Type)</c>）——禁止直接 DI 解析
/// （<c>DomainGuardException</c>）；运行时经 <c>user.Use&lt;DataService&gt;()</c> NoAop 直建；门面
/// <c>IBusinessAuditWriter</c> 经 <c>user.Use&lt;IBusinessAuditWriter&gt;()</c> 帧内守卫工厂解析；
/// 接线型 <c>IAuditLogStore</c> 经普通 DI 解析。测试宿主不注册 <c>IDomainUser</c> 桩。</para>
/// </summary>
public class ProductionDataServiceResolutionTests
{
    /// <summary>
    /// 生产契约回归锁：扩展生成上下文 GetServiceRegistrations() 必须含 AuditLogEntityDataService
    /// （MetaType.DataService）。v4.10.8 缺口 = 此注册缺失；v4.10.11 修复 = 恢复生成。
    /// 若框架 SG1a 再次裁剪 DataService，此测试红。
    /// </summary>
    [Fact]
    public void GeneratedContext_Registers_AuditLogEntityDataService()
    {
        var regs = TKWF.Ext.AuditLogging.Generated.ProjectMetaContext.GetOrCreateInstance()
            .GetServiceRegistrations().ToList();

        Assert.Contains(regs, r => r.Type == MetaType.DataService
                                && r.Implementation == typeof(AuditLogEntityDataService));
        Assert.Contains(regs, r => r.Type == MetaType.DataService
                                && r.Implementation == typeof(BusinessAuditEntityDataService));
    }

    /// <summary>
    /// 生产 DI 解析形态验证：镜像 DomainHostInitializerBase.RegisterGeneratedServices 的扩展上下文聚合
    /// （扩展 DataService → <c>AddService(Type)</c> throw-factory，仅满足 ValidateOnBuild）+ 真实扩展
    /// <c>ConfigureServices</c>（AddConstructibleService 守卫工厂 / IAuditLogStore TryAddScoped）→
    /// ① Store 普通 DI 可解析；② DataService 直解抛 <see cref="DomainGuardException"/>；
    /// ③ 帧内 <c>user.Use&lt;DataService&gt;()</c> / <c>user.Use&lt;IBusinessAuditWriter&gt;()</c> 可用并落库。
    /// </summary>
    [Fact]
    public async Task Store_Resolves_Through_ProductionRegistrationPath()
    {
        using var fsql = TestFreeSqlFactory.CreateSqlite("Data Source=:memory:", isDevelopment: true);
        fsql.CodeFirst.SyncStructure<AuditLogEntity>();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();

        // 1. 生产聚合：遍历扩展生成上下文 DataService 注册 → throw-factory（镜像生产 RegisterGeneratedServices）
        var regs = TKWF.Ext.AuditLogging.Generated.ProjectMetaContext.GetOrCreateInstance()
            .GetServiceRegistrations().ToList();
        var dataServiceRegs = regs.Where(r => r.Type == MetaType.DataService).ToList();
        Assert.NotEmpty(dataServiceRegs); // 前置：DataService 注册必须存在（缺口回归锁）

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        services.AddSingleton<IEntityDAC<AuditLogEntity>, FreeSqlEntityDAC<AuditLogEntity>>();
        services.AddSingleton<IEntityDAC<BusinessAuditEntity>, FreeSqlEntityDAC<BusinessAuditEntity>>();
        new AuditLoggingExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        foreach (var reg in dataServiceRegs)
            services.AddService(reg.Implementation);

        using var sp = services.BuildServiceProvider();

        // 2. 生产解析：Store 可解析（接线型——普通 DI GetService 形态，即主框架 AuditLogFilter 的解析链）
        var store = sp.GetRequiredService<IAuditLogStore>();
        Assert.IsType<AuditLogWriter>(store);

        // 3. DataService 禁止直接 DI 解析（throw-factory → DomainGuardException）
        Assert.Throws<DomainGuardException>(() => sp.GetRequiredService<AuditLogEntityDataService>());
        Assert.Throws<DomainGuardException>(() => sp.GetRequiredService<BusinessAuditEntityDataService>());

        // 4. 帧内 user.Use<DataService>()/user.Use<IBusinessAuditWriter>() 可用（真实守卫工厂 + NoAop 直建）
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = AuditLoggingTestHost.CreateUser();
        await AuditLoggingTestHost.RunInFrameAsync(sp, user, async () =>
        {
            var ds = user.Use<AuditLogEntityDataService>();
            Assert.NotNull(ds);
            Assert.Empty(await ds.EntitySelectAsync(predicate: null, ct: CancellationToken.None));

            var writer = user.Use<IBusinessAuditWriter>();
            Assert.NotNull(writer);
            await writer.SaveStrictAsync(new BusinessAuditEntry(
                Actor: AuditActor.User("u-1", "测试"),
                Target: new AuditTarget("prod", "1"),
                ActionType: AuditActionType.Created,
                ExecutionTime: DateTimeOffset.UtcNow,
                CorrelationId: "corr-resolution-1"), CancellationToken.None);
        });

        var saved = await user.Use<BusinessAuditEntityDataService>()
            .EntityGetAsync(e => e.CorrelationId == "corr-resolution-1", CancellationToken.None);
        Assert.NotNull(saved);
        Assert.Equal("prod", saved!.TargetType);
    }
}