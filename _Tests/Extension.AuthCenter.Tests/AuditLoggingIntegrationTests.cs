using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Interception;
using TKWF.Ext.AuditLogging;
using TKWF.Ext.AuthCenter;
using TKWF.Ext.Permissions.Abstractions;
using TKWF.Ext.SecurityLog;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// v0.11.0 领域自治整改（R2 C3）：<b>真实装配</b>集成用例——真实 <see cref="AuditLoggingExtensionInitializer{TUserInfo}"/>
/// （AddConstructibleService 守卫工厂 + Availability marker + 真实 <see cref="IBusinessAuditWriter"/> 实现，
/// 无 no-op/替换 writer）+ 真实 AuthCenter 写核（<see cref="IAccountProvisioningService"/> /
/// <see cref="IAccountCredentialService"/>）+ 真实 FreeSql SQLite 内存库 + 真实 <see cref="DomainUser{TUserInfo}"/>
/// + 生产 <see cref="StaticDomainInterceptor"/> 域帧。校验口令写核不触发 <c>DomainGuardException</c>、
/// 业务口令写入成功、业务审计行真实落入 <c>BusinessAuditEntity</c> 表（经生产读门面
/// <see cref="IBusinessAuditQueryService"/> → 真实 DataService 读取）。
/// </summary>
public class AuditLoggingIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Host : IDisposable
    {
        public required IFreeSql Fsql { get; init; }
        public required ServiceProvider Provider { get; init; }
        public required DomainUser<TestUserInfo> User { get; init; }
        public required WpdFakeSecurityLogSink SecurityLog { get; init; }
        public required WpdFakePermissionChecker Permissions { get; init; }

        public static Host Create(bool enableAuditLogging = true)
        {
            var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
            fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
            fsql.CodeFirst.SyncStructure<AuditLogEntity>();

            var authOptions = new AuthCenterOptions { Issuer = "https://auth.example.com/auth" };
            var domainOptions = new DomainOptions();
            var securityLog = new WpdFakeSecurityLogSink();
            var permissions = new WpdFakePermissionChecker { DefaultGrant = true };

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddSingleton<IFreeSql>(fsql);
            services.AddSingleton<UnitOfWorkManager>();
            services.AddSingleton<DomainScopeConcurrencyGuard>();
            AuthenticationTestHost.RegisterEntityDacs(services);
            services.AddSingleton<IEntityDAC<BusinessAuditEntity>, FreeSqlEntityDAC<BusinessAuditEntity>>();
            services.AddSingleton<IOptions<AuthCenterOptions>>(Options.Create(authOptions));
            services.AddSingleton<IOptions<DomainOptions>>(Options.Create(domainOptions));
            services.AddSingleton<IOptions<SecurityLoggingOptions>>(Options.Create(new SecurityLoggingOptions { Enabled = false }));
            services.AddSingleton<ICredentialProtector>(new FakeCredentialProtector());
            services.AddSingleton<ISecurityLogSink>(securityLog);
            services.AddSingleton<IPermissionChecker>(permissions);

            services.AddConstructibleService<IAuthAccountService, AuthAccountService>();
            services.AddConstructibleService<IAuthAccountQueryService, AuthAccountQueryService>();
            services.AddConstructibleService<IAuthFactorService, AuthFactorService>();
            services.AddConstructibleService<IFreezeService, FreezeService>();
            services.AddConstructibleService<IFreezeStateProvider, FreezeStateProvider>();
            services.AddConstructibleService<IAccountProvisioningService, AccountProvisioningService>();
            services.AddConstructibleService<IAccountCredentialService, AccountCredentialService>();
            services.AddConstructibleService<ICredentialWriteCore, AccountCredentialService>();

            // 真实 AuditLogging 扩展装配（真实 IBusinessAuditWriter + Availability marker；不替换 writer）
            if (enableAuditLogging)
                new AuditLoggingExtensionInitializer<TestUserInfo>().ConfigureServices(services);

            var provider = services.BuildServiceProvider();
            DomainUser<TestUserInfo>.BindScope(provider);
            var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("admin-1", "管理员") };
            AuthenticationTestHost.MarkAuthenticated(user);

            return new Host
            {
                Fsql = fsql,
                Provider = provider,
                User = user,
                SecurityLog = securityLog,
                Permissions = permissions,
            };
        }

        public void Dispose()
        {
            DomainUser<TestUserInfo>.UnBindScope();
            Provider.Dispose();
            Fsql.Dispose();
        }
    }

    private static async Task RunInFrameAsync(
        IServiceProvider provider, DomainUser<TestUserInfo> user, Func<Task> action)
    {
        var interceptor = new StaticDomainInterceptor(
            new TestFrameHost(user),
            provider.GetRequiredService<IServiceScopeFactory>());
        var context = new InvocationContext(new object(), new FrameTarget(), nameof(FrameTarget.Invoke), []);
        await interceptor.InterceptAsync(context, action);
    }

    private static async Task<T> RunInFrameAsync<T>(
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

    private static Task<BusinessAuditPagedResult> QueryBusinessAuditAsync(Host host, string uid)
        => RunInFrameAsync(host.Provider, host.User, () =>
            host.User.Use<IBusinessAuditQueryService>().GetListAsync(
                new BusinessAuditQueryInput { TargetType = "AuthAccount", TargetId = uid, Take = 50 }, Ct));

    private static async Task SeedAccountAsync(Host host, string uid)
        => await RunInFrameAsync(host.Provider, host.User, () =>
            host.User.Use<IAuthAccountService>().CreateAsync(new AuthAccountEntity
            {
                UId = uid,
                IsEnabled = true,
                CreateTime = DateTime.UtcNow,
                UpdateTime = DateTime.UtcNow,
            }, Ct));

    private static string ValidAssembledHash()
        => $"100000.{Convert.ToBase64String(new byte[16])}.{Convert.ToBase64String(new byte[32])}";

    [Fact]
    public async Task ProvisionAsync_InitialPassword_RealAuditLogging_WritesBusinessAudit()
    {
        using var host = Host.Create(enableAuditLogging: true);
        var uid = "u-audit-prov-1";
        Assert.NotNull(host.User.GetOptionalService<IBusinessAuditWriterAvailability>());

        ProvisionAccountResult result = null!;
        await RunInFrameAsync(host.Provider, host.User, async () =>
        {
            result = await host.User.Use<IAccountProvisioningService>().ProvisionAsync(
                new ProvisionAccountRequest(uid, InitialPassword: "InitPass1!", MustChangePassword: true), Ct);
        });

        Assert.True(result.Created);
        Assert.True(result.PasswordSet);
        Assert.Null(result.ConflictReason);

        // 业务口令写入成功（Password 因素落库）
        var factor = await host.User.Use<AuthFactorEntityDataService>().EntityGetAsync(
            f => f.UId == uid && f.FactorType == (int)AuthFactorTypes.Password, Ct);
        Assert.NotNull(factor);
        Assert.False(string.IsNullOrEmpty(factor!.SecretHash));

        // 业务审计行真实落入 BusinessAuditEntity（经生产读门面 → 真实 DataService）
        var page = await QueryBusinessAuditAsync(host, uid);
        Assert.True(page.Total >= 1);
        var row = Assert.Single(page.Items.Where(i => i.ActionType == "PasswordChange"));
        Assert.Equal("User", row.ActorType);
        Assert.Equal(uid, row.ActorId);
        Assert.Equal("AuthAccount", row.TargetType);
        Assert.Equal(uid, row.TargetId);
    }

    [Fact]
    public async Task CredentialWriteCore_SetPassword_And_RestoreHash_RealAuditLogging_WritesBusinessAudit()
    {
        using var host = Host.Create(enableAuditLogging: true);
        var uid = "u-audit-core-1";
        await SeedAccountAsync(host, uid);

        CredentialWriteResult setResult = null!;
        CredentialWriteResult restoreResult = null!;
        await RunInFrameAsync(host.Provider, host.User, async () =>
        {
            var credentials = host.User.Use<IAccountCredentialService>();
            setResult = await credentials.SetPasswordAsync(
                new SetPasswordRequest(uid, "Secret123!", MustChangePassword: true, ActorUid: "admin-1"), Ct);
            restoreResult = await credentials.RestorePasswordHashAsync(
                new RestorePasswordHashRequest(uid, ValidAssembledHash(), MustChangePassword: false,
                    Source: AuthFactorSources.Migration, ActorUid: "admin-2"), Ct);
        });

        Assert.True(setResult.Succeeded);
        Assert.True(restoreResult.Succeeded);

        var page = await QueryBusinessAuditAsync(host, uid);
        Assert.Equal(2, page.Items.Count);

        var setRow = Assert.Single(page.Items.Where(i => i.ActionType == "PasswordChange"));
        Assert.Equal("admin-1", setRow.ActorId);
        Assert.Equal("AuthAccount", setRow.TargetType);
        Assert.Equal(uid, setRow.TargetId);

        var restoreRow = Assert.Single(page.Items.Where(i => i.ActionType == "PasswordRestored"));
        Assert.Equal("admin-2", restoreRow.ActorId);
        Assert.Equal(uid, restoreRow.TargetId);
    }

    [Fact]
    public async Task RestorePasswordHash_WithoutAuditLogging_Succeeds_AndNoBusinessAudit()
    {
        using var host = Host.Create(enableAuditLogging: false);
        var uid = "u-audit-disabled-1";
        await SeedAccountAsync(host, uid);

        // AuditLogging 未启用 → marker 未注册（未装配语义）
        Assert.Null(host.User.GetOptionalService<IBusinessAuditWriterAvailability>());

        CredentialWriteResult result = null!;
        await RunInFrameAsync(host.Provider, host.User, async () =>
        {
            result = await host.User.Use<IAccountCredentialService>().RestorePasswordHashAsync(
                new RestorePasswordHashRequest(uid, ValidAssembledHash(), Source: AuthFactorSources.Migration), Ct);
        });

        Assert.True(result.Succeeded);
        var factor = await host.User.Use<AuthFactorEntityDataService>().EntityGetAsync(
            f => f.UId == uid && f.FactorType == (int)AuthFactorTypes.Password, Ct);
        Assert.NotNull(factor);
        Assert.Equal(0, await host.Fsql.Select<BusinessAuditEntity>().CountAsync(Ct));
    }

    private sealed class FrameTarget
    {
        public void Invoke() { }
    }

    private sealed class TestFrameHost : IDomainHost
    {
        private readonly DomainUser<TestUserInfo> _user;

        public TestFrameHost(DomainUser<TestUserInfo> user) => _user = user;

        public DomainContext NewDomainContext(InvocationContext invocation, IServiceProvider sp)
            => new DomainContext<TestUserInfo>(_user, invocation, new DomainContracts<TestUserInfo>(), sp, NullLoggerFactory.Instance);

        public IReadOnlyList<DomainFilterAttribute> GlobalFilters => Array.Empty<DomainFilterAttribute>();
        public Microsoft.Extensions.Logging.ILoggerFactory LoggerFactory => NullLoggerFactory.Instance;
        public DefaultExceptionLoggerFactory? ExceptionLoggerFactory => null;
    }
}