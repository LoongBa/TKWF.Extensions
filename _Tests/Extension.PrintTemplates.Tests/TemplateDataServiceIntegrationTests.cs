using System;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.PrintTemplates.Tests;

/// <summary>
/// PrintTemplates DataService 集成测试（WP4 Store 红线清理后——走生产路径）——
/// 使用 SQLite 内存库验证真实 CRUD / 版本查询 / Active 查询 / 版本倒序列表。
/// <para>生产路径：真实 DI + <c>DomainUser{TUserInfo}</c> BindScope → <c>User.Use&lt;PrintTemplateEntityDataService&gt;() + User.Use&lt;PrintTemplateVersionEntityDataService&gt;()</c>
/// AOP 路径解析（AddConstructibleService 接口守卫工厂）；两个 DataService（SG1/xCodeGen 生成，
/// FreeSqlEntityDAC + UnitOfWorkManager 驱动）委托持久化——数据访问红线不直接注入 IFreeSql。</para>
/// <para>存储层异常传播（审计关键，不静默）：唯一约束冲突（同 TemplateId+Version 并发直插）显式抛异常——"并发发布败者"语义（C1）。</para>
/// </summary>
public class TemplateDataServiceIntegrationTests
{
    /// <summary>同步建宿主 + AOP 解析两个 DataService（BindScope 必须发生在测试自身上下文，禁 async helper）。</summary>
    private static (PrintTemplateEntityDataService Templates, PrintTemplateVersionEntityDataService Versions) CreateStore()
    {
        var (provider, user) = TemplateTestSupport.CreateProductionHost();
        return (user.Use<PrintTemplateEntityDataService>(), user.Use<PrintTemplateVersionEntityDataService>());
    }

    [Fact]
    public async Task GetByKeyAsync_Exists_ReturnsTemplate()
    {
        var (templates, versions) = CreateStore();

        var template = new PrintTemplateEntity { Key = "Invoice.Standard", Name = "标准发票", Description = "测试模板" };
        await templates.UpsertByKeyAsync(template, ct: TestContext.Current.CancellationToken);

        var result = await templates.GetByKeyAsync("Invoice.Standard", ct: TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("Invoice.Standard", result!.Key);
        Assert.Equal("标准发票", result.Name);
        Assert.Equal("测试模板", result.Description);
    }

    [Fact]
    public async Task GetByKeyAsync_NotExists_ReturnsNull()
    {
        var (templates, versions) = CreateStore();

        var result = await templates.GetByKeyAsync("No.Such.Key", ct: TestContext.Current.CancellationToken);

        Assert.Null(result);
    }

    [Fact]
    public async Task UpsertTemplateAsync_InsertsNewTemplate()
    {
        var (templates, versions) = CreateStore();

        await templates.UpsertByKeyAsync(new PrintTemplateEntity { Key = "k1", Name = "n1" }, ct: TestContext.Current.CancellationToken);

        var saved = await templates.GetByKeyAsync("k1", CancellationToken.None);
        Assert.NotNull(saved);
    }

    [Fact]
    public async Task GetVersionAsync_Exists_ReturnsVersion()
    {
        var (templates, versions) = CreateStore();

        var template = new PrintTemplateEntity { Key = "k", Name = "n" };
        await templates.UpsertByKeyAsync(template, ct: TestContext.Current.CancellationToken);
        var savedTemplate = await templates.GetByKeyAsync("k", ct: TestContext.Current.CancellationToken);

        var version = new PrintTemplateVersionEntity
        {
            TemplateId = savedTemplate!.Id,
            Version = "1.0.0",
            Content = "Hello {{ model.Name }}",
            Status = PrintTemplateVersionStatus.Active
        };
        await versions.UpsertVersionAsync(version, ct: TestContext.Current.CancellationToken);

        var result = await versions.GetByTemplateAndVersionAsync(savedTemplate.Id, "1.0.0", ct: TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("1.0.0", result!.Version);
        Assert.Equal("Hello {{ model.Name }}", result.Content);
        Assert.Equal(PrintTemplateVersionStatus.Active, result.Status);
    }

    [Fact]
    public async Task GetActiveVersionAsync_Exists_ReturnsActiveVersion()
    {
        var (templates, versions) = CreateStore();

        var template = new PrintTemplateEntity { Key = "k", Name = "n" };
        await templates.UpsertByKeyAsync(template, ct: TestContext.Current.CancellationToken);
        var savedTemplate = await templates.GetByKeyAsync("k", ct: TestContext.Current.CancellationToken);

        await versions.UpsertVersionAsync(new PrintTemplateVersionEntity
        {
            TemplateId = savedTemplate!.Id,
            Version = "1.0.0",
            Content = "archived",
            Status = PrintTemplateVersionStatus.Archived
        }, ct: TestContext.Current.CancellationToken);
        await versions.UpsertVersionAsync(new PrintTemplateVersionEntity
        {
            TemplateId = savedTemplate.Id,
            Version = "1.1.0",
            Content = "active",
            Status = PrintTemplateVersionStatus.Active
        }, ct: TestContext.Current.CancellationToken);

        var result = await versions.GetActiveByTemplateAsync(savedTemplate.Id, ct: TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("1.1.0", result!.Version);
        Assert.Equal("active", result.Content);
        Assert.Equal(PrintTemplateVersionStatus.Active, result.Status);
    }

    [Fact]
    public async Task ListVersionsAsync_ReturnsVersions()
    {
        var (templates, versions) = CreateStore();

        var template = new PrintTemplateEntity { Key = "k", Name = "n" };
        await templates.UpsertByKeyAsync(template, ct: TestContext.Current.CancellationToken);
        var savedTemplate = await templates.GetByKeyAsync("k", ct: TestContext.Current.CancellationToken);

        await versions.UpsertVersionAsync(new PrintTemplateVersionEntity { TemplateId = savedTemplate!.Id, Version = "1.1.0", Content = "c1" }, ct: TestContext.Current.CancellationToken);
        await versions.UpsertVersionAsync(new PrintTemplateVersionEntity { TemplateId = savedTemplate.Id, Version = "1.0.0", Content = "c0" }, ct: TestContext.Current.CancellationToken);
        await versions.UpsertVersionAsync(new PrintTemplateVersionEntity { TemplateId = savedTemplate.Id, Version = "1.2.0", Content = "c2" }, ct: TestContext.Current.CancellationToken);

        var result = await versions.ListVersionsByTemplateAsync(savedTemplate.Id, ct: TestContext.Current.CancellationToken);

        Assert.Equal(3, result.Count);
        // OrderByDescending(Version)：按版本号倒序
        Assert.Equal("1.2.0", result[0].Version);
        Assert.Equal("1.1.0", result[1].Version);
        Assert.Equal("1.0.0", result[2].Version);
    }

    [Fact]
    public async Task UpsertVersionAsync_InsertsNewVersion()
    {
        var (templates, versions) = CreateStore();

        var template = new PrintTemplateEntity { Key = "k", Name = "n" };
        await templates.UpsertByKeyAsync(template, ct: TestContext.Current.CancellationToken);
        var savedTemplate = await templates.GetByKeyAsync("k", ct: TestContext.Current.CancellationToken);

        await versions.UpsertVersionAsync(new PrintTemplateVersionEntity
        {
            TemplateId = savedTemplate!.Id,
            Version = "1.0.0",
            Content = "content",
            Status = PrintTemplateVersionStatus.Draft
        }, ct: TestContext.Current.CancellationToken);

        var versionRows = await versions.ListVersionsByTemplateAsync(savedTemplate.Id, CancellationToken.None);
        Assert.Single(versionRows);
        Assert.Equal(savedTemplate.Id, versionRows[0].TemplateId);
        Assert.Equal("1.0.0", versionRows[0].Version);
        Assert.Equal("content", versionRows[0].Content);
    }

    // ── 异常传播（审计关键，不静默）──

    /// <summary>
    /// 唯一约束冲突（同 TemplateId+Version 并发直插）→ 数据库约束异常显式向上传播，不被吞掉（C1）。
    /// <para>模拟并发：绕过 Store 的"先查后插/更"预检，直接对已占用键再次 DataService Create——
    /// 等价于并发发布双方都过了预检后败者直插，命中 <c>TKWFIX_Ptv_Template_Version</c> 唯一索引。</para>
    /// </summary>
    [Fact]
    public async Task UpsertVersionAsync_DuplicateTemplateVersion_ThrowsNotSwallowed()
    {
        var (provider, user) = TemplateTestSupport.CreateProductionHost();
        var templates = user.Use<PrintTemplateEntityDataService>();
        var versions = user.Use<PrintTemplateVersionEntityDataService>();

        var template = new PrintTemplateEntity { Key = "k", Name = "n" };
        await templates.UpsertByKeyAsync(template, ct: TestContext.Current.CancellationToken);
        var savedTemplate = await templates.GetByKeyAsync("k", ct: TestContext.Current.CancellationToken);

        // 首次创建 1.0.0
        await versions.UpsertVersionAsync(new PrintTemplateVersionEntity
        {
            TemplateId = savedTemplate!.Id,
            Version = "1.0.0",
            Content = "v1"
        }, ct: TestContext.Current.CancellationToken);

        // 并发败者直插同键 → 唯一约束异常必须向上传播（不吞）
        var dupDataService = new PrintTemplateVersionEntityDataService(
            user, new FreeSqlEntityDAC<PrintTemplateVersionEntity>(new UnitOfWorkManager(
                provider.GetRequiredService<IFreeSql>()), new DomainScopeConcurrencyGuard()));
        var ex = await Record.ExceptionAsync(() => dupDataService.EntityCreateAsync(new PrintTemplateVersionEntity
        {
            TemplateId = savedTemplate.Id,
            Version = "1.0.0",
            Content = "v2"
        }, ct: TestContext.Current.CancellationToken));

        // 异常显式暴露（审计关键资产，存储层错误不得静默）
        Assert.NotNull(ex);
        var versionRows = await versions.ListVersionsByTemplateAsync(savedTemplate.Id, CancellationToken.None);
        Assert.Single(versionRows);
    }
}

