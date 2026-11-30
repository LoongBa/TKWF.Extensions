using System;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain.Events;
using TKW.Framework.Domain.Testing.xUnit.PgContainer;
using TKWF.Ext.Approval;
using TKWF.Ext.Testing.Pg;
using TKWF.Ext.Testing.Shared;
using Xunit;

namespace TKWF.Ext.Approval.Tests;

/// <summary>PG 容器集合定义（与使用同程序集；<c>DisableParallelization=true</c>——ADR100 §五 / 方案 D5 + C-6）。</summary>
[CollectionDefinition("PgContainer", DisableParallelization = true)]
public sealed class PgContainerCollection : ICollectionFixture<PgContainerTestFixture> { }

/// <summary>
/// Approval A 级 PG 物理事务测试（回滚原子性——核心 C-2）。
/// <para>外层 <c>TransactionManager.Begin()</c> scope 内写入三实体（流程定义 <c>CreateFlowAsync</c> +
/// 审批实例 <c>StartAsync</c> + 审批任务 <c>SubmitAsync</c>——Submit 内层 TM.BeginAsync 经 Required 加入）→
/// 中途显式抛异常 → <c>scope.Rollback()</c> → 三表 0 行（无部分成功）。若 Submit 的内层 Commit 真提交了物理事务，
/// 回滚后任务行仍存在 → 断言失败（C-1 装配自检）。</para>
/// </summary>
[Collection("PgContainer")]
[Trait("Category", "PgContainer")]
public sealed class ApprovalPgTransactionTests : PgTransactionTestBase
{
    private const string FlowTable = "TKWF_ApprovalFlow";
    private const string InstanceTable = "TKWF_ApprovalInstance";
    private const string TaskTable = "TKWF_ApprovalTask";
    private const string CcTable = "TKWF_ApprovalCC";

    public ApprovalPgTransactionTests(PgContainerTestFixture fx) : base(fx) { }

    protected override void ConfigureExtension(IServiceCollection services)
    {
        // ApprovalManager 完成事件派发依赖 ILocalEventBus
        services.AddSingleton<ILocalEventBus, LocalEventBus>();

        AddEntityDac<ApprovalFlowEntity>(services);
        AddEntityDac<ApprovalInstanceEntity>(services);
        AddEntityDac<ApprovalTaskEntity>(services);
        AddEntityDac<ApprovalCCEntity>(services);
        new ApprovalExtensionInitializer<TestUserInfo>().ConfigureServices(services);
    }

    protected override void SyncStructure(IFreeSql fsql)
    {
        fsql.CodeFirst.SyncStructure<ApprovalFlowEntity>();
        fsql.CodeFirst.SyncStructure<ApprovalInstanceEntity>();
        fsql.CodeFirst.SyncStructure<ApprovalTaskEntity>();
        fsql.CodeFirst.SyncStructure<ApprovalCCEntity>();
    }

    /// <summary>回滚原子性（核心）：外层事务内流程定义 + 实例 + 任务三实体写入 → 中途异常 → Rollback → 无部分成功。</summary>
    [PgContainerRequired]
    public async Task Rollback_MultiEntityChain_NoPartialSuccess()
    {
        Fx.EnsureAvailable();
        EnsureHost();
        TruncateTables(FlowTable, InstanceTable, TaskTable, CcTable);

        var approval = User.Use<IApprovalService>();
        using (var scope = TransactionManager.Begin())
        {
            await approval.CreateFlowAsync("pg-expense", "PG 报销审批",
            [
                new ApprovalStepDefinition(0, "部门经理", ApprovalApproverType.User, "pg-mgr-1", ApprovalMode.Any)
            ]);
            var instanceId = await approval.StartAsync("Expense", "pg-biz-1", "pg-expense", "pg-submitter");
            await approval.SubmitAsync(instanceId);

            // 三实体均已写入（flow + instance + task）——模拟审批链中途失败 → 外层回滚 → 无部分成功
            try
            {
                throw new InvalidOperationException("模拟审批链中途异常");
            }
            catch (InvalidOperationException)
            {
                scope.Rollback();
            }
        }

        Assert.Equal(0, Fsql.Select<ApprovalFlowEntity>().Count());
        Assert.Equal(0, Fsql.Select<ApprovalInstanceEntity>().Count());
        Assert.Equal(0, Fsql.Select<ApprovalTaskEntity>().Count());
    }
}
