using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Interception;
using TKW.Framework.Domain.Interception.Auditing;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuditLogging.Tests;

/// <summary>
/// 测试公共设施（v0.11.0 领域自治整改后：生产路径 + 真实守卫，P12）。
/// <para>硬约束（R2 C3）：测试宿主不得把 <see cref="IDomainUser"/> / DataService 注册成普通 DI 可构造桩——
/// 生产形态为：<c>AuditLoggingExtensionInitializer&lt;TestUserInfo&gt;.ConfigureServices(services)</c>
/// （AddConstructibleService 守卫工厂 + 实现类 throw-factory + Availability marker + IAuditLogStore TryAddScoped），
/// 基础设施仅注册 <c>IFreeSql / UnitOfWorkManager / DomainScopeConcurrencyGuard / IEntityDAC&lt;T&gt;</c>。</para>
/// <list type="bullet">
/// <item><b>业务审计写入门面</b>（<see cref="IBusinessAuditWriter"/>）：<c>User.Use&lt;IBusinessAuditWriter&gt;()</c>（帧内）；</item>
/// <item><b>调用审计 Store</b>（<see cref="IAuditLogStore"/> / <see cref="AuditLogWriter"/>）：普通 DI 解析，
///     写入必须处于域 AOP 帧内（<see cref="StaticDomainInterceptor.CurrentContext"/> 取当前域用户）；</item>
/// <item><b>分层单测直构门面</b>（<see cref="AuditLogQueryService"/> / <see cref="AuditLogAnalyticsService"/>）：
///     可配置 stub 直构（经基类 User 取上下文），其 <c>Use&lt;T&gt;()</c> 按生产 NoAop 路径等价
///     （<c>ActivatorUtilities.CreateInstance(provider, typeof(T), this)</c>，IEntityDAC 从 DI 解析）。</item>
/// </list>
/// </summary>
internal static class AuditLoggingTestHost
{
    /// <summary>构建 SQLite 内存 + 真实 FreeSql 基础设施 provider（IFreeSql/UnitOfWorkManager/IEntityDAC）——
    /// stub <c>Use&lt;T&gt;()</c> NoAop 直建 DataService 的解析源（不注册 IDomainUser / DataService）。</summary>
    public static IServiceProvider BuildInfrastructure(IFreeSql fsql)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        services.AddSingleton<IEntityDAC<AuditLogEntity>, FreeSqlEntityDAC<AuditLogEntity>>();
        services.AddSingleton<IEntityDAC<BusinessAuditEntity>, FreeSqlEntityDAC<BusinessAuditEntity>>();
        return services.BuildServiceProvider();
    }

    /// <summary>构建基于 SQLite 内存库的可配置 stub 用户（经基类 User 取上下文）。</summary>
    public static StubDomainUser BuildStub(IFreeSql fsql)
        => new() { ServiceProvider = BuildInfrastructure(fsql) };

    /// <summary>
    /// 构建生产形态 DI provider：真实扩展 Initializer ConfigureServices（AddConstructibleService 守卫工厂 +
    /// 实现类 throw-factory + Availability marker + IAuditLogStore TryAddScoped + Options）+ FreeSql 基础设施。
    /// <b>不注册</b> <see cref="IDomainUser"/> / DataService（DataService 经 <c>User.Use&lt;具体类&gt;()</c> 帧内 NoAop 直建）。
    /// </summary>
    public static ServiceProvider BuildProductionProvider(
        IFreeSql fsql, Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(
            new ConfigurationBuilder().Build());
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        services.AddSingleton<IEntityDAC<AuditLogEntity>, FreeSqlEntityDAC<AuditLogEntity>>();
        services.AddSingleton<IEntityDAC<BusinessAuditEntity>, FreeSqlEntityDAC<BusinessAuditEntity>>();
        new AuditLoggingExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    /// <summary>构建生产形态 provider（接线型 Store 解析链；失败策略显式配置）。</summary>
    public static ServiceProvider BuildWriterProvider(
        IFreeSql fsql, bool failOpen = false, bool publishEvents = false,
        Action<IServiceCollection>? configure = null)
        => BuildProductionProvider(fsql, services =>
        {
            services.Configure<AuditFailurePolicyOptions>(o => o.FailOpen = failOpen);
            services.Configure<AuditEventPublishingOptions>(o => o.PublishEvents = publishEvents);
            configure?.Invoke(services);
        });

    /// <summary>创建测试域用户（帧内 <c>Use&lt;T&gt;()</c> 解析源）。</summary>
    public static DomainUser<TestUserInfo> CreateUser(string userId = "u-1", string userName = "测试")
        => new() { UserInfo = new TestUserInfo(userId, userName) };

    /// <summary>
    /// 帧内执行辅助——驱动真实生产拦截器 <see cref="StaticDomainInterceptor"/> 构造 AOP 帧
    /// （<see cref="StaticDomainInterceptor.CurrentContext"/> 在 proceed 前设置，帧内 <c>Use&lt;T&gt;()</c>/Store 写入可用）。
    /// 调用前须已 <c>DomainUser&lt;TestUserInfo&gt;.BindScope(provider)</c>。
    /// </summary>
    public static async Task RunInFrameAsync(
        IServiceProvider provider, DomainUser<TestUserInfo> user, Func<Task> action)
    {
        var interceptor = new StaticDomainInterceptor(
            new TestFrameHost(user),
            provider.GetRequiredService<IServiceScopeFactory>());
        var context = new InvocationContext(new object(), new FrameTarget(), nameof(FrameTarget.Invoke), []);
        await interceptor.InterceptAsync(context, action);
    }

    /// <summary>帧内执行辅助（自含 BindScope/UnBindScope 配对；用于未显式 BindScope 的调用方）。</summary>
    public static async Task RunScopedInFrameAsync(
        IServiceProvider provider, DomainUser<TestUserInfo> user, Func<Task> action)
    {
        DomainUser<TestUserInfo>.BindScope(provider);
        try
        {
            await RunInFrameAsync(provider, user, action);
        }
        finally
        {
            DomainUser<TestUserInfo>.UnBindScope();
        }
    }

    /// <summary>帧内执行辅助（有返回值重载）。</summary>
    public static async Task<T> RunInFrameAsync<T>(
        IServiceProvider provider, DomainUser<TestUserInfo> user, Func<Task<T>> action)
    {
        var interceptor = new StaticDomainInterceptor(
            new TestFrameHost(user),
            provider.GetRequiredService<IServiceScopeFactory>());
        var context = new InvocationContext(new object(), new FrameTarget(), nameof(FrameTarget.Invoke), []);
        T result = default!;
        await interceptor.InterceptAsync(context, async () => { result = await action(); });
        return result;
    }

    /// <summary>创建基于 SQLite 内存库的 AuditLogQueryService（标准门面——经基类 User 懒加载 DataService）。</summary>
    public static AuditLogQueryService CreateQueryService(IFreeSql fsql)
    {
        var user = BuildStub(fsql);
        return new AuditLogQueryService(user, NullLogger<AuditLogQueryService>.Instance);
    }

    /// <summary>创建基于 SQLite 内存库的 AuditLogAnalyticsService（标准门面——经基类 User 懒加载 DataService + Options + 空日志）。</summary>
    public static AuditLogAnalyticsService CreateAnalyticsService(
        IFreeSql fsql, AuditLoggingOptions? options = null)
    {
        var user = BuildStub(fsql);
        return new AuditLogAnalyticsService(user,
            new OptionsWrapper<AuditLoggingOptions>(options ?? new AuditLoggingOptions()),
            NullLogger<AuditLogAnalyticsService>.Instance);
    }

    /// <summary>创建基于 SQLite 内存库的 AuditLogEntityDataService（真实 FreeSql DAC 驱动——落库断言只读辅助直构用）。</summary>
    public static AuditLogEntityDataService CreateDataService(IFreeSql fsql, IDomainUser? user = null)
    {
        var dac = new FreeSqlEntityDAC<AuditLogEntity>(new UnitOfWorkManager(fsql), new DomainScopeConcurrencyGuard());
        return new AuditLogEntityDataService(user ?? new StubDomainUser(), dac);
    }

    /// <summary>创建基于 SQLite 内存库的 BusinessAuditEntityDataService（真实 FreeSql DAC 驱动——落库断言只读辅助直构用）。</summary>
    public static BusinessAuditEntityDataService CreateBusinessDataService(IFreeSql fsql, IDomainUser? user = null)
    {
        var dac = new FreeSqlEntityDAC<BusinessAuditEntity>(new UnitOfWorkManager(fsql), new DomainScopeConcurrencyGuard());
        return new BusinessAuditEntityDataService(user ?? new StubDomainUser(), dac);
    }

    /// <summary>帧目标桩（InvocationContext 需真实 MethodInfo——GetMethodInfo 反射 Name=Invoke）。</summary>
    private sealed class FrameTarget
    {
        public void Invoke() { }
    }

    /// <summary>最小 <see cref="IDomainHost"/> 表面（测试帧辅助用）——空过滤器 + 直接构造泛型
    /// <see cref="DomainContext{TUserInfo}"/>；帧机制本身走生产拦截器主链。</summary>
    private sealed class TestFrameHost : IDomainHost
    {
        private readonly DomainUser<TestUserInfo> _user;

        public TestFrameHost(DomainUser<TestUserInfo> user) => _user = user;

        public DomainContext NewDomainContext(InvocationContext invocation, IServiceProvider sp)
            => new DomainContext<TestUserInfo>(_user, invocation, new DomainContracts<TestUserInfo>(), sp, NullLoggerFactory.Instance);

        public IReadOnlyList<DomainFilterAttribute> GlobalFilters => Array.Empty<DomainFilterAttribute>();
        public ILoggerFactory LoggerFactory => NullLoggerFactory.Instance;
        public DefaultExceptionLoggerFactory? ExceptionLoggerFactory => null;
    }
}

/// <summary>
/// 测试用户桩——实现 <see cref="IDomainUser"/> 最小契约（User/Tenant/匿名可配置）。
/// <para>仅用于<b>直接构造</b>分层单测门面（Query/Analytics/AccessPolicy/BusinessAuditQuery）——不注册为 DI 服务
/// （生产 IDomainUser 永不注册 DI，D01）。<c>Use&lt;T&gt;()</c> 按生产 NoAop 路径等价实现：具体类经
/// <c>ActivatorUtilities.CreateInstance(provider, typeof(T), this)</c> 直建（IDomainUser 参数显式传 this，
/// IEntityDAC 等其余从 DI 解析）；接口经 <c>provider.GetRequiredService(t)</c> 解析。</para>
/// </summary>
internal sealed class StubDomainUser : IDomainUser
{
    private readonly string? _userId;
    private readonly long? _tenantId;
    private readonly bool _isAuthenticated;

    public StubDomainUser(string? userId = null, long? tenantId = null, bool isAuthenticated = false)
    {
        _userId = userId;
        _tenantId = tenantId;
        _isAuthenticated = isAuthenticated;
    }

    /// <summary>ServiceProvider（测试工厂注册时注入——Use&lt;T&gt; 解析源）。</summary>
    public IServiceProvider? ServiceProvider { get; set; }

    public string SessionKey => "test-session";
    public bool IsAuthenticated => _isAuthenticated;
    public bool IsSystemActor => false;
    public IUserInfo? UserInfo => null;
    public long? TenantId => _tenantId;
    public bool IsNoAuditActive => false;
    public string? UserId => _userId;
    public string? UserName => "test";
    public bool IsInRole(string role) => false;

    public TDomainService Use<TDomainService>() where TDomainService : IDomainService
    {
        if (ServiceProvider is null)
            throw new NotSupportedException("Stub: Use<T> 未注入 ServiceProvider");

        if (typeof(TDomainService).IsInterface)
            return ServiceProvider.GetRequiredService<TDomainService>();

        // 生产 NoAop 路径等价（具体类）：ActivatorUtilities 直建，IDomainUser 参数显式传 this
        return (TDomainService)ActivatorUtilities.CreateInstance(ServiceProvider, typeof(TDomainService), this);
    }

    public TService GetService<TService>() where TService : notnull
    {
        if (ServiceProvider is null)
            throw new NotSupportedException("Stub: GetService<T> 未注入 ServiceProvider");
        return ServiceProvider.GetRequiredService<TService>();
    }

    public TService GetOptionalService<TService>() where TService : class
        => ServiceProvider?.GetService(typeof(TService)) as TService ?? null!;

    public IEnumerable<TService> GetServices<TService>() where TService : notnull
        => ServiceProvider?.GetServices(typeof(TService)).OfType<TService>() ?? [];
}
