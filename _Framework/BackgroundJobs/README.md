# TKWF.Ext.BackgroundJobs 后台任务持久化增强技术规范

**状态**: 核心基础设施 (Core Infrastructure) | **版本**: V0.5.0（已发布 tag `BackgroundJobs/v0.5.0`，2026-12-30——表/索引 `TKWF_`/`TKWFIX_` 前缀迁移 + ORM 中性聚合 API 迁移 + D-008 UTC 窗口参数捕获修复）；前版 V0.4.1（历史线 V0.1.0~V0.4.0——V0.1.0 持久化增强（执行历史审计 + 业务结果追踪）；V0.2.0 历史清理（RetentionDays 落地）；V0.4.0 领域自治根治（V4.10.53 ADR90——正确路线：4 门面 AddConstructibleService + 测试宿主生产路径）；V0.4.1（V4.10.55 ADR92/T3——JobExecutionRecorder 泛型化 + ctor 移除 IDomainUser，经 IDomainUserAccessor SystemUser 落库）） | **框架**: .NET 10

**定位**（ADR-BackgroundJobs-持久化增强与执行追踪架构）：补齐主框架三实现（内置 `TKWF.BackgroundJobs` / `TKWF.BackgroundJobs.Hangfire` / `TKWF.BackgroundJobs.Quartz`）的持久化缺口：
- **执行历史审计**：`JobExecutionEntity` 实体（表 `TKWF_JobExecution`）——每次执行一行（耗时/重试/异常归档），经统一 `IBackgroundJobExecutionListener` 同步回调自动落库
- **业务结果追踪**：`JobResultEntity` 实体（表 `TKWF_JobResult`） + `IJobResultRecorder`（作业内显式记录业务产出）+ 查询 API（按 JobId 回查）

**核心约束**: 数据访问全部走 SG1 DataService（禁裸 ORM / 禁直接 IEntityDAC）；实体 `[DomainGenerateCode]` 不指定 UserType（ADR42 D4）；审计字段 DateTime（UTC）

---

## 一、模块结构

```
_Framework/BackgroundJobs/
├── TKWF.Ext.BackgroundJobs.csproj        # 引 TKWF.BackgroundJobs + FreeSql + SG1 接线 ①-⑤
├── JobExecutionEntity.cs                  # SG1 实体（手写声明部）：执行历史（每次执行一行）
├── JobResultEntity.cs                     # SG1 实体（手写声明部）：业务结果
├── Entities/                              # SG1 生成物（入库随 xCodeGen 重跑——实体/模板变更后运行 pwsh .xCodeGen/run-xcodegen.ps1 -Ext BackgroundJobs，禁止直改）
│   ├── JobExecutionEntity.g.cs            # 生成：IDomainEntity 实现 + 列映射
│   ├── JobResultEntity.g.cs               # 生成：IDomainEntity 实现 + 列映射
│   ├── JobExecutionEntity.biz.cs          # 生成骨架：OnBusinessValidate 业务验证分部
│   ├── JobResultEntity.biz.cs             # 生成骨架：OnBusinessValidate 业务验证分部
│   ├── DTOs/                              # 实体 DTO（.g.cs 基座 + 手写分部 .cs）
│   └── Conditions/                        # 查询条件（.g.cs，含 TKWFIX_ 索引组合条件）
├── JobExecutionRecorder.cs               # IBackgroundJobExecutionListener 实现 → DataService 落库
├── IJobResultRecorder.cs                 # 作业内显式记录业务产出接口
├── JobResultRecorder.cs                  # IJobResultRecorder 实现
├── IJobExecutionQueryService.cs          # 执行历史查询接口 + DTO/Input 定义
├── JobExecutionQueryService.cs           # 查询服务实现
├── IJobResultQueryService.cs             # 业务结果查询接口 + DTO/Input 定义
├── JobResultQueryService.cs              # 结果查询服务实现
├── IJobHistoryCleanupService.cs          # 历史清理接口 + 结果记录（v0.2.0）
├── JobHistoryCleanupService.cs           # 历史清理服务（v0.2.0，分批 + 异常静默）
├── BackgroundJobsPersistenceOptions.cs   # TKWF:BackgroundJobs 配置（RetentionDays 已启用 + CleanupBatchSize）
├── BackgroundJobsExtensionInitializer.cs # [TKWFExtension] + AddConstructibleService 三钩子（V0.3.0）
├── DataServices/
│   ├── JobExecutionEntityDataService.cs  # partial 业务方法（分页过滤 + SQL 级聚合 + DeleteExpiredAsync）——构造器 + 标准 CRUD 基座在 .g.cs
│   └── JobResultEntityDataService.cs     # partial 业务方法（分页 + 按 JobId 查最新 + DeleteExpiredAsync）——构造器 + 标准 CRUD 基座在 .g.cs
└── README.md
```

## 二、核心组件

| 组件 | 职责 | 默认实现 |
|------|------|---------|
| `IBackgroundJobExecutionListener` | 执行完成回调（主框架契约） | `JobExecutionRecorder`（internal sealed） |
| `IJobResultRecorder` | 作业内记录业务产出 | `JobResultRecorder`（internal sealed） |
| `IJobExecutionQueryService` | 执行历史分页/统计 | `JobExecutionQueryService`（internal sealed） |
| `IJobResultQueryService` | 业务结果查询 | `JobResultQueryService`（internal sealed） |
| `IJobHistoryCleanupService` | 历史清理（v0.2.0——按保留天数分批删除过期执行/结果） | `JobHistoryCleanupService`（internal sealed） |
| `BackgroundJobsPersistenceOptions` | 配置（RetentionDays 已启用 + CleanupBatchSize） | 180 天 / 500 条 |

## 三、使用说明

### 1. 启用扩展

```csharp
[TKWFEnabledExtension(typeof(BackgroundJobsExtensionInitializer<>))]
public class MyDomainInitializer : DomainHostInitializerBase<MyUserInfo> { ... }
```

> **自动注册（V0.3.0 领域自治根治，ADR90——正确路线三态）**：
> - **门面（AddConstructibleService——接口可构造守卫工厂 + 实现类 throw-factory，消费方 `User.Use<接口>()` 解析）**：
>   `IJobResultRecorder` / `IJobExecutionQueryService` / `IJobResultQueryService` / `IJobHistoryCleanupService`
> - **主框架契约监听器（V4.10.55 ADR92/T3 特例收编）**：`IBackgroundJobExecutionListener` → `JobExecutionRecorder<TUserInfo>`
>   （主框架 Core 契约非 IDomainService，可叠加；**ctor 移除 IDomainUser**——TryAddEnumerableConstructible 约束
>   `where TInterface : IDomainService` 不满足，且三桥 GetServices 裸枚举无法供给 D01——改泛型 + 接线型 ctor
>   `IDomainUserAccessor<TUserInfo>`，DataService 经 SystemUser（三桥 BeginSystemScopeAsync System 帧内已设
>   StandaloneDomainUserAccessor）NoAop 直建；Initializer 注册 `IDomainUserAccessor<TUserInfo>` → `StandaloneDomainUserAccessor<TUserInfo>`）
> - **零 DataService 手动注册**（ADR61/D17 铁律）——JobExecution/JobResult DataService 经 SG1 消费方聚合自动注册
>   （throw-factory）+ Options 绑定（`TKWF:BackgroundJobs`，[Options] SG 自动绑定 + Initializer 显式 BindConfiguration 双通道）

> **V0.3.0 消费方式**：4 门面经 `User.Use<接口>()` 解析（AOP 路径），**禁构造注入**（DI004 零豁免）——
> IDomainUser 永不注册 DI，领域服务继承 `DomainServiceBase` 后经基类 `User` 拉取。见下各节示例。

### 2. 作业内记录业务产出

```csharp
public class OrderJobHandler : DomainServiceBase   // V0.3.0：领域服务继承 DomainServiceBase（IDomainUser 永不注册 DI）
{
    public OrderJobHandler(IDomainUser user, ...) : base(user) { }

    public async Task HandleAsync(...)
    {
        // ... 业务逻辑 ...

        // 记录业务产出（JobId 从 BackgroundJobContext.Current 自动读取）——经 User.Use<IJobResultRecorder>() 解析（AddConstructibleService）
        var recorder = User.Use<IJobResultRecorder>();
        await recorder.RecordAsync("success", JsonSerializer.Serialize(result), "处理完成", ct);
    }
}
```

### 3. 查询执行历史

```csharp
public class ExecutionHistoryService : DomainServiceBase   // V0.3.0：继承 DomainServiceBase，经 User.Use<接口>() 解析
{
    public ExecutionHistoryService(IDomainUser user) : base(user) { }

    public async Task<JobExecutionStats> GetDailyStatsAsync()
    {
        var queryService = User.Use<IJobExecutionQueryService>();
        return await queryService.GetStatsAsync(TimeSpan.FromHours(24));
    }

    public async Task<JobExecutionPagedResult> SearchAsync(string? provider, bool? isSuccess)
    {
        var queryService = User.Use<IJobExecutionQueryService>();
        return await queryService.GetListAsync(new JobExecutionQueryInput(
            Provider: provider, IsSuccess: isSuccess, Take: 50));
    }
}
```

### 4. 历史清理（V0.2.0）

`IJobHistoryCleanupService` 按 `RetentionDays`（默认 180 天）分批物理删除过期的执行历史（`TKWF_JobExecution`，锚点 `StartedAtUtc`）与业务结果（`TKWF_JobResult`，锚点 `CreateTime`）。扩展**不内建调度器**——由消费方经 BackgroundJob/Quartz/Hangfire 定时调用；V0.3.0 起经 `User.Use<IJobHistoryCleanupService>()` 解析（AddConstructibleService）：

```csharp
public class HistoryCleanupTask : DomainServiceBase   // V0.3.0：继承 DomainServiceBase，经 User.Use<接口>() 解析
{
    public HistoryCleanupTask(IDomainUser user) : base(user) { }

    public async Task CleanupAsync(CancellationToken ct)
        => await User.Use<IJobHistoryCleanupService>().CleanupAsync(ct);
}
```

- 分批大小 `CleanupBatchSize`（默认 500）——每轮每表最多删除条数，循环至不足一批/清空，防大表一次性删爆事务
- 时间锚点均有索引：`TKWFIX_JobExecution_StartedAt` / `TKWFIX_JobResult_CreateTime`（v0.2.0 补齐）
- 异常静默——单表清理失败 LogWarning，不阻断另一表

## 四、数据模型

### TKWF_JobExecution（JobExecutionEntity 执行历史）

| 字段 | 类型 | 说明 |
|------|------|------|
| Id | long | 主键自增 |
| JobId | string(64) | 调度器 JobId（弱关联透传） |
| JobType | string(1024) | 作业类型（AQN） |
| Provider | string(16) | builtin/hangfire/quartz |
| IsSuccess | bool | 是否成功 |
| IsCancelled | bool | 是否取消 |
| RetryAttempt | int | 第几次尝试 |
| DurationMs | long | 耗时毫秒 |
| StartedAtUtc | DateTime | 开始时间 UTC |
| CompletedAtUtc | DateTime | 完成时间 UTC |
| ErrorText | string? | 异常归档（nvarchar(max)） |
| TenantId | long? | 租户 Id |
| CreateTime | DateTime | 创建时间 UTC |

索引：TKWFIX_JobExecution_JobId / TKWFIX_JobExecution_Provider_Success / TKWFIX_JobExecution_StartedAt

### TKWF_JobResult（JobResultEntity 业务结果）

| 字段 | 类型 | 说明 |
|------|------|------|
| Id | long | 主键自增 |
| JobId | string(64) | 调度器 JobId |
| ResultType | string(32) | 结果类型（默认 "success"） |
| ResultJson | string? | 业务产出 JSON（nvarchar(max)） |
| Summary | string(512)? | 摘要 |
| CreateTime | DateTime | 创建时间 UTC |

索引：TKWFIX_JobResult_JobId / TKWFIX_JobResult_CreateTime（v0.2.0——历史清理时间锚点）

## 五、架构决策

- **列表 DTO 不含 ErrorText**（安全决策，对齐 AuditLogging 先例）——详情按 Id 取全量
- **统计 SQL 级聚合**（Oracle C1）——`Dac.CountAsync`（SQL COUNT(*) 分区计数）+ ORM 中性聚合 API `AggregateAvgAsync/AggregateMaxAsync`（v4.10.187 `TKW.Framework.Domain.Query`，SQL AVG/MAX 下推）——**禁 Dac.ToListAsync + 内存 GroupBy**
- **TryAddEnumerable 注册监听器**（Oracle C3）——多监听器可叠加，无注册时零开销
- **V0.3.0 领域自治根治（ADR90）**——4 门面（`IJobResultRecorder`/`IJobExecutionQueryService`/`IJobResultQueryService`/`IJobHistoryCleanupService`）实现继承 `DomainServiceBase`（经基类 `User` 获取用户上下文——IDomainUser 永不注册 DI，旧 TryAddScoped 构造注入 IDomainUser 生产解析必失败）+ `[DiContractIgnore]` 豁免 DI001；注册由 TryAddScoped 改 **`AddConstructibleService`**（接口可构造守卫工厂 + 实现类 throw-factory，消费方统一 `User.Use<接口>()` 解析）；`JobExecutionRecorder` 属**边界保留组**（实现主框架 `IBackgroundJobExecutionListener` 契约非 IDomainService——多实现集合 TryAddEnumerable 保持，ADR88 方案 i 懒加载窗口已收敛，本批不改代码）；测试宿主重写走生产路径（真实 DI + `DomainUser<TUserInfo>.BindScope` + `User.Use<接口>()` AOP）
- **V0.4.1（V4.10.55 ADR92/T3 特例收编）**——`JobExecutionRecorder` **泛型化 `JobExecutionRecorder<TUserInfo>` + ctor 移除 IDomainUser**：框架 §6.1 修正确认三桥 `GetServices` 裸枚举（BeginSystemScopeAsync 只设 StandaloneDomainUserAccessor，**不设 CurrentAopUser**）→ ctor(IDomainUser) 生产解析必失败（非"可用逃生通道"）；`IBackgroundJobExecutionListener` 非 `IDomainService`（TryAddEnumerableConstructible 约束不满足）→ 改接线型 ctor(`IDomainUserAccessor<TUserInfo>`, ILogger)，DataService 经 `IDomainUserAccessor.DomainUser`（三桥 System 帧内 SystemUser）NoAop 直建；Initializer 注册 `IDomainUserAccessor<TUserInfo>` → `StandaloneDomainUserAccessor<TUserInfo>`（TryAddSingleton）；**实体无执行者列、context 亦无执行者字段**（框架 §6.4.3"取执行者身份"建议前提不成立——以 SystemUser 落库等价实现）；测试宿主 D6/D10 走生产路径（BindScope + SetCurrentUser）；40 用例全绿
- **v0.1.0 无 ExecutionId**（Oracle C4）——JobExecution 后置写入，执行中不可得（YAGNI）
- **异常静默**——监听器/记录器异常不阻断作业执行，ILogger.Warning 记录
- **历史清理经 DataService 物理删**（v0.2.0）——`DeleteExpiredAsync` 先查过期 Id 列表（Take batchSize）再 `EntityDeleteBatchAsync`（hasSoftDelete:false，绝不用 `EntitySoftDeleteAsync`——会抛 InvalidOperationException）；`JobHistoryCleanupService` 只依赖 2 个 DataService + IOptions + ILogger，红线合规
- **不内建调度器**（v0.2.0）——BackgroundJobs 定位"持久化增强"，清理由消费方定时调度（BackgroundJob/Quartz/Hangfire），文档给接线示例

## 六、AI Agent 协作契约

1. **红线**：全部数据访问走 SG1 DataService（禁裸 ORM / 禁直接 IEntityDAC）
2. **实体范式**：partial + BCL `[Table]` + FreeSql 全限定 `[Column]` + `[DomainGenerateCode]` 不指定 UserType
3. **聚合范式**：SQL 级聚合（Dac.CountAsync + ORM 中性 `AggregateAvgAsync/AggregateMaxAsync`——禁 Dac.ToListAsync + 内存 GroupBy；v4.10.187 迁 `TKW.Framework.Domain.Query`）
4. **异常静默**：监听器/记录器 try/catch + ILogger.Warning

### 文档信息

- 归档日期: 2026-09-09
- 维护团队: TKW Framework Team
