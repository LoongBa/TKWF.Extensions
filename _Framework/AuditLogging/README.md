# TKWF.Ext.AuditLogging 审计日志扩展技术规范

**状态**: 核心业务扩展 (Core Business Extension) | **版本**: v0.11.0（已发布 tag `AuditLogging/v0.11.0`，2026-12-31——Writer 领域自治整改：`IBusinessAuditWriter : IDomainService` + `BusinessAuditWriter : DomainServiceBase`（`User.Use<BusinessAuditEntityDataService>()`）+ `AddConstructibleService` + `IBusinessAuditWriterAvailability` 投影；`AuditLogWriter` 经 `StaticDomainInterceptor.CurrentContext.DomainUser` 解析 DataService；`FailOpen` 缺省 false fail-closed）；前版 v0.10.2（已发布 tag `AuditLogging/v0.10.2`，2026-12-30——D-008 UTC 修复：`ExecutionTime` 取 `UtcDateTime`、`CreateTime` `UtcNow`）；前版 v0.10.1 / v0.10.0（已发布 tag `AuditLogging/v0.10.0`，2026-12-24；沿革：V0.9.1 配置分层整改 → V0.9.2 `SearchLogsAsync` REST POST 化 → **V0.10.0 v0.7 延后项收口：`IAuditActorProvider` 接线（空 Actor 派生/fail-closed）+ Permissions 集成（`IPermissionChecker` 优先 + 权限定义贡献者 5 键 + 删除 `AuditLogging.Query` 死键）+ v0.7.0 已实现项核实回写**；v0.10.0 后未打 tag 修复：`GetStatsAsync` REST POST 化〔REST002 闭环〕） | **框架**: .NET 10

**核心约束**: 方法级审计日志持久化、查询 API、统计聚合 + 保留天数清理、**管理 API（V0.4.0：`[GenerateController]` + ExcludeMethods 排除含 ArgumentsJson 标准 CRUD）**、异常静默处理、ORM 无关存储抽象、SG1 声明式实体

---

## 一、需求分析 (Demand Analysis)

在领域驱动设计 (DDD) 的应用层中，常需对业务操作进行审计日志记录——超越调试日志（LoggingFilter），面向安全合规的持久化存储、脱敏、结构化记录。

- **调试日志不足**：LoggingFilter 输出到 ILogger（开发调试用），不持久化、不脱敏、不结构化。

- **安全合规需求**：生产环境需记录谁在什么时间调用了什么方法、参数（脱敏）、耗时、成功/异常。

- **持久化耦合**：审计日志存储直接依赖特定 ORM（FreeSql/EF Core），扩展无法做到 ORM 无关。

- **配置割裂**：审计配置（是否启用、是否记录匿名用户）散落在代码中，无法通过 `appsettings.json` 统一管理。

- **查询缺失**（V0.2.0 解决）：V0.1.0 仅提供写入（`IAuditLogStore.SaveAsync`），消费方无法按条件查询审计日志——安全审计、问题排查均需标准化查询能力。

- **统计聚合/清理缺失**（V0.3.0 解决）：查询 API 只提供列表/计数，无法做"哪个服务/用户调用最热、成功/失败比例、耗时分布"等聚合分析；且日志无限增长耗尽存储——需保留天数清理（合规留存窗口）回收。

---

## 二、设计原理 (Design Principles)

本扩展采用 **"存储抽象 + 查询 API + ORM 无关持久化 + 异常静默"** 架构。

### 1. 结构分层

- **过滤器级 (`AuditLogFilterAttribute`)**：主框架已有，记录调用者/目标方法/参数（脱敏）/耗时/关联 ID 到 `IAuditLogStore`。消费方 opt-in 启用。

- **存储抽象 (`IAuditLogStore`)**：主框架已有接口，定义 `SaveAsync(AuditLogEntry)`。扩展提供 FreeSql 默认实现。

- **查询抽象 (`IAuditLogQueryService`)**：V0.2.0 新增，扩展侧自建接口（不修改主框架）。按条件分页查询审计日志，返回 DTO 列表。

- **持久化实现 (`AuditLogWriter`)**：将 `AuditLogEntry` 映射为 `AuditLogEntity` 并持久化（DataService 经当前域帧 `StaticDomainInterceptor.CurrentContext.DomainUser` → `user.Use<AuditLogEntityDataService>()`）。写失败按 `AuditFailurePolicyOptions.FailOpen`（缺省 false fail-closed：抛出并触发 hook/诊断；显式 true 才仅 Warning 不阻断）。

- **查询实现 (`AuditLogQueryService`)**：V0.2.0 新增，internal sealed，FreeSql 查询 + 异常静默（Warning 日志 + 返回空结果）。

- **分析服务 (`IAuditLogAnalyticsService`)**：V0.3.0 新增，internal sealed——调用次数 TopN 聚合（ByService/ByUser）+ SQL 级统计（Total/Succeeded/Failed/AvgDurationMs/MaxDurationMs）+ 保留天数清理（分批物理删），全走 DataService 委托（数据访问红线合规）。

- **声明式实体 (`AuditLogEntity`)**：SG1 化实体，`partial class` + `[DomainGenerateCode]`，FreeSql `[Column]` + `[Index]` 特性。

### 2. 安全语义

- **失败策略（v0.11.0）**：缺省 `FailOpen=false` fail-closed——审计写入失败抛出并触发 `IAuditFailureHook` + 诊断计数；显式配置 `FailOpen=true` 才 opt-in fail-open（仍触发 hook/诊断，不静默）。查询门面失败仍 Warning + 空结果降级。

- **注册语义**：`IAuditLogStore`（主框架契约）DI 注册用 `TryAddScoped`（接线型，先注册优先）——消费方自定义实现优先。`IAuditLogQueryService`/`IAuditLogAnalyticsService`/`IBusinessAuditWriter`（接口 `: IDomainService`）用 `AddConstructibleService`（接口守卫工厂 + 实现 throw-factory）——消费方经 `User.Use<接口>()` 解析；`IBusinessAuditWriterAvailability` 为启用投影（`TryAddSingleton` 普通标记，仅 AuditLogging 启用时注册）。⚠️ `AddConstructibleService` 为 **last-wins**（后注册覆盖）：自定义 `IBusinessAuditWriter` 若经普通 DI 覆盖须在扩展 `ConfigureServices` 之后注册，且须自注册 `IBusinessAuditWriterAvailability`（否则可选探测方视为未装配）。

- **Scoped 生命周期**：`IAuditLogStore` / `IAuditLogQueryService` Scoped，自动参与当前请求上下文。

- **DTO 安全（D5）**：`AuditLogListItemDto` 不含 `ArgumentsJson`——防止脱敏前的参数结构泄露。

### 3. 与主框架的关系

- `IAuditLogStore` + `AuditLogEntry` + `AuditLogFilterAttribute` 由主框架定义（不动）。
- 本扩展提供 `AuditLogStore` 实现 + `IAuditLogQueryService` 查询服务 + `AuditLoggingExtensionInitializer` 注册。
- 消费方通过 `FilterBuilder.AddAuditLog()` 启用审计日志过滤器。

---

## 三、使用说明 (Usage Guide)

### 1. 宿主集成 (Hosting)

消费方引用 `TKWF.Ext.AuditLogging` 包，扩展经 `[TKWFExtension]` 被 SG1 编译期发现（生成能力清单）。**V4.9.85 起发现不自动启用**——消费方须在自身领域初始化器上声明白名单，三钩子才接线：

```csharp
[TKWFEnabledExtension(typeof(AuditLoggingExtensionInitializer<>))]
public class XxxDomainInitializer : DomainHostInitializerBase<XxxUserInfo> { ... }
```

白名单声明后自动注册（**V0.4.3 领域自治根治，ADR90——正确路线注册形态三态**）：

| 接口 | 实现 | 注册形态 | 消费方式 |
|------|------|---------|---------|
| `IAuditLogStore`（主框架契约） | `AuditLogWriter` | **接线型 `TryAddScoped`**（ctor `IServiceProvider` + `ILogger`——无 IDomainUser；DataService 经 `StaticDomainInterceptor.CurrentContext.DomainUser` → `user.Use<AuditLogEntityDataService>()`，非域帧 fail-loud） | 主框架 `AuditLogFilterAttribute` 经 `context.ServiceProvider.GetService<IAuditLogStore>()` 普通 DI 解析（AOP 帧内） |
| `IAuditLogQueryService` | `AuditLogQueryService`（继承 `DomainServiceBase`） | **`AddConstructibleService`**（接口可构造守卫工厂 + 实现类 throw-factory） | `User.Use<IAuditLogQueryService>()` |
| `IAuditLogAnalyticsService` | `AuditLogAnalyticsService`（继承 `DomainServiceBase`） | **`AddConstructibleService`** | `User.Use<IAuditLogAnalyticsService>()` |

> **V0.4.3（V4.10.53 ADR90 领域自治根治；v0.11.0 更新）**：`IAuditLogStore` 是**主框架契约**（非 IDomainService，不可修改主框架），主框架过滤器经普通 DI 解析 → 实现为**接线型**（skill §4.2/§4.7-7）：ctor `(IServiceProvider, ILogger)`（全 DI 可解析，不注入 `IDomainUser`）；**v0.11.0 起 DataService 不再由 DI 解析**——改经框架公开 `StaticDomainInterceptor.CurrentContext.DomainUser` → `user.Use<AuditLogEntityDataService>()`（非域帧 fail-loud；上文 v0.4.3 旧行「`IServiceProvider.GetRequiredService` 延迟解析」已弃用）。Query/Analytics 两门面接口已标 `: IDomainService` → 继承 `DomainServiceBase`（经基类 `User` 取上下文）+ `[DiContractIgnore]` + 注册改 `AddConstructibleService`（消费方统一 `User.Use<接口>()` 解析）；`IBusinessAuditWriter` v0.11.0 同改 `: IDomainService`；`FailOpen` 缺省 false fail-closed（「异常静默」仅指查询/清理门面降级，不指写入）。

### 2. 启用审计日志过滤器

在消费方 `ConfigureGlobalFilters` 中通过 `FilterBuilder.AddAuditLog()` 启用：

```csharp
protected override void ConfigureGlobalFilters(FilterBuilder<MyUserInfo> builder)
{
    builder.AddAuditLog(filter =>
    {
        // 可选：为匿名调用记录审计日志
        filter.IsEnabledForAnonymous = true;
        // 可选：序列化返回值到审计记录（慎用，防止大对象/敏感返回值落盘）
        filter.SaveReturnValues = false;
    });
}
```

### 3. 查询审计日志（V0.2.0）

```csharp
// 消费方领域服务内经 User.Use<IAuditLogQueryService>() 解析（V0.4.3 起 AddConstructibleService——
// 禁 ctor 构造注入，DI004 编译期门控零豁免）
public class AuditQueryService
{
    // 按时间范围 + 用户查询
    var result = await User.Use<IAuditLogQueryService>().GetListAsync(new AuditLogQueryInput
    {
        StartTime = DateTime.Today.AddDays(-7),
        UserName = "alice",
        Success = false,
        Take = 20
    });

    // 统计总数
    var total = await User.Use<IAuditLogQueryService>().CountAsync(new AuditLogQueryInput
    {
        ServiceName = "OrderService"
    });
}
```

### 4. 配置选项

通过 `appsettings.json` 配置：

```json
{
  "TKWF": {
    "AuditLogging": {
      "IsEnabled": true,
      "LogAnonymous": false,
      "SaveReturnValues": false,
      "AdditionalSensitiveFields": ["creditCard", "ssn"],
      "RetentionDays": 90,
      "CleanupBatchSize": 500
    }
  }
}
```

消费方如需从配置绑定 Options，在自身 `ConfigureServices` 中调用：
```csharp
services.Configure<AuditLoggingOptions>(configuration.GetSection("TKWF:AuditLogging"));
```

### 5. 自定义 IAuditLogStore

若需替换 `AuditLogStore`（如写文件、发送到 SIEM）：

```csharp
// 消费方 ConfigureServices 中
services.AddScoped<IAuditLogStore, SiemAuditLogStore>();
```

TryAdd 语义确保消费方实现优先。

### 6. 统计聚合（V0.3.0）

`IAuditLogAnalyticsService`（V0.4.3 起 `AddConstructibleService` 注册——**经 `User.Use<IAuditLogAnalyticsService>()` 解析，禁构造注入（DI004 零豁免）**）：

```csharp
public class AuditDashboardService : DomainServiceBase
{
    public AuditDashboardService(IDomainUser user) : base(user) { }

    public async Task ShowTopAsync()
    {
        var analytics = User.Use<IAuditLogAnalyticsService>();   // 域内解析（AddConstructibleService 守卫工厂）
        // 调用次数 TopN（按服务名/用户名，窗口相对 UtcNow；null = 全量）
        var topServices = await analytics.GetTopServicesAsync(topN: 10, window: TimeSpan.FromDays(7));
        var topUsers = await analytics.GetTopUsersAsync(topN: 10);

        // SQL 级统计（Total/Succeeded/Failed/AvgDurationMs/MaxDurationMs）
        var stats = await analytics.GetStatsAsync(window: TimeSpan.FromHours(24));
        var failureRate = stats.Total > 0 ? stats.Failed / (double)stats.Total : 0;
    }
}
```

### 7. 保留天数清理（V0.3.0）

```csharp
// 删除 ExecutionTime < UtcNow - RetentionDays（默认 90 天）的过期记录，分批循环清完
var deleted = await analytics.CleanupExpiredAsync();
Console.WriteLine($"清理审计日志 {deleted} 条");
```

- 分批大小 `CleanupBatchSize`（默认 500）——每批最多删除条数，循环至清完，防大表一次性删爆事务
- 时间锚点 `ExecutionTime` 已有索引（`TKWFIX_AuditLog_ExecutionTime`）
- **决策记录**：保留清理引入**物理删除**路径——合规留存窗口（默认 90 天）下过期日志必须可回收，否则无限膨胀。限定：① 仅 `AuditLogEntityDataService.DeleteExpiredAsync` 单点物理删（`hasSoftDelete:false`，绝不走 `EntitySoftDeleteAsync`——对未启用软删实体抛 InvalidOperationException）；② 无管理端点/单条删除；③ 聚合仍只读。以代码注释 + 本 README 承担决策记录职责。
  > ✅ **② 已推翻（V0.4.0）**：管理 API 已实施（5 REST 端点含 `DeleteAsync` 单条物理删除 + `GetDetailAsync` 含 ArgumentsJson 的详情读取）——决策记录见 ADR-AuditLogging-管理API与删除端点（本仓 docs/ 或主框架 `03_扩展模块/AuditLogging/`）。
- **双清理路径差异（AL-12）**：本扩展存在两条保留清理路径，行为差异如下——
  - `IAuditLogAnalyticsService.CleanupExpiredAsync()`（门面，V0.3.0）：`while(true)` 循环**无轮次上限**，逐批删除直至清完（`deleted <= 0` 或不足一批即停）；外层 try/catch **异常静默**（失败记 Warning 返回 0）。供消费方后台任务每日调度。
  - `AuditLogEntityDataService.CleanupAsync()`（管理 API 端点，V0.4.0）：**`maxRounds = 100` 死循环保护** + 循环内 `ct.ThrowIfCancellationRequested()`，同样分批删除（`deleted < batchSize` 提前退出）——上限保护下即使极端持续有数据也最多 100 轮；**不吞异常**（取消/失败自然传播，HTTP 面可见）。
  - 两者共享 `DeleteExpiredAsync(cutoffUtc, batchSize)` 单点删除，仅循环策略与异常语义不同：后台门面低频可静默；管理端点重试有限且失败可见（运维可感知）。
- 扩展**不内建调度器**——由消费方经 BackgroundJob/Quartz/Hangfire 定时调用。

---

## 四、核心组件清单 (Component List)

| **组件** | **职责** | **默认实现** |
|----------|---------|------------|
| **`IAuditLogStore`** | 审计日志存储抽象（主框架定义） | `AuditLogStore`（本扩展） |
| **`IAuditLogQueryService`** | 审计日志查询服务（V0.2.0，扩展侧自建） | `AuditLogQueryService`（本扩展） |
| **`IAuditLogAnalyticsService`** | 统计聚合 + 保留天数清理（V0.3.0，扩展侧自建） | `AuditLogAnalyticsService`（internal sealed，委托 DataService + IOptions + ILogger，异常静默） |
| **`AuditLogEntry`** | 审计日志数据模型（主框架定义） | record 类型 |
| **`AuditLogFilterAttribute`** | 方法级审计日志过滤器（主框架定义） | 消费方 opt-in 启用 |
| **`AuditLogEntity`** | 审计日志表实体（SG1 声明式） | 内置，`partial class` + `[DomainGenerateCode]` |
| **`AuditLogQueryInput`** | 查询输入参数（V0.2.0） | record 类型 |
| **`AuditLogListItemDto`** | 查询列表项 DTO（V0.2.0，不含 ArgumentsJson） | record 类型 |
| **`AuditLogDimensionCount`** | 调用次数 TopN 聚合项（V0.3.0，Dimension=服务名/用户名） | record 类型 |
| **`AuditLogStats`** | SQL 级统计输出项（V0.3.0，Total/Succeeded/Failed/AvgDurationMs/MaxDurationMs） | record 类型 |
| **`AuditLogPagedResult`** | 分页查询结果（V0.2.0） | record 类型 |
| **`AuditLoggingUserInfo`** | 扩展专用用户类型（继承 SimpleUserInfo） | 内置 |
| **`AuditLoggingOptions`** | 配置选项（`TKWF:AuditLogging` 节，V0.3.0 + RetentionDays/CleanupBatchSize） | 内置 |
| **`AuditLoggingExtensionInitializer`** | 扩展初始化器（三钩子） | 内置，`[TKWFExtension]` SG1 发现（能力清单）+ 消费方 `[TKWFEnabledExtension]` 白名单启用 |

---

## 五、实体表结构 (Entity Schema)

`AuditLogEntity` 映射到 `TKWF_AuditLog` 表：

| 列名 | 类型 | 说明 |
|------|------|------|
| Id | BIGINT (PK, Identity) | 主键 |
| UserName | NVARCHAR(128) | 调用者用户名 |
| UserId | NVARCHAR(128) | 调用者用户 ID |
| ServiceName | NVARCHAR(200) | 目标服务名（类名） |
| MethodName | NVARCHAR(200) | 目标方法名 |
| ArgumentsJson | NVARCHAR(MAX) | 参数 JSON（已脱敏） |
| ExecutionTime | DATETIME | 执行时间 |
| DurationMs | INT | 执行耗时（毫秒） |
| Success | BIT | 是否执行成功 |
| Exception | NVARCHAR(MAX) | 异常信息（失败时记录） |
| CorrelationId | NVARCHAR(128) | 关联 ID（分布式链路追踪） |
| CreateTime | DATETIMEOFFSET | 记录创建时间 |

**索引**：`TKWFIX_AuditLog_ExecutionTime` / `TKWFIX_AuditLog_UserName` / `TKWFIX_AuditLog_CorrelationId` / `TKWFIX_AuditLog_ServiceName`（均为非唯一索引；V0.2.0 补建前 3 个，V0.3.0 补 ServiceName——服务聚合查询的 WHERE/排序下推；命名随 v4.10.66 `TKWF_`/`TKWFIX_` 前缀批次）。

---

## 六、与 EntityHistoryFilter 的区别 (Comparison)

| 维度 | AuditLogFilter | EntityHistoryFilter |
|------|---------------|-------------------|
| **跟踪对象** | 方法调用事件 | 实体字段变更 |
| **记录内容** | 调用者、方法、参数、耗时、异常 | 实体字段 OldValue/NewValue |
| **持久化** | 需 IAuditLogStore 实现 | 需 IEntityHistoryStore 实现 |
| **查询** | `IAuditLogQueryService`（V0.2.0 已实现） | 无查询门面（框架仅提供 `IEntityHistoryStore` 写入契约；查询能力待需求驱动） |
| **脱敏** | 内置（SensitiveFields） | 无 |
| **适用场景** | 安全合规审计 | 业务数据变更追踪 |

---

## 七、架构演进路线 (Architecture Roadmap)

### V0.10.0（已发布 2026-12-24，tag `AuditLogging/v0.10.0`）——v0.7 延后项收口（ActorProvider / Permissions）
- **`IAuditActorProvider` 接线**：`BusinessAuditWriter.SaveAsync/SaveStrictAsync` 在 `entry.Actor == null` 时经可选 `IAuditActorProvider.ResolveActor()` 派生（`record with` 复制）；仍为 null → fail-closed `ArgumentNullException`（可操作提示）；显式 Actor 优先（不调用 provider）；派生后仍走统一脱敏落库管线。
- **Permissions 集成**：`DefaultAuditAccessPolicy` 经 `User.GetOptionalService<IPermissionChecker>()` 判定敏感操作（`QueryAll/Detail/Export/Delete/Purge` → `AuditPermissionNames.*`）；系统帧先判（仅 `AllowWithoutPermissions=true` 放行，先于 checker 解析）；Permissions 未启用回退 `AllowWithoutPermissions`；`QueryOwn` 保持认证级。
- **权限定义单源**：`AuditLoggingPermissionDefinitionContributor : IPermissionDefinitionContributor` 声明 5 个权限键（Group=AuditLogging）；删除死键 `AuditPermissionNames.Query`；主包引 `Permissions.Abstractions` + `[TKWFExtensionDependency(IPermissionChecker, 0.2.1)]`。
- **核实已做项（v0.7.0/v0.9.0）**：E9 契约随迁（Abstractions）、业务审计 REST/GraphQL+受控详情 DTO（Web 包）、`IAuditIntegrityProvider`（SHA-256 单条哈希，非哈希链）、TenantId DDL（v0.9.0 通知）；文档回写。
- 测试：Extension.AuditLogging.Tests（ActorProvider 5 + Permissions 矩阵 + 贡献者定义 = 157 全绿）；append-only（ExcludeMethods）与脱敏单源不破。

### V0.9.2（已随 `AuditLogging/v0.10.0` 发布，无独立 tag）——`SearchLogsAsync` REST 动词 POST 化（v4.10.174 REST IR 对齐）
- **问题**：`SearchLogsAsync(AuditLogQueryInput)` 为单复杂参数（Body 绑定），方法名前缀推导默认 GET → 生成 `GET /audit-log-entity/search-logs` + Body（非 wrapper GET+Body，fetch 不可发送，`@tkwf/tsclient` 1.5.0 起 fail-loud）。
- **修复**：方法显式标注 `[ApiExpose(RestMethod = "POST")]`（保留 `[GenerateControllerMethod]`）→ 生成 `POST /audit-log-entity/search-logs` + JSON body；**路由不变、GraphQL 字段 `searchLogs`/参数/裁剪 DTO 不变**；`AuditLogging.Abstractions` 无变化。
- **回归**：`AuditLogManagementApiTests.SearchLogs_RestEndpoint_IsPost_NotGetBody` 断言 `RestMethod=POST`、`ExposeRest/ExposeGraphQL=true`、`RestRoute=null`（路由仍自动推导）。

### v0.10.0 后修复（2026-12-24，未打 tag，待下一版本发布）——`GetStatsAsync` REST 动词 POST 化（REST002 闭环）
- **问题**：`GetStatsAsync(DateTime? fromUtc, DateTime? toUtc)` 在消费方 SG2 按 wrapper body 绑定，默认 GET 触发 `TKWF_SG2a_REST002`（GET 端点含请求体参数），阻塞 DMP-Lite 构建。
- **修复**：显式 `[ApiExpose(RestMethod = "POST")]`（保留 `[GenerateControllerMethod]`）→ `POST /audit-log-entity/get-stats`；路由与 GraphQL 字段 `getStats` 不变。
- **回归**：`AuditLogManagementApiTests.GetStats_RestEndpoint_IsPost_NotGetBody` 断言 `RestMethod=POST`、`ExposeRest/ExposeGraphQL=true`、`RestRoute=null`；`Extension.AuditLogging.Tests` **161/161**；DMP-Lite `DMP-Lite.slnx` Rebuild **0 警告 / 0 错误**（消费方适配通过）。
- **说明**：WeChatOperations 多参查询 `logs/interactions`、`gateway/forward-logs` 在 v4.10.190 可空标量分类器修复后恢复原 GET 路由。

### V0.1.0
- FreeSql 审计日志存储
- 基础查询（实体建表）
- 异常静默处理

### V0.2.0
- 查询 API（`IAuditLogQueryService`：按时间/用户/服务名/方法名等条件分页查询）
- 索引补建（ExecutionTime / UserName / CorrelationId）
- Options 绑定修复（`AddOptions<AuditLoggingOptions>` 注册）
- DTO 安全（不含 ArgumentsJson）

### V0.3.0
- 统计聚合 API（`IAuditLogAnalyticsService`：CountByServiceAsync / CountByUserAsync TopN + GetStatsAsync SQL 级统计）
- 保留天数清理（`RetentionDays` 默认 90 + `CleanupBatchSize` 默认 500，分批物理删）
- `CountAsync` 低效修复（内存计数 → SQL COUNT）
- 索引补建（ServiceName——聚合查询全表扫描修复）

### V0.4.3（已实施：V4.10.53 领域自治根治，ADR90——正确路线）
- **类1 `AuditLogStore` 改接线型**（主框架契约 `IAuditLogStore` 非 IDomainService，不可修改主框架；主框架 `AuditLogFilterAttribute` 经 `context.ServiceProvider.GetService<IAuditLogStore>()` 普通 DI 解析）——ctor `(IDomainUser, ILogger)` → `(IServiceProvider, ILogger)`，DataService 经 `GetRequiredService<AuditLogEntityDataService>()` C1 延迟解析；注册保持 `TryAddScoped`。**修复真实生产故障**：旧 ctor 注入 IDomainUser（永不注册 DI）致 GetService 构造失败、审计落库静默失效；改后全 DI 可解析、落库生效（对齐 Account `FreeSqlAccountLockoutPolicy`/`LoginHistoryService` 接线型先例）
- **类2/3 改标准门面**（`AuditLogQueryService`/`AuditLogAnalyticsService`，接口已标 `: IDomainService` 勿改）——继承 `DomainServiceBase`（经基类 `User` 取上下文，IDomainUser 永不注册 DI）+ `[DiContractIgnore]`（豁免 DI001）+ DataService 仍经 `User.Use<具体类>()` NoAop 懒加载（DI004 零豁免）；注册 `TryAddScoped` → `AddConstructibleService<接口, 实现>`（接口守卫工厂 + 实现 throw-factory）
- **测试宿主重写**：弃 StubDomainUser + 手写 DataService 单例注册（掩盖 IDomainUser 生产失败）——真实 DI（Initializer ConfigureServices + FreeSql SQLite + AddLogging）+ `DomainUser<TestUserInfo>.BindScope` + `User.Use<接口>()` AOP 路径 + 接线型 Store 普通 DI GetService 解析（DataService 可构造注册镜像）+ 注册形态断言（TryAddScoped ImplementationType / 守卫工厂 / throw-factory / 域外抛）；管理 API 与实体/DataService 生成物未动（ExcludeMethods 保持）
- 用例全绿（禁止 slnx 构建，仅 AuditLogging 项目 + 测试项目）

### V0.4.2（已实施：聚合 SQL 下推——V4.10.39 分组聚合 API）
- **TopN 聚合 SQL 下推**：`CountByServiceAsync`/`CountByUserAsync` 经框架 ORM 中性聚合 API `AggregateGroupCountAsync(key, topN)`（v4.10.187 `TKW.Framework.Domain.Query`）——SQL `GROUP BY + COUNT + ORDER BY COUNT DESC + LIMIT` 全下推（替代 `Take(100_000)` + 内存 GroupBy，消除全量拉取）；空白键过滤 `!string.IsNullOrWhiteSpace` 一并下推 SQL（`WHERE trim(ServiceName/UserName) <> ''`）
- 对齐框架审核报告 §六（v4.10.39-分组聚合API；v4.10.187 迁 ORM 中性 `Aggregate*Async`，FreeSql / EF Core 双通道）；使用指南补 ORM 中性聚合 API 说明

### V0.4.0（当前）
- **管理 API**（`[GenerateController(FromDataService=true)]` + `ExcludeMethods` 排除含 ArgumentsJson 标准 CRUD——防 D5 泄露 + 防伪造审计）+ **SubDomain 路由**（`/AuditLogging`）+ **DataService public**（消费方 SG1 生成控制器）
- 5 管理端点：`SearchLogsAsync`（列表裁剪 DTO）/ `GetDetailAsync`（含 ArgumentsJson，权限门控）/ `CleanupAsync`（直接实现批量循环——MaxRounds + ct 取消检查，不委托 AnalyticsService 避循环依赖）/ `GetStatsAsync`（统计暴露）/ `DeleteAsync`（单条物理删除）
- `AuditLogDetailDto`（含 ArgumentsJson——详情显式暴露，列表 D5 保持）
- QueryService 单一真相源委托（谓词/分页/映射集中 DataService）
- **推翻 v0.3.0 "无管理端点/单条删除"限定**（ADR-AuditLogging-管理API与删除端点）

### V0.6.0（已发布 tag `AuditLogging/v0.6.0`，2026-11-27）
- **业务事实审计面**：`BusinessAuditEntity`（表 `TKWF_BusinessAudit`，内容列显式 `[MaxLength(-1)]`）+ `IBusinessAuditWriter`（v0.11.0 起 `: IDomainService`；域帧 `User.Use<IBusinessAuditWriter>()`，系统帧 `System.Use<IBusinessAuditWriter>()`；可选探测 `IBusinessAuditWriterAvailability`）+ 查询门面 `IBusinessAuditQueryService`（裁剪 DTO，不含 Before/After）。
- **新契约包** `TKWF.Ext.AuditLogging.Abstractions`（消费方只引契约）：Actor/Target/Action、脱敏/失败/访问策略、事件载荷、业务审计查询、Options。
- **脱敏单源（G3）**：`IAuditMaskingPolicy` 在 store 层统一应用——调用审计 `ArgumentsJson` 与业务审计 `Before/After`（默认字段集 + `AdditionalSensitiveFields`）。
- **失败信号（G7）**：同步 `IAuditFailureHook` + `IAuditDiagnostics`（替代静默；v0.11.0 缺省 fail-closed 抛出，显式 `FailOpen=true` 可 opt-in fail-open 仍必触发 hook）。
- **不可抵赖（G4）**：管理端点默认排除单条删除（`ExcludeMethods` 含 `DeleteAsync`/`AdminDeleteAsync`，append-only）。
- **清理收敛（G12）**：`PurgeAsync`（有界轮次 + 取消 + 失败可见）；旧 `CleanupExpiredAsync` 委托之（保留静默契约）。
- **访问策略（G5）**：`IAuditAccessPolicy` 接入业务查询（`QueryOwn` 需已认证；敏感操作 fail-closed）。
- **事件（E1/E2）**：`AuditLogPersisted`/`AuditLogPersistFailed` 默认关（落库后发布、失败隔离、载荷无原文）。
- **SecurityLog（V0.5.0）**：`CorrelationId` 64→128（三面同域，存量库需 ALTER）；复用同一失败信号契约（默认 no-op，可 `services.Replace`）。
- **v0.7 延后项已全部收口**：① E9 既有两查询契约随迁 Abstractions + ② 业务审计 REST/GraphQL 与受控详情 DTO（AuditLogging.Web）+ ⑤ `IAuditIntegrityProvider` 实装（单条 SHA-256 哈希，接口语义为准）+ ⑥ TenantId 存量迁移（v0.9.0 DDL）**于 v0.7.0/v0.9.0 已实现**；③ `IAuditActorProvider` 接线 + ④ Permissions 集成于 **V0.10.0 补齐**（见上 §七）。

- **V0.10.1（2026-12-25）**：**GetStatsAsync REST 动词 POST 化（REST002 闭环）+ 兼容断代清理**：`GetStatsAsync` 改 POST；清理旧兼容注释/文档（无其他行为变更）；测试 161 全绿
