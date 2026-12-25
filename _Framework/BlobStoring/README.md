# TKWF.Ext.BlobStoring 二进制存储扩展技术规范

**状态**: 核心业务扩展 (Core Business Extension) | **版本**: V0.5.0（时间列 `DateTime`（UTC）根治：SQLite/PostgreSQL 兼容、DTO `DateTime`、存量 DDL；技术债 D-002 闭环）+ 历史 V0.4.0（遗留项收口：`IsEnabled` 删除 → `BlobStoring.Abstractions` v0.2.0；`Tags` 无界列；`BlobRecordEntityDataService` 公开化）/ V0.3.1（安全修复）/ V0.3.0（领域自治整合）/ V0.2.x / V0.1.0 | **框架**: .NET 10

**核心约束**: 本地文件系统 Blob 存储、FreeSql 元数据持久化（SG1 DataService 直组，无 Store 层）、文件存储异常静默、SG1 声明式实体、不引入外部存储 SDK

---

## 一、需求分析 (Demand Analysis)

在领域驱动设计 (DDD) 的应用层中，常需对二进制大对象（图片、文档、视频、附件）进行上传/下载管理，同时持久化其元数据。

- **存储耦合**：文件上传直接依赖特定存储 SDK（Azure Blob / AWS S3 / MinIO），扩展无法做到存储方式无关。

- **记录缺失**：文件上传后无元数据记录，无法审计上传历史、按名称/内容类型检索。

- **配置割裂**：存储根目录散落在代码中，无法通过 `appsettings.json` 统一管理。

- **异常阻塞**：文件读写失败时抛出异常，阻塞业务调用（本地文件存储路径采用异常静默降级；元数据 DataService 则保留异常传播，语义见 §二.2）。

---

## 二、设计原理 (Design Principles)

本扩展采用 **"存储抽象 + SG1 声明式元数据实体 + 本地文件系统实现 + 文件存储异常静默"** 架构。

### 1. 结构分层

- **存储抽象 (`IBlobStorageService`)**：定义上传/下载/删除/存在性检查操作（`BlobStoring.Abstractions` 契约包）。扩展提供本地文件系统默认实现。

- **本地实现 (`LocalStorageService`)**：使用 `System.IO.File` / `System.IO.Directory` 在 RootPath 下读写文件，自定义子目录按 Guid 隔离，避免文件名冲突。下载直接返回 `FileStream` 流式读取（V0.2.0，大文件不占内存），调用方负责释放。文件读写失败异常静默处理（不阻塞业务）。

- **元数据（`public` `BlobRecordEntityDataService`）**：SG1 自动生成的 DataService（`DomainDataServiceBase<BlobRecordEntity, BlobRecordEntityDto>`，`hasSoftDelete:false`；**v0.4.0 起 `public partial class`**，公开方法见 §三.3，无 `[GenerateController]`/无 REST/GraphQL 端点暴露）。**A5 Store-debt cleanup 起无 Store 层**——v0.3.1 曾公开的 `IBlobRecordStore`（及内部实现 `BlobRecordStore`）已删除；消费方在领域服务内经 `User.Use<BlobRecordEntityDataService>()` 直组（不注入 `IEntityDAC<T>`/ORM，遵循数据访问红线）。业务方法见 §三.3；旧 Store 方法迁移映射见适配通知。

- **声明式实体 (`BlobRecordEntity`)**：SG1 化实体，`partial class` + `[DomainGenerateCode]`，FreeSql `[Column]` 特性；表名 `TKWF_BlobRecord`（`[Table("TKWF_BlobRecord")]`）。`Tags` 为无界内容列（`[MaxLength(-1)]`）；`CreateTime`/`UpdateTime` 为 `DateTime`（UTC，默认 `DateTime.UtcNow`；V0.5.0 根治，对齐 Tagging/FileManagement 先例）。

### 2. 安全语义

- **文件存储异常静默**：文件读写 / 删除 / 存在性检查失败时记录 Warning 日志并返回 `null`/`false`（不阻塞业务调用）；例外：`content == null` 抛 `ArgumentNullException`，路径/文件名防穿越校验失败抛 `ArgumentException`（fail-closed，try 块外不落静默 catch）。
- **元数据异常语义**：`BlobRecordEntityDataService` 为标准 SG1 DataService，**不吞异常**——数据库/唯一约束等异常自然向上传播给调用方（需静默由调用方自行 try/catch）。
- **注册形态**：`IBlobStorageService`（`Abstractions` 契约非 `IDomainService`——**接线型基础设施**，纯文件系统无用户上下文依赖）保持 `TryAddScoped` 普通 DI——消费方自定义实现优先，扩展默认实现不覆盖消费方；元数据 `BlobRecordEntityDataService` 由 SG1 自动注册（不手写注册、无 Store 接口门面）。
- **启用通道**：消费方 `[TKWFEnabledExtension]` 白名单 + `registry.Enable("BlobStoring")`（发现≠启用）；Options 仅 `RootPath`（不提供启用开关）。
- **Scoped 生命周期**：`IBlobStorageService` Scoped；DataService 随领域作用域按请求创建。

### 3. 与主框架的关系

- 本扩展提供 `LocalStorageService` + `BlobRecordEntity`（SG1 声明式实体/DataService）+ `BlobStoringExtensionInitializer` 注册。
- 消费方通过 `IBlobStorageService` 上传下载文件、经 `User.Use<BlobRecordEntityDataService>()` 管理元数据，无需关心存储细节。
- V0.1.0 不引入 Azure/S3 SDK——后续版本可平滑替换存储后端（接口不变）。

---

## 三、使用说明 (Usage Guide)

### 1. 宿主集成 (Hosting)

消费方引用 `TKWF.Ext.BlobStoring` 包，扩展经 `[TKWFExtension]` 被 SG1 自动发现；**V4.9.85 起发现不自动启用**——消费方须在领域初始化器上声明 `[TKWFEnabledExtension]` 白名单 + `registry.Enable("BlobStoring")`，三钩子才接线：

```csharp
// 消费方 .csproj
<ProjectReference Include="..\Framework\BlobStoring\TKWF.Ext.BlobStoring.csproj" />

// 消费方领域初始化器
using TKWF.Ext.BlobStoring;

[TKWFEnabledExtension(typeof(BlobStoringExtensionInitializer<>))]
public class MyDomainInitializer : DomainHostInitializerBase<MyUserInfo>
{
    // ...
}
```

自动注册：`IBlobStorageService`（默认 `LocalStorageService`，**接线型** TryAddScoped 普通 DI）+ `BlobRecordEntityDataService`（SG1 自动注册，消费方经 `User.Use<BlobRecordEntityDataService>()` 直组；无 Store 契约）。Options 绑定 `TKWF:BlobStoring` 节（仅 `RootPath`）。

### 2. 上传 / 下载 / 删除

```csharp
// 注入 IBlobStorageService
public class FileService(IBlobStorageService blobStorage)
{
    public async Task<BlobInfo> UploadAsync(Stream stream, string fileName, string contentType)
    {
        // 上传成功返回元数据（Name / Path / ContentType / Size），Path 可直接用于后续下载/删除
        return await blobStorage.UploadAsync(fileName, stream, contentType);
    }

    public async Task<Stream?> DownloadAsync(string blobPath)
    {
        return await blobStorage.DownloadAsync(blobPath); // 不存在返回 null
    }

    public async Task<bool> DeleteAsync(string blobPath)
    {
        return await blobStorage.DeleteAsync(blobPath);
    }

    public async Task<bool> ExistsAsync(string blobPath)
    {
        return await blobStorage.ExistsAsync(blobPath);
    }
}
```

### 3. 元数据记录

`BlobRecordEntity` 与文件存储独立——元数据经 SG1 生成的 `BlobRecordEntityDataService` 读写（**无 Store 契约**，`IBlobRecordStore` 已删除）。在领域服务（`DomainServiceBase`）内懒加载：

```csharp
public class BlobMetadataService : DomainServiceBase
{
    public BlobMetadataService(IDomainUser user) : base(user) { }

    private BlobRecordEntityDataService? _blobRecords;
    private BlobRecordEntityDataService BlobRecords => _blobRecords ??= User.Use<BlobRecordEntityDataService>();

    // Upsert：Id=0 插入 / Id>0 更新（保留自增 Id 与 CreateTime，不做先删后插）
    public Task SaveRecordAsync(BlobRecordEntity record, CancellationToken ct = default)
        => BlobRecords.UpsertAsync(record, ct);

    // 按主键 Id 查询
    public Task<BlobRecordEntity?> GetAsync(long id, CancellationToken ct = default)
        => BlobRecords.GetEntityByIdAsync(id, ct);

    // 按名称查询单条——Name 非唯一（Path 以 {guid} 隔离支持同名多行）；命中多行仅返回一条、不保证确定
    public Task<BlobRecordEntity?> GetByNameAsync(string name, CancellationToken ct = default)
        => BlobRecords.GetByNameAsync(name, ct);

    // 按内容类型过滤 + 分页（Id 倒序；contentType=null 时返回全部）
    public Task<List<BlobRecordEntity>> GetListAsync(
        string? contentType, int skip = 0, int take = 20, CancellationToken ct = default)
        => BlobRecords.GetListByContentTypeAsync(contentType, skip, take, ct);

    // 按 Id 物理删除
    public Task DeleteAsync(long id, CancellationToken ct = default)
        => BlobRecords.DeleteByIdAsync(id, ct);
}
```

> 元数据读写异常向上传播（DataService 不静默）；`IEntityDAC<BlobRecordEntity>` 需由消费方注册（`UseFreeSqlEntityDAC()`）；与 Blob 文件存储（`IBlobStorageService`）互不依赖。

### 4. 配置选项

通过 `appsettings.json` 配置：

```json
{
  "TKWF": {
    "BlobStoring": {
      "RootPath": "./blobs"
    }
  }
}
```

| 配置项 | 类型 | 默认值 | 说明 |
|---|---|---|---|
| `TKWF:BlobStoring:RootPath` | string | `./blobs` | Blob 存储根目录（本地文件系统） |

> V0.4.0 / `BlobStoring.Abstractions` v0.2.0 起不再提供启用开关配置（历史 `TKWF:BlobStoring:IsEnabled` 键已移除，残留键会被 `BindConfiguration` 忽略、不报错）；扩展启用统一走 `[TKWFEnabledExtension]` 白名单 + `registry.Enable("BlobStoring")`。

### 5. 自定义 IBlobStorageService

若需替换本地文件系统（如 Azure Blob、S3、MinIO）：

```csharp
// 消费方 ConfigureServices 中
services.AddScoped<IBlobStorageService, AzureBlobStorageService>();
```

TryAdd 语义确保消费方实现优先。`IBlobStorageService` 接口不依赖本地文件系统概念（Path 为相对逻辑路径），可平滑替换后端。自定义元数据持久化：在消费方实现自己的实体 + SG1 DataService（`tkwf-entity`/`tkwf-service`），经 `User.Use<TDataService>()` 组合；扩展侧不提供 Store 扩展点。

---

## 四、核心组件清单 (Component List)

| **组件** | **职责** | **默认实现** |
|----------|---------|------------|
| **`IBlobStorageService`** | Blob 存储抽象（上传/流式下载/删除/检查）——Abstractions 契约非 IDomainService（**接线型**） | `LocalStorageService`（本扩展，TryAddScoped 普通 DI） |
| **`BlobRecordEntityDataService`** | Blob 元数据记录 CRUD（SG1 生成 DataService；A5 Store-debt cleanup 起无 Store 层，`IBlobRecordStore`/`BlobRecordStore` 已删除） | 内置（SG1 自动注册，消费方 `User.Use<BlobRecordEntityDataService>()` 直组） |
| **`BlobInfo`** | Blob 元数据信息模型（Name/Path/ContentType/Size） | 内置 |
| **`BlobRecordEntity`** | Blob 记录表实体（SG1 声明式，表 `TKWF_BlobRecord`） | 内置，`partial class` + `[DomainGenerateCode]` |
| **`BlobStoringUserInfo`** | 扩展专用用户类型（继承 SimpleUserInfo） | 内置 |
| **`BlobStoringOptions`** | 配置选项（`TKWF:BlobStoring` 节；仅 `RootPath`） | 内置 |
| **`BlobStoringExtensionInitializer`** | 扩展初始化器（三钩子） | 内置，`[TKWFExtension]` SG1 发现 |

---

## 五、实体表结构 (Entity Schema)

`BlobRecordEntity` 映射到 `TKWF_BlobRecord` 表：

| 列名 | 类型 | 说明 |
|------|------|------|
| Id | BIGINT (PK, Identity) | 主键 |
| Name | NVARCHAR(256) | Blob 名称（业务键，如文件名；非唯一——Guid/Id 为身份键） |
| Path | NVARCHAR(1024) | 存储路径（相对 RootPath，形如 `{guid}/{name}`） |
| ContentType | NVARCHAR(128) | MIME 内容类型（如 image/png） |
| Size | BIGINT | 文件大小（字节） |
| Tags | NVARCHAR(MAX) / TEXT | 标签（JSON 数组字符串；`[MaxLength(-1)]` 无界内容列） |
| UploaderName | NVARCHAR(128) | 上传者名称 |
| CreateTime | TIMESTAMP（PG） / DATETIME（SQL Server） / NVARCHAR(255) ISO8601 TEXT（SQLite 经框架 handler） | 创建时间（UTC，默认 `DateTime.UtcNow`；更新保留） |
| UpdateTime | 同上 | 更新时间（UTC，默认 `DateTime.UtcNow`；更新由调用方赋值） |

> **存量库加宽 DDL（V0.4.0）**：`UseAutoSyncStructure` 只建新表/加新列、不 ALTER 已有列；既有库请执行 `ALTER TABLE "TKWF_BlobRecord" ALTER COLUMN "Tags" TYPE text;`（PostgreSQL）/ `ALTER TABLE [TKWF_BlobRecord] ALTER COLUMN [Tags] NVARCHAR(MAX) NULL;`（SQL Server）；SQLite 无需。详见 `docs/适配通知/v0.4.0-BlobStoring-遗留项收口-适配通知.md`。
>
> **V0.5.0 时间列变更与存量 DDL（D-002 已闭环）**：`CreateTime`/`UpdateTime` 由 `DateTimeOffset` 改为 `DateTime`（UTC）；FreeSql SQLite 与 PostgreSQL provider 均**不映射 `DateTimeOffset`**（V0.4.0 文档「PG 正常落 DATETIMEOFFSET」不实——PG 同样静默缺列，V0.5.0 订正）。SQLite 宿主须经框架标准 `UseFreeSqlEntityDAC(DataType.Sqlite, …)` 装配以注册 `SqliteTypeHandlerRegistrar`（`DateTime` UTC ISO8601 TEXT 往返，保留 `Kind=Utc` 与 Ticks；裸 `FreeSqlBuilder` 按 FreeSql 原生本地墙钟语义，非标准路径）。`UseAutoSyncStructure` 仅开发期开启；**生产宿主（`IsDevelopment=false`）不执行结构同步**，存量库按两态处置：
> - **SQLite 开发期**：`SyncStructure`/`UseAutoSyncStructure` 自动补两列（旧行读出 `default(DateTime)` / `Kind=Unspecified`，非真实创建时间、不回溯）；**SQLite 生产期**：手工 `ALTER TABLE "TKWF_BlobRecord" ADD COLUMN "CreateTime" NVARCHAR(255);`（`UpdateTime` 同；可空列、无 DEFAULT，与自动补列 schema 一致；旧行 SQL NULL 读回 `default(DateTime)` / `Kind=Unspecified`；**Kind=Utc 仅 SQLite 标准装配新写入保真**，PG/SQL Server 读回 `Kind=Unspecified`）；
> - **PostgreSQL**：v0.4.0 表缺两列 → `ALTER TABLE "TKWF_BlobRecord" ADD COLUMN "CreateTime" timestamp NOT NULL DEFAULT '0001-01-01 00:00:00';`（`UpdateTime` 同；若曾手工建 `timestamptz` 列则 `ALTER COLUMN ... TYPE timestamp USING ("CreateTime" AT TIME ZONE 'UTC')`）；
> - **SQL Server**：旧列 `datetimeoffset` → 仅当存量行可能含非零偏移时先 `UPDATE [TKWF_BlobRecord] SET [CreateTime] = SWITCHOFFSET([CreateTime], '+00:00');`；若列带 DEFAULT 约束先 `DROP CONSTRAINT`；再 `ALTER TABLE [TKWF_BlobRecord] ALTER COLUMN [CreateTime] DATETIME NOT NULL;`（列缺失时 `ADD ... DATETIME NOT NULL CONSTRAINT DF_TKWF_BlobRecord_CreateTime DEFAULT '1753-01-01T00:00:00'`，`datetime` 值域自 1753-01-01 起）。
>
> 详见 `docs/适配通知/v0.5.0-BlobStoring-时间列DateTimeUTC根治-适配通知.md`。

---

## 六、架构演进路线 (Architecture Roadmap)

### V0.1.0（已发布）
- 本地文件系统 Blob 存储（`System.IO`，无外部存储 SDK）
- FreeSql Blob 元数据持久化（SG1 实体/DataService）
- 文件存储异常静默处理

### V0.2.0~V0.2.3（已发布）
- V0.2.0：下载改 `FileStream` 流式（不占内存）；V0.2.1~V0.2.3 修复/打磨
- 测试宿主走生产路径（真实 DI + `DomainUser<TestUserInfo>.BindScope` + AOP 解析）
- 注：**V0.2.4 未单独发 v0.2.4 tag**——领域自治整改（V4.10.53 ADR90）内容并入 V0.3.0

### V0.3.0（已发布，2026-10-04，提交 d279499）
- 领域自治整合（V4.10.53 ADR90——含原 V0.2.4 内容）：`IDomainUser` 永不注册 DI；DataService 经 `User.Use<T>()` 懒加载（历史 `BlobRecordStore` 门面后续在 A5 提交 `e7be330` 删除）

### V0.3.1（已发布，2026-11-09 安全修复——BL-P0 rooted/UNC 漏洞闭环）
- 表前缀迁移（2026-10-07，框架 v4.10.66）：表名统一 `TKWF_BlobRecord`（旧无前缀表名映射见 `docs/扩展模块表前缀迁移-消费方通知.md:27`）
- **路径白名单 + 规范化双保险**：`EnsureSafeRelativePath` 升级为段级白名单整路径锚定正则（`SafeRelativePathPattern`——段首尾必须字母数字、中缀 `[A-Za-z0-9._-]`、`\z` 严格末尾）+ `Path.GetFullPath` 规范化后 RootPath 前缀 OrdinalIgnoreCase 双保险（`IsUnderRoot`，分隔符边界防兄弟目录误判）；`EnsureSafeFileName` 同步改实例方法
- **结构性拒绝形态**：绝对路径（`/etc/passwd`、`\Windows\System32\x`）/ UNC（`//server/share/x`）/ 盘符与 NTFS ADS（`C:\evil`、`good.txt::$DATA`）/ `..` 穿越段 / 前导分隔符与空段（`/a/b`、`a//b`）/ 尾分隔符（`a/b/`）/ 尾点（`evil.txt.`）/ 尾随换行（`evil.txt\n`）/ 尾空格 / 短名 `~` / Unicode——校验失败抛 `ArgumentException`（fail-closed，延续 C2 语义，try 块外不落异常静默 catch）
- **⚠️ 行为变更（显著标注）**：白名单收紧——中文/空格/括号/尾点/尾分隔符/尾随换行等文件名**自 V0.3.1 起被拒**；合法 ASCII 文件名（含大小写，如 `photo.JPG`）与内部 `{guid}/{name}` 路径零回归（FileManagement `photo.JPG` 用例实证）
- **⚠️ 存量数据影响**：V0.3.1 前经旧黑名单校验已存储的**非白名单 `Path`**（如 `{guid}/中文名.png`）在 Download/Delete/Exists 读路径**同样被白名单拦截——不可读不可删**；升级前按使用指南「安全说明」节迁移指引处理（消费方扫描 `TKWF_BlobRecord` 表 `Path` 重命名/迁移），升级后新写入自动合规

### V0.4.0（已实施，2026-12-25 遗留项收口；Abstractions v0.2.0）
- **`BlobStoringOptions.IsEnabled` 删除（Abstractions 破坏性 v0.2.0）**：零消费死配置；启用唯一通道 = `[TKWFEnabledExtension]` 白名单 + `registry.Enable("BlobStoring")`；残留 `TKWF:BlobStoring:IsEnabled` 键被忽略（不报错，建议删除）；不提供 `[Obsolete]`/兼容别名（内部测试期断代）
- **`Tags` 列 `[MaxLength(-1)]`**：JSON 内容列无界化（Pg/SQLite text、SQL Server nvarchar(max)）；manifest `cost.migrations: true`；存量库加宽 DDL 见 §五与适配通知
- **`CreateTime`/`UpdateTime` 默认 `DateTimeOffset.UtcNow`**（仅默认值；列类型/DTO 不变；存量行不回溯）
- **`GetByNameAsync` 语义文档化**：`Name` 非唯一（`Path` 以 `{guid}` 隔离支持同名多行）；命中多行仅返回其中一条、不保证确定；`Id`/`Guid` 为身份键（不增强制排序/不加唯一索引）
- **文档/注释/测试命名对齐**：`TKWF_BlobRecord` 表名、`BlobRecordEntityDataService` 直组、文件存储静默 vs 元数据 DataService 异常传播、测试类改名 `BlobRecordEntityDataServiceTests`；FileManagement 同模式注释清理（零行为）
- **`BlobRecordEntityDataService` 公开化（公开面补齐）**：由 `internal` 改为 `public partial class`（`GetEntityByIdAsync`/`GetByNameAsync`/`GetListByContentTypeAsync`/`UpsertAsync`/`DeleteByIdAsync`/`AdminDeleteAsync` 供外部程序集经 `User.Use<BlobRecordEntityDataService>()` 调用；同时随 `public` 化继承 `DomainDataServiceBase`/`DomainReadOnlyDataServiceBase` 的标准 DTO CRUD 方法如 `CreateAsync`/`UpdateAsync`/`DeleteAsync`/`GetByIdAsync`/`SelectAsync` 等及公共主构造器）；**不标 `[GenerateController]`**（不新增 REST/GraphQL 暴露）；替代 v0.3.1 已公开、A5 已删除的 `IBlobRecordStore`（迁移映射见适配通知）
- **HK-A6 检测器修正**：裸后缀内容列（`Tags`/`Content`/`Body` 等）纳入扫描；Emailing/PrintTemplates 3 处 2026-11-14 漏网存量入棘轮基线（独立小迭代收口）
- 契约（`BlobStoring.Abstractions`）**破坏性变更为 v0.2.0**；无新依赖；安全白名单语义零变更

### V0.5.0（时间列 DateTime（UTC）根治；D-002 闭环）
- **破坏性**：`BlobRecordEntity.CreateTime/UpdateTime`（及 SG1 DTO 属性）`DateTimeOffset` → **`DateTime`**（UTC，默认 `DateTime.UtcNow`）；DTO 值类型不再标 `required`（xCodeGen 生成口径随类型派生）
- **根治**：FreeSql SQLite/PostgreSQL 均不映射 `DateTimeOffset` 列（v0.4.0 导致时间静默缺列、不持久化）；改 `DateTime` UTC 后 SQLite 经框架 `SqliteTypeHandlerRegistrar`（ISO8601 TEXT 保 Ticks+Kind）、PG `TIMESTAMP`、SQL Server `DATETIME` 全 Provider 一致；订正 v0.4.0「PG 正常落 DATETIMEOFFSET」文档漂移
- **测试宿主走框架生产路径**（P12）：`UseFreeSqlEntityDAC(DataType.Sqlite, …)` + `EntityDACRegistration.ApplyRegistrars` + `IFreeSqlCache.GetOrAdd`；新增 DTO/实体类型锁、SQLite 列存在与 UTC 精确往返、旧 SQLite 表补列升级回归锁
- **存量 DDL 两态**与文字通知见 `docs/适配通知/v0.5.0-BlobStoring-时间列DateTimeUTC根治-适配通知.md`；`IBlobStorageService`/`BlobInfo`/Options 与 v0.3.1 路径白名单零改动；ADR 见 `docs/BlobStoring/ADR/ADR-BlobStoring-时间列DateTimeUTC单源.md`；技术债 D-002 闭环

### 未规划能力（不承诺版本）
- Azure Blob / S3 / MinIO 存储实现（`IBlobStorageService` 不变）
- CDN / 公开访问 URL 支持
- 文件扫描（病毒检测）/ 图片处理（缩略图）
- 分片上传 / 断点续传
- 存储配额与目录结构策略
- 管理 UI（文件浏览/删除/审计）
