using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using TKWF.Ext.SmsCode;
using TKWF.Ext.Testing.Shared;
using Xunit;

namespace TKWF.Ext.SmsCode.Tests;

/// <summary>
/// D-008 生产路径对齐回归锁：
/// <list type="bullet">
/// <item><see cref="TestFreeSqlFactory"/> 创建路径与生产 <c>UseFreeSqlEntityDAC</c> 同构（DateTimeUtcHandler ISO8601 UTC TEXT 往返）；</item>
/// <item><c>isDevelopment</c> 语义等价 <c>UseAutoSyncStructure(bool)</c>；</item>
/// <item>SmsCode <c>ExpireAt</c> 范围谓词（CountActive/InvalidateActive）在生产路径下按 ISO8601 UTC 正确比较，
/// 锁定内联 <c>DateTime.UtcNow</c> 被翻译成 SQLite <c>current_timestamp</c> 的回归。</item>
/// </list>
/// </summary>
public class ProductionPathUtcAndFactoryTests
{
    [Fact]
    public void CreateSqlite_UsesProductionUtcTextRoundTrip()
    {
        using var fsql = TestFreeSqlFactory.CreateSqlite();
        fsql.CodeFirst.SyncStructure<SmsCodeRecordEntity>();

        var atUtc = new DateTime(2026, 12, 25, 13, 45, 30, DateTimeKind.Utc);
        fsql.Insert(new SmsCodeRecordEntity
        {
            Subject = "13800000099",
            DeliveryTarget = "13800000099",
            Scene = SmsScenes.Login,
            CodeHash = "hash-utc",
            ExpireAt = atUtc,
            CreateTime = atUtc,
        }).ExecuteAffrows();

        var storedType = fsql.Ado.ExecuteScalar(
            "SELECT typeof(\"ExpireAt\") FROM \"TKWF_SmsCode\" LIMIT 1")?.ToString();
        Assert.Equal("text", storedType);

        var row = fsql.Select<SmsCodeRecordEntity>().Where(e => e.CodeHash == "hash-utc").First();
        Assert.NotNull(row);
        Assert.Equal(DateTimeKind.Utc, row!.ExpireAt.Kind);
        Assert.Equal(atUtc, row.ExpireAt);
        Assert.Equal(atUtc.ToString("o"), fsql.Ado.ExecuteScalar(
            "SELECT \"ExpireAt\" FROM \"TKWF_SmsCode\" WHERE \"CodeHash\" = 'hash-utc'")?.ToString());
    }

    [Fact]
    public void CreateSqlite_IsDevelopmentFalse_DoesNotSyncStructure()
    {
        using var fsql = TestFreeSqlFactory.CreateSqlite(isDevelopment: false);
        // Ado.ExecuteScalar 不触发 FreeSql 结构同步；须经实体级查询验证 UseAutoSyncStructure(false) 接线（防假绿）
        Assert.ThrowsAny<Exception>(() => fsql.Select<SmsCodeRecordEntity>().Count());
        Assert.Equal(0L, Convert.ToInt64(fsql.Ado.ExecuteScalar(
            "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='TKWF_SmsCode'")));
    }

    [Fact]
    public void CreateSqlite_IsDevelopmentTrue_SyncsStructureOnEntityQuery()
    {
        using var fsql = TestFreeSqlFactory.CreateSqlite(isDevelopment: true);
        Assert.Equal(0L, fsql.Select<SmsCodeRecordEntity>().Count());  // 实体查询触发生产路径自动建表
        Assert.Equal(1L, Convert.ToInt64(fsql.Ado.ExecuteScalar(
            "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='TKWF_SmsCode'")));
    }

    [Fact]
    public async Task ExpireAt_RangePredicate_UsesIso8601UtcComparison()
    {
        using var host = SmsCodeTestHost.Create();
        var subject = "13800000098";
        var ct = TestContext.Current.CancellationToken;
        var now = DateTime.UtcNow;
        Assert.Equal(now.Date, now.AddMinutes(-1).Date);  // 同日前提：UTC 午夜窗口直接失败而非静默失效

        // 明确 UTC 边界：past 已过期、future 未过期——生产路径 ISO8601 TEXT 比较
        await host.Codes.CreateAsync(NewRecord(subject, "range", "hash-past", expireAt: now.AddMinutes(-1)), ct);
        await host.Codes.CreateAsync(NewRecord(subject, "range", "hash-future", expireAt: now.AddMinutes(5)), ct);

        Assert.Equal(1, await host.Codes.CountActiveAsync(subject, "range", ct));
        Assert.Equal(1, await host.Codes.InvalidateActiveAsync(subject, "range", ct));
        Assert.Equal(0, await host.Codes.CountActiveAsync(subject, "range", ct));

        // 锁 SET 侧写入 ISO8601 UTC TEXT（非 current_timestamp 空格格式）与 Kind=Utc
        var invalidated = host.Fsql.Select<SmsCodeRecordEntity>()
            .Where(e => e.CodeHash == "hash-past").First();
        Assert.NotNull(invalidated);
        Assert.Equal(DateTimeKind.Utc, invalidated!.ExpireAt.Kind);
        Assert.Equal(invalidated.ExpireAt.ToString("o"), host.Fsql.Ado.ExecuteScalar(
            "SELECT \"ExpireAt\" FROM \"TKWF_SmsCode\" WHERE \"CodeHash\" = 'hash-past'")?.ToString());

        var future = host.Fsql.Select<SmsCodeRecordEntity>()
            .Where(e => e.CodeHash == "hash-future").First();
        Assert.NotNull(future);
        Assert.Equal(DateTimeKind.Utc, future!.ExpireAt.Kind);
        Assert.True(future.ExpireAt <= DateTime.UtcNow);   // InvalidateActiveAsync 将活跃码 ExpireAt 置为捕获的 nowUtc
        Assert.Equal(future.ExpireAt.ToString("o"), host.Fsql.Ado.ExecuteScalar(
            "SELECT \"ExpireAt\" FROM \"TKWF_SmsCode\" WHERE \"CodeHash\" = 'hash-future'")?.ToString());
    }

    private static SmsCodeRecordEntity NewRecord(string subject, string scene, string codeHash, DateTime? expireAt = null)
        => new()
        {
            Subject = subject,
            DeliveryTarget = subject,
            Scene = scene,
            CodeHash = codeHash,
            ExpireAt = expireAt ?? DateTime.UtcNow.AddMinutes(5),
            CreateTime = DateTime.UtcNow,
        };
}
