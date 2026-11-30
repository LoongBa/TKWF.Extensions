using System;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain.Testing.xUnit.PgContainer;
using TKWF.Ext.OrganizationUnit;
using TKWF.Ext.Testing.Pg;
using Xunit;

namespace TKWF.Ext.OrganizationUnit.Tests;

/// <summary>PG 容器集合定义（与使用同程序集；<c>DisableParallelization=true</c> 与并行 SQLite 测试错开，
/// 共享宿主静态根——ADR100 §五 / 方案 D5 + C-6）。</summary>
[CollectionDefinition("PgContainer", DisableParallelization = true)]
public sealed class PgContainerCollection : ICollectionFixture<PgContainerTestFixture> { }

/// <summary>
/// OrganizationUnit A 级 PG 物理事务测试（Commit 闭环 + 级联原子性；回滚自检门 C-8）。
/// <para>外层 <c>TransactionManager.Begin()</c> scope 包裹 <c>CreateAsync</c>（内层 TM.BeginAsync 经
/// Propagation.Required 加入）+ <c>AssignUserAsync</c>（无内层 TM，写经 DAC 绑定外层事务）——
/// 验证 C-1 单一共享 UoWManager 装配正确性：Commit → 两表一致；回滚 → 两表 0 行（若装配空转，回滚断言必失败）。</para>
/// </summary>
[Collection("PgContainer")]
[Trait("Category", "PgContainer")]
public sealed class OrganizationUnitPgTransactionTests : PgTransactionTestBase
{
    private const string OuTable = "TKWF_OrganizationUnit";
    private const string OuUserTable = "TKWF_OrganizationUnitUser";

    public OrganizationUnitPgTransactionTests(PgContainerTestFixture fx) : base(fx) { }

    protected override void ConfigureExtension(IServiceCollection services)
    {
        AddEntityDac<OrganizationUnitEntity>(services);
        AddEntityDac<OrganizationUnitUserEntity>(services);
        new OrganizationUnitExtensionInitializer<OrganizationUnitUserInfo>().ConfigureServices(services);
    }

    protected override void SyncStructure(IFreeSql fsql)
    {
        fsql.CodeFirst.SyncStructure<OrganizationUnitEntity>();
        fsql.CodeFirst.SyncStructure<OrganizationUnitUserEntity>();
    }

    /// <summary>Commit 闭环：外层事务内 OU + 用户归属跨表写入 → Commit → 两表均落库且一致。</summary>
    [PgContainerRequired]
    public async Task Commit_CrossTable_OuAndUser_Persists()
    {
        Fx.EnsureAvailable();
        EnsureHost();
        TruncateTables(OuTable, OuUserTable);

        var manager = User.Use<IOrganizationUnitManager>();
        long ouId;
        using (var scope = TransactionManager.Begin())
        {
            var ou = await manager.CreateAsync("PG_ENG", "PG 工程部", null);
            ouId = ou.Id;
            await manager.AssignUserAsync(ou.Id, "pg-user-1");
            scope.Commit();
        }

        Assert.True(ouId > 0);
        Assert.Equal(1, Fsql.Select<OrganizationUnitEntity>().Where(o => o.Id == ouId).Count());
        Assert.Equal(1, Fsql.Select<OrganizationUnitUserEntity>().Where(u => u.OrganizationUnitId == ouId).Count());
    }

    /// <summary>
    /// 回滚自检门（C-8）：外层事务内写入 OU + 用户归属 → 显式中途异常 → <c>scope.Rollback()</c> → 两表 0 行。
    /// <para>此用例是本装配的**自检门**——若 <c>FreeSqlTransactionManager</c> 与 DAC 未共享同一 UoWManager（空转），
    /// 写入会即时 autocommit，回滚断言必失败（只做 Commit 无法发现该缺陷）。</para>
    /// </summary>
    [PgContainerRequired]
    public async Task Rollback_MidWay_NoPartialSuccess()
    {
        Fx.EnsureAvailable();
        EnsureHost();
        TruncateTables(OuTable, OuUserTable);

        var manager = User.Use<IOrganizationUnitManager>();
        using (var scope = TransactionManager.Begin())
        {
            var ou = await manager.CreateAsync("PG_ROLLBACK", "PG 回滚部", null);
            await manager.AssignUserAsync(ou.Id, "pg-user-2");

            // 模拟级联写入中途失败（两表均已写入后显式抛）→ 外层回滚
            try
            {
                throw new InvalidOperationException("模拟组织单元级联写入中途异常");
            }
            catch (InvalidOperationException)
            {
                scope.Rollback();
            }
        }

        Assert.Equal(0, Fsql.Select<OrganizationUnitEntity>().Count());
        Assert.Equal(0, Fsql.Select<OrganizationUnitUserEntity>().Count());
    }
}
