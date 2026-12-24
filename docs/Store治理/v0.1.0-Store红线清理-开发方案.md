# Store 红线清理（P2 存量治理）— 开发方案

> **性质**：公开开发方案（实施前评审用）｜ **阶段**：内部测试期｜ **驱动源**：`docs/数据访问红线与Store治理.md` §四 17 项台账（2026-12-01 Oracle 裁定）
> **权威指针**：判据三问/四类处置/台账/豁免口径只在 `docs/数据访问红线与Store治理.md`（本方案不复制定义）；设计原则只在 `docs/扩展模块机制-设计原理与审核经验.md` §2（本方案按编号引用，不复述）；开发规则见仓库根 `Agents_TKWF_Ext.md` §3/§5/§8。
> **范围**：主包内手写 Store 类/接口的删除与正名（不含 `.Abstractions` 契约目录排除项）。**唯一保留**：`NoOpPermissionStore`。

---

## 1. 阶段确认

**结论：内部测试期（默认阶段）。**

- 依据：用户未声明切换对外期；`docs/扩展模块机制-设计原理与审核经验.md` §2 P11「阶段策略」默认内部测试期；仓库根 `Agents_TKWF_Ext.md` §5「兼容承诺起点 = 对外发布（2026-12-01 用户裁定）」——内部测试期 0.x minor 可承载破坏性重构。
- 本方案据此执行：**不留 Obsolete 双通道、不建回退分支、不写迁移垫片、不为兼容回退公开契约名**；删除即删除、正名即正名。
- tag 仅确认版本号与本地部署，**不构成兼容承诺**（AGENTS §5）；tag 创建/推送须用户明确同意（AGENTS §5 Tag 纪律）。
- 若后续用户裁定切换对外期，本方案须按 P11 对外期策略重新评审批次的兼容/弃用路径。

---

## 2. 目标与终态

**终态验收（机器可判）**：

1. **HK-A5 finding = 0**——`pwsh build/build-ext-healthcheck.ps1` 的 HK-A5 项无 P0/P1/P2，且基线重生成后不出现幽灵项。
2. 主包 `*Store` 类/接口**仅保留 `NoOpPermissionStore`**（A 类契约实现，`IPermissionStore` 在 `Permissions.Abstractions`，fail-closed 回退依赖）。
3. `.Abstractions` 目录内的契约（`IPermissionStore`、正名后的 `ISecurityLogSink`）按目录豁免口径不计为伪层。
4. 处置计数闭合：**删除 10 / 改名 6 / 保留 1 = 17**（与 `docs/数据访问红线与Store治理.md` §四 Oracle4 终裁一致）。

**六处改名（按符号，显式列全）**：

| # | 现符号 | 目标符号 | 备注 |
|---|--------|----------|------|
| 1 | `CaptchaChallengeStateStore` | `CaptchaChallengeStateCache` | D 类，无 DB 内存设施正名；`_Framework/Captcha/CaptchaChallengeState.cs:28` |
| 2 | `SecurityLogStore`（+ 契约 `ISecurityLogStore`） | `SecurityLogSink`（+ 契约 `ISecurityLogSink`） | A 类正名（原名不诚实）；契约在 `SecurityLog.Abstractions` |
| 3 | `INotificationStore` | `INotificationInboxService` | C 类连接口正名（收件箱业务语义） |
| 4 | `NotificationStore` | `NotificationInboxService` | 与 #3 成对 |
| 5 | `NotificationPreferenceStore` | `NotificationPreferenceManager` | 实现类已实现 `INotificationPreferenceManager`，仅正名 |
| 6 | `NotificationSubscriptionStore` | `NotificationSubscriptionManager` | 实现类已实现 `INotificationSubscriptionManager`，仅正名 |

> **附带清扫（不在 17 项内，同款谎言）**：`FreeSqlTagAnalysisService` → `TagAnalysisService`（`_Framework/Tagging/FreeSqlTagAnalysisService.cs:21`，去 ORM 前缀）。台账 §四「同批附带清扫」。

**十处删除（按符号，显式列全）**：

| # | 删除符号 | 所属 | 新家/去向 |
|---|----------|------|-----------|
| 1 | `IUserStore` | Identity 主包 | 方法迁 `UserManager`（组合 4 个 DataService） |
| 2 | `UserStore` | Identity 主包 | 同上 |
| 3 | `IRoleStore` | Identity 主包 | 方法迁 `UserManager`；`GetRoles` VEntity 编排归门面 |
| 4 | `RoleStore` | Identity 主包 | 同上 |
| 5 | `ITemplateStore` | PrintTemplates 主包 | 纯透传，`TemplateManager` 直组两 DataService |
| 6 | `TemplateStore` | PrintTemplates 主包 | 同上 |
| 7 | `ITagHitStore` | Tagging 主包 | 映射迁 `TagHitRecordEntityDataService` 手写分部 |
| 8 | `FreeSqlTagHitStore` | Tagging 主包 | 同上 |
| 9 | `ITagRuleStore` | Tagging 主包 | 映射迁 `TagRuleEntityDataService` 手写分部 |
| 10 | `FreeSqlTagRuleStore` | Tagging 主包 | 同上 |

**保留（1）**：`NoOpPermissionStore : IPermissionStore`（`_Framework/Permissions/…`，`TryAddScoped` fail-closed 回退；HK-A5 基接口豁免口径内）。

---

## 3. 工作包拆分（WP1–WP6）

> 六个工作包均在本仓单批次内完成；WP6 跨到「刷 refs → 同一工作单元改消费方 → 全绿 → 提交推送」。每个 WP 收尾即 L0 编译门 + 对应 L1 定向测试（§6）。

### WP1 — Captcha / SecurityLog 正名 + Tagging 分析服务去 ORM 前缀

**目标**：完成 #1、#2 两处改名与附带清扫，零逻辑改动（仅符号/文件/引用/文档）。

| 动作 | 具体路径 | 说明 |
|------|----------|------|
| 改名实现类 | `_Framework/Captcha/CaptchaChallengeState.cs:28`（class）、`:36`（ctor/`ILogger<T>`） | `CaptchaChallengeStateStore` → `CaptchaChallengeStateCache` |
| 改注册 | `_Framework/Captcha/CaptchaExtensionInitializer.cs:40`（doc）、`:60`（`TryAddSingleton<…>`） | 容器内单例注册名同步 |
| 契约改名 | `_Framework/SecurityLog.Abstractions/ISecurityLogStore.cs` → `ISecurityLogSink.cs` | `ISecurityLogStore` → `ISecurityLogSink`（append-only 写端口语义） |
| 实现改名 | `_Framework/SecurityLog/SecurityLogStore.cs:24` → `SecurityLogSink.cs` | class `SecurityLogStore` → `SecurityLogSink`；实现体（append + 映射 + 失败钩子）**原样保留** |
| 改注册 | `_Framework/SecurityLog/SecurityLogExtensionInitializer.cs:14/42/57` | `AddConstructibleService<ISecurityLogSink, SecurityLogSink>()` |
| 改消费点 | `_Framework/AuthCenter/FreezeService.cs:188`、`_Framework/AuthCenter/AuthFactorService.cs:328`、`_Framework/SecurityLog/SecurityLogFilterAttribute.cs:90/104` | `User.Use<ISecurityLogSink>()` / `context.DomainUser.Use<ISecurityLogSink>()` |
| 分析服务去前缀 | `_Framework/Tagging/FreeSqlTagAnalysisService.cs:21` → `TagAnalysisService.cs`；`_Framework/Tagging/TaggingExtensionInitializer.cs:70` | `FreeSqlTagAnalysisService` → `TagAnalysisService` |
| 文档同步 | `_Framework/SecurityLog/README.md`、`docs/SecurityLog/安全日志扩展-使用指南.md`、`_Framework/Captcha/README.md`、`docs/SmsCode/SMS验证码扩展-使用指南.md`（门禁章节）、`_Framework/Tagging/README.md` | 用 `rg "ISecurityLogStore|SecurityLogStore|FreeSqlTagAnalysisService"` 兜底清零 |
| 测试同步 | `_Tests/Extension.SecurityLog.Tests/`（`SecurityLogStoreTests.cs` 改名 `SecurityLogSinkTests.cs`、`SecurityLogTestHost.cs`、`SecurityLogQueryServiceTests.cs`、`SecurityLogFilterPipeline.cs`、`SecurityLogExtensionInitializerTests.cs`）、`_Tests/Extension.Captcha.Tests/CaptchaInitializerTests.cs`、`_Tests/Extension.Tagging.Tests/`（`TaggingV03Tests.cs`、`TaggingOptionsTests.cs`） | 断言目标从旧符号改为新符号 |

> **约束**：`Account` 只消费 `ISecurityLogQueryService`/`ISecurityLogAnalyticsService`（`_Framework/Account/LoginHistoryService.cs:125-133`），**不消费** SecurityLog 写端口——本 WP 不改 Account 代码。

### WP2 — Identity 删除两 Store，方法迁入 `UserManager`

**目标**：#4–7 删除（`IUserStore`/`UserStore`/`IRoleStore`/`RoleStore`）；`UserManager` 直接组合 4 个 DataService。

| 动作 | 具体路径 | 说明 |
|------|----------|------|
| 删文件 | `_Framework/Identity/IUserStore.cs`、`UserStore.cs`、`IRoleStore.cs`、`RoleStore.cs` | 全删 |
| 迁方法 | `_Framework/Identity/UserManager.cs` | 台账口径「12 方法」= `IUserStore` 10 方法 + `IRoleStore` 6 方法按能力归纳。用户侧：`GetByIdAsync`/`GetByUserNameAsync`/`GetByEmailAsync`/`GetListAsync`/`CreateAsync`/`UpdateAsync`/`DeleteAsync`/`GetRolesAsync`/`AssignRoleAsync`/`RemoveRoleAsync`；角色侧：`GetByIdAsync`/`GetByNameAsync`/`GetListAsync`/`CreateAsync`/`UpdateAsync`/`DeleteAsync` |
| 组合 4 DataService | `_Framework/Identity/UserManager.cs` | 由 `User.Use<IUserStore>()`/`User.Use<IRoleStore>()` 改为懒加载 `UserEntityDataService`、`UserRoleEntityDataService`、`RoleEntityDataService`、`UserRoleViewDataService`（VEntity 只读，`GetRoles` 单查询编排保留） |
| 异常语义 | `_Framework/Identity/UserManager.cs` | **写路径异常传播**（Create/Update/Delete/Assign/Remove 不吞）；**读路径静默降级 + `ILogger<UserManager>` Warning**（`catch when (ex is not OperationCanceledException)`，返回 null/空，替代原 Store 的无日志静默） |
| **暴露面复核（Oracle 条件 2）** | `_Framework/Identity/UserManager.cs` + `IUserManager.cs` | 12 方法折入门面后**验收必做**：若 `IUserManager` 走生成端点/SG2a 暴露面扫描，按 `ExcludeMethods`/`[GenerateIgnore]`（v4.10.113+ / ADR129 链）复核，防用户 CRUD 意外暴露到 REST/GraphQL；结论写入审核报告（对齐 §10 第 2 条 Tagging 条款） |
| 改注册 | `_Framework/Identity/IdentityExtensionInitializer.cs:16/39/41/57/58/75/78-80/90/95/100/103` | 删除 `AddConstructibleService<IUserStore, UserStore>` 与 `<IRoleStore, RoleStore>`；`SeedAdminRoleAsync` 经 System 作用域 `sysScope.System.Use<IUserManager>()` 调用（门面已含角色方法），`IRoleStore` 引用清零 |
| 文档同步 | `_Framework/Identity/README.md`、`docs/Identity/身份管理扩展-使用指南.md` | 删 Store 概念，改教 `User.Use<IUserManager>()` |
| 测试同步 | `_Tests/Extension.Identity.Tests/IdentityExtensionInitializerTests.cs`（`typeof(UserStore/RoleStore)` 断言）、`FreeSqlUserStoreTests.cs`、`FreeSqlRoleStoreTests.cs`（并入 `UserManagerTests.cs` 或改名 `UserManager*`）、`IdentityV03Tests.cs`、`IdentityTestHost.cs`、`IdentityProductionPathTests.cs` | 生产路径改为 `User.Use<IUserManager>()`；删除具体类型 throw-factory 断言 |

### WP3 — Notifications 四处正名（连接口 + 三实现类）

**目标**：#8–11 改名；**保持 VEntity `UserNotificationView` 读取路径不变**。

| 动作 | 具体路径 | 说明 |
|------|----------|------|
| 契约改名 | `_Framework/Notifications/INotificationStore.cs` → `INotificationInboxService.cs` | `INotificationStore` → `INotificationInboxService` |
| 实现改名 | `_Framework/Notifications/NotificationStore.cs:26` → `NotificationInboxService.cs` | class `NotificationStore` → `NotificationInboxService` |
| 实现正名 | `_Framework/Notifications/NotificationPreferenceStore.cs:28` → `NotificationPreferenceManager.cs` | class 名 → `NotificationPreferenceManager`（接口 `INotificationPreferenceManager` 不变） |
| 实现正名 | `_Framework/Notifications/NotificationSubscriptionStore.cs:22` → `NotificationSubscriptionManager.cs` | class 名 → `NotificationSubscriptionManager`（接口 `INotificationSubscriptionManager` 不变） |
| 改注册 | `_Framework/Notifications/NotificationsExtensionInitializer.cs:16/45/81/84/87` | `AddConstructibleService<INotificationInboxService, NotificationInboxService>`、`<INotificationPreferenceManager, NotificationPreferenceManager>`、`<INotificationSubscriptionManager, NotificationSubscriptionManager>` |
| **不触碰** | `_Framework/Notifications/UserNotificationView*`（VEntity 只读 DataService 路径） | 台账 §五：VEntity 单查询路径保持原样 |
| 文档同步 | `_Framework/Notifications/README.md`、`docs/Notifications/通知中心扩展-使用指南.md` | 更新门面名与用法 |
| 测试同步 | `_Tests/Extension.Notifications.Tests/`（`NotificationStoreTests.cs` 改名 `NotificationInboxServiceTests.cs`、`NotificationsExtensionInitializerTests.cs`、`NotificationSubscriptionManagerTests.cs`、`NotificationPreferenceTests.cs`、`Helpers.cs`）、`_Tests/Extension.Notifications.SignalR.Tests/TestHost.cs` | 具体类型引用/断言同步 |

### WP4 — PrintTemplates 删除两 Store，`TemplateManager` 直组两 DataService

**目标**：#12–13 删除（`ITemplateStore`/`TemplateStore`，6/6 方法 1:1 纯透传）。

| 动作 | 具体路径 | 说明 |
|------|----------|------|
| 删文件 | `_Framework/PrintTemplates/ITemplateStore.cs`、`TemplateStore.cs` | 全删 |
| 直组两 DataService | `_Framework/PrintTemplates/TemplateManager.cs:27` | 将 `Store` 懒加载替换为 `PrintTemplateEntityDataService`（`GetByKeyAsync`/`UpsertByKeyAsync`）+ `PrintTemplateVersionEntityDataService`（`GetByTemplateAndVersionAsync`/`GetActiveByTemplateAsync`/`ListVersionsByTemplateAsync`/`UpsertVersionAsync`）；版本生命周期逻辑留在 `TemplateManager` |
| 改注册 | `_Framework/PrintTemplates/PrintTemplatesExtensionInitializer.cs:11/31/34/48` | 删 `AddConstructibleService<ITemplateStore, TemplateStore>()`；保留 `AddConstructibleService<ITemplateManager, TemplateManager>()` |
| 文档同步 | `_Framework/PrintTemplates/README.md`、`docs/PrintTemplates/打印模板扩展-使用指南.md` | 删 Store 概念 |
| 测试同步 | `_Tests/Extension.PrintTemplates.Tests/TemplateManagerTests.cs`、`PrintTemplatesExtensionInitializerTests.cs` | 生产路径直测 `ITemplateManager`；删除 `typeof(TemplateStore)` 断言 |

### WP5 — Tagging 删除两 Store，映射迁入 DataService 手写分部（不碰 `.g.cs`）

**目标**：#14–17 删除；`TagHit`/`TagRule` 领域模型映射迁入对应 DataService **手写分部**。

| 动作 | 具体路径 | 说明 |
|------|----------|------|
| 删文件 | `_Framework/Tagging/ITagHitStore.cs`、`FreeSqlTagHitStore.cs`、`ITagRuleStore.cs`、`FreeSqlTagRuleStore.cs` | 全删 |
| 迁映射 | `_Framework/Tagging/DataServices/TagHitRecordEntityDataService.cs`（手写分部） | 迁 `TagHit`↔`TagHitRecordEntity` 映射/查询；领域模型签名业务方法 |
| 迁映射 | `_Framework/Tagging/DataServices/TagRuleEntityDataService.cs`（手写分部） | 迁 `TagRule`↔`TagRuleEntity` 映射/查询 |
| **禁改生成物** | `_Framework/Tagging/DataServices/TagHitRecordEntityDataService.g.cs:27`、`TagRuleEntityDataService.g.cs:27` | SG 基座，**不得手改**；如需新增分部能力用手写 `.cs` 同名分部 |
| 改注册 | `_Framework/Tagging/TaggingExtensionInitializer.cs:68/69/70`（删 68/69、改动 70）、` :95-96/104/118` | 删 `ITagRuleStore`/`ITagHitStore` 注册；启动加载改经 `TagRuleEntityDataService`（具体类 NoAop）或 `ITagService` |
| 说明服务 | `_Framework/Tagging/TagAnalysisService.cs`（WP1 已正名） | `LoadRulesFromStoreAsync` 形参类型随 WP1/WP5 调整 |
| 文档同步 | `_Framework/Tagging/README.md`、`docs/Tagging/标签服务扩展-使用指南.md` | 删 Store 概念，说明映射位于 DataService 分部 |
| 测试同步 | `_Tests/Extension.Tagging.Tests/TaggingV03Tests.cs`、`TaggingOptionsTests.cs`、`TaggingExtensionInitializerTests`（如存在） | 改经 DataService 分部/`ITagService` 断言 |

> **生成物 doc-comment cref**：`_Framework/Tagging/Entities/DTOs/TagRuleEntityDto.g.cs:22` 的 `<see cref="ITagRuleStore"/>` 是 xCodeGen 模板产物，**不在本地手改**——登记为框架组生成器/模板问题，随下次模板迭代修复（见 §10）。

### WP6 — 基线重生成、适配通知、版本表与消费方验证

| 动作 | 具体路径 | 说明 |
|------|----------|------|
| 重生成 HK-A5 基线 | `pwsh build/build-ext-healthcheck.ps1 -UpdateBaseline`（全仓 L1/L2） | 删除/改名后重生成棘轮基线（台账 §六 第 4 条）；确认 HK-A5 finding = 0、P0/P1/P2 = 0 |
| 适配通知 | 新建 `docs/适配通知/Store红线清理-适配通知.md`（单文档，按「消费方必做 / 扩展组自查」分节） | 记录契约改名/删除清单、无需数据迁移、DMP-Lite `IPermissionStore` 不受影响 |
| 版本表 | 仓库根 `README.md` 扩展一览「版本」列、`docs/versions.json`（tag 后由 `build/gen-versions.ps1` 生成） | 随 tag 同步（§8） |
| 文档路由 | `docs/AGENTS.md`（已路由到台账，核验无需改）、仓库根 `README.md` 架构模式段「禁手写 Store CRUD 包装」表述与终态一致 | 核验/微调 |
| 消费方验证 | `rg "ISecurityLogStore|ISecurityLogSink|INotificationStore|ITemplateStore|IUserStore|IRoleStore|ITagHitStore|ITagRuleStore"` 扫 DMP-Lite / EduPlatform | DMP-Lite 仅 `IPermissionStore`（保留）；EduPlatform 零代码耦合 |

---

## 4. 判据三问应用表（17 项逐条）

> 判据定义见 `docs/数据访问红线与Store治理.md` §二；下表只给「类 + 决定性问题 + 处置 + 台账证据指针」，不复制定义。

| # | 符号 | 类 | 决定性问题（命中即定类） | 处置 | 台账证据 |
|---|------|----|--------------------------|------|----------|
| 1 | `CaptchaChallengeStateStore` | D 命名 | ③ 名字诚实？否（无 DB 内存设施叫 Store） | 改名 `CaptchaChallengeStateCache` | §四 #1 |
| 2 | `SecurityLogStore` / `ISecurityLogStore` | A 正名 | ① 契约锚定？是（实现 Abstractions）→ A；名字不诚实 → 正名 | 改名 `SecurityLogSink` / `ISecurityLogSink` | §四 #2、§二① |
| 3 | `NoOpPermissionStore` / `IPermissionStore` | A 保留 | ① 契约锚定？是；名字诚实 → 保留 | 保留 | §四 #3 |
| 4 | `IUserStore` | B 伪层 | ② 伪层？是（方法面镜像 DataService） | 删除 | §四 #4–5 |
| 5 | `UserStore` | B 伪层 | ② 是 | 删除 | §四 #4–5 |
| 6 | `IRoleStore` | B 伪层 | ② 是 | 删除 | §四 #6–7 |
| 7 | `RoleStore` | B 伪层 | ② 是 | 删除 | §四 #6–7 |
| 8 | `INotificationStore` | C 业务语义 | ② 非伪层（收件箱业务语义）；③ 名字不诚实 | 连接口改名 `INotificationInboxService` | §四 #8–9 |
| 9 | `NotificationStore` | C 业务语义 | 同 #8 | 实现改名 `NotificationInboxService` | §四 #8–9 |
| 10 | `NotificationPreferenceStore` | D 命名 | ③ 实现类名与所实现 `INotificationPreferenceManager` 不一致 | 改名 `NotificationPreferenceManager` | §四 #10 |
| 11 | `NotificationSubscriptionStore` | D 命名 | ③ 同 #10（接口 `INotificationSubscriptionManager`） | 改名 `NotificationSubscriptionManager` | §四 #11 |
| 12 | `ITemplateStore` | B 伪层 | ② 伪层？是（6/6 方法 1:1 透传） | 删除 | §四 #12–13 |
| 13 | `TemplateStore` | B 伪层 | ② 是 | 删除 | §四 #12–13 |
| 14 | `ITagHitStore` | C/B | ② 方法面透传 → 删；映射迁 DataService 分部 | 删除 | §四 #14–15、§五 |
| 15 | `FreeSqlTagHitStore` | C/B | ② 删；③ 带 ORM 前缀谎言 → 不保留 | 删除 | §四 #14–15 |
| 16 | `ITagRuleStore` | C/B | ② 删；映射迁 DataService 分部 | 删除 | §四 #16–17 |
| 17 | `FreeSqlTagRuleStore` | C/B | ② 删；③ 去 ORM 前缀（删即消解） | 删除 | §四 #16–17 |

**附带清扫**：`FreeSqlTagAnalysisService` → `TagAnalysisService`（命名诚实，去 ORM 前缀；台账 §四 附注）。

---

## 5. 适配影响面（四轴）

| 轴 | 是否命中 | 证据/说明 |
|----|:--------:|-----------|
| **(a) 对外契约/端点签名** | **命中** | 公开接口改名/删除：`ISecurityLogStore`→`ISecurityLogSink`（`SecurityLog.Abstractions`）、`INotificationStore`→`INotificationInboxService`、删除 `IUserStore`/`IRoleStore`/`ITemplateStore`/`ITagHitStore`/`ITagRuleStore`。实现类多为 `internal`（`SecurityLogStore`/`NotificationStore`/`CaptchaChallengeStateStore`/`FreeSqlTagAnalysisService` 等），但接口面变化对引用方是编译期破坏。`IPermissionStore` 保留、签名不变。 |
| **(b) SG 生成物（消费方须重编）** | **命中** | 消费方引用上述类型/接口的项目编译期即失败，须重编；SG1b 能力清单按接口短名聚合，接口改名后消费方生成物随之变化。本仓 `*.g.cs` 不手改（Tagging 基座与 DTO 见 §3 WP5）。 |
| **(c) 配置/接线** | **命中（类型级）** | 本仓初始化器 DI 注册类型名变化（WP1–WP5）；`registry.Enable("SecurityLog"/"Notifications"/…)` 的扩展 Key 与配置节键**不变**。消费方若在 `User.Use<IUserStore>()` 等处以旧类型接线须同步（经扫描，DMP-Lite/EduPlatform 无此类消费）。 |
| **(d) 数据迁移** | **不命中** | 无表/列/索引/Schema 变更；实体与 `[Table]` 不动；VEntity `UserNotificationView` 读取路径保持。 |

**结论：需适配通知。**

- 单文档落点：`docs/适配通知/Store红线清理-适配通知.md`（按「消费方（项目组）必做 / 扩展模块组自查」分节，不按对象拆分）。
- 实际消费方代码改动窗口：**仅限本仓内部**（AuthCenter 3 处 `ISecurityLogStore` 调用点随 WP1 同批改）+ **DMP-Lite 的 `IPermissionStore` 完全不动**（保留）；EduPlatform 零代码耦合（仅 2 处 markdown 文本命中，非代码）。
- 通知纪律：有适配 → 必须发出文字通知消费方按文档自查；仅落文件未通知 = 收尾未完成（AGENTS §3 步骤 6）。

---

## 6. 验证计划

按 AGENTS §8 测试纪律三级分层执行（不改源码构建/测试以外的动作由实施批次执行；本方案为计划，不在此执行）：

1. **L0 编译门**：`dotnet build TKWF.Extensions.slnx` → **0 错误**（每次 WP 收尾与全批次收尾各一次）。
2. **L1 受影响面定向测试**（反向图 = 变更类型「单扩展内部 + 跨扩展契约消费」）：
   - Captcha：`_Tests/Extension.Captcha.Tests`
   - SecurityLog：`_Tests/Extension.SecurityLog.Tests`
   - Identity：`_Tests/Extension.Identity.Tests`
   - Notifications：`_Tests/Extension.Notifications.Tests` + `_Tests/Extension.Notifications.SignalR.Tests`
   - PrintTemplates：`_Tests/Extension.PrintTemplates.Tests`
   - Tagging：`_Tests/Extension.Tagging.Tests`
   - Permissions：`_Tests/Extension.Permissions.Tests` + `_Tests/Extension.Permissions.Consumer`（确认 `IPermissionStore`/`NoOpPermissionStore` 零回归）
   - Account：`_Tests/Extension.Account.Tests`（`ISecurityLogQueryService`/`AnalyticsService` 消费面）
   - AuthCenter：`_Tests/Extension.AuthCenter.Tests`（`ISecurityLogSink` 3 调用点）
3. **健康自检**：`pwsh build/build-ext-healthcheck.ps1` → **P0/P1/P2 = 0 + HK-A5 = 0**；随后 `pwsh build/build-ext-healthcheck.ps1 -UpdateBaseline` 重生成基线并复核无幽灵项。
4. **刷 refs → 同一工作单元改消费方**：`.\build\build-ext-deployment.ps1 -Cleanup` 推新 DLL → 同一工作单元完成消费方编译/测试（§5）；**断代窗口不隔夜、不推半成品**。
5. **tag 纪律**：所有测试绿 + 审核报告落盘后，**tag 须用户明确同意**方可创建/推送（AGENTS §5）。

---

## 7. 回滚点

| 回滚点 | 条件 | 动作 |
|--------|------|------|
| **R1：刷 refs 之前** | 本仓批次尚未推 DLL 到部署根 | 直接 `git revert`/丢弃本仓改动 → 净回滚，消费方零影响 |
| **R2：刷 refs 之后** | 新 DLL 已推部署根 | revert 本仓 commit → 重跑 `build-ext-deployment.ps1` 回推旧 DLL → 消费方同步 revert 本工作单元改动。窗口内（同一工作单元）执行，避免断代隔夜 |

> 回滚不依赖兼容垫片（内部测试期不建双通道）；回滚 = 实现层撤销，非契约双写。

---

## 8. 版本清单（内部测试期破坏批次）

> 版本口径见 `docs/数据访问红线与Store治理.md` §8；tag 仅版本确认、不承诺兼容（AGENTS §5）。**tag 创建/推送须用户同意。**

| 包 | 目标版本 | 破坏点 |
|----|----------|--------|
| `SecurityLog` | **v0.6.0** | `SecurityLogStore`/`ISecurityLogStore` → `SecurityLogSink`/`ISecurityLogSink` |
| `SecurityLog.Abstractions` | **v0.2.0** | 契约接口 `ISecurityLogStore` → `ISecurityLogSink` |
| `Notifications` | **v0.7.0** | `INotificationStore`/`NotificationStore` → `INotificationInboxService`/`NotificationInboxService`；两实现类正名 Manager |
| `Tagging` | **v0.5.0** | 删 `ITagHitStore`/`FreeSqlTagHitStore`/`ITagRuleStore`/`FreeSqlTagRuleStore`；`FreeSqlTagAnalysisService`→`TagAnalysisService` |
| `PrintTemplates` | **v0.4.0** | 删 `ITemplateStore`/`TemplateStore` |
| `Identity` | **v0.6.0** | 删 `IUserStore`/`UserStore`/`IRoleStore`/`RoleStore` |
| `AuthCenter` | **v0.16.0** | 内部 `ISecurityLogStore` 调用点改 `ISecurityLogSink`（对外行为不变，随契约同步） |
| `Captcha` | **v0.1.1** | `CaptchaChallengeStateStore` → `CaptchaChallengeStateCache`（internal 重命名） |

> 打 tag 后同步 `README.md` 版本列 + `_Framework/{扩展}/README.md` + `docs/versions.json`（`build/gen-versions.ps1`）+ 主框架变更记录。

---

## 9. 评审门禁

| 阶段 | 门禁 | 执行方 | 产出 |
|------|------|--------|------|
| **方案评审（实施前，必做）** | Oracle 随机道 **R1 求最优 / R2 合规复审**；prompt 须显式要求加载 `tkwf-ext-design-principles` 并读本仓 `docs/扩展模块机制-设计原理与审核经验.md` P1–P13（定义在文档，本方案只按编号引用） | Oracle | 阶段确认 + 三问 + P1–P13 对表 + 四轴适配影响面 + 证据锚点；`PASS WITH CONDITIONS` 逐条闭环、`FAIL/BLOCKER` 修订重审 |
| **代码审核（实施后）** | **按用户指定由 DeepGo / DeepGoHy4 做代码审核**（本批次**不使用** `code-reviewer`）；逐文件审 + 双向有效性/回归证据核查 | DeepGo / DeepGoHy4 | 代码审核意见（文件+行号+动作+优先级） |
| **审核报告** | 由 Sisyphus（主 Agent）**亲自编写/更新**，不得委派；落 `docs/Store治理/v{版本}-Store红线清理-审核报告.md`；**必含「适配状态」行**（`无需适配 / 已通知（附文档链接）/ 待适配`，禁止留空） | Sisyphus | 审核报告（含适配状态行） |
| **收尾自检** | `pwsh build/build-ext-healthcheck.ps1` P0/P1/P2=0 + HK-A5=0；适配已文字通知消费方（有适配时） | 实施批次 | 自检报告 + 通知回执 |

> 简单变更一轮评审的豁免不适用本批次：涉及 17 项台账 + 跨扩展契约 + 多扩展版本 → 必须 R1+R2 两轮。

---

## 10. 风险与开放项

1. **消费方重编窗口**：契约改名/删除后，消费方需新 DLL 才能编译新名。缓解：刷 refs 与消费方改动收敛在**同一工作单元**（§6/§7），不隔夜、不推半成品。经扫描，DMP-Lite 仅 `IPermissionStore`（保留）、EduPlatform 零代码耦合，实际风险面小。
2. **SG1b/ExcludeMethods 暴露面**：扩展 DataService 走 SG1b fallback，`ExcludeMethods` 自 v4.10.113 生效、`[GenerateIgnore]` 最高优先。删除 Store 并迁移方法到 DataService 分部时，须核对业务方法是否被误纳入生成端点（默认纳入）；收敛暴露面用 `ExcludeMethods`/`[GenerateIgnore]`（见 `tkwf-extension` §4.3 第 9 条）。
3. **测试按具体类型断言 throw-factory**：5+ 初始化器测试以 `typeof(XxxStore)` 断言描述符（Identity/Notifications/PrintTemplates/Captcha/SecurityLog）。删/改名后**必须同步测试**，不能只改源码；否则 L1 失败。已列入各 WP「测试同步」。
4. **生成物 doc-comment cref**：`TagRuleEntityDto.g.cs:22` 的 `<see cref="ITagRuleStore"/>` 为 xCodeGen 模板产物，**不在本地手改**；登记为框架组生成器/模板问题（模板更新后重生成消解）。同理 Tagging 两个 DataService `.g.cs:27` 基座不得手改。
5. **文档/README 同步**：6 扩展 README + 使用指南 + 根 README 版本列 + `docs/versions.json` 必须随代码同步；漏更新即 §6.1「已删 Store 仍被文档教学」型漂移（`docs/扩展模块机制-设计原理与审核经验.md` §6.1 复核 grep）。
6. **不建兼容垫片**：内部测试期按 P11 不保留 Obsolete 双通道/回退分支/迁移垫片；不得为「让旧消费方少改」回退公开契约名（违反红线 + P11）。
7. **HK-A5 基线棘轮**：Store 检测按「扩展目录 + 类型名」作键（`build/build-ext-healthcheck.ps1` HK-A5 逻辑），删除/改名后**必须 `-UpdateBaseline` 重生成**，否则旧键成幽灵项或误放行。
8. **开放项**：xCodeGen 模板 doc-comment cref 修复归框架组（生成器/模板），本批次只登记不本地修；待模板更新后重生成 `TagRuleEntityDto.g.cs` 复验。

---

## 变更记录

| 日期 | 变更 |
|------|------|
| 2026-12-01 | 初稿：按 `docs/数据访问红线与Store治理.md` §四 17 项台账（删 10 / 改 6 / 留 1）+ 判据三问 + 四轴适配影响面落开发方案；WP1–WP6 拆分；适配结论「需适配通知」（单文档 `docs/适配通知/Store红线清理-适配通知.md`）；版本清单按台账 §8。 |
