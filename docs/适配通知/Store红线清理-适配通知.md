---
framework: false
extensions: []
axes: [contract, wiring]
breaking: true
status: required
---

# Store 红线清理 — 适配通知

> 内部测试期破坏性清理（删除 10 / 改名 6 / 保留 1 = 17），按 `docs/数据访问红线与Store治理.md` 执行；本通知是**唯一**面向消费方的适配文档。

**状态行**：
- **tag**：已合入主线（提交 `9408360`，2026-12-01）；`SecurityLog/v0.6.0`、`SecurityLog.Abstractions/v0.2.0`、`Tagging/v0.5.0` 已于 **2026-12-30** 随存量包补发批次打 tag；其余受影响包（Notifications / Identity / AuthCenter / Captcha / PrintTemplates）已随各自版本发布
- **本地部署**：已刷新（`build/refs` 与 `build/extensions/refs` 一致）
- **在线发布**：未发布（内部测试期，待「发布」动作）

---

## 消费方（项目组）必做

1. **无需源码改动（已核实）**：DMP-Lite 代码耦合的仅 `IPermissionStore`（`DmpPermissionStore.cs:11/16/19`、`PlatformPermissionStore.cs:11/15`、`DmpDomainInitializer.cs:287/289`、`PlatformDomainInitializer.cs:126`、`PlatformFederationAdminService.cs:57/58`、`PlatformAuditAccessPolicy.cs:15/16` + 6 个测试文件）——该契约**保持不改名、不删除**（`NoOpPermissionStore` 仍为 fail-closed 默认）。EduPlatform 零代码耦合（仅 2 处 markdown 提及）。
2. **必须重编**：本次变更含公开契约/接口改名与删除，二进制引用失效。扩展模块组刷新 refs 后，请在同一工作单元内完整重编 DMP-Lite / EduPlatform 并跑测试；窗口不隔夜、不推半成品。
3. **如有仓外自定义实现**：若消费方自建过下表任一接口的实现，按映射改名/迁移；本次为断代升级，不提供 Obsolete 别名或双通道。

| 原符号 | 新形态 |
|---|---|
| `ISecurityLogStore` / `SecurityLogStore` | `ISecurityLogSink` / `SecurityLogSink`（契约包 `SecurityLog.Abstractions`） |
| `INotificationStore` / `NotificationStore` | `INotificationInboxService` / `NotificationInboxService` |
| `NotificationPreferenceStore` | `NotificationPreferenceManager` |
| `NotificationSubscriptionStore` | `NotificationSubscriptionManager` |
| `IUserStore` / `UserStore`、`IRoleStore` / `RoleStore` | 删除；逻辑并入 `UserManager`（经 `User.Use<UserManager>()`） |
| `ITemplateStore` / `TemplateStore` | 删除；逻辑并入 `TemplateManager` |
| `ITagHitStore` / `FreeSqlTagHitStore`、`ITagRuleStore` / `FreeSqlTagRuleStore` | 删除；领域模型映射与业务方法迁入 `TagHitRecordEntityDataService` / `TagRuleEntityDataService` 手写分部 |
| `CaptchaChallengeStateStore` | `CaptchaChallengeStateCache` |
| `FreeSqlTagAnalysisService` | `TagAnalysisService` |
| `IPermissionStore` / `NoOpPermissionStore` | **保持不变** |

4. **无配置 / 数据迁移**：无 JSON 配置键变更、无表名/实体/DTO 变更、无 REST 端点 URL 变更；Captcha 为纯内存设施，无持久化类型名。

---

## 扩展模块组自查

- [ ] `dotnet build TKWF.Extensions.slnx` 0 错误（L0）。
- [ ] L1 受影响面测试全绿：Captcha / SecurityLog / Identity / Notifications(+SignalR) / PrintTemplates / Tagging / Permissions / Account / AuthCenter。
- [ ] `pwsh build/build-ext-healthcheck.ps1` → P0/P1/P2=0 且 HK-A5=0；随后 `-UpdateBaseline` 收紧棘轮。
- [ ] `pwsh build/build-ext-deployment.ps1` 刷新 refs；同工作单元内消费方重编 + 测试绿。
- [ ] 各扩展 README / 使用指南删 Store 概念；根 README 版本表与 `docs/versions.json` 同步（tag 后由 `build/gen-versions.ps1` 生成）。
- [ ] 方案 Oracle 评审（R1/R2）+ DeepGo/DeepGoHy4 代码审核；审核报告落 `docs/{扩展名}/vX.Y.Z-Store红线清理-审核报告.md`，含「适配状态 = 已通知（本文档链接）」行。
- [ ] Tag 仅在用户明示同意后逐个打（见版本清单）。

---

## 版本与反馈（反馈未必等于回执；如无必要无需回执）

| 包 | 目标版本（台账 §8） |
|---|---|
| SecurityLog / SecurityLog.Abstractions | v0.6.0 / v0.2.0 |
| Notifications | v0.7.0 |
| Tagging | v0.5.0 |
| PrintTemplates | v0.4.0 |
| Identity | v0.6.0 |
| AuthCenter | v0.16.0 |
| Captcha | v0.1.1 |

**反馈**：文字通知即完成交付，**如无必要无需回执/回写**；如遇问题由用户决定是否转达或落档。

---

## 不适用声明

当前为**内部测试期**：本次清理不提供 `[Obsolete]` 兼容别名、回退分支或迁移垫片；tag 仅确认版本号与本地部署，**不构成兼容承诺**。对外期（用户明示切换后）的 SemVer / 弃用周期另行约定。
