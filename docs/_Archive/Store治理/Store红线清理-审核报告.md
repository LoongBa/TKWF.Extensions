# Store 红线清理（P2 存量治理）— 审核报告

> **性质**：跨扩展治理迭代审核报告（公开仓）｜ **阶段**：内部测试期｜ **权威源**：`docs/Store治理/v0.1.0-Store红线清理-开发方案.md`（Oracle 通过方案）+ `docs/数据访问红线与Store治理.md`（17 项台账）
> **适配状态**：**已通知**（`docs/适配通知/Store红线清理-适配通知.md`；文字通知足够、如无必要无需回执）

---

## 1. 阶段与范围

- **阶段**：内部测试期（默认）——不留 `[Obsolete]` 双通道/回退分支/迁移垫片；tag 仅确认版本、不构成兼容承诺。
- **范围**：17 项台账（**删除 10 / 改名 6 / 保留 1**）+ 同批附带清扫 `FreeSqlTagAnalysisService`→`TagAnalysisService`。
- **保留**：`NoOpPermissionStore : IPermissionStore`（契约实现、fail-closed 回退，治理文档 §6.2 基接口豁免）。

## 2. 变更清单（终态）

| 工作包 | 处置 | 结果 |
|---|---|---|
| WP1 Captcha | `CaptchaChallengeStateStore`→`CaptchaChallengeStateCache`（D 类，内存设施） | 完成；`TryAddSingleton` 注册同步 |
| WP1 SecurityLog | `ISecurityLogStore`/`SecurityLogStore`→`ISecurityLogSink`/`SecurityLogSink`（A 类正名，逻辑零变更） | 完成；契约包 + 实现 + AuthCenter 2 处消费点 + 测试 + 文档同步 |
| WP1 附带 | `FreeSqlTagAnalysisService`→`TagAnalysisService` | 完成 |
| WP2 Identity | 删除 `IUserStore`/`UserStore`/`IRoleStore`/`RoleStore`，12 方法折入 `UserManager` | 完成；写路径异常传播/读路径 Warning 降级；VEntity `GetRoles` 单查询保留；角色侧方法加 `Role` 前缀消歧 |
| WP3 Notifications | `INotificationStore`/`NotificationStore`→`INotificationInboxService`/`NotificationInboxService`；`NotificationPreferenceStore`→`NotificationPreferenceManager`；`NotificationSubscriptionStore`→`NotificationSubscriptionManager` | 完成；VEntity `UserNotificationView` 读路径不变；技术规范 README 已同步至 V0.7.0 |
| WP4 PrintTemplates | 删除 `ITemplateStore`/`TemplateStore`，`TemplateManager` 直组两 DataService | 完成；重复键异常传播用例保持同宿主验证 |
| WP5 Tagging | 删除 `ITagHitStore`/`FreeSqlTagHitStore`/`ITagRuleStore`/`FreeSqlTagRuleStore`，领域模型映射迁入两 DataService 手写分部 | 完成；`.g.cs` 未手改；强制重生成后陈旧 cref 已消解 |
| WP6 门禁 | 适配通知、健康自检棘轮、refs 与消费方同工作单元 | 完成（见 §4） |

## 3. 评审与修复闭环

### 3.1 方案评审（Oracle6，随机入口）
- 结论：**PASS WITH CONDITIONS**，原则偏离 0 条；R1 判 17 项分类全部正确；R2 P1–P13 对表无冲突。
- 条件 1：修正 §2 改名计数括注（7/18→6/17）——**已闭环**（方案按台账 17 行计，`SecurityLog` 对按 1 项）。
- 条件 2：WP2 补 12 方法折入门面后的暴露面复核——**已闭环**（`IUserManager`/`UserManager` 无 `[GenerateController]`、不在生成控制器清单；`[TKWFExtensionCapability]` 仅元数据；无需 `ExcludeMethods`/`[GenerateIgnore]`）。

### 3.2 代码审核（DeepGo，按本会话用户裁定替代 code-reviewer）
- 结论：**PASS WITH CONDITIONS**，无 P0。
- 条件 1（P1）：`_Framework/Notifications/README.md` 未更新仍教旧 API（V0.6.3）——**已修复**（全量符号改名 + V0.7.0 + 旧名改「已实施」现状注记）。
- 条件 2（P2）：`docs/Account/账户管理扩展-使用指南.md:76` 残留 `IUserStore`——**已修复**（→`IUserManager`）。
- 条件 3（P2）：PrintTemplates 两个 DataService 注释残留 `TemplateStore`——**已修复**（→`TemplateManager`）。
- 建议项（已处理）：Tagging `InitializeAsync` 自动加载在持久化未接线时由抛异常改为 Warning 降级（与原 Store 静默语义一致）；模板项目 doc 笔误与断言描述修正；HK-A5 契约实现豁免正则健壮性备注（当前无幽灵命中，留待工具迭代）。
- 审核确认：无 Obsolete/双通道/垫片；无伪层新增；无裸 ORM/`IEntityDAC<T>`；测试未走 Stub 掩盖守卫。

## 4. 验证证据

- **L0 编译门**：`dotnet build TKWF.Extensions.slnx` → **0 错误**（末次 9.03s）。
- **L1 受影响面定向测试**：Captcha 29 / SecurityLog 62 / Identity 70 / Notifications 78 / SignalR 14 / PrintTemplates 34 / Tagging 39 / Permissions 52 / Account 49 / AuthCenter 282 —— **全部 0 失败**（复审修复后复验 Tagging 39 / PrintTemplates 34 / Notifications 78 / Account 49 仍全绿）。
- **生成物**：`pwsh .\.xCodeGen\run-xcodegen.ps1 -Ext Tagging -Force` → 8 个 `.g.cs` 刷新，`TagRuleEntityDto.g.cs` 陈旧 `<see cref="ITagRuleStore"/>` 已消解；其余扩展无实体变更、无需重生成。
- **健康自检**：`pwsh .\build\build-ext-healthcheck.ps1` → **P0=0 / P1=0 / P2=0**，HK-A5=0；随后 `-UpdateBaseline` 收紧棘轮（基线现为空，旧 40 项含已不存在扩展）。
- **HK-A5 口径落地**：`build/build-ext-healthcheck.ps1` 增「实现 `I*Store` 契约的类豁免 + `.Abstractions` 目录排除」结构性判据（治理文档 §6.2）。
- **refs 与消费方同工作单元**：`pwsh .\build\build-ext-deployment.ps1 -SkipBuild -NoCleanOrphans` → refs 与 `build\extensions\refs` 时间戳一致（新 DLL 已可见）；DMP-Lite / EduPlatform **编译 0 错误**（DMP-Lite 18.21s / EduPlatform 7.21s）。
- **消费方测试**：DMP-Lite 全量测试因 **PostgreSQL `Npgsql: Timeout during reading attempt`**（fixture 初始化阶段连接超时）未能通过；与本次符号改名无关（DMP-Lite 无源码改动、编译通过、失败堆栈均落在 PG 读取/权限种子阶段）。EduPlatform 无代码耦合。记为环境性未验证项，**不视为本次回归**。

## 5. 适配状态与发布

- **适配通知**：`docs/适配通知/Store红线清理-适配通知.md`（三态状态行：tag 待同意 / 本地部署已执行 / 在线发布不适用）。
- **文字通知**：本迭代收尾在会话中向消费方（DMP-Lite / EduPlatform）发出文字通知；文字通知足够、如无必要无需回执（反馈未必等于回执；项目方主动发来的文字回执由用户决定是否落档）。
- **Tag**：按纪律须用户明示同意；本次迭代**只提交推送，不打 tag**。目标版本见方案 §8（SecurityLog v0.6.0 + Abstractions v0.2.0 / Notifications v0.7.0 / Tagging v0.5.0 / PrintTemplates v0.4.0 / Identity v0.6.0 / AuthCenter v0.16.0 / Captcha v0.1.1）。
- **回滚点**：refs 刷新前 revert 即净；之后 = revert 本仓提交 → 重跑部署脚本 → 消费方同步 revert。

## 6. 开放项

1. DMP-Lite 测试需在 PG 连接稳定环境复跑（环境性，非本次代码回归）。
2. Tag 需用户同意后逐个打；`docs/versions.json` 与根 README 表在 tag 后由 `build/gen-versions.ps1` 同步。
3. 框架组：xCodeGen 模板 doc-comment cref 由实体源生成的问题已通过强制重生成消解，无需转达；若未来模板再引入旧名 cref，按治理文档 §10 登记。
