using System;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Interception;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.Account.Tests;

/// <summary>
/// 测试公共设施——DataService CRUD 分层单测辅助（非生产帧路径）。
/// <para><c>CreateLockoutDataService/CreatePasswordResetDataService</c> 仅用于 FreeSql*StoreTests
/// 直接测试 DataService 业务方法（经 StubDomainUser 的 NoAop 等价工厂）；策略/流程生产路径测试
/// 一律经 <see cref="RunInFrameAsync(IServiceProvider, DomainUser{TestUserInfo}, Func{Task})"/> 真实拦截器帧。</para>
/// <para>集成测试（真实 DI + BindScope + User.Use&lt;接口&gt;()）见 <see cref="AccountProductionPathTests"/>。</para>
/// </summary>
internal static class AccountTestHost
{
    /// <summary>构建基于 SQLite 内存库 + 真实 FreeSqlEntityDAC 的 AccountLockoutEntityDataService（分层单测用）。</summary>
    public static AccountLockoutEntityDataService CreateLockoutDataService(IFreeSql fsql)
    {
        var user = BuildStub(fsql, typeof(AccountLockoutEntity));
        return user.Use<AccountLockoutEntityDataService>();
    }

    /// <summary>构建基于 SQLite 内存库 + 真实 FreeSqlEntityDAC 的 PasswordResetCodeEntityDataService（分层单测用）。</summary>
    public static PasswordResetCodeEntityDataService CreatePasswordResetDataService(IFreeSql fsql)
    {
        var user = BuildStub(fsql, typeof(PasswordResetCodeEntity));
        return user.Use<PasswordResetCodeEntityDataService>();
    }

    /// <summary>
    /// 帧内执行辅助——驱动真实生产拦截器 <see cref="StaticDomainInterceptor"/> 构造 AOP 帧
    /// （<c>CurrentContext</c> ambient 域用户，策略/流程经此在帧内解析具体 DataService）。
    /// 移植自 WeChatOperationsTestHost.RunInFrameAsync（同型生产路径）。
    /// </summary>
    public static async Task<T> RunInFrameAsync<T>(
        IServiceProvider provider, DomainUser<TestUserInfo> user, Func<Task<T>> action)
    {
        var interceptor = new StaticDomainInterceptor(
            new TestFrameHost(user), provider.GetRequiredService<IServiceScopeFactory>());
        var context = new InvocationContext(new object(), new FrameTarget(), nameof(FrameTarget.Invoke), []);
        T result = default!;
        await interceptor.InterceptAsync(context, async () => { result = await action(); });
        return result;
    }

    public static async Task RunInFrameAsync(
        IServiceProvider provider, DomainUser<TestUserInfo> user, Func<Task> action)
    {
        await RunInFrameAsync(provider, user, async () => { await action(); return true; });
    }

    private sealed class FrameTarget
    {
        public void Invoke() { }
    }

    private sealed class TestFrameHost(DomainUser<TestUserInfo> user) : IDomainHost
    {
        public DomainContext NewDomainContext(InvocationContext invocation, IServiceProvider sp)
            => new DomainContext<TestUserInfo>(user, invocation, new DomainContracts<TestUserInfo>(), sp, NullLoggerFactory.Instance);

        public IReadOnlyList<DomainFilterAttribute> GlobalFilters => Array.Empty<DomainFilterAttribute>();
        public Microsoft.Extensions.Logging.ILoggerFactory LoggerFactory => NullLoggerFactory.Instance;
        public DefaultExceptionLoggerFactory? ExceptionLoggerFactory => null;
    }

    private static StubDomainUser BuildStub(IFreeSql fsql, params Type[] entityTypes)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        foreach (var entityType in entityTypes)
        {
            var dacType = typeof(IEntityDAC<>).MakeGenericType(entityType);
            var implType = typeof(FreeSqlEntityDAC<>).MakeGenericType(entityType);
            services.AddSingleton(dacType, implType);
        }
        var provider = services.BuildServiceProvider();
        return new StubDomainUser { ServiceProvider = provider };
    }
}

/// <summary>
/// 测试用户桩——实现 <see cref="IDomainUser"/> 最小契约（User/Tenant/匿名可配置）。
/// <para>V4.10.53（领域自治根治）：<c>Use&lt;T&gt;()</c> 按生产 NoAop 路径等价实现——具体类经
/// <c>ActivatorUtilities.CreateInstance(provider, typeof(T), this)</c> 直建（IDomainUser 参数显式传 this，
/// IEntityDAC 等其余从 DI 解析——对齐 Settings/Tagging 测试桩）；接口（IDomainService）经
/// <c>provider.GetRequiredService(t)</c> 解析（守卫工厂在集成测试经真实 DomainUser 验证，桩内不重复守卫）。</para>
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

    /// <summary>ServiceProvider（测试工厂注册时注入——User.Use&lt;T&gt;() 解析源）。</summary>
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

        // 生产 NoAop 路径等价（具体类）：ActivatorUtilities 直建，IDomainUser 参数显式传 this
        return (TDomainService)ActivatorUtilities.CreateInstance(ServiceProvider, typeof(TDomainService), this);
    }

    public TService GetService<TService>() where TService : notnull
    {
        if (ServiceProvider is null)
            throw new NotSupportedException("Stub: GetService<T> 未注入 ServiceProvider");
        return ServiceProvider.GetRequiredService<TService>();
    }

    public TService GetOptionalService<TService>() where TService : class => null!;
    public IEnumerable<TService> GetServices<TService>() where TService : notnull => [];
}