using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.Testing.Shared;

/// <summary>
/// 测试宿主 FreeSql 生产路径工厂（D-008）——替代 <c>_Tests</c> 下散落的 raw <c>new FreeSqlBuilder</c>。
/// <para>统一经 <see cref="FreeSqlAppBuilderExtensions.UseFreeSqlEntityDAC(DomainOptions, DataType, string?)"/> +
/// <c>EntityDACRegistration.ApplyRegistrars</c> → <c>RegisterFreeSqlCore</c> 创建
/// <see cref="IFreeSqlCache"/>，再取框架规范化后的 <see cref="IFreeSql"/>；与生产宿主同构：</para>
/// <list type="bullet">
/// <item><c>SqliteTypeHandlerRegistrar.EnsureRegistered()</c>：DateTime / DateTime? UTC ISO8601 往返、DateOnly / string[] 映射；</item>
/// <item><c>SqliteMemoryKeeper.NormalizeMemoryConnStr</c> + <c>EnsureKeeper</c>：<c>Data Source=:memory:</c> → 独立临时文件库（用例隔离、多连接共享）；</item>
/// <item><c>NrtNullabilityConfigurer.Attach</c>：NRT 列可空性；<c>UseAutoSyncStructure(isDevelopment)</c> 与 <see cref="TestHostBase"/> 同语义。</item>
/// </list>
/// <para>每次调用独立 <see cref="ServiceProvider"/>（<c>GetOrAdd</c> 后用后即 Dispose，仅承载缓存构造期依赖）与
/// <see cref="IFreeSqlCache"/>（避免跨宿主共享缓存实例）；返回的 <see cref="IFreeSql"/> 由调用方 <c>using</c> 释放；
/// 非 SQLite 源经 <c>RegisterFreeSqlCore</c> 触发进程级 SQLite TypeHandlers 混用告警（条件化，与生产一致）。</para>
/// <para>⚠️ 框架内部边界：<c>Data Source=:memory:</c> 经 <c>SqliteMemoryKeeper</c> 规范化为 <c>%TEMP%\tkwf_mem_*.db</c>，
/// Keeper 保活连接与临时文件由框架进程级持有（进程退出 / 超龄清扫回收，扩展侧无释放入口；见框架
/// <c>SqliteMemoryKeeper</c>）。</para>
/// </summary>
public static class TestFreeSqlFactory
{
    /// <summary>
    /// 按生产路径创建 SQLite <see cref="IFreeSql"/>。
    /// <paramref name="connectionString"/> 默认 <c>Data Source=:memory:</c>（每次调用独立临时文件库）；
    /// <paramref name="isDevelopment"/> 默认 true（等价原 raw builder 的 <c>UseAutoSyncStructure(true)</c>）。
    /// </summary>
    public static IFreeSql CreateSqlite(string connectionString = "Data Source=:memory:", bool isDevelopment = true)
        => Create(DataType.Sqlite, connectionString, isDevelopment);

    /// <summary>
    /// 按生产路径创建 PostgreSQL <see cref="IFreeSql"/>（仅 <c>Extension.Testing.Pg</c> 集成测试宿主使用）。
    /// </summary>
    public static IFreeSql CreatePostgreSql(string connectionString, bool isDevelopment = true)
        => Create(DataType.PostgreSQL, connectionString, isDevelopment);

    private static IFreeSql Create(DataType dataType, string connectionString, bool isDevelopment)
    {
        var cfg = new DomainOptions { IsDevelopment = isDevelopment };
        cfg.UseFreeSqlEntityDAC(dataType, connectionString);

        var services = new ServiceCollection();
        services.AddLogging();
        EntityDACRegistration.ApplyRegistrars(services, cfg.EntityDACType!, cfg);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IFreeSqlCache>().GetOrAdd(connectionString);
    }
}
