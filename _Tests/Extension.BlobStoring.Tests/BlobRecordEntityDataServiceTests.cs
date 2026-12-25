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
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.BlobStoring.Tests;

/// <summary>
/// BlobRecordEntityDataService 测试（A5 Store-debt cleanup 后）——经生产路径（真实 DI + DomainUser +
/// <c>User.Use&lt;BlobRecordEntityDataService&gt;()</c>）覆盖记录 CRUD。
/// </summary>
public class BlobRecordEntityDataServiceTests
{
    private static IFreeSql CreateInMemoryFreeSql()
        => new FreeSql.FreeSqlBuilder()
            .UseConnectionString(FreeSql.DataType.Sqlite, "Data Source=:memory:")
            .UseAutoSyncStructure(true)
            .Build();

    private static (ServiceProvider Provider, DomainUser<TestUserInfo> User) CreateProductionHost()
    {
        var services = new ServiceCollection();
        new BlobStoringExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        services.AddLogging();
        var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<BlobRecordEntity>();
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        services.AddSingleton<IEntityDAC<BlobRecordEntity>, FreeSqlEntityDAC<BlobRecordEntity>>();
        var provider = services.BuildServiceProvider();
        DomainUser<TestUserInfo>.BindScope(provider);
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("user-42", "测试用户") };
        return (provider, user);
    }

    [Fact]
    public async Task SaveAsync_NewRecord_PersistsToDatabase()
    {
        var (_, user) = CreateProductionHost();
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
        var (_, user) = CreateProductionHost();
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
        var (_, user) = CreateProductionHost();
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
        var (_, user) = CreateProductionHost();
        var store = user.Use<BlobRecordEntityDataService>();

        var result = await store.GetEntityByIdAsync(999, ct: TestContext.Current.CancellationToken);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetByNameAsync_ExistingRecord_ReturnsEntity()
    {
        var (_, user) = CreateProductionHost();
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
        var (_, user) = CreateProductionHost();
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
        var (_, user) = CreateProductionHost();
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
    public void BlobRecordEntity_DefaultTimestamps_AreUtc()
    {
        var before = DateTimeOffset.UtcNow;
        var entity = new BlobRecordEntity();
        var after = DateTimeOffset.UtcNow;

        Assert.Equal(TimeSpan.Zero, entity.CreateTime.Offset);
        Assert.Equal(TimeSpan.Zero, entity.UpdateTime.Offset);
        Assert.InRange(entity.CreateTime, before.AddSeconds(-5), after.AddSeconds(5));
        Assert.InRange(entity.UpdateTime, before.AddSeconds(-5), after.AddSeconds(5));
    }

    [Fact]
    public async Task UpsertAsync_Update_KeepsIdAndUpdatesFields()
    {
        var (_, user) = CreateProductionHost();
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

        saved.Name = "keep-v2.pdf";
        saved.Size = 4096;
        saved.UpdateTime = new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
        await service.UpsertAsync(saved, ct: TestContext.Current.CancellationToken);

        var updated = await service.GetEntityByIdAsync(originalId, ct: TestContext.Current.CancellationToken);
        Assert.NotNull(updated);
        Assert.Equal(originalId, updated!.Id);
        Assert.Equal("keep-v2.pdf", updated.Name);
        Assert.Equal(4096, updated.Size);
        Assert.Single(await service.GetListByContentTypeAsync(null, 0, 20, ct: CancellationToken.None));
        // 本用例仅验证更新路径：保留 Id / 字段更新 / 行数不变（不做先删后插）。
        // 不断言时间持久化：FreeSql SQLite 不支持 DateTimeOffset 列（SyncStructure 的 TKWF_BlobRecord 表无 CreateTime/UpdateTime 列，
        // 读回取实体默认值——见 README/指南「SQLite 限定」）；PG/SQL Server 列 DATETIMEOFFSET 语义不变。
        // "Upsert 更新不拷贝 CreateTime / 采用传入 UpdateTime" 由 UpsertAsync 源码路径评审覆盖；UTC 默认值由 T3 锁定。
    }

    [Fact]
    public async Task GetByNameAsync_DuplicateNames_ReturnsOneMatchingRow()
    {
        var (_, user) = CreateProductionHost();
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
        var (_, user) = CreateProductionHost();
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
}
