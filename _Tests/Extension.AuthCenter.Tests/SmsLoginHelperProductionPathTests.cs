using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKWF.Ext.SecurityLog;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.SmsCode;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>
/// P1-1 回归锁（code-reviewer）：<see cref="AuthenticationUserHelperBase{TUserInfo}"/> 的短信登录钩子
/// <c>OnLoginBySmsCodeAsync</c> 经 <c>user.Use&lt;AuthAccountEntityDataService&gt;()</c> 解析 DataService
/// （框架 v4.10.53+ DataService throw-factory 守卫；此前 <c>user.GetService&lt;...&gt;()</c> 在真实宿主必抛 DomainGuardException）。
/// 走真实 DomainUser + 真实守卫注册（<c>AddService</c> throw-factory）+ 真实 SQLite 库，非 stub。
/// </summary>
public class SmsLoginHelperProductionPathTests
{
    private static async Task<TestUserInfo> RunSmsLoginAsync()
    {
        var fsql = AuthenticationTestHost.CreateInMemoryFreeSql();
        using var sp = BuildProvider(fsql, out var user);

        DomainUser<TestUserInfo>.BindScope(sp);
        try
        {
            await user.Use<AuthAccountEntityDataService>().CreateAsync(
                new AuthAccountEntity { UId = "u-sms-login", IsEnabled = true }, CancellationToken.None);
            await user.Use<AuthFactorEntityDataService>().EntityCreateAsync(new AuthFactorEntity
            {
                UId = "u-sms-login",
                FactorType = (int)AuthFactorTypes.Sms,
                Identifier = "13800138000",
                State = 1,
            }, CancellationToken.None);

            var helper = new TestSmsHelper();
            return await helper.InvokeAsync(user, "13800138000", "123456", "ip-1");
        }
        finally
        {
            DomainUser<TestUserInfo>.UnBindScope();
        }
    }

    private static ServiceProvider BuildProvider(IFreeSql fsql, out DomainUser<TestUserInfo> user)
    {
        var domainUser = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("u-sms-login", "短信登录") };
        user = domainUser;
        var services = new ServiceCollection();
        services.AddSingleton(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        AuthenticationTestHost.RegisterEntityDacs(services);
        services.AddSingleton<IFreeSql>(fsql);
        // 生产守卫注册形态：DataService 为 throw-factory（直接 DI 解析必抛 DomainGuardException）
        services.AddScoped<AuthAccountEntityDataService>(_ => throw new DomainGuardException("Direct DI resolution forbidden"));
        services.AddScoped<AuthFactorEntityDataService>(_ => throw new DomainGuardException("Direct DI resolution forbidden"));
        services.AddSingleton<ISmsVerificationService>(new FakeSmsVerify());
        services.AddSingleton<IAuthFactorService>(new AuthFactorService(
            domainUser, Options.Create(new SecurityLoggingOptions()), NullLogger<AuthFactorService>.Instance));
        services.AddSingleton<IFreezeStateProvider>(new FakeFreezeStateProvider());
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task OnLoginBySmsCodeAsync_RealGuardFactory_ResolvesDataServiceViaUserUse()
    {
        var userInfo = await RunSmsLoginAsync();

        Assert.Equal("u-sms-login", userInfo.UserIdString);
        Assert.Equal("u-sms-login", userInfo.UserName);
    }

    private sealed class TestSmsHelper : AuthenticationUserHelperBase<TestUserInfo>
    {
        protected override TestUserInfo CreateUserInfoFromAccount(AuthAccountEntity account, IReadOnlyList<string> roles)
            => new(account.UId, account.UId, roles.ToArray());

        protected override TestUserInfo CreateUserInfoFromToken(TokenValidationResult token, IReadOnlyList<string> roles)
            => new(token.UserId, token.UserId, roles.ToArray());

        public Task<TestUserInfo> InvokeAsync(DomainUser<TestUserInfo> user, string phone, string code, string authInfo)
            => OnLoginBySmsCodeAsync(user, phone, code, authInfo);
    }

    private sealed class FakeSmsVerify : ISmsVerificationService
    {
        public Task SendCodeAsync(SendSmsCodeRequest request, CancellationToken ct = default) => Task.CompletedTask;
        public Task<SmsVerifyResponse> VerifyCodeAsync(SmsVerifyRequest request, CancellationToken ct = default)
            => Task.FromResult(new SmsVerifyResponse(true));
    }

    private sealed class FakeFreezeStateProvider : IFreezeStateProvider
    {
        public Task<bool> IsFrozenAsync(string uid, int? scope = null, CancellationToken ct = default) => Task.FromResult(false);
        public Task<IReadOnlyList<AuthAccountFreezeEntity>> GetActiveAsync(string uid, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AuthAccountFreezeEntity>>([]);
        public void Invalidate(string uid) { }
    }
}
