# TKWF.Ext.SecurityLog 安全日志扩展技术规范

**状态**: 核心业务扩展 (Core Business Extension) | **版本**: V0.6.0（已发布 tag `SecurityLog/v0.6.0`，2026-12-30——Store 红线清理改名 `ISecurityLogSink`/`SecurityLogSink` + 4 新事件常量 Freeze/Unfreeze/Bind/Unbind + ADR167 同 Scope 顺序 await）；前版 V0.3.0（契约拆包）+ V0.3.1（聚合 SQL 下推）+ V0.3.2（ADR88 A 批整改）+ **V0.4.0（领域自治根治，ADR90）** | **框架**: .NET 10

**核心约束**: 认证/授权安全事件自动记录（AOP 过滤器采集，不改主框架）+ 只增不改（append-only）+ 数据访问红线合规（全走 SG1 DataService）+ 异常静默 + 查询 API（列表 DTO 不含 Detail）

---

## 一、定位

**安全事件记录**——登录成功/失败、登出、改密、密码重置、账户锁定、注册、挑战等认证事件自动落库（含 IP/UA/结果/详情/关联 ID），并提供分页/过滤查询 API。**安全日志是登录历史的唯一数据源**（Account V0.3.0 登录历史消费本扩展查询，不重复建表）。

### 与 AuditLogging 划界

| 维度 | AuditLogging | SecurityLog（本扩展） |
|------|-------------|----------------------|
| 记录对象 | 方法调用事件（ServiceName/MethodName/ArgumentsJson/DurationMs） | 安全事件（EventType/IpAddress/UserAgent/Result） |
| 采集点 | `FilterBuilder.AddAuditLog()` 全局（声明式排除） | `FilterBuilder.AddSecurityLog()` 全局（**CanWeGo 正向白名单**，只拦安全方法） |
| 匿名事件 | 默认不记（IsEnabledForAnonymous=false） | **默认记录**（登录失败匿名事件是核心场景） |
| 数据语义 | 业务操作追踪 | 认证/授权留痕（暴力破解/合规审计） |

两者并存：方法调用审计归 AuditLog，安全事件归 SecurityLog。

---

## 二、安装接线

### 1. 消费方引用 + 白名单启用（V4.9.85 必需）

```xml
<!-- 消费方 .csproj -->
<ProjectReference Include="..\..\_Framework\SecurityLog\TKWF.Ext.SecurityLog.csproj" />
```

> **契约拆包（v0.3.0，ADR48 D7）**：查询/分析契约（`ISecurityLogQueryService`/`ISecurityLogAnalyticsService`/`ISecurityLogSink` + DTO/Options）现定义于 `TKWF.Ext.SecurityLog.Abstractions`（命名空间保持 `TKWF.Ext.SecurityLog`）——本体经 ProjectReference 引用 Abstractions；消费方**仅引 Abstractions 即可用查询 API**；启用扩展（初始化器/过滤器）仍需引本体。

```csharp
using TKWF.Ext.SecurityLog;

[TKWFEnabledExtension(typeof(SecurityLogExtensionInitializer<>))]
public class MyDomainInitializer : DomainHostInitializerBase<MyUserInfo>
{
    // 启用后自动注册（V0.4.0 领域自治根治，ADR90）：
    //   AddConstructibleService 三接口——ISecurityLogSink + ISecurityLogQueryService + ISecurityLogAnalyticsService
    //   （接口 = 可构造守卫工厂：仅 User.Use<接口>() AOP 路径可解析，域外解析抛 InvalidOperationException；
    //    实现类 = throw-factory：禁止直接 DI 解析）+ SecurityLogEntityDataService（SG ADR61 自动注册）+ Options
}
```

> **V0.4.0（V4.10.53 ADR90 领域自治根治）**：三领域服务（`SecurityLogSink`/`SecurityLogQueryService`/`SecurityLogAnalyticsService`）继承 `DomainServiceBase`（经基类 `User` 获取用户上下文——IDomainUser 永不注册 DI，旧 TryAddScoped 构造注入 IDomainUser 生产解析必失败）+ `[DiContractIgnore]`（运行时手写注册豁免 DI001）；Initializer 注册由 `TryAddScoped` 改 **`AddConstructibleService`**（三接口守卫工厂 + 实现类 throw-factory，消费方经 `User.Use<ISecurityLogSink>()` 等解析）；`SecurityLogFilterAttribute` 的 Sink 解析改 `context.DomainUser.Use<ISecurityLogSink>()`（域过滤器经 Use\<T\> AOP 窗口解析域服务，对齐 `PermissionFilterAttribute` 先例——旧 `GetOptionalService` 在守卫工厂下静默失败）。Analytics ctor 依赖 `IOptions`——Initializer `AddOptions<SecurityLoggingOptions>()` 默认值兜底。
```

### 2. 启用采集过滤器（opt-in，对齐 AddAuditLog 先例）

```csharp
protected override void ConfigureGlobalFilters(FilterBuilder<MyUserInfo> builder)
{
    builder.AddSecurityLog();   // 全局注册——CanWeGo 白名单只拦截 AuthController/IPasswordResetFlow 安全方法
}
```

采集路径（C1 实测确认）：**Domain AOP 过滤器**——`AuthController` 经 `User.Use<IAuthController>()` 调用时由装饰器路由进 `StaticDomainInterceptor`，全局过滤器随管线执行；`IPasswordResetFlow` 实现作为 AOP 目标或方法名命中时同样拦截。

### 3. 查询安全事件

```csharp
// V0.4.0（领域自治根治）：领域服务门面经 User.Use<ISecurityLogQueryService>() 解析（禁构造注入——DI004 零豁免）
public class SecurityAuditService : DomainServiceBase
{
    public SecurityAuditService(IDomainUser user) : base(user) { }

    public async Task AnalyzeAsync()
    {
        var queryService = User.Use<ISecurityLogQueryService>();

        // 按 IP + 事件类型分页查询（暴力破解分析）
        var result = await queryService.GetListAsync(new SecurityLogQueryInput
        {
            IpAddress = "203.0.113.7",
            EventType = "Login",
            Result = "Failed",
            Take = 50
        });

        // 详情（含 Detail 全文）
        var detail = await queryService.GetDetailAsync(result.Items[0].Id);

        // 统计失败次数
        var failedCount = await queryService.CountAsync(new SecurityLogQueryInput
        {
            UserName = "alice",
            Result = "Failed"
        });
    }
}
```

### 4. 配置选项

`appsettings.json`：

```json
{
  "TKWF": {
    "SecurityLog": {
      "Enabled": true,
      "EventTypes": ["Login", "Logout", "Lockout"]   // 空 = 全部；false 时过滤器零开销
    }
  }
}
```

---

## 三、事件类型与采集点

| EventType | 拦截方法 | Result 判定 |
|-----------|---------|------------|
| Login | `LoginByPasswordAsync` / `LoginByContextAsync` | 正常返回 = Success；`AuthenticationException` = Failed + Detail（异常消息，脱敏） |
| Logout | `LogoutAsync` | 正常返回 = Success |
| PasswordChange | `ChangePasswordSecureAsync` | 返回值 `RegisterResult.Success` |
| PasswordReset | `InitiateResetAsync` / `CompleteResetAsync`（`IPasswordResetFlow` 实现） | 返回值 `bool` / `ResetResult.Success` |
| Lockout | `LoginByContextAsync` 锁定分支 | **判定（C4）**：`AuthenticationException` 消息含"锁定"关键字（**异常消息文案耦合——主框架改文案需回归，无守卫测试**） |
| Register | `RegisterSecureAsync` | 返回值 `RegisterResult.Success` |
| Challenge | `RequestChallengeAsync` | 正常返回 = Success |
| **Freeze / Unfreeze** | **（扩展直写——非过滤器采集）** AuthCenter 冻结/解冻门面经 `User.Use<ISecurityLogSink>()` 直写（ADR-AuthCenter-密码策略与口令协议 决策 7——`UserName` 填被冻结账号，操作者在 `Detail`） | 直写方自控 |
| **Bind / Unbind** | **（扩展直写——非过滤器采集，V0.11.0）** AuthCenter `AuthFactorService` 认证因素绑定/解绑直写审计副本（领域事实源 `AuthFactorEvent`，ADR-AuthCenter-认证因素模型与冻结解绑） | 直写方自控 |

**Result 判定细则**：
- 异常路径仅 `AuthenticationException` 记 Failed；**其他异常不记录**（保持原异常语义，不吞不遮蔽）。
- 成功路径按返回值承载的业务失败判定（`RegisterResult`/`ResetResult`/`bool` 为 false → Failed）。
- `UserName` = **尝试用户名**（请求输入优先，防枚举语义下保留审计来源）；登录成功后回填 `UserId`。

---

## 四、只增不改语义（Oracle C2）

- `SecurityLogEntity` / `SecurityLogEntityDataService` **无 Update/Delete 业务方法**、**不标 `[GenerateController(FromDataService=true)]`**——不生成任何管理端点。
- 写路径一（过滤器采集主路径）：`SecurityLogFilterAttribute` → `ISecurityLogSink.SaveAsync` → `SecurityLogEntityDataService.EntityCreateAsync`（追加写）。
- 写路径二（扩展直写——V0.3.1+，ADR-AuthCenter-密码策略与口令协议 决策 6/7）：扩展可经 `User.Use<ISecurityLogSink>()` 直写安全事件（须自读 `IOptions<SecurityLoggingOptions>` 门控：`Enabled=false` 或 `EventTypes` 非空且不含目标事件类型时跳过写入——绕过过滤器内 `SecurityLogFilterAttribute` L110 门控，补齐语义对齐）。先例：AuthCenter 冻结/解冻门面直写 `Freeze`/`Unfreeze` 事件、认证因素绑定/解绑直写 `Bind`/`Unbind` 事件（V0.11.0，ADR-AuthCenter-认证因素模型与冻结解绑）。
- `CreateTime` 列 `[Column(CanUpdate = false)]` 列级兜底。
- 数据访问红线合规：Sink/QueryService **不注入 IFreeSql / IEntityDAC**，全走 SG1 DataService。

## 五、实体表结构

`SecurityLogEntity` → `TKWF_SecurityLog` 表：

| 列名 | 类型 | 说明 |
|------|------|------|
| Id | BIGINT (PK, Identity) | 主键 |
| EventType | NVARCHAR(32) | Login/Logout/PasswordChange/PasswordReset/Lockout/Register/Challenge/Freeze/Unfreeze/Bind/Unbind（后四者**扩展直写**——事件表直写语义：扩展门面经 `ISecurityLogSink` 直写审计副本、写入方自控，见 §三/§四） |
| EventCategory | NVARCHAR(32) | Authentication（v0.1.0 均为 Authentication） |
| UserName | NVARCHAR(128) | 尝试用户名（登录失败 = 请求输入） |
| UserId | BIGINT? | 认证成功后回填 |
| IpAddress | NVARCHAR(64) | 客户端 IP（IAmbientContext["ClientIp"]） |
| UserAgent | NVARCHAR(512) | 客户端 UA（IAmbientContext["UserAgent"]，无则 null） |
| Result | NVARCHAR(16) | Success/Failed |
| Detail | NVARCHAR(MAX) | 详情（异常消息，脱敏——不含密码/令牌） |
| CorrelationId | NVARCHAR(128) | 关联 ID（链路追踪；V0.5.0 由 64 加宽至 128，对齐 AuditLog/`AuditCorrelationId.MaxLength`） |
| CreateTime | DATETIME (UTC) | 记录创建时间 |

**索引**：`TKWFIX_SecurityLog_UserEventTime`（UserName+EventType+CreateTime）/ `TKWFIX_SecurityLog_IpTime`（IpAddress+CreateTime）

> 注：Detail 用 `StringLength = -1`（nvarchar(max) 等价，跨 Provider 映射），对齐 JobResultEntity 先例。

## 六、查询 API（列表 DTO 不含 Detail）

- `GetListAsync(SecurityLogQueryInput)`：过滤 UserName（LIKE）/IpAddress（LIKE）/EventType（精确）/Result（精确）/FromUtc/ToUtc（CreateTime UTC）+ Skip/Take（默认 50 上限 200）；**`SecurityLogListItemDto` 不含 Detail**（安全决策 D5：Detail 含异常消息，列表不拉大字段/敏感信息）。
- `GetDetailAsync(long id)`：含 Detail 全文。
- `CountAsync(SecurityLogQueryInput)`：同条件计数。

## 七、边界

- ✅ **异常检测聚合**（失败次数 TopN by 用户名/来源 IP）——v0.2.0 已实施（`ISecurityLogAnalyticsService`：GetTopFailedUsersAsync / GetTopFailedIpsAsync，内存 GroupBy 范式，对齐 Tagging GetFrequencyAsync）
- ✅ **保留天数清理**——v0.2.0 已实施（`SecurityLoggingOptions.RetentionDays` 默认 90 + `CleanupBatchSize` 默认 500；`ISecurityLogAnalyticsService.CleanupExpiredAsync` 分批清完）
  > **运维语义**：清理经 DataService 物理删除，受**域用户全局查询过滤器**影响——属**系统运维操作**，调用方建议在**系统帧/无域用户过滤器上下文**执行（如后台作业宿主），非普通用户请求内触发。
  > **决策记录（打破"只增不改" Oracle C2）**：保留清理引入**物理删除**路径——合规留存窗口（默认 90 天）下过期记录必须可回收，否则日志无限膨胀。限定：① 仅 `DeleteExpiredAsync` 单点物理删（`hasSoftDelete:false`，绝不走 `EntitySoftDeleteAsync`——对未启用软删实体抛 InvalidOperationException）；② 无管理端点/单条删除；③ `CreateTime` 仍 `CanUpdate=false`（列级不可改）、聚合仍只读。**主框架 ADR 待用户许可后补录**，本次以代码注释 + 本 README 承担决策记录职责。
- ❌ 安全事件实时推送（WebSocket/SignalR）——v0.2.0 之后（超出后端扩展范围）
- ❌ Account"登录历史"UI/接口——Account V0.3.0 消费本扩展查询
- ❌ 修改主框架（AuthController/IAccountLockoutPolicy 不动）

## 八、与主框架的关系

- `SecurityLogFilterAttribute<TUserInfo>` 派生 `DomainFilterAttribute<TUserInfo>` + 实现 `IExceptionAwareFilter`（异常路径触发 PostProceed）——对齐 `AuditLogFilterAttribute` 模式。
- IP 经 `IAmbientContext["ClientIp"]`（对齐 `AuthController.GetClientIp`）；`CanWeGo` 白名单判定 `Target is IAuthController` / `Target is IPasswordResetFlow` / 方法名集合。
- `ISecurityLogSink` / `ISecurityLogQueryService` / `SecurityLogEntry` 均为扩展侧自建接口（不修改主框架）。

## 九、组件清单（Component List）

| **组件** | **职责** | **默认实现** |
|----------|---------|------------|
| **`SecurityLogEntity`** | 安全日志表实体（SG1 声明式，11 列，只增不改 + CreateTime UTC） | 内置，`partial class` + `[DomainGenerateCode]` |
| **`SecurityLogFilterAttribute<TUserInfo>`** | 安全事件采集过滤器（Domain AOP + CanWeGo 白名单 + Result/Lockout 判定） | 内置（消费方 opt-in：`builder.AddSecurityLog()`） |
| **`ISecurityLogSink`** | 安全事件写入存储（追加写） | `SecurityLogSink`（internal sealed，委托 DataService；契约定义于 SecurityLog.Abstractions） |
| **`ISecurityLogQueryService`** | 分页/过滤查询 + 详情 + 计数（列表 DTO 不含 Detail） | `SecurityLogQueryService`（internal sealed，委托 DataService；契约定义于 SecurityLog.Abstractions） |
| **`ISecurityLogAnalyticsService`** | v0.2.0 异常检测聚合（失败次数 TopN by 用户名/来源 IP）+ 保留天数清理 | `SecurityLogAnalyticsService`（internal sealed，委托 DataService + IOptions + ILogger，异常静默；契约定义于 SecurityLog.Abstractions） |
| **`SecurityLogEntityDataService`** | SG1 DataService——CRUD 转发 + v0.2.0 聚合（GetTopFailedByUserAsync/GetTopFailedByIpAsync）+ 清理（DeleteExpiredAsync） | xCodeGen 生成（.g.cs + 手写分部业务方法） |
| **`SecurityLogEventTypes`** | v0.2.0 事件类型/结果/分类字符串常量（收敛字面量） | 内置静态类（契约定义于 SecurityLog.Abstractions） |
| **`SecurityLoggingOptions`** | 配置（`TKWF:SecurityLog`）：Enabled / EventTypes / v0.2.0 RetentionDays(90) + CleanupBatchSize(500) | 内置，`[Options]` + SG1 绑定（契约定义于 SecurityLog.Abstractions） |
| **`SecurityLogExtensionInitializer`** | 扩展初始化器（三钩子：Options + DataService + 三接口 AddConstructibleService 注册 + 过滤器 opt-in） | 内置，`[TKWFExtension]` SG1 发现 |

## 十、V0.3.1 简述（聚合 SQL 下推——V4.10.39 分组聚合 API）

- **异常检测聚合 SQL 下推**：`GetTopFailedByUserAsync`/`GetTopFailedByIpAsync` 经框架 ORM 中性聚合 API `AggregateGroupCountAsync(key, topN)`（v4.10.187 `TKW.Framework.Domain.Query`）——SQL `GROUP BY + COUNT + ORDER BY COUNT DESC + LIMIT` 全下推（替代 `Take(100_000)` + 内存 GroupBy，消除全量拉取）；空白键过滤 `!string.IsNullOrWhiteSpace` 一并下推 SQL（`WHERE trim(UserName/IpAddress) <> ''`）
- 对齐框架审核报告 §六（v4.10.39-分组聚合API；v4.10.187 迁 ORM 中性 `Aggregate*Async`，FreeSql / EF Core 双通道）；使用指南补 ORM 中性聚合 API 说明

## 十一、V0.3.0 简述

公开契约拆包至 `TKWF.Ext.SecurityLog.Abstractions`（ADR48 D7），命名空间保持 `TKWF.Ext.SecurityLog`，行为零变化。

<!-- EOF -->
