using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.Federation.Tests;

/// <summary>
/// D-007 回归锁：<see cref="TestHostBase.BindTestScope"/> 走框架生产 FreeSql 注册路径
/// （<c>UseFreeSqlEntityDAC</c> + <c>EntityDACRegistration.ApplyRegistrars</c> → <c>RegisterFreeSqlCore</c>）。
/// <para>锁定两态：① SQLite <c>DateTime</c> UTC ISO8601 往返（<c>SqliteTypeHandlerRegistrar</c>——Kind=Utc、
/// 墙钟/Ticks 一致、落库文本 Z 结尾）；② NRT 列可空性挂载（<c>NrtNullabilityConfigurer.Attach</c>——
/// 非空 string 建 NOT NULL、<c>string?</c> 建可空；DateTime 列按 handler <c>MapType(string)</c> 建 TEXT 列）。</para>
/// <para>单 provider 铁律：断言经同一 provider 的 <c>IFreeSqlCache.GetOrAdd</c> 取库（与写读同物理库）。</para>
/// </summary>
public sealed class TestHostBaseProductionPathTests : TestHostBase
{
    private const string SqliteMemoryConn = "Data Source=:memory:";

    protected override TestUserInfo CreateUser() => new("prod-path-user", "生产路径回归测试用户");

    protected override void SyncStructure(IFreeSql fsql)
    {
        fsql.CodeFirst.SyncStructure<FollowEventEntity>();
        fsql.CodeFirst.SyncStructure<FollowStateEntity>();
    }

    protected override void ConfigureHost(IServiceCollection services)
    {
        new FederationExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        FederationTestHost.RegisterEntityDacs(services);
    }

    /// <summary>SQLite DateTime UTC 往返（DateTime 非空）：Kind=Utc + 墙钟/Ticks 一致 + 落库 ISO8601 Z 文本。</summary>
    [Fact]
    public async Task BindTestScope_SqliteDateTimeUtc_RoundTripsKindWallClockAndIsoText()
    {
        using var _ = this;
        var (provider, user) = BindTestScope();
        var occurred = new DateTime(2026, 12, 26, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234567);
        var received = new DateTime(2026, 12, 26, 3, 4, 6, DateTimeKind.Utc).AddTicks(7654321);

        await user.Use<FollowEventEntityDataService>().EntityCreateAsync(new FollowEventEntity
        {
            ChannelId = "mp-1",
            ExternalUserId = "openid-utc",
            EventType = "follow",
            OccurredAt = occurred,
            ReceivedAt = received,
            DedupeKey = "utc-roundtrip",
            CreatedAt = occurred,
        }, CancellationToken.None);

        var readBack = await user.Use<FollowEventEntityDataService>()
            .EntityGetAsync(e => e.ExternalUserId == "openid-utc", CancellationToken.None);

        Assert.NotNull(readBack);
        Assert.Equal(occurred, readBack!.OccurredAt);
        Assert.Equal(DateTimeKind.Utc, readBack.OccurredAt.Kind);
        Assert.Equal(received, readBack.ReceivedAt);
        Assert.Equal(DateTimeKind.Utc, readBack.ReceivedAt.Kind);
        Assert.Equal(occurred, readBack.CreatedAt);
        Assert.Equal(DateTimeKind.Utc, readBack.CreatedAt.Kind);

        // 同一 provider 的 IFreeSqlCache 与写读同库（单 provider 铁律）+ 落库文本为 UTC ISO8601（Z 结尾）
        var fsql = provider.GetRequiredService<IFreeSqlCache>().GetOrAdd(SqliteMemoryConn);
        var stored = fsql.Ado.Query<string>("SELECT \"OccurredAt\" FROM \"TKWF_FollowEvent\"");
        Assert.Single(stored);
        Assert.EndsWith("Z", stored[0]);
        Assert.Equal(occurred, DateTime.Parse(stored[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
    }

    /// <summary>SQLite DateTime?（可空）UTC 往返：有值 Kind=Utc，null 保持 null。</summary>
    [Fact]
    public async Task BindTestScope_SqliteNullableDateTime_UtcRoundTripsAndNullStaysNull()
    {
        using var _ = this;
        var (_, user) = BindTestScope();
        var subscribed = new DateTime(2026, 12, 26, 3, 4, 5, DateTimeKind.Utc).AddTicks(4567890);

        await user.Use<FollowStateEntityDataService>().EntityCreateAsync(new FollowStateEntity
        {
            ChannelId = "mp-1",
            ExternalUserId = "openid-nullable-utc",
            IsFollowing = true,
            SubscribedAt = subscribed,
            LastEventType = "follow",
            LastEventAt = subscribed,
            LastReceivedAt = subscribed,
        }, CancellationToken.None);

        var readBack = await user.Use<FollowStateEntityDataService>()
            .EntityGetAsync(s => s.ExternalUserId == "openid-nullable-utc", CancellationToken.None);

        Assert.NotNull(readBack);
        Assert.Equal(subscribed, readBack!.SubscribedAt);
        Assert.Equal(DateTimeKind.Utc, readBack.SubscribedAt!.Value.Kind);
        Assert.Null(readBack.UnsubscribedAt);
    }

    /// <summary>NRT 列可空性挂载生效（非空 string → NOT NULL / string? → 可空；DateTime 列 TEXT NVARCHAR(255)）。</summary>
    [Fact]
    public void BindTestScope_NrtNullabilityAndDateTimeColumnType_MountedFromProductionRegistration()
    {
        using var _ = this;
        var (provider, _) = BindTestScope();
        var fsql = provider.GetRequiredService<IFreeSqlCache>().GetOrAdd(SqliteMemoryConn);

        var nullability = fsql.Ado.Query<string>(
            "SELECT name || ':' || \"notnull\" FROM pragma_table_info('TKWF_FollowEvent')");

        // NRT 单源（NrtNullabilityConfigurer）：非空 string → NOT NULL（1）；string? → 可空（0）
        Assert.Contains("ChannelId:1", nullability);
        Assert.Contains("ExternalUserId:1", nullability);
        Assert.Contains("EventType:1", nullability);
        Assert.Contains("DedupeKey:1", nullability);
        Assert.Contains("UnionId:0", nullability);
        Assert.Contains("EventKey:0", nullability);
        Assert.Contains("Source:0", nullability);
        Assert.Contains("MessageId:0", nullability);

        // SQLite DateTime handler FluentApi.MapType(string) → 建 TEXT 列（NVARCHAR(255)）
        var occurredAtType = fsql.Ado.Query<string>(
            "SELECT type FROM pragma_table_info('TKWF_FollowEvent') WHERE name = 'OccurredAt'");
        Assert.Single(occurredAtType);
        Assert.Equal("NVARCHAR(255)", occurredAtType[0]);
    }
}
