# 数据访问红线与 Store 治理（判据 + 台账 + 豁免口径）

> **状态**：生效（2026-12-01 Oracle 裁定）｜ **性质**：§8 数据访问红线的细则承载（AGENTS 只留判据，判例台账在此）
> **关联**：`Agents_TKWF_Ext.md` §8（红线速查 + HK-A5 口径）｜ `docs/扩展模块健康自检与优化机制.md`（HK-A5 检查项）｜ 主框架 `01_核心原则/02-数据访问.md`（框架侧原则）

---

## 一、为什么需要这份文档

红线原文（2026-10-05）禁的是 **DataService 薄包装伪层**，不是 `Store` 这个词。健康自检 HK-A5 是**名字启发式**，会过捕：部分存量 `*Store` 是合法契约实现/领域适配/内存设施。本文件承载：

1. **判据三问**（判定某 Store 该留/该改/该删）；
2. **四类处置**与**存量台账**（随处置演进，§四）；
3. **HK-A5 豁免口径**（结构性豁免，逐条 justification）；
4. **新契约命名**（一次定型，避免未来再欠账）。

---

## 二、判据三问（按序，任一命中即定类）

| # | 问 | 判定 | 处置 |
|---|----|------|------|
| ① | **契约锚定**？实现 `.Abstractions` 包/主框架定义的接口？ | 是 → 契约实现（A 类） | 保留；类名呼应契约（`NoOpXxx : IXxx` 惯例）；**名不诚实时正名**（见台账 #2 `SecurityLogStore`→`SecurityLogSink`）；HK-A5 基接口豁免 |
| ② | **伪层**？方法面 1:1 镜像 DataService（或仅 `EntityXxxAsync` 透传），零映射零语义？ | 是 → 伪层（B 类） | **删除**；门面直组 `User.Use<具体 DataService>()`；映射/编排先找新家（见 §五） |
| ③ | **名字诚实**？名字如实反映角色？ | 否 → 命名债（D 类） | 正名：无 DB 内存设施 → `Cache`/`Holder`；实现类去 ORM 前缀（`FreeSql*`）；类名与所实现接口角色一致 |

> 是否**碰数据库**不是判定轴：`CaptchaChallengeStateStore` 不碰库但名字撒谎（D 类）；`SecurityLogStore` 碰库且合契约（A 类）。

## 三、四类处置 + 目标形态

| 类 | 定义 | 处置 | 目标命名 |
|---|---|---|---|
| **A 契约实现** | 实现 Abstractions/主框架契约，含真实映射/语义 | 保留（名不诚实则正名） | 呼应契约（`SecurityLogSink`/`NoOpPermissionStore`） |
| **B 伪层** | 无契约锚定 + 方法面镜像 DataService | 删除（门面直组 DataService） | — |
| **C 领域模型适配/业务语义门面** | 签名围绕非实体领域模型（映射是真实工作）或含业务语义 | 保留；类名去 ORM 前缀谎言 | `FreeSqlTagHitStore`→`TagHitStore` |
| **D 非持久化内存设施** | 零数据访问 | 正名 | `CaptchaChallengeStateStore`→`CaptchaChallengeStateCache` |

**新契约命名（一次定型）**：避免 `Store` 后缀——写端口用 `Sink`/`Writer`，读端口用 `Provider`/`Port`/`Manager`；公开契约接口名**不随意改**（已发布 NuGet；内部测试期允许破坏但须按 §五 顺序执行）。

---

## 四、存量台账（2026-12-01 裁定，17 项）

| # | 类/接口 | 类 | 处置 | 目标/说明 |
|---|---|---|---|---|
| 1 | `CaptchaChallengeStateStore` | D | 改名 | `CaptchaChallengeStateCache`（IMemoryCache，无 DB） |
| 2 | `SecurityLogStore` : `ISecurityLogStore` | A/正名 | **改名（第 6 项）** | `ISecurityLogSink` / `SecurityLogSink`——契约实现内容（append-only + 映射 + 失败钩子）全部保留，仅正名；终态主包不再有 `*Store` 类 |
| 3 | `NoOpPermissionStore` : `IPermissionStore` | A | 保留 | fail-closed 空对象；`TryAddScoped` 回退依赖 |
| 4–5 | `IUserStore` / `UserStore` | B | 删除 | `UserManager` 直组 4 个 DataService；写路径异常传播、读路径静默降级 |
| 6–7 | `IRoleStore` / `RoleStore` | B | 删除 | 同上；`GetRoles` VEntity 编排归 `UserManager` |
| 8–9 | `INotificationStore` / `NotificationStore` | C | 连接口改名 | `INotificationInboxService` / `NotificationInboxService`（收件箱业务语义） |
| 10 | `NotificationPreferenceStore` | D/命名 | 改名 | `NotificationPreferenceManager`（对齐所实现 `INotificationPreferenceManager`） |
| 11 | `NotificationSubscriptionStore` | D/命名 | 改名 | `NotificationSubscriptionManager` |
| 12–13 | `ITemplateStore` / `TemplateStore` | B | 删除 | 纯透传（6/6 方法 1:1），`TemplateManager` 直组两 DataService |
| 14–15 | `ITagHitStore` / `FreeSqlTagHitStore` | C/B | 删除 | 映射迁 `TagHitRecordEntityDataService` 手写分部（领域模型签名业务方法） |
| 16–17 | `ITagRuleStore` / `FreeSqlTagRuleStore` | C/B | 删除 | 同上（`TagRule` 模型映射入 `TagRuleEntityDataService` 分部） |

**同批附带清扫**（同款谎言，不在 17 内）：`FreeSqlTagAnalysisService` → `TagAnalysisService`；全仓 `rg "class FreeSql\w+|interface I\w+Store"` 兜底。

**终态**：主包 `*Store` 类/接口仅保留 `NoOpPermissionStore`（契约实现，名实相符）；`SecurityLog` 契约/实现正名为 `ISecurityLogSink`/`SecurityLogSink`（第 6 项改名，非保留）；`.Abstractions` 保留 `IPermissionStore` 等契约（目录排除）；HK-A5 finding = 0。

> **裁定来源**：Oracle4 终裁「删除 10 ｜ 改名 6 ｜ 保留 1 = 17」——初稿把 `SecurityLogStore` 误记为「A 保留」，与本节终态及 Oracle 计数冲突；2026-12-01 修正为 A 类正名（改名第 6 项），计数归位：删除 10 / 改名 6 / 保留 1。

---

## 五、映射/编排去哪（删层不丢逻辑）

| 迁移物 | 新家 | 边界 |
|---|---|---|
| `TagHit`↔`TagHitRecordEntity`、`TagRule`↔`TagRuleEntity` 映射 | 对应 **DataService 手写分部**（领域模型签名业务方法） | 与实体存取强耦合的映射/查询 → DataService 分部（先例：`SecurityLogEntityDataService.GetTopFailedByUserAsync` 返回领域统计） |
| Identity `GetRoles` VEntity 编排、角色分配 | **`UserManager` 门面** | 跨实体编排/事务/策略 → 门面 |
| PrintTemplates 版本生命周期 | `TemplateManager`（既有） | 纯透传无物可迁 |
| 异常语义 | A 类保留原语义（SecurityLog 静默有据）；B 类随迁时逐个定（Identity 写传播/读降级） | 不按模式一刀切 |

## 六、HK-A5 豁免口径（结构性，逐条 justification）

1. **`.Abstractions` 目录排除**（既有）——契约声明不是伪层。
2. **基接口豁免**（新增）——声明行实现 `I*Store` 的类豁免（契约治理实现；未来主框架 `I*Store` 形契约的主包实现自动覆盖）。现存命中：`NoOpPermissionStore`。
3. **逐文件豁免**（既有，保留 justification）——`Metrics/IMetricResultStore.cs`（消费方实现端口，`Store` 是诚实词）。
4. **棘轮基线随每批重生成**（删除/改名后重生成，防幽灵项/误放行）。

> **禁止**：为零容忍把名字改差（反向 gaming）；把伪层改名 `Repository` 换皮存活；删 `NoOpPermissionStore`（fail-closed 回退消失）。

## 七、迁移顺序（防 refs 断代）+ 回滚

1. **盘点**：`rg "ISecurityLogStore|INotificationStore|ITemplateStore|IUserStore|IRoleStore|ITagHitStore|ITagRuleStore"` 扫 DMP-Lite / EduPlatform / 本仓 `_Tests` / AuthCenter。
2. **本仓单批次**：17 项 + 附带清扫 + 跨扩展消费方适配 → slnx 0 错误 + L1 定向测试 → code-reviewer → 审核报告。
3. **刷 refs → 同一工作单元改消费方**：`build-ext-deployment.ps1` 推新 DLL 后立即改 DMP/EduPlatform 命中点并编译测试绿（消费方需新 DLL 才能编译新名；断代窗口收敛在同一工作单元，不隔夜、不推半成品）。
4. **全绿后**：提交推送 → 逐个 tag（需用户同意）。
5. **回滚点**：refs 刷新前（revert 即净）；之后 = revert 本仓 commit → 重跑部署脚本 → 消费方同步 revert。

## 八、版本与发布门禁

- 内部测试期 0.x minor 承载破坏（SecurityLog v0.6.0 + Abstractions v0.2.0、Notifications v0.7.0、Tagging v0.5.0、PrintTemplates v0.4.0、Identity v0.6.0、AuthCenter v0.16.0、Captcha v0.1.1）；tag 仅版本确认、不承诺兼容（见 AGENTS §5「兼容承诺起点 = 对外发布」）。
- **对外发布前置门禁**：HK-A5=0 + 公开 API 面冻结评审（「一次定型」检查点）——本次清理即首次执行。

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-01 | 初稿：Oracle 裁定落盘（判据三问 + 四类 + 17 项台账 + HK-A5 豁免 + 迁移顺序） |
| 2026-12-01 | 修正 `SecurityLogStore` 处置：初稿记「A 保留」与本节终态（仅 `NoOpPermissionStore` 保留）及 Oracle4 计数（删 10/改 6/留 1）冲突 → 改为 A 类正名 `ISecurityLogSink`/`SecurityLogSink`（改名第 6 项），同步 §二①/§三 A 行/§四终态。 |
