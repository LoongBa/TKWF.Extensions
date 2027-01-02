using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain;
using TKWF.Ext.WeChatChannels;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.TrustCenter.Tests;

/// <summary>
/// E8 通道在用守卫测试（TrustCenter 侧）——<see cref="AuthorizationCodeChannelUsageGuard"/>：AuthorizationCode
/// 按 <c>ChannelId</c> 存在任意行（含已用/过期——保守 fail-closed）即 InUse，无行/空白/其他通道放行；
/// Initializer 集合注册形态断言。生产路径：真实 DI（TrustCenterExtensionInitializer.ConfigureServices）+ SQLite + BindScope + Use。
/// </summary>
public sealed class AuthorizationCodeChannelUsageGuardTests : TestHostBase
{
    protected override TestUserInfo CreateUser() => new("tc-guard-user", "E8 TrustCenter 守卫测试用户");

    protected override void SyncStructure(IFreeSql fsql)
    {
        fsql.CodeFirst.SyncStructure<AuthorizationCodeEntity>();
    }

    protected override void ConfigureHost(IServiceCollection services)
    {
        new TrustCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        TrustCenterTestHost.RegisterEntityDacs(services);
    }

    [Fact]
    public async Task Check_NoRows_Clears_BlankAlsoClears()
    {
        using var _ = this;
        var (_, user) = BindTestScope();
        var guard = user.Use<AuthorizationCodeChannelUsageGuard>();
        var ct = TestContext.Current.CancellationToken;

        Assert.False((await guard.CheckAsync("ch-empty", ct)).InUse);
        Assert.False((await guard.CheckAsync("", ct)).InUse);
    }

    [Fact]
    public async Task Check_AuthorizationCodeExists_InUse_IncludingUsedOrExpired()
    {
        using var _ = this;
        var (_, user) = BindTestScope();
        var ct = TestContext.Current.CancellationToken;
        var now = new DateTime(2026, 12, 25, 1, 0, 0, DateTimeKind.Utc);

        await user.Use<AuthorizationCodeEntityDataService>().EntityCreateAsync(new AuthorizationCodeEntity
        {
            CodeHash = "hash-used-expired",
            ChannelId = "ch-code",
            TargetAppId = "app-1",
            UId = "u-1",
            ExpiresAt = now.AddMinutes(-10),
            Used = true,
            CreateTime = now,
            UpdateTime = now,
        }, ct);

        var hit = await user.Use<AuthorizationCodeChannelUsageGuard>().CheckAsync("ch-code", ct);
        Assert.True(hit.InUse);
        var item = Assert.Single(hit.Items);
        Assert.Equal("TrustCenter", item.Domain);
        Assert.Equal("AuthorizationCode", item.Category);
        Assert.Equal(1, item.Count);
        Assert.Contains("授权码", item.Reason);

        Assert.False((await user.Use<AuthorizationCodeChannelUsageGuard>().CheckAsync("ch-other", ct)).InUse);
    }

    [Fact]
    public void Initializer_Registers_Guard_AsEnumerableConstructible()
    {
        var services = new ServiceCollection();
        new TrustCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        var descriptor = services.FirstOrDefault(d =>
            d.ServiceType == typeof(IChannelUsageGuard) && d.ImplementationFactory is not null);
        Assert.NotNull(descriptor);
        Assert.Equal(ServiceLifetime.Scoped, descriptor!.Lifetime);
        Assert.Contains(services, d =>
            d.ServiceType == typeof(AuthorizationCodeChannelUsageGuard) && d.ImplementationFactory is not null);
    }
}
