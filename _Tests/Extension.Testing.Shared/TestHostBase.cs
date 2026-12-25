using FreeSql;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;

namespace TKWF.Ext.Testing.Shared;

/// <summary>
/// 测试宿主抽象基类——生产路径测试宿主公共样板（C 基座，2026-10-04 框架组裁定 C 先行）。
/// <para>API 面**镜像 A 精简版目标签名**（同名 <see cref="BindTestScope"/>）——框架 <c>TKWF.Domain.Testing</c>
/// 包定位核查确定、A 精简版落地迁移 = 替换 using + 包引用，非重写（转达文档 §6.1）。</para>
/// <para>设计约束（对齐 A 精简版安全设计，勿违背）：<c>BindTestScope</c> 走**真实 <c>DomainUser&lt;TestUserInfo&gt;.BindScope</c>**，
/// 不注入合成 CurrentAopUser（人体工学封装，非守卫绕过）；断言走真实 AOP 解析路径（见 <see cref="TestHostAssert"/>）。</para>
/// </summary>
public abstract class TestHostBase : IDisposable
{
    private ServiceProvider? _provider;
    private bool _disposed;

    /// <summary>测试用户构造（默认 <c>user-42/测试用户</c>，子类可覆写为测试专属用户）。</summary>
    protected virtual TestUserInfo CreateUser() => new("user-42", "测试用户");

    /// <summary>扩展特定：实体/VEntity 表结构同步（子类 override；无实体扩展可省略）。</summary>
    protected virtual void SyncStructure(IFreeSql fsql) { }

    /// <summary>扩展特定：额外服务/基础设施注册（子类 override；在 FreeSql 基础设施之后执行）。</summary>
    protected virtual void ConfigureHost(IServiceCollection services) { }

    /// <summary>
    /// 绑定域作用域（生产路径等价）：真实 DI + 框架生产 FreeSql 注册路径（<c>UseFreeSqlEntityDAC</c> +
    /// <c>EntityDACRegistration.ApplyRegistrars</c> → <c>RegisterFreeSqlCore</c>）+
    /// 真实 <see cref="DomainUser{TUserInfo}"/> BindScope。返回 <c>(ServiceProvider, DomainUser&lt;TestUserInfo&gt;)</c>
    /// ——经 <c>User.Use&lt;接口&gt;()</c> AOP 路径解析门面。
    /// <para>生产路径等价性：<c>RegisterFreeSqlCore</c> 自动触发 <c>SqliteTypeHandlerRegistrar.EnsureRegistered()</c>
    /// （SQLite DateTime UTC ISO8601 往返处理器）与 <c>NrtNullabilityConfigurer.Attach</c>（NRT 列可空性挂载），
    /// 并经唯一 provider 的 <c>IFreeSqlCache.GetOrAdd</c> 取框架规范化后的 <see cref="IFreeSql"/>
    /// （<c>Data Source=:memory:</c> → 临时文件库 <c>%TEMP%\tkwf_mem_&lt;guid&gt;.db</c>，进程退出清理）——
    /// SQLite DateTime Kind/墙钟与 NRT 列可空性行为可直接断言（对齐生产 / BlobStoring v0.5.0 先例）。</para>
    /// <para>单 provider 铁律：每次调用**唯一** <c>BuildServiceProvider()</c>（<c>ApplyRegistrars</c> →
    /// <see cref="ConfigureHost"/> → <c>configure</c> → 构建 → 取 fsql → <see cref="SyncStructure"/> → BindScope）。
    /// 每个 provider 持独立 <c>IFreeSqlCache</c> 且连接串规范化每次生成新 GUID 临时文件库——二次构建 = 另一物理库（建表丢失）。</para>
    /// <para><c>IsDevelopment = true</c> 为显式行为契约（等价原 <c>UseAutoSyncStructure(true)</c>：
    /// <c>RegisterFreeSqlCore</c> 按该开关挂 auto-sync 与 <c>ITableStructureSynchronizer</c>；默认 false 将致未覆写
    /// <see cref="SyncStructure"/> 的宿主报 no such table）。<c>UnitOfWorkManager</c> / <c>DomainScopeConcurrencyGuard</c>
    /// 由 <c>RegisterFreeSqlCore</c> 覆盖，不再手工注册。</para>
    /// </summary>
    protected (ServiceProvider Provider, DomainUser<TestUserInfo> User) BindTestScope(
        Action<IServiceCollection>? configure = null)
    {
        const string connStr = "Data Source=:memory:";
        var cfg = new DomainOptions { IsDevelopment = true };
        cfg.UseFreeSqlEntityDAC(DataType.Sqlite, connStr);

        var services = new ServiceCollection();
        services.AddLogging();
        EntityDACRegistration.ApplyRegistrars(services, cfg.EntityDACType!, cfg);
        ConfigureHost(services);
        configure?.Invoke(services);

        var provider = services.BuildServiceProvider();
        var fsql = provider.GetRequiredService<IFreeSqlCache>().GetOrAdd(connStr);
        SyncStructure(fsql);
        DomainUser<TestUserInfo>.BindScope(provider);
        var user = new DomainUser<TestUserInfo> { UserInfo = CreateUser() };
        _provider = provider;
        return (provider, user);
    }

    /// <summary>模板方法：UnBindScope + OnDispose + Provider 释放（子类跨测试生命周期清理在 <see cref="OnDispose"/>）。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            DomainUser<TestUserInfo>.UnBindScope();
        }
        catch
        {
            // BindScope 未建立的宿主 Dispose 不抛——忽略 UnBindScope 失败
        }
        OnDispose();
        _provider?.Dispose();
    }

    /// <summary>子类清理钩子（VEntity 视图外临时文件/目录、文件模式 DB 等）。</summary>
    protected virtual void OnDispose() { }
}