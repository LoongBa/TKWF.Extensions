# PG 测试容器物理事务验证 — 审核报告

> **迭代**：PG 测试容器评估（任务看板 §三 开放待办，用户 2026-11-30 裁定推进）
> **性质**：测试基建增强（A 级物理事务覆盖），零生产代码 / 零扩展版本 / 零 NuGet 发布
> **方案**：[v0.1.0-PG测试容器物理事务验证-开发方案.md](./v0.1.0-PG测试容器物理事务验证-开发方案.md)
> **审核链**：Oracle 8 方案评审（PASS WITH CONDITIONS，10 条件闭环）→ 实施（DeepGo）→ code-reviewer 首审（附条件通过，2 重要条件）→ 整改 → code-reviewer 复审（PASS）
> **报告执笔**：Sisyphus（主 Agent，按 AGENTS §3 职责亲自编写，不委派）

---

## 一、交付清单

| 类别 | 文件 | 说明 |
|---|---|---|
| 依赖 | `Directory.Packages.props` | + `Testcontainers.PostgreSql` 4.17.0 / `FreeSql.Provider.PostgreSQL` 3.5.311 / `xunit.v3.extensibility.core` 3.2.2（对齐框架 CPM） |
| 基建 | `_Tests/Extension.Testing.Pg/TKWF.Ext.Testing.Pg.csproj`（新） | 独立 PG 测试支撑项目（双模式引用 + PG 依赖隔离） |
| 基建 | `_Tests/Extension.Testing.Pg/PgTransactionTestBase.cs`（新） | PG 宿主基类：单一共享 UoWManager + 真实 FreeSqlTransactionManager + TRUNCATE 隔离 |
| 测试 | `Extension.OrganizationUnit.Tests/OrganizationUnitPgTransactionTests.cs`（新） | A 级 Commit 闭环 + 回滚自检门（2 Fact） |
| 测试 | `Extension.FeatureManagement.Tests/FeatureManagementPgTransactionTests.cs`（新） | A 级多层 FeatureValue Commit（1 Fact） |
| 测试 | `Extension.Approval.Tests/ApprovalPgTransactionTests.cs`（新） | A 级三实体中途异常回滚 / 无部分成功（1 Fact） |
| 配置 | 3 个目标测试 csproj + `TKWF.Extensions.slnx` | Pg ProjectReference + `TKWF.Domain.Testing.xUnit` 双模式引用块 + slnx 注册 |
| 文档 | 开发方案 + 本审核报告 | 方案含评审记录与整改闭环 |

---

## 二、评审与整改闭环

### 2.1 Oracle 8 方案评审：PASS WITH CONDITIONS（10 条件）

| 条件 | 闭环位置（方案 §6） |
|---|---|
| C-1 单一共享 UoWManager 铁律 | §3.2 D3（含禁止照抄 OU per-DAC 反例） |
| C-2 外层事务 scope 骨架 | §2.2 用例骨架 + §3.3 步骤 4 |
| C-3 FeatureManagement 多层 FeatureValue 口径 | §2.2 |
| C-4 csproj 双模式引用 | §3.1 + §3.3 步骤 3 |
| C-5 PG provider + 版本 4.17.0 | §3.3 步骤 1 + §四 |
| C-6 xUnit 集合机制 | §3.2 D5 + §3.3 步骤 3 |
| C-7 PG 视图方言（跳过） | §3.2 D4 |
| C-8 OU 冒烟含回滚自检 | §2.2 + §3.3 步骤 4 |
| C-9 禁用/无需钉子 | §3.3 步骤 2 |
| C-10 验收自洽/数据隔离/CI 注记 | §3.4 + §3.3 步骤 3 + §3.2 D6 |

### 2.2 code-reviewer 首审：附条件通过（无 BLOCKER），2 项重要条件

| # | 重要条件 | 整改动作 | 复审结论 |
|---|---|---|---|
| ① | Docker 可用→全绿证据缺失（本机仅 Skip） | 本机无 Docker 属环境限制（ADR100 §4.5 合法三态）；4 条 A 级用例实证 SKIP 非 FAIL；CI 首跑验证留后续 | ✅ 接受（附 CI 前置待核实，见 §四） |
| ② | PG 依赖加在 Shared 致 41 项目传递膨胀 | D1 改为独立项目 `Extension.Testing.Pg`；Shared `git checkout` 恢复 HEAD（diff=0）；3 目标 csproj 改引 Pg；slnx 注册 | ✅ 真正闭环（assets 实证 Account 零传递） |

### 2.3 复审（code-reviewer）：**PASS**

两项条件闭环确认，未引入事务语义 / 命名空间 / 编码回归。低危观察 3 项记录于 §四，不阻断。

---

## 三、验证证据

| 项 | 结果 |
|---|---|
| L0 编译门 `dotnet build TKWF.Extensions.slnx -c Release` | **0 错误**（42 存量警告） |
| L1 `Extension.OrganizationUnit.Tests` | 68 通过 / 2 跳过（A 级 PG）/ **0 失败** |
| L1 `Extension.FeatureManagement.Tests` | 131 通过 / 1 跳过 / **0 失败** |
| L1 `Extension.Approval.Tests` | 83 通过 / 1 跳过 / **0 失败** |
| A 级 PG 用例 | 4 条（OU 2 + FM 1 + Approval 1）全部本地 SKIP（Docker daemon 不可用），非 FAIL |
| 依赖隔离 | `Extension.Account.Tests` assets `libraries`/`targets` 中 Testcontainers/Npgsql/Docker.DotNet = **0**；仅 centralPackageVersions 元数据含版本名 |
| Shared 恢复 | `git diff -- _Tests/Extension.Testing.Shared/` 为空 |
| slnx 注册 | `dotnet sln list` 含 `TKWF.Ext.Testing.Pg.csproj`；全 slnx Release 构建 0/0 |
| 编码 | 新增文件 UTF-8 无 BOM / LF；既有文件仅增量 diff，无 EOL/BOM 规范化伪 diff |

**关键正确性核实（code-reviewer 反编译/源码级）**：
- `FreeSqlTransactionManager` + DAC 共享同一 `UnitOfWorkManager`，内层 `BeginAsync`（Propagation.Required）命中活动事务返回 `UnitOfWorkVirtual`（Commit 空操作 / Rollback 透传）——C-2 外层 scope 语义成立
- `ITransactionScope.Dispose` 仅在未提交未回滚时自动回滚，显式 `Commit()`/`Rollback()` 后 dispose 安全（无二次回滚）
- 回滚自检门（OU/Approval）：若装配空转（per-DAC autocommit），0 行断言必失败——具备真实判别力
- TRUNCATE 表名与实体 `[Table]` 逐一核对一致

---

## 四、遗留与边界（低危，不阻断）

| # | 项 | 说明 |
|---|---|---|
| 1 | **CI 首跑验证待排期** | 本机无 Docker → A 级用例仅 Skip；CI 侧框架 `EnsureAvailable()` 有 `Assert.Fail` 兜底（不会静默跳过）。但 CI 当前有前置阻塞：`TKWF.CodeGeneration` 锁 `4.10.156-local`（nuget.org 无、CI 无 local-feed 源），而 fw-online 判据仅查 `TKWF.Domain`（4.10.156 已在线）→ build-test 触发时 restore 可能 NU1101。属既存基础设施问题，非本迭代引入；待框架发正式号或 CI 配 local-feed 后，在 CI 首跑确认 4 条 A 级用例全绿。 |
| 2 | **refs 测试 DLL 噪声** | Pg（及既有 Shared）为测试支撑项目但 `IsTestProject` 非 true，`_PushToRefs` 会将其 DLL 推入消费方可见 refs。无功能危害，符合 Shared 既有形态；后续可在 `_PushToRefs` 增加测试支撑项目排除条件统一治理。 |
| 3 | **Approval `ApprovalAppendEntity` 未建表** | 当前用例不触达加签/会签路径（Submit 写实例 + 任务），安全；后续若加 Append 相关 A 级用例需补 `AddEntityDac` + `SyncStructure` + TRUNCATE。 |

---

## 五、结论与后续

- **审核结论：通过**（Oracle 方案评审条件全闭环 + code-reviewer 复审 PASS）。
- **迭代状态**：实施 + 本地验证完成；**未打 tag、未发布 NuGet、未改生产代码**。
- **下一步**：① CI 前置（local-feed / 正式号）就绪后，首跑确认 4 条 A 级 PG 用例全绿；② 届时若需固化本迭代，按 AGENTS §5 征求用户同意后打 tag（纯测试基建，可按构建基建无前缀 v tag 或独立决定）；③ 任务看板 §六 补登本迭代完成记录。

---

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-11-30 | 初版：方案评审（Oracle 10 条件）→ 实施 → 首审（2 重要条件）→ 整改 → 复审 PASS → 本报告 |
