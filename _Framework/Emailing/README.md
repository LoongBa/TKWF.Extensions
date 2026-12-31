# TKWF.Ext.Emailing 邮件发送扩展技术规范

**状态**: 核心业务扩展 (Core Business Extension) | **版本**: V0.5.0（已发布 tag `Emailing/v0.5.0`，2026-12-31——领域自治整改：`SmtpEmailSender` 记录写入经 `StaticDomainInterceptor.CurrentContext.DomainUser` → `User.Use<EmailRecordEntityDataService>()`（非域帧 Warning 跳过不静默）；ctor 调整 `(IOptions, ILogger)`）；前版 V0.4.1（已发布 tag `Emailing/v0.4.1`，2026-12-30——D-008 UTC 修复：`CreateTime`/`SendTime` 统一 `DateTime.UtcNow`）；前版 V0.4.0（A5 Store-debt cleanup：删 `IEmailRecordStore`/`EmailRecordStore`，改 SG1 `EmailRecordEntityDataService` 直组；内容列 `Body` 无界；文档对齐） | **框架**: .NET 10

**核心约束**: SMTP 邮件发送、FreeSql 记录持久化、异常静默处理、SG1 声明式实体

---

## 一、需求分析 (Demand Analysis)

在领域驱动设计 (DDD) 的应用层中，常需对系统邮件进行发送与记录——如通知邮件、密码重置、营销邮件等。

- **发送耦合**：邮件发送直接依赖特定 SMTP 库（System.Net.Mail / MailKit），扩展无法做到发送方式无关。

- **记录缺失**：邮件发送后无持久化记录，无法审计发送历史、追踪失败原因。

- **配置割裂**：SMTP 配置散落在代码中，无法通过 `appsettings.json` 统一管理。

- **异常阻塞**：邮件发送失败时抛出异常，阻塞业务调用。

---

## 二、设计原理 (Design Principles)

本扩展采用 **"发送抽象 + ORM 无关持久化 + 异常静默"** 架构。

### 1. 结构分层

- **发送抽象 (`IEmailSender`)**：定义 `SendAsync(EmailMessage)` 操作。扩展提供 SMTP 默认实现。

- **SMTP 实现 (`SmtpEmailSender`)**：使用 MailKit 的 `SmtpClient` 发送邮件。异常静默处理（不阻塞业务）。

- **记录持久化（`EmailRecordEntityDataService`）**：SG1/xCodeGen 生成的 DataService——邮件记录 CRUD 经 `GetEntityByIdAsync` / `GetListByStatusAsync` / `UpsertAsync` / `DeleteByIdAsync` 直组（`User.Use<EmailRecordEntityDataService>()`）；**无手写 Store 薄包装**（`IEmailRecordStore`/`EmailRecordStore` 已随 A5 Store-debt cleanup 删除）。异常语义：发送器写记录经 `SaveRecordSafeAsync` 保持静默（只记 Warning），消费方直调 DataService 时数据库异常向上传播。

- **声明式实体 (`EmailRecordEntity`)**：SG1 化实体，`partial class` + `[DomainGenerateCode]`，FreeSql `[Column]` 特性。

### 2. 安全语义

- **异常静默**：发送失败时记录 Warning 日志，不抛出异常（不阻塞业务调用）。

- **TryAdd 语义**：`IEmailSender` 注册用 `TryAddScoped`——消费方自定义实现优先；扩展默认实现不覆盖消费方。

- **Scoped 生命周期**：`IEmailSender` Scoped，自动参与当前请求上下文；`EmailRecordEntityDataService` 由 SG1 自动注册（经 `User.Use<EmailRecordEntityDataService>()` 获取）。

### 3. 与主框架的关系

- 本扩展提供 `SmtpEmailSender` + `EmailingExtensionInitializer` 注册；邮件记录经 SG1 生成的 `EmailRecordEntityDataService` 持久化（无 Store 契约）。
- 消费方通过 `IEmailSender` 发送邮件，无需关心 SMTP 细节。

---

## 三、使用说明 (Usage Guide)

### 1. 宿主集成 (Hosting)

消费方引用 `TKWF.Ext.Emailing` 包，扩展经 `[TKWFExtension]` 被 SG1 编译期发现（生成能力清单）。**V4.9.85 起发现不自动启用**——消费方须在自身领域初始化器上声明白名单，三钩子才接线：

```csharp
[TKWFEnabledExtension(typeof(EmailingExtensionInitializer<>))]
public class XxxDomainInitializer : DomainHostInitializerBase<XxxUserInfo> { ... }
```

白名单声明后自动注册：`IEmailSender`（默认 `SmtpEmailSender`，TryAddScoped）；邮件记录访问经 SG1 自动注册的 `EmailRecordEntityDataService`（`IEmailRecordStore`/`EmailRecordStore` 已随 A5 Store-debt cleanup 删除）。

### 2. 发送邮件

```csharp
// 注入 IEmailSender
public class MyService(IEmailSender emailSender)
{
    public async Task SendWelcomeEmailAsync(string userEmail)
    {
        await emailSender.SendAsync(new EmailMessage
        {
            To = userEmail,
            Subject = "Welcome!",
            Body = "<h1>Welcome to our platform!</h1>",
            IsHtml = true
        });
    }
}
```

> ⚠️ **V0.4.0 记录持久化**：`IEmailRecordStore`/`EmailRecordStore` 已删除（A5 Store-debt cleanup）——`SmtpEmailSender` 直接经 `IServiceProvider` C1 延迟解析 SG1 自动注册的 `EmailRecordEntityDataService`；写记录失败仅 `LogWarning`（`SaveRecordSafeAsync`），不阻塞发送。消费方查询/管理记录请经 `User.Use<EmailRecordEntityDataService>()`（域作用域内）。

### 3. 配置选项

通过 `appsettings.json` 配置：

```json
{
  "TKWF": {
    "Emailing": {
      "SmtpHost": "smtp.example.com",
      "SmtpPort": 587,
      "SmtpUser": "user@example.com",
      "SmtpPassword": "your-password",
      "DefaultFrom": "noreply@example.com",
      "UseSsl": false,
      "IsEnabled": true,
      "RetryCount": 2,
      "RetryBaseDelayMilliseconds": 1000
    }
  }
}
```

`RetryCount`（默认 0 = 不重试）= 失败后额外重试次数，总尝试 = `RetryCount + 1`；`RetryBaseDelayMilliseconds`（默认 1000）= 指数退避基数，第 i 次重试前等待 `base * 2^(i-1)` 毫秒（如 1000 → 1s、2s、4s…）。`UseSsl`（默认 false，V0.1.1 起）：true = `SslOnConnect`（465 端口隐式 SSL），false = `StartTls`（587 标准）。

### 4. 自定义 IEmailSender

若需替换 `SmtpEmailSender`（如 SendGrid、Amazon SES）：

```csharp
// 消费方 ConfigureServices 中
services.AddScoped<IEmailSender, SendGridEmailSender>();
```

TryAdd 语义确保消费方实现优先。

---

## 四、核心组件清单 (Component List)

| **组件** | **职责** | **默认实现** |
|----------|---------|------------|
| **`IEmailSender`** | 邮件发送抽象 | `SmtpEmailSender`（本扩展） |
| **`EmailRecordEntityDataService`** | 邮件记录持久化（SG1/xCodeGen 生成：`GetEntityByIdAsync` / `GetListByStatusAsync` / `UpsertAsync` / `DeleteByIdAsync`） | 内置，经 `User.Use<EmailRecordEntityDataService>()` 解析（`IEmailRecordStore`/`EmailRecordStore` 已于 V0.4.0 删除） |
| **`EmailMessage`** | 邮件消息模型 | record 类型 |
| **`EmailRecordEntity`** | 邮件记录表实体（SG1 声明式） | 内置，`partial class` + `[DomainGenerateCode]` |
| **`EmailingUserInfo`** | 扩展专用用户类型（继承 SimpleUserInfo） | 内置 |
| **`EmailingOptions`** | 配置选项（`TKWF:Emailing` 节） | 内置 |
| **`EmailingExtensionInitializer`** | 扩展初始化器（三钩子） | 内置，`[TKWFExtension]` SG1 发现（能力清单）+ 消费方 `[TKWFEnabledExtension]` 白名单启用 |

> **V0.2.0**：`IEmailSender` / `EmailMessage` 契约迁至独立项目 [`TKWF.Ext.Emailing.Abstractions`](../Emailing.Abstractions/README.md)（ADR48 D7 依赖倒置）——实现项目与消费方共用，命名空间 `TKWF.Ext.Emailing` 不变（既有 `using` 零破坏）。

---

## 五、实体表结构 (Entity Schema)

`EmailRecordEntity` 映射到 `TKWF_EmailRecord` 表（V0.4.0；旧表名 `EmailRecord` 存量库按 `docs/扩展模块表前缀迁移-消费方通知.md` RENAME）：

| 列名 | 类型 | 说明 |
|------|------|------|
| Id | BIGINT (PK, Identity) | 主键 |
| To | NVARCHAR(512) | 收件人（多个以逗号分隔） |
| From | NVARCHAR(256) | 发件人地址 |
| Subject | NVARCHAR(512) | 邮件主题 |
| Body | NVARCHAR(MAX) | 邮件正文（无界文本） |
| IsHtml | BIT | 是否为 HTML 格式正文 |
| Status | NVARCHAR(32) | 发送状态（Pending / Sent / Failed） |
| ErrorMessage | NVARCHAR(MAX) | 错误信息（发送失败时记录；无界文本） |
| RetryCount | INT | 重试次数 |
| CreateTime | DATETIME | 记录创建时间 |
| SendTime | DATETIME | 实际发送时间（发送成功时记录） |

> **V0.4.0 内容列无界**：`Body` 显式 `[MaxLength]`（长度 -1）——Pg/SQLite `text`、SQL Server `nvarchar(max)`，防 Pg 22001（2026-11-14 事故红线）。`ErrorMessage` 已随 2026-12-01 批次加宽。**存量库需执行加宽 DDL**（`docs/内容列加宽-2026-12-01-DBA脚本.md` 第一批/第二批；`UseAutoSyncStructure` 只建新表/加新列、不改已有列）。

---

## 六、架构演进路线 (Architecture Roadmap)

### V0.2.0（已实施）
- **发送重试策略（指数退避）**——`EmailingOptions.RetryCount`（默认 0）+ `RetryBaseDelayMilliseconds`（默认 1000）配置化：失败按 `base * 2^(i-1)` 退避重试，取消不重试，最终失败异常静默保存 `Failed`（`record.RetryCount` 记录重试次数，不含首次尝试）
- **拆包 Abstractions（ADR48 D7）**——`IEmailSender` / `EmailMessage` 契约迁至 `TKWF.Ext.Emailing.Abstractions`，命名空间 `TKWF.Ext.Emailing` 零破坏

### V0.1.0（已实施）
- SMTP 邮件发送（MailKit）
- FreeSql 邮件记录存储
- 异常静默处理

### V0.3.0（已实施：v4.10.53 领域自治整改，ADR90；历史——Store 已于 V0.4.0 删除）
- `EmailRecordStore` 继承 `DomainServiceBase` + 注册改 `AddConstructibleService`（接口守卫工厂 + 实现 throw-factory）——消费方经 `User.Use<IEmailRecordStore>()` 解析（旧 TryAddScoped 构造注入 IDomainUser 生产解析必失败）
- `SmtpEmailSender` 内部接线型（`IEmailRecordStore` 经 C1 延迟解析——帧外发邮件先经 `User.Use<IEmailSender>()` 或 DomainServiceBase 基类 `User` 建立 AOP 帧，见 §三.2 注记）

### V0.4.0（已实施，2026-12-25——Store 删除差量 + 内容列无界收口）
- **Store 删除差量**：`IEmailRecordStore`/`EmailRecordStore` 随 A5 Store-debt cleanup 删除（`e7be330`）；记录访问改经 SG1 自动注册的 `EmailRecordEntityDataService`（`GetEntityByIdAsync`/`GetListByStatusAsync`/`UpsertAsync`/`DeleteByIdAsync`）；`SmtpEmailSender` 经 `IServiceProvider` C1 延迟解析 DataService，写记录失败保持异常静默
- **表前缀**：`TKWF_EmailRecord`（`c0319c4`；旧表名存量库按 `docs/扩展模块表前缀迁移-消费方通知.md` RENAME）
- **内容列无界**：`Body` 显式 `[MaxLength]`（长度 -1）——Pg/SQLite `text`、SQL Server `nvarchar(max)`；存量库 DDL 见 `docs/内容列加宽-2026-12-01-DBA脚本.md` 第二批
- 文档/注释同步（README/指南/源码注释表名与 Store 现状对齐）；测试补齐（schema 回归锁）；`cost.migrations: true`

### V0.5.0（候选，能力完善）
- 邮件模板引擎
- 批量发送支持
- 多 SMTP 提供者支持
- 邮件发送统计分析
- 附件支持
