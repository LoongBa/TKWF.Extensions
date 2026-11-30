using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain.Events;
using TKW.Framework.Domain.Testing.xUnit.PgContainer;
using TKWF.Ext.FeatureManagement;
using TKWF.Ext.Testing.Pg;
using Xunit;

namespace TKWF.Ext.FeatureManagement.Tests;

/// <summary>PG 容器集合定义（与使用同程序集；<c>DisableParallelization=true</c>——ADR100 §五 / 方案 D5 + C-6）。</summary>
[CollectionDefinition("PgContainer", DisableParallelization = true)]
public sealed class PgContainerCollection : ICollectionFixture<PgContainerTestFixture> { }

/// <summary>
/// FeatureManagement A 级 PG 物理事务测试（Commit 闭环 C-3）。
/// <para>口径：外层 <c>TransactionManager.Begin()</c> scope 包裹多层 <see cref="FeatureValueEntity"/> 写入
/// （Global 层 <c>SetValueAsync</c> 内部 TM.BeginAsync 经 Required 加入 + User 层 <c>SetValueAsync</c>
/// 无内层 TM 直接写入）→ Commit → 行均落库。功能定义是内存 Contributor 不落库、非 Global 层无 TM 包裹，
/// 故不使用「定义 + 项」口径。</para>
/// </summary>
[Collection("PgContainer")]
[Trait("Category", "PgContainer")]
public sealed class FeatureManagementPgTransactionTests : PgTransactionTestBase
{
    private const string FeatureValueTable = "TKWF_FeatureValue";

    public FeatureManagementPgTransactionTests(PgContainerTestFixture fx) : base(fx) { }

    protected override void ConfigureExtension(IServiceCollection services)
    {
        // Initializer 的 AddOptions<FeatureOptions>().BindConfiguration(...) 需 IConfiguration（空配置，默认值生效）
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        // FeatureManager 写路径发布 FeatureValueChangedEvent 依赖 ILocalEventBus
        services.AddSingleton<ILocalEventBus, LocalEventBus>();

        AddEntityDac<FeatureValueEntity>(services);
        new FeatureManagementExtensionInitializer<FeatureManagementUserInfo>().ConfigureServices(services);
    }

    protected override void SyncStructure(IFreeSql fsql)
        => fsql.CodeFirst.SyncStructure<FeatureValueEntity>();

    /// <summary>Commit 闭环：外层事务内 Global + User 两层 FeatureValue 写入 → Commit → 两行均落库。</summary>
    [PgContainerRequired]
    public async Task Commit_MultiLayerFeatureValues_Persists()
    {
        Fx.EnsureAvailable();
        EnsureHost();
        TruncateTables(FeatureValueTable);

        var manager = User.Use<IFeatureManager>();
        using (var scope = TransactionManager.Begin())
        {
            // Global 层：内部 TM.BeginAsync（Required 加入外层）
            await manager.SetValueAsync("pg.commit.global", "true", FeatureProviders.Global, null);
            // User 层：无内层 TM——写路径经 DAC 绑定外层事务
            await manager.SetValueAsync("pg.commit.user", "false", FeatureProviders.User, "pg-user-1");
            scope.Commit();
        }

        Assert.Equal(2, Fsql.Select<FeatureValueEntity>().Count());
        Assert.Equal(1, Fsql.Select<FeatureValueEntity>()
            .Where(f => f.ProviderName == FeatureProviders.Global).Count());
        Assert.Equal(1, Fsql.Select<FeatureValueEntity>()
            .Where(f => f.ProviderName == FeatureProviders.User && f.ProviderKey == "pg-user-1").Count());
    }
}
