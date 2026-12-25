using System;
using System.Linq;
using System.Threading.Tasks;
using TKW.Framework.Domain;
using TKWF.Ext.Testing.Shared;
using Xunit;

namespace TKWF.Ext.AuthSurface.Tests;

/// <summary>
/// D-008 生产路径 UTC 谓词回归锁（AuthSurface）：
/// <list type="bullet">
/// <item><c>RedemptionCodeEntityDataService.RedeemCodeAsync</c> CAS WHERE 同日已过期码必须拒绝；</item>
/// <item><c>UserAppsViewDataService.GetActiveByUserIdAsync</c> 同日已过期授权必须排除；</item>
/// <item>条件 UPDATE 的 SET 侧写入 ISO8601 UTC TEXT（非 <c>current_timestamp</c> 空格格式）。</item>
/// </list>
/// </summary>
public class ProductionPathUtcPredicateTests
{
    private static DomainUser<TestUserInfo> BindUser(ServiceProvider sp, string userId = "u-1001")
    {
        DomainUser<TestUserInfo>.BindScope(sp);
        return new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo(userId, "测试用户") };
    }

    [Fact]
    public async Task RedeemCodeAsync_RejectsSameDayExpiredCode_CasPredicate()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = AuthSurfaceTestHost.CreateProvider(fsql);
        var user = BindUser(sp);
        var ct = TestContext.Current.CancellationToken;
        var now = DateTime.UtcNow;
        Assert.Equal(now.Date, now.AddMinutes(-3).Date);  // 同日前提：UTC 午夜窗口直接失败而非静默失效

        var expired = await fsql.Insert(new RedemptionCodeEntity
        {
            CodeHash = "hash-same-day-expired",
            CodeMasked = "EDU-****-EXPIRED",
            ProductName = "同日过期商品",
            TargetAppId = "edu-course",
            Status = 0,
            ExpireAtUtc = now.AddMinutes(-3),
            CreateTime = now.AddMinutes(-10),
            UpdateTime = now.AddMinutes(-10),
        }).ExecuteAffrowsAsync(ct);
        Assert.Equal(1, expired);

        var codes = user.Use<RedemptionCodeEntityDataService>();
        var ok = await codes.RedeemCodeAsync(
            (await fsql.Select<RedemptionCodeEntity>().Where(e => e.CodeHash == "hash-same-day-expired").FirstAsync(ct))!.Id,
            "u-1001", now, ct);
        Assert.False(ok);   // 内联 DateTime.UtcNow → current_timestamp 时同日恒判「未过期」→ 假成功

        var row = await fsql.Select<RedemptionCodeEntity>()
            .Where(e => e.CodeHash == "hash-same-day-expired").FirstAsync(ct);
        Assert.NotNull(row);
        Assert.Equal(0, row!.Status);               // CAS 未改状态
        Assert.Null(row.RedeemedByUId);
    }

    [Fact]
    public async Task MarkExpiredAsync_WritesIso8601UtcText_SetSide()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = AuthSurfaceTestHost.CreateProvider(fsql);
        var user = BindUser(sp);
        var ct = TestContext.Current.CancellationToken;
        var now = DateTime.UtcNow;

        await fsql.Insert(new RedemptionCodeEntity
        {
            CodeHash = "hash-set-side",
            CodeMasked = "EDU-****-SET",
            ProductName = "SET 侧格式",
            TargetAppId = "edu-course",
            Status = 0,
            CreateTime = now.AddMinutes(-10),
            UpdateTime = now.AddMinutes(-10),
        }).ExecuteAffrowsAsync(ct);

        var codes = user.Use<RedemptionCodeEntityDataService>();
        var row = await fsql.Select<RedemptionCodeEntity>()
            .Where(e => e.CodeHash == "hash-set-side").FirstAsync(ct);
        Assert.True(await codes.MarkExpiredAsync(row!.Id, ct));

        var updated = await fsql.Select<RedemptionCodeEntity>()
            .Where(e => e.Id == row.Id).FirstAsync(ct);
        Assert.Equal(DateTimeKind.Utc, updated!.UpdateTime.Kind);
        var stored = fsql.Ado.ExecuteScalar(
            "SELECT \"UpdateTime\" FROM \"TKWF_RedemptionCode\" WHERE \"Id\" = " + row.Id)?.ToString();
        Assert.Equal(updated.UpdateTime.ToString("o"), stored);  // '...T...Z'，非 current_timestamp 空格格式
    }

    [Fact]
    public async Task GetAppsAsync_ExcludesSameDayExpiredGrant()
    {
        using var fsql = AuthSurfaceTestHost.CreateInMemoryFreeSql();
        using var sp = AuthSurfaceTestHost.CreateProvider(fsql);
        var ct = TestContext.Current.CancellationToken;
        var now = DateTime.UtcNow;
        Assert.Equal(now.Date, now.AddMinutes(-3).Date);  // 同日前提：UTC 午夜窗口直接失败而非静默失效
        await AuthSurfaceTestHost.SeedAccountAsync(fsql, "u-1001");
        await AuthSurfaceTestHost.SeedGrantAsync(fsql, "u-1001", "app-same-day-expired", status: 0, validUntil: now.AddMinutes(-3));
        await AuthSurfaceTestHost.SeedGrantAsync(fsql, "u-1001", "app-active", status: 0, validUntil: now.AddMinutes(30));

        var user = BindUser(sp);
        var list = await user.Use<IUserAppsQueryService>().GetAppsAsync("u-1001", ct);

        var app = Assert.Single(list);
        Assert.Equal("app-active", app.AppId);
    }
}
