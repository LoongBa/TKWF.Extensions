using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.CodeGeneration;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.AuthSurface.Tests;

/// <summary>
/// AuthSurface v0.7.0（BD-007 TargetAppId 过滤 + BD-008 GetBatchSummaryAsync 聚合统计门面）测试——
/// 生产路径（真实 DI + FreeSql SQLite 真实视图 TKWFV_CodeBatchCodeStats + BindScope + 门面 AOP）。
/// <para>覆盖：TargetAppId 过滤组合/分页；每个过滤轴 summary ≡ 逐批基准（防双表达式谓词漂移）；105 批 &gt;100 无截断；
/// 口径不变式（mixed 状态/手工码排除/过期边界/空集）；SQL 下推（3 聚合查询 + GROUP BY 视图 + 无全表拉取）；
/// 过滤轴清单反射穷尽锁（R2-2）。</para>
/// </summary>
public class CodeBatchSummaryTests
{
    private static ServiceProvider CreateProvider(IFreeSql fsql) => AuthSurfaceTestHost.CreateProvider(fsql);

    private static DomainUser<TestUserInfo> BindUser(ServiceProvider sp, string userId = "u-1001")
    {
        DomainUser<TestUserInfo>.BindScope(sp);
        return new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo(userId, "测试用户") };
    }

    private static CreateCodeBatchRequest Request(string name, string targetAppId, int quantity = 1, string? channel = null, bool test = false)
        => new(
            Name: name,
            ProductName: "英语陪练",
            TargetAppId: targetAppId,
            ValidityDays: 30,
            ExpireAtUtc: DateTime.UtcNow.AddDays(30),
            Channel: channel,
            Quantity: quantity,
            Test: test,
            CreatedBy: "admin-1");

    private static Task GenerateAsync(ICodeBatchService facade, long batchId)
        => facade.GenerateBatchAsync(batchId, (_, _) => Task.CompletedTask, CancellationToken.None);

    /// <summary>种子混合状态批次（5 码：2 已兑 / 2 时间派生过期 / 1 吊销）。</summary>
    private static async Task<long> SeedMixedBatchAsync(
        IFreeSql fsql, ICodeBatchService facade, string name, string targetAppId, string? channel = null, bool test = false)
    {
        var batch = await facade.CreateBatchAsync(Request(name, targetAppId, 5, channel, test), CancellationToken.None);
        await GenerateAsync(facade, batch.Id);
        var rows = await fsql.Select<RedemptionCodeEntity>().Where(e => e.BatchId == batch.Id).OrderBy(e => e.Id).ToListAsync();
        var past = DateTime.UtcNow.AddDays(-1);
        await fsql.Update<RedemptionCodeEntity>()
            .Where(e => e.Id == rows[0].Id || e.Id == rows[1].Id)
            .Set(e => e.Status, 1).Set(e => e.RedeemedAtUtc, DateTime.UtcNow).Set(e => e.RedeemedByUId, "u-1001")
            .ExecuteAffrowsAsync();
        await fsql.Update<RedemptionCodeEntity>()
            .Where(e => e.Id == rows[2].Id || e.Id == rows[3].Id)
            .Set(e => e.ExpireAtUtc, past).ExecuteAffrowsAsync();
        await fsql.Update<RedemptionCodeEntity>()
            .Where(e => e.Id == rows[4].Id)
            .Set(e => e.Status, 3).ExecuteAffrowsAsync();
        return batch.Id;
    }

    // ── BD-007：TargetAppId 过滤（SQL 下推 + 组合 + 分页） ──

    [Fact]
    public async Task TargetAppId_Filter_GetBatches_CombinesAndPaginates()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp);
        var facade = user.Use<ICodeBatchService>();

        var a1 = await facade.CreateBatchAsync(Request("A1", "app-a", 1, "official"), CancellationToken.None);
        var a2 = await facade.CreateBatchAsync(Request("A2", "app-a", 1, "online"), CancellationToken.None);
        var b1 = await facade.CreateBatchAsync(Request("B1", "app-b", 1, "official"), CancellationToken.None);

        var onlyA = await facade.GetBatchesAsync(new CodeBatchFilter(TargetAppId: "app-a"), 1, 1, CancellationToken.None);
        Assert.Equal(2, onlyA.Total);
        Assert.Single(onlyA.Items);
        var page2 = await facade.GetBatchesAsync(new CodeBatchFilter(TargetAppId: "app-a"), 2, 1, CancellationToken.None);
        Assert.Equal(2, page2.Total);
        Assert.Equal(2, page2.Items.Count + onlyA.Items.Count);
        Assert.DoesNotContain(page2.Items, i => i.TargetAppId != "app-a");

        var combined = await facade.GetBatchesAsync(new CodeBatchFilter(Channel: "official", TargetAppId: "app-a"), 1, 20, CancellationToken.None);
        Assert.Equal(1, combined.Total);
        Assert.Equal(a1.Id, combined.Items[0].Id);

        var none = await facade.GetBatchesAsync(new CodeBatchFilter(TargetAppId: "app-none"), 1, 20, CancellationToken.None);
        Assert.Equal(0, none.Total);
        Assert.Empty(none.Items);

        var all = await facade.GetBatchesAsync(new CodeBatchFilter(), 1, 20, CancellationToken.None);
        Assert.Equal(3, all.Total);
        Assert.Contains(all.Items, i => i.Id == a2.Id);
        Assert.Contains(all.Items, i => i.Id == b1.Id);

        // summary 同 filter 口径与列表 Total 一致
        var summaryA = await facade.GetBatchSummaryAsync(new CodeBatchFilter(TargetAppId: "app-a"), CancellationToken.None);
        Assert.Equal(onlyA.Total, summaryA.BatchCount);
        var summaryNone = await facade.GetBatchSummaryAsync(new CodeBatchFilter(TargetAppId: "app-none"), CancellationToken.None);
        Assert.Equal(0, summaryNone.BatchCount);
    }

    // ── BD-007/BD-008：7 个过滤轴 summary ≡ 逐批基准（双表达式谓词漂移锁） ──

    [Fact]
    public async Task Summary_EachFilterAxis_MatchesPerBatchBaseline()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp);
        var facade = user.Use<ICodeBatchService>();

        var mixedA = await SeedMixedBatchAsync(fsql, facade, "暑期A", "app-a", "official", test: false);
        _ = await SeedMixedBatchAsync(fsql, facade, "暑期B", "app-b", "official", test: false);
        var testBatch = await facade.CreateBatchAsync(Request("内部测试", "app-a", 2, "vip", test: true), CancellationToken.None);
        await GenerateAsync(facade, testBatch.Id);
        var draft = await facade.CreateBatchAsync(Request("草稿", "app-a", 1), CancellationToken.None);   // Status=0（判别 Status 轴）
        var now = DateTime.UtcNow;
        await fsql.Update<CodeBatchEntity>().Where(e => e.Id == testBatch.Id)
            .Set(e => e.CreateTime, now.AddDays(-10)).ExecuteAffrowsAsync();
        const int totalBatches = 4;   // mixedA + mixedB + testBatch + draft

        var filters = new (string Name, CodeBatchFilter Filter)[]
        {
            ("Status", new CodeBatchFilter(Status: 2)),
            ("StatusZero", new CodeBatchFilter(Status: 0)),
            ("Channel", new CodeBatchFilter(Channel: "official")),
            ("StartTime", new CodeBatchFilter(StartTime: now.AddDays(-1))),
            ("EndTime", new CodeBatchFilter(EndTime: now.AddDays(-5))),
            ("NameKeyword", new CodeBatchFilter(NameKeyword: "暑期")),
            ("Test", new CodeBatchFilter(Test: true)),
            ("TargetAppId", new CodeBatchFilter(TargetAppId: "app-a")),
            ("Combined", new CodeBatchFilter(Channel: "vip", TargetAppId: "app-a", Test: true)),
        };

        foreach (var (name, filter) in filters)
        {
            var page = await facade.GetBatchesAsync(filter, 1, 100, TestContext.Current.CancellationToken);
            var summary = await facade.GetBatchSummaryAsync(filter, TestContext.Current.CancellationToken);

            Assert.True(page.Total < totalBatches, $"过滤轴 {name} 未排除任何批次（断言将空转）");
            Assert.Equal(page.Total, summary.BatchCount);
            Assert.Equal(page.Items.Sum(i => (long)i.GeneratedCount), summary.GeneratedCount);
            Assert.Equal(page.Items.Sum(i => (long)i.RedeemedCount), summary.RedeemedCount);
            Assert.Equal(page.Items.Sum(i => (long)i.PendingCount), summary.PendingCount);
            Assert.Equal(page.Items.Sum(i => (long)i.ExpiredCount), summary.ExpiredCount);
            Assert.Equal(page.Items.Sum(i => (long)i.RevokedCount), summary.RevokedCount);
            var expectedRate = summary.GeneratedCount > 0 ? (double)summary.RedeemedCount / summary.GeneratedCount : 0;
            Assert.Equal(expectedRate, summary.RedeemRate, 12);
            Assert.True(summary.GeneratedCount == summary.RedeemedCount + summary.PendingCount + summary.ExpiredCount + summary.RevokedCount,
                $"不变式破坏（filter={name}）");
        }

        var one = await facade.GetBatchSummaryAsync(new CodeBatchFilter(TargetAppId: "app-a", NameKeyword: "暑期"), CancellationToken.None);
        var mixedBaseline = await facade.GetBatchAsync(mixedA, CancellationToken.None);
        Assert.Equal(1, one.BatchCount);
        Assert.Equal(mixedBaseline.Batch.RedeemedCount, one.RedeemedCount);
        Assert.Equal(mixedBaseline.Batch.ExpiredCount, one.ExpiredCount);
        Assert.Equal(mixedBaseline.Batch.RevokedCount, one.RevokedCount);
        Assert.Equal(mixedBaseline.Batch.PendingCount, one.PendingCount);

        // Status 轴判别性：Status=0 只命中 DRAFT（无码，四桶全 0）
        var draftOnly = await facade.GetBatchSummaryAsync(new CodeBatchFilter(Status: 0), CancellationToken.None);
        Assert.Equal(1, draftOnly.BatchCount);
        Assert.Equal(0, draftOnly.GeneratedCount);
        Assert.Equal(0, draftOnly.RedeemedCount + draftOnly.PendingCount + draftOnly.ExpiredCount + draftOnly.RevokedCount);
        Assert.Equal(0, draftOnly.RedeemRate);
        Assert.Equal(draft.Id, (await facade.GetBatchesAsync(new CodeBatchFilter(Status: 0), 1, 100, CancellationToken.None)).Items.Single().Id);
    }

    [Fact]
    public void VEntity_CodeBatchCodeStatsView_ExposeGraphqlQueryFalse_AndViewSqlDeclared()
    {
        var attr = typeof(CodeBatchCodeStatsView).GetCustomAttribute<DomainGenerateCodeAttribute>();
        Assert.NotNull(attr);
        Assert.True(attr!.IsView);
        Assert.False(attr.ExposeGraphqlQuery);
        Assert.Contains("TKWFV_CodeBatchCodeStats", attr.ViewSql, StringComparison.Ordinal);
        Assert.Contains("INNER JOIN", attr.ViewSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CREATE VIEW IF NOT EXISTS", attr.ViewSqlSQLite, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TKWF_RedemptionCode", attr.ViewSqlSQLite, StringComparison.Ordinal);
        Assert.Contains("TKWF_CodeBatch", attr.ViewSqlSQLite, StringComparison.Ordinal);
    }

    // ── BD-008：不变式 / 混合状态 / 手工码排除 / 空集 ──

    [Fact]
    public async Task Summary_Invariant_MixedStatuses_ManualCodeExcluded_EmptyZero()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp);
        var facade = user.Use<ICodeBatchService>();

        var draft = await facade.CreateBatchAsync(Request("草稿", "app-a", 2), CancellationToken.None);
        var mixed = await SeedMixedBatchAsync(fsql, facade, "混合", "app-a");
        var pendingBatch = await facade.CreateBatchAsync(Request("待兑", "app-b", 3), CancellationToken.None);
        await GenerateAsync(facade, pendingBatch.Id);

        // 手工造码（BatchId null）不得计入任何批次聚合法
        await AuthSurfaceTestHost.SeedAccountAsync(fsql, "u-2002");
        await user.Use<IRedemptionCommandService>().CreateCodeAsync("手工码", "peilian", ct: CancellationToken.None);

        var all = await facade.GetBatchSummaryAsync(null, CancellationToken.None);

        var dtoDraft = (await facade.GetBatchAsync(draft.Id, CancellationToken.None)).Batch;
        var dtoMixed = (await facade.GetBatchAsync(mixed, CancellationToken.None)).Batch;
        var dtoPending = (await facade.GetBatchAsync(pendingBatch.Id, CancellationToken.None)).Batch;

        Assert.Equal(3, all.BatchCount);
        Assert.Equal(dtoDraft.GeneratedCount + dtoMixed.GeneratedCount + dtoPending.GeneratedCount, all.GeneratedCount);
        Assert.Equal(dtoDraft.RedeemedCount + dtoMixed.RedeemedCount + dtoPending.RedeemedCount, all.RedeemedCount);
        Assert.Equal(dtoDraft.PendingCount + dtoMixed.PendingCount + dtoPending.PendingCount, all.PendingCount);
        Assert.Equal(dtoDraft.ExpiredCount + dtoMixed.ExpiredCount + dtoPending.ExpiredCount, all.ExpiredCount);
        Assert.Equal(dtoDraft.RevokedCount + dtoMixed.RevokedCount + dtoPending.RevokedCount, all.RevokedCount);
        Assert.Equal(all.GeneratedCount, all.RedeemedCount + all.PendingCount + all.ExpiredCount + all.RevokedCount);
        Assert.Equal(2, all.RedeemedCount);
        Assert.Equal(2, all.ExpiredCount);
        Assert.Equal(1, all.RevokedCount);
        Assert.Equal(3, all.PendingCount);   // 待兑批 3 张
        Assert.Equal((double)all.RedeemedCount / all.GeneratedCount, all.RedeemRate, 12);

        var empty = await facade.GetBatchSummaryAsync(new CodeBatchFilter(TargetAppId: "不存在"), CancellationToken.None);
        Assert.Equal(new CodeBatchSummaryDto(0, 0, 0, 0, 0, 0, 0), empty);
    }

    // ── BD-008：>100 批无分页截断（105 批 vs 全量分页逐批合计） ──

    [Fact]
    public async Task Summary_MoreThan100Batches_MatchesFullPagedAggregate()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp);
        var facade = user.Use<ICodeBatchService>();

        const int count = 105;
        var expectedGenerated = 0L;
        for (var i = 0; i < count; i++)
        {
            var qty = (i % 2) + 1;   // 1/2 交替
            var batch = await facade.CreateBatchAsync(Request($"批量{i}", "app-many", qty), CancellationToken.None);
            await GenerateAsync(facade, batch.Id);
            expectedGenerated += qty;
        }

        var summary = await facade.GetBatchSummaryAsync(new CodeBatchFilter(TargetAppId: "app-many"), CancellationToken.None);
        Assert.Equal(count, summary.BatchCount);
        Assert.Equal(expectedGenerated, summary.GeneratedCount);
        Assert.Equal(expectedGenerated, summary.PendingCount);   // 全部未兑未过期
        Assert.Equal(0, summary.RedeemedCount);

        // 全量分页逐批合计基准（分页页大小 100 → 2 页；仅作测试断言基准，生产门面无循环）
        long pagedGenerated = 0, pagedBatchCount = 0, pagedPending = 0;
        for (var page = 1; ; page++)
        {
            var p = await facade.GetBatchesAsync(new CodeBatchFilter(TargetAppId: "app-many"), page, 100, CancellationToken.None);
            if (p.Items.Count == 0) break;
            pagedBatchCount += p.Items.Count;
            pagedGenerated += p.Items.Sum(i => (long)i.GeneratedCount);
            pagedPending += p.Items.Sum(i => (long)i.PendingCount);
            if (page > 10) throw new InvalidOperationException("分页未终止");
        }
        Assert.Equal(count, pagedBatchCount);
        Assert.Equal(pagedGenerated, summary.GeneratedCount);
        Assert.Equal(pagedPending, summary.PendingCount);
    }

    // ── BD-008：SQL 下推验证（3 聚合查询 + 视图 GROUP BY + TargetAppId WHERE） ──

    [Fact]
    public async Task Summary_SqlPushdown_AggregateQueries_NoFullRowPull()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = CreateProvider(fsql);
        var user = BindUser(sp);
        var facade = user.Use<ICodeBatchService>();
        _ = await SeedMixedBatchAsync(fsql, facade, "SQL验证", "app-sql", "official");

        var sqlLog = new List<string>();
        fsql.Aop.CommandBefore += (_, e) => sqlLog.Add(e.Command.CommandText);

        var summary = await facade.GetBatchSummaryAsync(new CodeBatchFilter(TargetAppId: "app-sql"), TestContext.Current.CancellationToken);
        Assert.Equal(1, summary.BatchCount);
        Assert.Equal(5, summary.GeneratedCount);

        Assert.Equal(3, sqlLog.Count);   // COUNT(批次) + SUM(GeneratedCount) + 视图 GROUP BY(码分桶)
        Assert.Contains(sqlLog, s => s.Contains("SUM(", StringComparison.OrdinalIgnoreCase) && s.Contains("TKWF_CodeBatch", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(sqlLog, s => s.Contains("COUNT(", StringComparison.OrdinalIgnoreCase) && s.Contains("TKWF_CodeBatch", StringComparison.OrdinalIgnoreCase));
        var groupSql = Assert.Single(sqlLog, s => s.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("TKWFV_CodeBatchCodeStats", groupSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TargetAppId", groupSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CodeStatus", groupSql, StringComparison.OrdinalIgnoreCase);
    }

    // ── R2-2：过滤轴清单反射穷尽锁（新增 CodeBatchFilter 公共属性未注册即红） ──

    [Fact]
    public void FilterAxes_Reflection_AllPublicPropertiesRegistered()
    {
        var actual = typeof(CodeBatchFilter).GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        var registered = CodeBatchFilterAxes.RegisteredPropertyNames.OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(actual, registered);
    }
}
