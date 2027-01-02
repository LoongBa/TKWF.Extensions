using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Hosting;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Interception;
using TKW.Framework.Domain.Transactions;
using TKWF.Ext.AuditLogging;
using TKWF.Ext.Testing.Shared;
using TKWF.Federation.WeChat;

namespace TKWF.Ext.WeChatChannels.Tests;

/// <summary>
/// 通道底座测试宿主——生产路径（真实 DI：WeChatChannelsExtensionInitializer ConfigureServices 三态注册 +
/// FreeSql SQLite <b>文件模式</b> + 真实 BindScope）。对齐 WeChatOperationsTestHost 宿主形态，仅按
/// 通道底座自身依赖裁剪（无平台库/Federation 门面/FeatureManagement/网关——底座零运营依赖）。
/// <para>数据库形态：文件模式（经 <c>TestFreeSqlFactory</c> 生产路径注册 DateTimeUtcHandler ISO8601 UTC 往返）——对齐 WeChatOperationsTestHost 先例（SQLite :memory:
/// 连接池下每连接独立内存库，跨 UoW 写读错乱）；共享单 UoW = 单连接单库，裸 fsql.Select 断言同库可读。</para>
/// <para>测试类继承本类：BindScope() → <c>User.Use&lt;IChannelConfigService&gt;()</c> AOP 解析门面；
/// <c>using var _ = this</c> 触发 UnBindScope + 清理临时库文件。</para>
/// </summary>
public class WeChatChannelsTestHost : IDisposable
{
    private ServiceProvider? _provider;
    private string? _dbPath;
    private bool _disposed;

    /// <summary>记录型事务管理器（SQLite 测试约定 §2.2：验证 Begin→Commit/Rollback 结构；不搭真实 FreeSqlTransactionManager）。</summary>
    public RecordingTransactionManager TransactionManager { get; } = new();

    /// <summary>可选：装配平台库 AddWeChatFederationChannels（连通性测试需要；默认 false 保持既有用例零依赖）。</summary>
    public bool UseWeChatPlatform { get; set; }

    /// <summary>可选：WeChatOptions 编程覆盖（连通性探测凭证来源）。</summary>
    public Action<WeChatOptions>? ConfigureWeChatOptions { get; set; }

    /// <summary>可选：出站 HTTP 桩 handler（连通性测试）。</summary>
    public HttpMessageHandler? HttpHandler { get; set; }

    /// <summary>可选：额外服务注册（测试专属 fake/装饰器，最后注册优先）。</summary>
    public Action<IServiceCollection>? ExtraServices { get; set; }

    /// <summary>绑定域作用域（生产路径等价）：真实 DI + FreeSql 文件库 + 真实 <see cref="DomainUser{TUserInfo}"/> BindScope。</summary>
    public (ServiceProvider Provider, DomainUser<TestUserInfo> User) BindScope()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var fsql = CreateFileFreeSql(out _dbPath);
        SyncStructure(fsql);
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        ConfigureHost(services);
        var provider = services.BuildServiceProvider();
        DomainUser<TestUserInfo>.BindScope(provider);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };
        _provider = provider;
        return (provider, user);
    }

    /// <summary>SQLite 文件模式库（每次新建唯一临时文件——对齐 FileManagement/WeChatOperations CreateFileFreeSql 先例；
    /// 经 <c>TestFreeSqlFactory</c> 生产路径注册 DateTimeUtcHandler 统一 ISO8601 UTC 存储语义）。</summary>
    private static IFreeSql CreateFileFreeSql(out string dbPath)
    {
        dbPath = Path.Combine(Path.GetTempPath(), "tkwf-wxchannels-db-" + Guid.NewGuid().ToString("N") + ".db");
        return TestFreeSqlFactory.CreateSqlite($"Data Source={dbPath}", isDevelopment: true);
    }

    /// <summary>实体表结构同步（通道底座唯一实体 + AuditLogging 业务审计实体——真实 AuditLogging 集成测试用）。</summary>
    protected void SyncStructure(IFreeSql fsql)
    {
        fsql.CodeFirst.SyncStructure<WeChatChannelConfigEntity>();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
    }

    /// <summary>额外服务/基础设施注册（AddLogging + IFreeSql + UnitOfWorkManager 已在 BindScope 注册）。</summary>
    protected virtual void ConfigureHost(IServiceCollection services)
    {
        // ① 扩展装配——生产形态（消费方白名单启用后三钩子执行 ConfigureServices：
        //    AddConstructibleService 门面 + keyed ISymmetricKeyProvider + DB 凭证解析器/通道来源两源并存）
        new WeChatChannelsExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        // ② 测试桥接：IDomainUser 注册（DataService ctor 需 IDomainUser——接线型 DbWeChatCredentialResolver/
        //    WeChatChannelRegistrySource 的 GetRequiredService&lt;DataService&gt;() 需 DI 可构造；生产永不注册，D01）
        var user = new StubDomainUser();
        services.AddSingleton<IDomainUser>(sp => { user.ServiceProvider = sp; return user; });

        // ③ IEntityDAC<T> 基础设施（共享单 UoW——同连接同库数据可见，对齐 Settings/AuthCenter 先例）
        services.AddSingleton<IEntityDAC<WeChatChannelConfigEntity>>(sp => new FreeSqlEntityDAC<WeChatChannelConfigEntity>(sp.GetRequiredService<UnitOfWorkManager>(), new DomainScopeConcurrencyGuard()));
        services.AddSingleton<IEntityDAC<BusinessAuditEntity>>(sp => new FreeSqlEntityDAC<BusinessAuditEntity>(sp.GetRequiredService<UnitOfWorkManager>(), new DomainScopeConcurrencyGuard()));

        // ④ DataService 可构造注册（测试镜像生产 ADR61 可构造工厂，非 throw-factory——接线型 GetRequiredService 需要）
        services.AddSingleton<WeChatChannelConfigEntityDataService>();
        // 真实 AuditLogging 的 BusinessAuditEntityDataService 为 internal（由框架 Use<具体类>() 解析，不显式注册；对齐 AuthCenter 集成测试）
        // 真实 AuditLogging BindConfiguration 需要 IConfiguration（空配置——默认值生效）
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        // ⑤ Options 兜底默认值（守卫工厂 ActivatorUtilities 解析剩余参数需 IOptions 可解析；IsProduction=false——
        //    测试环境开发模式：FileSymmetricKeyProvider 随机兜底密钥，生产模式缺密钥文件 fail-fast 会拒绝启动）
        services.AddOptions<WeChatChannelsOptions>().Configure(o => o.IsProduction = false);

        // ⑥ 事务管理器（V0.3.0 写路径 + 业务审计同一事务边界）——按 docs/测试约定-SQLite物理事务与Noop限制.md §2.2：
        //    SQLite 测试默认 Recording 模式（验证 Begin→Commit/Rollback 结构；物理原子性归 PostgreSQL，不搭真实 FreeSqlTransactionManager）
        services.AddSingleton<ITransactionManager>(TransactionManager);

        // ⑦ 可选平台库装配（连通性测试）——AddWeChatFederationChannels（WeChatApiClient typed client + Options 凭证源）
        if (UseWeChatPlatform)
        {
            services.AddWeChatFederationChannels(o => ConfigureWeChatOptions?.Invoke(o));
            if (HttpHandler is not null)
                services.AddSingleton<IHttpClientFactory>(new StubHttpClientFactory(HttpHandler));
        }

        ExtraServices?.Invoke(services);
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;
        public StubHttpClientFactory(HttpMessageHandler handler) => _handler = handler;
        public HttpClient CreateClient(string name) => new(_handler);
    }

    /// <summary>帧内执行辅助（生产 AOP 帧等价——<see cref="StaticDomainInterceptor.CurrentContext"/> 域用户供
    /// <c>DbWeChatCredentialResolver</c> DB 优先解析；COPY 自 WeChatOperationsTestHost 既有先例）。
    /// <paramref name="noAudit"/> = true 时注入 <c>NoAuditFlagAttribute</c> 方法标志（验证框架 NoAudit 跳过标记）。</summary>
    public static async Task<T> RunInFrameAsync<T>(
        IServiceProvider provider, DomainUser<TestUserInfo> user, Func<Task<T>> action, bool noAudit = false)
    {
        var interceptor = new StaticDomainInterceptor(
            new TestFrameHost(user, noAudit),
            provider.GetRequiredService<IServiceScopeFactory>());
        var context = new InvocationContext(new object(), new FrameTarget(), nameof(FrameTarget.Invoke), []);
        T result = default!;
        await interceptor.InterceptAsync(context, async () => { result = await action(); });
        return result;
    }

    private sealed class FrameTarget
    {
        public void Invoke() { }
    }

    private sealed class TestFrameHost : IDomainHost
    {
        private readonly DomainUser<TestUserInfo> _user;
        private readonly bool _noAudit;
        public TestFrameHost(DomainUser<TestUserInfo> user, bool noAudit = false) { _user = user; _noAudit = noAudit; }

        public DomainContext NewDomainContext(InvocationContext invocation, IServiceProvider sp)
        {
            var contracts = new DomainContracts<TestUserInfo>();
            if (_noAudit)
                contracts.MethodFlags.Add(new TKW.Framework.Domain.Interception.Filters.NoAuditFlagAttribute());
            return new DomainContext<TestUserInfo>(_user, invocation, contracts, sp, NullLoggerFactory.Instance);
        }

        public IReadOnlyList<DomainFilterAttribute> GlobalFilters => Array.Empty<DomainFilterAttribute>();
        public ILoggerFactory LoggerFactory => NullLoggerFactory.Instance;
        public DefaultExceptionLoggerFactory? ExceptionLoggerFactory => null;
    }

    /// <summary>模板方法：UnBindScope + Provider 释放 + 清理临时库文件。</summary>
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
        _provider?.Dispose();
        if (_dbPath is not null && File.Exists(_dbPath))
        {
            try
            {
                File.Delete(_dbPath);
            }
            catch
            {
                // 库文件被占用（罕见）——忽略，系统 temp 清理兜底
            }
        }
    }
}