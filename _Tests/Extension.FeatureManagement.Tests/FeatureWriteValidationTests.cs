using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace TKWF.Ext.FeatureManagement.Tests;

/// <summary>
/// v0.5.0 写侧 Provider 校验测试——fail-closed：
/// 未注册 Provider（含未定义 Feature）→ FEATURE_PROVIDER_UNKNOWN；不在定义 AllowedProviders 内 → FEATURE_PROVIDER_NOT_ALLOWED；
/// DeleteValueAsync 保留清理通道；读侧仍按 AllowedProviders 过滤；系统帧/管理 API 路径一致。
/// </summary>
public class FeatureWriteValidationTests
{
    private const string Theme = ConsumerFeatureContributor.StringFeature;
    private const string Restricted = ConsumerFeatureContributor.RestrictedGlobalOnlyFeature;
    private const string Multi = ConsumerFeatureContributor.MultiProviderFeature;
    private const string Edition = "Edition";

    private static FeatureManagementException AssertFeatureError(Exception ex, string expectedCode)
    {
        var fe = Assert.IsType<FeatureManagementException>(ex);
        Assert.Equal(expectedCode, fe.ErrorCode);
        Assert.StartsWith(expectedCode, fe.Message);
        return fe;
    }

    // ── 多 Provider 白名单：[Global, Tenant, Edition] ──

    [Fact]
    public async Task MultiProvider_AllowsListedLayers()
    {
        using var host = FeatureManagementTestHost.Create(configure: services =>
        {
            services.AddScoped<IFeatureValueProvider, TestEditionProvider>();
            services.Configure<FeatureOptions>(o => o.ProviderOrder =
                [FeatureProviders.User, FeatureProviders.Role, FeatureProviders.Tenant, Edition, FeatureProviders.Global]);
        });

        await host.Manager.SetValueAsync(Multi, "true", FeatureProviders.Global, null, TestContext.Current.CancellationToken);
        await host.Manager.SetValueAsync(Multi, "true", FeatureProviders.Tenant, "1", TestContext.Current.CancellationToken);
        await host.Manager.SetValueAsync(Multi, "true", Edition, "pro", TestContext.Current.CancellationToken);

        var rows = await host.Manager.GetFeatureValuesAsync(null, null, TestContext.Current.CancellationToken);
        Assert.Equal(3, rows.Count);
        Assert.Contains(rows, r => r.ProviderName == FeatureProviders.Global);
        Assert.Contains(rows, r => r.ProviderName == FeatureProviders.Tenant && r.ProviderKey == "1");
        Assert.Contains(rows, r => r.ProviderName == Edition);
    }

    [Theory]
    [InlineData(FeatureProviders.User, "u-1")]
    [InlineData(FeatureProviders.Role, "admin")]
    public async Task MultiProvider_NotAllowedLayer_ThrowsProviderNotAllowed_NoRowWritten(string providerName, string providerKey)
    {
        using var host = FeatureManagementTestHost.Create();

        var ex = await Assert.ThrowsAsync<FeatureManagementException>(() =>
            host.Manager.SetValueAsync(Multi, "true", providerName, providerKey, TestContext.Current.CancellationToken));

        AssertFeatureError(ex, FeatureManagementErrorCodes.ProviderNotAllowed);
        Assert.Contains(providerName, ex.Message);
        Assert.Contains("AllowedProviders", ex.Message);
        Assert.Empty(await host.Manager.GetFeatureValuesAsync(providerName, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SetValueTyped_NotAllowedLayer_ThrowsProviderNotAllowed()
    {
        using var host = FeatureManagementTestHost.Create();

        var ex = await Assert.ThrowsAsync<FeatureManagementException>(() =>
            host.Manager.SetValueAsync(Restricted, true, FeatureProviders.User, "u-1", TestContext.Current.CancellationToken));

        AssertFeatureError(ex, FeatureManagementErrorCodes.ProviderNotAllowed);
    }

    // ── 仅 Global 层：[Global] ──

    [Fact]
    public async Task RestrictedGlobalOnly_AllowsGlobal_RejectsUserRoleTenant()
    {
        using var host = FeatureManagementTestHost.Create();

        await host.Manager.SetValueAsync(Restricted, "true", FeatureProviders.Global, null, TestContext.Current.CancellationToken);
        Assert.Equal("true", await host.Manager.GetValueAsync(Restricted, host.User.AsAuthenticated("u-1"), "false", TestContext.Current.CancellationToken));

        foreach (var (provider, key) in new[]
                 {
                     (FeatureProviders.User, "u-1"),
                     (FeatureProviders.Role, "admin"),
                     (FeatureProviders.Tenant, "1"),
                 })
        {
            var ex = await Assert.ThrowsAsync<FeatureManagementException>(() =>
                host.Manager.SetValueAsync(Restricted, "false", provider, key, TestContext.Current.CancellationToken));
            AssertFeatureError(ex, FeatureManagementErrorCodes.ProviderNotAllowed);
        }
    }

    // ── 未注册 Provider（含未定义 Feature） ──

    [Fact]
    public async Task UnknownProvider_DefinedFeature_ThrowsProviderUnknown_WithRegisteredList()
    {
        using var host = FeatureManagementTestHost.Create();

        var ex = await Assert.ThrowsAsync<FeatureManagementException>(() =>
            host.Manager.SetValueAsync(Theme, "dark", "Nope", "k", TestContext.Current.CancellationToken));

        AssertFeatureError(ex, FeatureManagementErrorCodes.ProviderUnknown);
        Assert.Contains("Global", ex.Message);
        Assert.Contains(FeatureProviders.User, ex.Message);
    }

    [Fact]
    public async Task UnknownProvider_UndefinedFeature_ThrowsProviderUnknown()
    {
        using var host = FeatureManagementTestHost.Create();

        var ex = await Assert.ThrowsAsync<FeatureManagementException>(() =>
            host.Manager.SetValueAsync("App.NotDefined", "abc", "Nope", "k", TestContext.Current.CancellationToken));

        AssertFeatureError(ex, FeatureManagementErrorCodes.ProviderUnknown);
        Assert.Empty(await host.Manager.GetFeatureValuesAsync(null, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UndefinedFeature_RegisteredProvider_StillAllowed()
    {
        using var host = FeatureManagementTestHost.Create();

        await host.Manager.SetValueAsync("App.NotDefined", "abc", FeatureProviders.Tenant, "1", TestContext.Current.CancellationToken);

        var row = Assert.Single(await host.Manager.GetFeatureValuesAsync("Tenant", "1", TestContext.Current.CancellationToken));
        Assert.Equal("abc", row.Value);
    }

    [Fact]
    public async Task BlankProviderName_StillThrowsArgumentException()
    {
        using var host = FeatureManagementTestHost.Create();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            host.Manager.SetValueAsync(Theme, "dark", "  ", null, TestContext.Current.CancellationToken));
    }

    // ── 自定义 Provider（Edition）：未注册拒绝 / 注册后按 AllowedProviders 判定 ──

    [Fact]
    public async Task CustomProvider_NotRegistered_ThrowsProviderUnknown()
    {
        using var host = FeatureManagementTestHost.Create();

        var ex = await Assert.ThrowsAsync<FeatureManagementException>(() =>
            host.Manager.SetValueAsync(Multi, "true", Edition, "pro", TestContext.Current.CancellationToken));

        AssertFeatureError(ex, FeatureManagementErrorCodes.ProviderUnknown);
    }

    [Fact]
    public async Task CustomProvider_Registered_NotInAllowedProviders_ThrowsNotAllowed()
    {
        using var host = FeatureManagementTestHost.Create(configure: services =>
        {
            services.AddScoped<IFeatureValueProvider, TestEditionProvider>();
            services.Configure<FeatureOptions>(o => o.ProviderOrder =
                [FeatureProviders.User, FeatureProviders.Role, FeatureProviders.Tenant, Edition, FeatureProviders.Global]);
        });

        // 全层定义（AllowedProviders=null）→ Edition 可写
        await host.Manager.SetValueAsync(Theme, "pro", Edition, "pro", TestContext.Current.CancellationToken);

        // 仅 Global 定义 → Edition 已注册但未列入 → NOT_ALLOWED
        var ex = await Assert.ThrowsAsync<FeatureManagementException>(() =>
            host.Manager.SetValueAsync(Restricted, "true", Edition, "pro", TestContext.Current.CancellationToken));
        AssertFeatureError(ex, FeatureManagementErrorCodes.ProviderNotAllowed);
    }

    // ── 系统帧：各层写入同判据（无帧依赖漏洞） ──

    [Fact]
    public async Task SystemActor_WriteAllLayers_AllowedListEnforced()
    {
        using var host = FeatureManagementTestHost.Create();
        host.User.AsAuthenticated("sys-1", tenantId: 1, roles: ["admin"]);
        host.User.IsSystemActor = true;
        var api = new FeatureManagementApiService(host.User);

        // 全局/租户层允许
        await api.SetFeatureValueAsync(Multi, "true", FeatureProviders.Global, null, TestContext.Current.CancellationToken);
        await api.SetFeatureValueAsync(Multi, "true", FeatureProviders.Tenant, "1", TestContext.Current.CancellationToken);

        // User/Role 越界拒绝（系统帧不绕过）
        var userEx = await Assert.ThrowsAsync<FeatureManagementException>(() =>
            api.SetFeatureValueAsync(Multi, "true", FeatureProviders.User, "sys-1", TestContext.Current.CancellationToken));
        AssertFeatureError(userEx, FeatureManagementErrorCodes.ProviderNotAllowed);

        var roleEx = await Assert.ThrowsAsync<FeatureManagementException>(() =>
            api.SetFeatureValueAsync(Multi, "true", FeatureProviders.Role, "admin", TestContext.Current.CancellationToken));
        AssertFeatureError(roleEx, FeatureManagementErrorCodes.ProviderNotAllowed);

        // 仅 Global 定义：Tenant 层亦拒绝
        var tenantEx = await Assert.ThrowsAsync<FeatureManagementException>(() =>
            api.SetFeatureValueAsync(Restricted, "true", FeatureProviders.Tenant, "1", TestContext.Current.CancellationToken));
        AssertFeatureError(tenantEx, FeatureManagementErrorCodes.ProviderNotAllowed);

        await api.SetFeatureValueAsync(Restricted, "true", FeatureProviders.Global, null, TestContext.Current.CancellationToken);
        var rows = await host.Manager.GetFeatureValuesAsync(null, null, TestContext.Current.CancellationToken);
        Assert.Equal(3, rows.Count);
    }

    [Fact]
    public async Task AuthenticatedFrame_WriteAllLayers_AllowedListEnforced()
    {
        using var host = FeatureManagementTestHost.Create();
        host.User.AsAuthenticated("u-1", tenantId: 1, roles: ["admin"]);

        await host.Manager.SetValueAsync(Theme, "dark", FeatureProviders.User, "u-1", TestContext.Current.CancellationToken);
        await host.Manager.SetValueAsync(Theme, "dark", FeatureProviders.Role, "admin", TestContext.Current.CancellationToken);
        await host.Manager.SetValueAsync(Theme, "dark", FeatureProviders.Tenant, "1", TestContext.Current.CancellationToken);
        await host.Manager.SetValueAsync(Theme, "dark", FeatureProviders.Global, null, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<FeatureManagementException>(() =>
            host.Manager.SetValueAsync(Restricted, "true", FeatureProviders.User, "u-1", TestContext.Current.CancellationToken));
        Assert.Equal(4, (await host.Manager.GetFeatureValuesAsync(null, null, TestContext.Current.CancellationToken)).Count);
    }

    // ── 管理 API 路径 ──

    [Fact]
    public async Task ApiService_SetFeatureValue_PropagatesFeatureManagementException()
    {
        using var host = FeatureManagementTestHost.Create();
        host.User.AsAuthenticated("u-1");
        var api = new FeatureManagementApiService(host.User);

        var ex = await Assert.ThrowsAsync<FeatureManagementException>(() =>
            api.SetFeatureValueAsync(Restricted, "true", FeatureProviders.User, "u-1", TestContext.Current.CancellationToken));
        AssertFeatureError(ex, FeatureManagementErrorCodes.ProviderNotAllowed);

        var unknown = await Assert.ThrowsAsync<FeatureManagementException>(() =>
            api.SetFeatureValueAsync(Restricted, "true", "Nope", "k", TestContext.Current.CancellationToken));
        AssertFeatureError(unknown, FeatureManagementErrorCodes.ProviderUnknown);
    }

    // ── DeleteValueAsync 保留清理通道 ──

    [Fact]
    public async Task DeleteValue_NonAllowedLayer_StillSucceeds_ForCleanup()
    {
        using var host = FeatureManagementTestHost.Create();
        await SeedRawAsync(host, Restricted, "true", FeatureProviders.User, "u-1");

        await host.Manager.DeleteValueAsync(Restricted, FeatureProviders.User, "u-1", TestContext.Current.CancellationToken);

        Assert.Null(await host.DataService.GetAsync(Restricted, FeatureProviders.User, "u-1", TestContext.Current.CancellationToken));
    }

    // ── 读语义不回归（历史死值被忽略） ──

    [Fact]
    public async Task Read_HidesHistoricalNonAllowedRow_OnlyGlobalResolves()
    {
        using var host = FeatureManagementTestHost.Create();
        await SeedRawAsync(host, Restricted, "true", FeatureProviders.User, "u-1");
        var user = host.User.AsAuthenticated("u-1");

        var (value, provider) = await host.Manager.GetEffectiveValueAsync(Restricted, user, TestContext.Current.CancellationToken);

        Assert.Null(value);
        Assert.Equal(FeatureProviders.Global, provider);
        // 未命中非允许层 → 回退定义默认值 "false"（显式 defaultValue 为 null 时取定义默认）
        Assert.Equal("false", await host.Manager.GetValueAsync(Restricted, user, null, TestContext.Current.CancellationToken));
    }

    private static Task SeedRawAsync(
        FeatureManagementTestHost host, string name, string value, string providerName, string? providerKey)
        => host.DataService.SetAsync(new FeatureValueEntity
        {
            Name = name,
            Value = value,
            ProviderName = providerName,
            ProviderKey = providerKey,
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, TestContext.Current.CancellationToken);
}
