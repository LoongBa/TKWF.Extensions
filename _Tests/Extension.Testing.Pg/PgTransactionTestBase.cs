using System;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Transactions;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.Testing.Pg;

/// <summary>
/// PG 物理事务测试宿主基类（A 级——扩展侧双模式 Fixture <see cref="PgTestFixture"/> +
/// <see cref="ExtPgRequiredAttribute"/>：env-first 本机 PG / Docker 容器 fallback；
/// 见 <c>docs/v0.1.0-PG测试容器物理事务验证-开发方案.md</c>）。
///
/// <para><b>目的</b>：在真实 PostgreSQL（Testcontainers 容器）上验证 <see cref="FreeSqlTransactionManager"/>
/// 的物理 Commit/Rollback 闭环——补齐 SQLite + Noop 事务测试的覆盖缺口（<c>docs/测试约定-SQLite物理事务与Noop限制.md</c> §三）。</para>
///
/// <para><b>铁律（C-1）——单一共享 <see cref="UnitOfWorkManager"/></b>：本基类注册一个由 DI 构造的
/// <see cref="UnitOfWorkManager"/> 单例，<see cref="FreeSqlTransactionManager"/> 与每个
/// <c>FreeSqlEntityDAC&lt;T&gt;</c>（经 <see cref="AddEntityDac{TEntity}"/>）均通过
/// <c>sp.GetRequiredService&lt;UnitOfWorkManager&gt;()</c> 解析<b>同一实例</b>——因此外层
/// <c>TransactionManager.Begin()</c> 的物理事务可被内层门面 <c>BeginAsync()</c>（Propagation.Required）加入，
/// 且门面写路径经 DAC 的 <c>uowManager.Orm</c> 绑定该事务。<b>禁止照抄 OrganizationUnitTestHost 的 per-DAC
/// <c>new UnitOfWorkManager(...)</c> 反例</b>（每 DAC 分立 UoW → 事务永远包不住写入）。</para>
///
/// <para><b>装配原则</b>（C-9 钉子）：不安装 <c>DomainHost&lt;T&gt;</c>/<c>DomainXunitTestBase</c>
/// （进程级静态根与同程序集并行 SQLite 测试冲突）——沿用 <c>DomainUser&lt;TestUserInfo&gt;.BindScope</c>
/// AsyncLocal + 每测试一次宿主；不安装 TestMetaContext/ProjectMetaContext（直调 Initializer 不解析 meta）；
/// 视图按方案 D4 跳过（SQLite <c>CREATE VIEW IF NOT EXISTS</c> 方言在 PG 无效，A 级用例不消费视图）。</para>
///
/// <para><b>使用</b>：子类（各扩展测试项目）继承本类并覆写 <see cref="ConfigureExtension"/>（注册实体 DAC +
/// 调扩展初始化器 <c>ConfigureServices</c>）与 <see cref="SyncStructure"/>（显式建表）；测试 Fact 首行调用
/// <c>Fx.EnsureAvailable()</c> + <see cref="EnsureHost"/>()，并用 <see cref="TransactionManager"/> 开外层 scope。</para>
/// </summary>
public abstract class PgTransactionTestBase : IDisposable
{
    private readonly PgTestFixture _fx;
    private ServiceProvider? _provider;
    private IFreeSql? _fsql;
    private bool _disposed;

    /// <summary>构造（<see cref="PgTestFixture"/> 经 xUnit <c>ICollectionFixture</c> 注入）。</summary>
    protected PgTransactionTestBase(PgTestFixture fx)
        => _fx = fx ?? throw new ArgumentNullException(nameof(fx));

    /// <summary>PG 双模式 Fixture（本机 env-first / 容器 fallback；类级共享，成本受控 ADR100 §五）。</summary>
    protected PgTestFixture Fx => _fx;

    /// <summary>PG 根 <see cref="IFreeSql"/>——仅用于 Schema/CodeFirst（<c>SyncStructure</c>）与**事务外**
    /// 事后验证读（Commit/Rollback 后新连接）。事务性 CRUD 一律经 DAC 的 UoW（勿用本根实例写）。</summary>
    protected IFreeSql Fsql => _fsql
        ?? throw new InvalidOperationException("PG 测试宿主未初始化：请先调用 EnsureHost()。");

    /// <summary>域作用域用户（匿名——经真实 <c>DomainUser&lt;TestUserInfo&gt;.Use&lt;T&gt;()</c>
    /// AOP 路径解析门面，已验证并行安全）。</summary>
    protected DomainUser<TestUserInfo> User { get; } = new();

    /// <summary>共享物理事务管理器（真实 <see cref="FreeSqlTransactionManager"/>——与所有 DAC 同一 UoWManager）。</summary>
    protected ITransactionManager TransactionManager
        => Resolve<ITransactionManager>();

    /// <summary>扩展专属装配（子类实现）：经 <see cref="AddEntityDac{TEntity}"/> 注册实体 DAC +
    /// 调扩展初始化器 <c>XxxExtensionInitializer.ConfigureServices(services)</c>。</summary>
    protected abstract void ConfigureExtension(IServiceCollection services);

    /// <summary>扩展专属显式建表（子类实现）：对被测实体 <c>fsql.CodeFirst.SyncStructure&lt;TEntity&gt;()</c>
    /// （事务外建表，方案 D4——PG 无 SQLite 单写者锁，事务前同步无碍）。</summary>
    protected virtual void SyncStructure(IFreeSql fsql) { }

    /// <summary>
    /// 初始化 PG 测试宿主（每测试一次；幂等）。
    /// <para>首步 <see cref="PgTestFixture.EnsureAvailable"/>：未设置 <c>TKWF_TEST_PG_CONNECTION</c>
    /// 且无 Docker → 本地 <c>Assert.Skip</c>（合法三态，ADR100 §4.5）；CI 或显式配置本机 PG 失败 →
    /// <c>Assert.Fail</c>（不静默跳过）；消息消费 <c>FailureReason</c>（P7 诊断透出）。</para>
    /// </summary>
    protected void EnsureHost()
    {
        if (_provider != null) return;

        // 刻意双重守卫：测试 Fact 首行也调用 Fx.EnsureAvailable()（快速 Skip/Fail，早于宿主构建），
        // 此处再调一次用于宿主初始化路径本身自足（幂等，行为不变）。
        _fx.EnsureAvailable();

        var fsql = new FreeSqlBuilder()
            .UseConnectionString(DataType.PostgreSQL, _fx.TestConnectionString)
            .UseAutoSyncStructure(true)
            .Build();
        _fsql = fsql;
        SyncStructure(fsql);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IFreeSql>(fsql);

        // C-1：单一共享 UoWManager（DI 单例：DAC / TM 均解析同一实例）
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        services.AddSingleton<ITransactionManager>(sp =>
            new FreeSqlTransactionManager(sp.GetRequiredService<UnitOfWorkManager>(), new DomainScopeConcurrencyGuard()));

        ConfigureExtension(services);

        var provider = services.BuildServiceProvider();
        // 生产路径等价：绑定当前异步流的解析作用域（DomainHost.NewDomainContext 等价——测试 BindScope）
        DomainUser<TestUserInfo>.BindScope(provider);
        _provider = provider;
    }

    /// <summary>
    /// 注册实体 DAC——恒从 DI 解析同一 <see cref="UnitOfWorkManager"/>（C-1：禁止 per-DAC
    /// <c>new UnitOfWorkManager(...)</c>）。子类对每个被测实体调用一次。
    /// </summary>
    protected void AddEntityDac<TEntity>(IServiceCollection services)
        where TEntity : class, IDomainEntity, new()
        => services.AddScoped<IEntityDAC<TEntity>>(sp =>
            new FreeSqlEntityDAC<TEntity>(sp.GetRequiredService<UnitOfWorkManager>(), new DomainScopeConcurrencyGuard()));

    /// <summary>解析服务（Scoped 服务经根容器解析，生命周期与宿主一致——仅基础设施/事务管理器，域服务经 <see cref="User"/>）。</summary>
    protected T Resolve<T>() where T : notnull
        => (_provider ?? throw new InvalidOperationException("PG 测试宿主未初始化：请先调用 EnsureHost()。"))
            .GetRequiredService<T>();

    /// <summary>清空指定表（每 Fact 数据隔离——PG 物理 <c>TRUNCATE ... RESTART IDENTITY CASCADE</c>，
    /// 对齐框架冒烟 <c>ClearTables</c> 先例）。须在 <see cref="EnsureHost"/> 之后调用（表已建）。</summary>
    protected void TruncateTables(params string[] tableNames)
    {
        if (tableNames.Length == 0) return;
        var list = string.Join(", ", Array.ConvertAll(tableNames, t => "\"" + t + "\""));
        Fsql.Ado.ExecuteNonQuery($"TRUNCATE TABLE {list} RESTART IDENTITY CASCADE;");
    }

    /// <summary>清理：解绑域作用域 + 释放 Provider（含 UoWManager 单例）+ 释放根 FreeSql。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { DomainUser<TestUserInfo>.UnBindScope(); }
        catch { /* BindScope 未建立的宿主 Dispose 不抛——忽略 */ }
        _provider?.Dispose();
        _fsql?.Dispose();
    }
}
