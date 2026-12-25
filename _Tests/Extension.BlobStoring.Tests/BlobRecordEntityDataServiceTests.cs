using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Core.Hosting;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.BlobStoring.DTOs;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.BlobStoring.Tests;

/// <summary>
/// BlobRecordEntityDataService 测试（A5 Store-debt cleanup 后）——经生产路径（真实 DI + DomainUser +
/// <c>User.Use&lt;BlobRecordEntityDataService&gt;()</c>）覆盖记录 CRUD。
/// <para>v0.5.0（时间列 DateTime UTC 根治）：测试宿主改走框架生产 FreeSql 注册路径
/// <c>UseFreeSqlEntityDAC(DataType.Sqlite, …)</c> + <c>EntityDACRegistration.ApplyRegistrars</c>，
/// 由 <c>RegisterFreeSqlCore</c> 触发 <c>SqliteTypeHandlerRegistrar.EnsureRegistered()</c>（框架级单源
/// SQLite DateTime UTC 处理器）——不再用 raw <c>FreeSqlBuilder</c> + 手工 Singleton 绕过 handler
/// （v0.4.0 「测试绿、生产红」根因，P12）。</para>
/// <para><c>"Data Source=:memory:"</c> 经框架 <c>SqliteMemoryKeeper.NormalizeMemoryConnStr</c> 规范化为
/// <c>%TEMP%\tkwf_mem_&lt;guid&gt;.db</c> 临时文件库（每宿主独立 IFreeSqlCache → 独立 GUID 文件，测试隔离保持；
/// 进程退出清理）；裸 <c>IFreeSql</c> 用于同步结构按框架先例 <c>IFreeSqlCache.GetOrAdd(connStr)</c> 取用。</para>
/// </summary>
public class BlobRecordEntityDataServiceTests
{
    private const string SqliteMemoryConn = "Data Source=:memory:";

    private static (ServiceProvider Provider, DomainUser<TestUserInfo> User, IFreeSql Fsql) CreateProductionHost(
        bool syncSchema = true)
    {
        var cfg = new DomainOptions();
        cfg.UseFreeSqlEntityDAC(FreeSql.DataType.Sqlite, SqliteMemoryConn);

        var services = new ServiceCollection();
        new BlobStoringExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        services.AddLogging();
        EntityDACRegistration.ApplyRegistrars(services, cfg.EntityDACType!, cfg);
        // 对齐框架契约测试先例（FreeSqlDacContractTests.cs）：显式注册测试元数据容器；
        // FreeSql Registrar 不注册 IProjectMetaContext，FreeSqlEntityDAC 可选参数为 null。
        services.AddSingleton<IProjectMetaContext>(new TestMetaContext());

        var provider = services.BuildServiceProvider();
        var fsql = provider.GetRequiredService<IFreeSqlCache>().GetOrAdd(SqliteMemoryConn);
        if (syncSchema)
            fsql.CodeFirst.SyncStructure<BlobRecordEntity>();
        DomainUser<TestUserInfo>.BindScope(provider);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };
        return (provider, user, fsql);
    }

    [Fact]
    public async Task SaveAsync_NewRecord_PersistsToDatabase()
    {
        var (_, user, _) = CreateProductionHost();
        var store = user.Use<BlobRecordEntityDataService>();

        var record = new BlobRecordEntity
        {
            Name = "photo.png",
            Path = "abc123/photo.png",
            ContentType = "image/png",
            Size = 1024,
            UploaderName = "testuser"
        };
        await store.UpsertAsync(record, ct: TestContext.Current.CancellationToken);

        var list = await store.GetListByContentTypeAsync(null, 0, 20, ct: CancellationToken.None);
        Assert.Single(list);
        var saved = list[0];
        Assert.Equal("photo.png", saved.Name);
        Assert.Equal("abc123/photo.png", saved.Path);
        Assert.Equal("image/png", saved.ContentType);
        Assert.Equal(1024, saved.Size);
        Assert.Equal("testuser", saved.UploaderName);
    }

    [Fact]
    public async Task SaveAsync_UpdateExisting_UpdatesRecord()
    {
        var (_, user, _) = CreateProductionHost();
        var store = user.Use<BlobRecordEntityDataService>();

        var record = new BlobRecordEntity
        {
            Name = "doc.pdf",
            Path = "abc/doc.pdf",
            ContentType = "application/pdf",
            Size = 2048
        };
        await store.UpsertAsync(record, ct: TestContext.Current.CancellationToken);

        var saved = (await store.GetListByContentTypeAsync(null, 0, 20, ct: CancellationToken.None))[0];
        var originalId = saved.Id;
        saved.Size = 4096;
        await store.UpsertAsync(saved, ct: TestContext.Current.CancellationToken);

        var list = await store.GetListByContentTypeAsync(null, 0, 20, ct: CancellationToken.None);
        Assert.Single(list);
        var updated = list[0];
        Assert.Equal(originalId, updated.Id);
        Assert.Equal(4096, updated.Size);
    }

    [Fact]
    public async Task GetAsync_ExistingRecord_ReturnsEntity()
    {
        var (_, user, _) = CreateProductionHost();
        var store = user.Use<BlobRecordEntityDataService>();

        var record = new BlobRecordEntity
        {
            Name = "video.mp4",
            Path = "def/video.mp4",
            ContentType = "video/mp4",
            Size = 1048576
        };
        await store.UpsertAsync(record, ct: TestContext.Current.CancellationToken);
        var id = (await store.GetListByContentTypeAsync(null, 0, 20, ct: CancellationToken.None))[0].Id;

        var result = await store.GetEntityByIdAsync(id, ct: TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("video.mp4", result!.Name);
        Assert.Equal("video/mp4", result.ContentType);
    }

    [Fact]
    public async Task GetAsync_NonExistent_ReturnsNull()
    {
        var (_, user, _) = CreateProductionHost();
        var store = user.Use<BlobRecordEntityDataService>();

        var result = await store.GetEntityByIdAsync(999, ct: TestContext.Current.CancellationToken);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetByNameAsync_ExistingRecord_ReturnsEntity()
    {
        var (_, user, _) = CreateProductionHost();
        var store = user.Use<BlobRecordEntityDataService>();

        await store.UpsertAsync(new BlobRecordEntity
        {
            Name = "image.jpg",
            Path = "ghi/image.jpg",
            ContentType = "image/jpeg"
        }, ct: TestContext.Current.CancellationToken);

        var result = await store.GetByNameAsync("image.jpg", ct: TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("image.jpg", result!.Name);
    }

    [Fact]
    public async Task GetListAsync_MultipleRecords_ReturnsAll()
    {
        var (_, user, _) = CreateProductionHost();
        var store = user.Use<BlobRecordEntityDataService>();

        await store.UpsertAsync(new BlobRecordEntity { Name = "a.txt", Path = "a/a.txt", ContentType = "text/plain" }, ct: TestContext.Current.CancellationToken);
        await store.UpsertAsync(new BlobRecordEntity { Name = "b.png", Path = "b/b.png", ContentType = "image/png" }, ct: TestContext.Current.CancellationToken);
        await store.UpsertAsync(new BlobRecordEntity { Name = "c.pdf", Path = "c/c.pdf", ContentType = "application/pdf" }, ct: TestContext.Current.CancellationToken);

        var list = await store.GetListByContentTypeAsync(null, 0, 20, ct: TestContext.Current.CancellationToken);

        Assert.Equal(3, list.Count);
    }

    [Fact]
    public void Use_BlobRecordDataService_ResolvesInstance()
    {
        var (_, user, _) = CreateProductionHost();
        var s1 = user.Use<BlobRecordEntityDataService>();
        var s2 = user.Use<BlobRecordEntityDataService>();

        Assert.NotNull(s1);
        Assert.NotNull(s2);
    }

    [Fact]
    public void BlobRecordEntityDataService_IsPublic_WithPublicMetadataMethods()
    {
        // v0.4.0 公开面：消费方外部程序集可经 User.Use<BlobRecordEntityDataService>() 直组（无 Store、无 [GenerateController] 端点暴露）
        var type = typeof(BlobRecordEntityDataService);
        Assert.True(type.IsPublic);
        foreach (var name in new[]
        {
            nameof(BlobRecordEntityDataService.GetEntityByIdAsync),
            nameof(BlobRecordEntityDataService.GetByNameAsync),
            nameof(BlobRecordEntityDataService.GetListByContentTypeAsync),
            nameof(BlobRecordEntityDataService.UpsertAsync),
            nameof(BlobRecordEntityDataService.DeleteByIdAsync),
            nameof(BlobRecordEntityDataService.AdminDeleteAsync)
        })
        {
            var method = type.GetMethod(name);
            Assert.NotNull(method);
            Assert.True(method!.IsPublic, $"{name} 应为 public");
        }
    }

    [Fact]
    public void BlobRecordEntity_Tags_HasUnboundedMaxLength()
    {
        var prop = typeof(BlobRecordEntity).GetProperty(nameof(BlobRecordEntity.Tags));
        Assert.NotNull(prop);
        var attr = prop!.GetCustomAttribute<MaxLengthAttribute>();
        Assert.NotNull(attr);
        Assert.Equal(-1, attr!.Length);
    }

    [Fact]
    public void BlobRecordEntity_TableName_IsTKWFBlobRecord()
    {
        var attr = typeof(BlobRecordEntity).GetCustomAttribute<TableAttribute>();
        Assert.NotNull(attr);
        Assert.Equal("TKWF_BlobRecord", attr!.Name);
    }

    [Fact]
    public void BlobRecordEntity_TimeProperties_AreDateTimeUtc()
    {
        // v0.5.0 双向回归锁：实体与 SG1 DTO 时间属性均为 DateTime（防回退 DateTimeOffset）
        foreach (var type in new[] { typeof(BlobRecordEntity), typeof(BlobRecordEntityDto) })
        {
            foreach (var name in new[] { nameof(BlobRecordEntity.CreateTime), nameof(BlobRecordEntity.UpdateTime) })
            {
                var prop = type.GetProperty(name);
                Assert.NotNull(prop);
                Assert.Equal(typeof(DateTime), prop!.PropertyType);
            }
        }
    }

    [Fact]
    public void BlobRecordEntity_DefaultTimestamps_AreUtc()
    {
        var before = DateTime.UtcNow;
        var entity = new BlobRecordEntity();
        var after = DateTime.UtcNow;

        Assert.Equal(DateTimeKind.Utc, entity.CreateTime.Kind);
        Assert.Equal(DateTimeKind.Utc, entity.UpdateTime.Kind);
        Assert.InRange(entity.CreateTime, before.AddSeconds(-5), after.AddSeconds(5));
        Assert.InRange(entity.UpdateTime, before.AddSeconds(-5), after.AddSeconds(5));
    }

    [Fact]
    public void SqliteSchema_IncludesCreateTimeUpdateTimeColumnsAsText()
    {
        // 锁定 v0.4.0「SQLite 静默不建时间列」缺陷：生产注册路径经框架 handler MapType(string) 建 NVARCHAR(255)
        var (_, _, fsql) = CreateProductionHost();
        var cols = fsql.Ado.Query<string>(
            "SELECT name || ':' || type FROM pragma_table_info('TKWF_BlobRecord')");
        Assert.Contains("CreateTime:NVARCHAR(255)", cols);
        Assert.Contains("UpdateTime:NVARCHAR(255)", cols);
    }

    [Fact]
    public async Task InsertAsync_PersistsCreateTimeUpdateTime_UtcRoundTrip()
    {
        var (provider, user, _) = CreateProductionHost();
        var dac = provider.GetRequiredService<IEntityDAC<BlobRecordEntity>>();
        var createTime = new DateTime(2026, 10, 11, 9, 15, 0, DateTimeKind.Utc).AddTicks(3456789);
        var updateTime = new DateTime(2026, 10, 12, 16, 45, 0, DateTimeKind.Utc).AddTicks(9876543);

        var inserted = await dac.InsertAsync(new BlobRecordEntity
        {
            Name = "insert-times.bin",
            Path = "i/insert-times.bin",
            ContentType = "application/octet-stream",
            CreateTime = createTime,
            UpdateTime = updateTime
        }, ct: TestContext.Current.CancellationToken);

        var readBack = await user.Use<BlobRecordEntityDataService>()
            .GetEntityByIdAsync(inserted.Id, ct: TestContext.Current.CancellationToken);
        Assert.NotNull(readBack);
        Assert.Equal(createTime, readBack!.CreateTime);
        Assert.Equal(DateTimeKind.Utc, readBack.CreateTime.Kind);
        Assert.Equal(updateTime, readBack.UpdateTime);
        Assert.Equal(DateTimeKind.Utc, readBack.UpdateTime.Kind);
    }

    [Fact]
    public async Task UpsertAsync_NewRecord_PersistsExplicitUtcTimes()
    {
        var (_, user, _) = CreateProductionHost();
        var service = user.Use<BlobRecordEntityDataService>();
        var createTime = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc).AddTicks(1234567);
        var updateTime = new DateTime(2026, 9, 2, 8, 30, 0, DateTimeKind.Utc).AddTicks(7654321);

        await service.UpsertAsync(new BlobRecordEntity
        {
            Name = "times.txt",
            Path = "t/times.txt",
            ContentType = "text/plain",
            CreateTime = createTime,
            UpdateTime = updateTime
        }, ct: TestContext.Current.CancellationToken);

        var saved = await service.GetByNameAsync("times.txt", ct: TestContext.Current.CancellationToken);
        Assert.NotNull(saved);
        Assert.Equal(createTime, saved!.CreateTime);
        Assert.Equal(DateTimeKind.Utc, saved.CreateTime.Kind);
        Assert.Equal(updateTime, saved.UpdateTime);
        Assert.Equal(DateTimeKind.Utc, saved.UpdateTime.Kind);
    }

    [Fact]
    public async Task UpsertAsync_Update_KeepsIdAndUpdatesFields()
    {
        var (_, user, _) = CreateProductionHost();
        var service = user.Use<BlobRecordEntityDataService>();

        await service.UpsertAsync(new BlobRecordEntity
        {
            Name = "keep.pdf",
            Path = "keep/keep.pdf",
            ContentType = "application/pdf",
            Size = 2048
        }, ct: TestContext.Current.CancellationToken);

        var saved = (await service.GetListByContentTypeAsync(null, 0, 20, ct: CancellationToken.None))[0];
        var originalId = saved.Id;
        var originalCreateTime = saved.CreateTime;

        saved.Name = "keep-v2.pdf";
        saved.Size = 4096;
        var expectedUpdateTime = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234567);
        saved.UpdateTime = expectedUpdateTime;
        await service.UpsertAsync(saved, ct: TestContext.Current.CancellationToken);

        var updated = await service.GetEntityByIdAsync(originalId, ct: TestContext.Current.CancellationToken);
        Assert.NotNull(updated);
        Assert.Equal(originalId, updated!.Id);
        Assert.Equal("keep-v2.pdf", updated.Name);
        Assert.Equal(4096, updated.Size);
        Assert.Equal(originalCreateTime, updated.CreateTime);
        Assert.Equal(expectedUpdateTime, updated.UpdateTime);
        Assert.Equal(DateTimeKind.Utc, updated.UpdateTime.Kind);
        Assert.Single(await service.GetListByContentTypeAsync(null, 0, 20, ct: CancellationToken.None));
    }

    [Fact]
    public async Task SyncStructure_ExistingSqliteTableWithoutTimeColumns_AddsColumnsAndPersistsTime()
    {
        // 升级路径：v0.4.0 SQLite 旧表无 CreateTime/UpdateTime 列 + 已有 1 行 → SyncStructure 补列成功且可读回时间
        var (_, user, fsql) = CreateProductionHost(syncSchema: false);
        fsql.Ado.ExecuteNonQuery(
            "CREATE TABLE \"TKWF_BlobRecord\" (" +
            "\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_TKWF_BlobRecord\" PRIMARY KEY AUTOINCREMENT, " +
            "\"Name\" TEXT NOT NULL, \"Path\" TEXT NOT NULL, \"ContentType\" TEXT NULL, " +
            "\"Size\" INTEGER NOT NULL, \"Tags\" TEXT NULL, \"UploaderName\" TEXT NULL)");
        fsql.Ado.ExecuteNonQuery("INSERT INTO \"TKWF_BlobRecord\" (\"Name\", \"Path\", \"Size\") VALUES ('legacy.bin', 'legacy/legacy.bin', 7)");

        fsql.CodeFirst.SyncStructure<BlobRecordEntity>();

        var cols = fsql.Ado.Query<string>("SELECT name || ':' || type FROM pragma_table_info('TKWF_BlobRecord')");
        Assert.Contains("CreateTime:NVARCHAR(255)", cols);
        Assert.Contains("UpdateTime:NVARCHAR(255)", cols);

        var service = user.Use<BlobRecordEntityDataService>();
        var legacy = await service.GetByNameAsync("legacy.bin", ct: TestContext.Current.CancellationToken);
        Assert.NotNull(legacy);
        // 实测旧行补列后时间读出 default(DateTime)（0001-01-01，Kind=Unspecified）——
        // 非真实创建时间，文档明示不回溯；新写入时间则按 UTC 精确往返。
        Assert.Equal(default(DateTime), legacy.CreateTime);
        Assert.Equal(DateTimeKind.Unspecified, legacy.CreateTime.Kind);
        Assert.Equal(default(DateTime), legacy.UpdateTime);
        var newTime = new DateTime(2030, 3, 4, 5, 6, 7, DateTimeKind.Utc).AddTicks(8912345);
        legacy!.UpdateTime = newTime;
        await service.UpsertAsync(legacy, ct: TestContext.Current.CancellationToken);
        var reread = await service.GetEntityByIdAsync(legacy.Id, ct: TestContext.Current.CancellationToken);
        Assert.NotNull(reread);
        Assert.Equal(newTime, reread!.UpdateTime);
        Assert.Equal(DateTimeKind.Utc, reread.UpdateTime.Kind);
    }

    [Fact]
    public async Task GetByNameAsync_DuplicateNames_ReturnsOneMatchingRow()
    {
        var (_, user, _) = CreateProductionHost();
        var service = user.Use<BlobRecordEntityDataService>();

        await service.UpsertAsync(new BlobRecordEntity
        {
            Name = "dup.txt",
            Path = "aaa/dup.txt",
            ContentType = "text/plain"
        }, ct: TestContext.Current.CancellationToken);
        await service.UpsertAsync(new BlobRecordEntity
        {
            Name = "dup.txt",
            Path = "bbb/dup.txt",
            ContentType = "text/plain"
        }, ct: TestContext.Current.CancellationToken);

        var result = await service.GetByNameAsync("dup.txt", ct: TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("dup.txt", result!.Name);
    }

    [Fact]
    public async Task UpsertAsync_LongTags_RoundTrips()
    {
        var (_, user, _) = CreateProductionHost();
        var service = user.Use<BlobRecordEntityDataService>();
        var tags = "[\"" + new string('x', 1024) + "\"]";

        await service.UpsertAsync(new BlobRecordEntity
        {
            Name = "longtags.txt",
            Path = "lt/longtags.txt",
            Tags = tags
        }, ct: TestContext.Current.CancellationToken);

        var saved = await service.GetByNameAsync("longtags.txt", ct: TestContext.Current.CancellationToken);

        Assert.NotNull(saved);
        Assert.Equal(tags, saved!.Tags);
    }

    [Fact]
    public async Task ManualProductionSqliteDdl_AddsNullableTimeColumns_AndOldRowsReadDefaultUnspecified()
    {
        // 生产宿主（IsDevelopment=false）无结构同步：按适配通知手工补两列（可空 NVARCHAR(255)、无 DEFAULT，
        // 与框架生产建表 / SyncStructure 自动补列 schema 一致）；旧行读回 default(DateTime)/Kind=Unspecified，
        // 新写入按 UTC 精确往返。锁定「NOT NULL DEFAULT '0001-01-01 00:00:00' 会读成 Kind=Utc」的分叉。
        var (_, user, fsql) = CreateProductionHost(syncSchema: false);
        fsql.Ado.ExecuteNonQuery(
            "CREATE TABLE \"TKWF_BlobRecord\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_TKWF_BlobRecord\" PRIMARY KEY AUTOINCREMENT, " +
            "\"Name\" TEXT NOT NULL, \"Path\" TEXT NOT NULL, \"ContentType\" TEXT NULL, \"Size\" INTEGER NOT NULL, " +
            "\"Tags\" TEXT NULL, \"UploaderName\" TEXT NULL)");
        fsql.Ado.ExecuteNonQuery("INSERT INTO \"TKWF_BlobRecord\" (\"Name\", \"Path\", \"Size\") VALUES ('legacy.bin', 'legacy/legacy.bin', 7)");
        fsql.Ado.ExecuteNonQuery("ALTER TABLE \"TKWF_BlobRecord\" ADD COLUMN \"CreateTime\" NVARCHAR(255)");
        fsql.Ado.ExecuteNonQuery("ALTER TABLE \"TKWF_BlobRecord\" ADD COLUMN \"UpdateTime\" NVARCHAR(255)");

        var cols = fsql.Ado.Query<string>(
            "SELECT name || ':' || type || ':nn=' || \"notnull\" || ':dflt=' || COALESCE(dflt_value,'<null>') FROM pragma_table_info('TKWF_BlobRecord')");
        Assert.Contains("CreateTime:NVARCHAR(255):nn=0:dflt=<null>", cols);
        Assert.Contains("UpdateTime:NVARCHAR(255):nn=0:dflt=<null>", cols);

        var service = user.Use<BlobRecordEntityDataService>();
        var legacy = await service.GetByNameAsync("legacy.bin", ct: TestContext.Current.CancellationToken);
        Assert.NotNull(legacy);
        Assert.Equal(default(DateTime), legacy!.CreateTime);
        Assert.Equal(DateTimeKind.Unspecified, legacy.CreateTime.Kind);
        Assert.Equal(default(DateTime), legacy.UpdateTime);

        var newTime = new DateTime(2030, 6, 7, 8, 9, 10, DateTimeKind.Utc).AddTicks(2345678);
        legacy.UpdateTime = newTime;
        await service.UpsertAsync(legacy, ct: TestContext.Current.CancellationToken);
        var reread = await service.GetEntityByIdAsync(legacy.Id, ct: TestContext.Current.CancellationToken);
        Assert.NotNull(reread);
        Assert.Equal(newTime, reread!.UpdateTime);
        Assert.Equal(DateTimeKind.Utc, reread.UpdateTime.Kind);
    }
}
