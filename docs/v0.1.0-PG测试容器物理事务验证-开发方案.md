# PG 测试容器物理事务验证 — 开发方案

> **来源**：任务看板 §三 开放待办「PG 测试容器评估（转达建议 2）」——用户 2026-11-30 裁定推进。
> **前置依据**：本仓 `docs/测试约定-SQLite物理事务与Noop限制.md` §四（PG 容器增强评估，已给出方案与覆盖建议）；框架 v4.10.72 ADR100 基座（`PgContainerTestFixture` / `[PgContainerRequired]` / `DockerDaemonGuard` 泛化就绪）。
> **性质**：测试基建增强（A 级物理事务覆盖），不改生产代码、不改任何扩展包版本。
> **阶段**：非对外期（纯测试基建，不发布 NuGet 包、不打产品 tag）。
> **评审**：Oracle 8 PASS WITH CONDITIONS（2026-11-30）——10 条条件 C-1~C-10 已逐条闭环（见 §六），闭环后方可实施。

---

## 一、元原则三问（tkwf-design-principles）

1. **若无历史，我会怎么设计？** → 共享测试基建项目提供 PG 容器 fixture + 每个目标扩展 1 个 A 级物理事务测试（Commit 闭环 / 回滚原子性），Docker 不可用发现期 Skip、CI 强制 Fail。即本方案。
2. **理由里有"因为已有 X"吗？** → "沿用 SQLite + Noop"的理由是历史惯性（§一 实证已证伪物理事务覆盖）；删除该理由后应选 PG 容器补唯一缺口。
3. **是否为兼容留尾巴？** → 否。现有 SQLite/Noop/Recording 测试全部保留（B/C 级覆盖），只新增 A 级 PG 用例，双轨并存非替换。

---

## 二、现状与目标

### 2.1 现状（缺口）

| 项 | 现状 | 证据 |
|---|---|---|
| 扩展测试 DB | SQLite `:memory:` + NoopTransactionManager | `docs/测试约定-*` §一 |
| 物理事务覆盖 | **零**——Noop 空操作，写路径直连池，无 Commit/Rollback 物理闭环 | §一/§三 |
| 事务结构覆盖 | RecordingTransactionManager（仅统计调用次数） | `OrganizationUnitTransactionTests.cs` |
| 框架 PG 基座 | ✅ 就绪：`PgContainerTestFixture` / `[PgContainerRequired]` / `DockerDaemonGuard`（v4.10.72 ADR100） | `_Domain.Testing/xUnit/PgContainer/` |
| 扩展侧落地 | **零**——3 测试项目 csproj 无 `Testcontainers.PostgreSQL` / `TKWF.Domain.Testing.xUnit` 引用 | 本轮核查 |

### 2.2 目标

3 个目标扩展各 ≥1 条 **A 级 PG 物理事务测试**（用例骨架统一为「外层 `tm.Begin()` scope 包裹多门面调用」——C-2）：

- **OrganizationUnit**：外层 scope 内 `CreateAsync`(OU) + `AssignUserAsync`(OUUser) → Commit → 两表数据一致（**Commit 闭环 + 级联原子性**）；冒烟另含回滚 Fact「写入 → 显式 throw → `scope.Rollback()` → 断言两表 0 行」作为装配自检门（C-8）
- **FeatureManagement**：外层 scope 内多层 `FeatureValue` 行（Global + User）批量写入 → Commit → 行均落库（**Commit 闭环**）——功能定义是内存 Contributor 不落库、非 Global 层 `SetValueAsync` 无 TM 包裹（`FeatureManager.cs` L157-174），故不用"定义+项"口径（C-3）
- **Approval**：外层 scope 内流程定义 + 实例 + 任务三实体 → `StartAsync` 中途显式 throw → `scope.Rollback()` → **无部分成功**（**回滚原子性**，核心）

**用例骨架（所有 A 级 Fact 统一形态）**：
```csharp
[PgContainerRequired]                       // 发现期 daemon Skip
public async Task Xxx() {
    _fx.EnsureAvailable();                  // 执行期容器 Skip/Fail（CI Fail / 本地 Skip）
    using var scope = tm.Begin();           // 外层物理事务 scope
    await facade.Write1Async(...);          // 内层门面 TM.BeginAsync 经 Propagation.Required 加入外层
    await facade.Write2Async(...);
    // Commit 用例：scope.Commit() 后断言两表一致
    // 回滚用例：显式 throw → scope.Rollback() → 断言 0 行
}
```

Docker 不可用 → 本地发现期 Skip（合法三态 ADR100 §4.5），CI 强制 Fail（承诺不可静默跳过）。不改任何生产代码 / 扩展版本 / NuGet 包；现有 B/C 级测试零改动。

---

## 三、设计

### 3.1 架构（共享基建 + 3 测试项目复用）

```
_Tests/Extension.Testing.Pg/                     ← 新增独立 PG 基建项目（单一事实源 + 依赖隔离；code-reviewer 整改）
  PgTransactionTestBase.cs                        （PG FreeSql + 真实 TM + 域宿主，单一共享 UoWManager）
  TKWF.Ext.Testing.Pg.csproj                      ← Testcontainers.PostgreSql(4.17.0) + FreeSql.Provider.PostgreSQL(3.5.311) + TKWF.Domain.Testing.xUnit(双模式) + ProjectReference Shared

_Tests/Extension.Testing.Shared/                 ← 恢复原状（移除本轮 PG 相关依赖，避免污染 41 个引用项目）
  （无 PG 代码/依赖）

_Tests/Extension.{OU/FeatureMgmt/Approval}.Tests/
  {Ext}PgTransactionTests.cs                      ← 各 1 个 A 级物理事务类（[PgContainerRequired] + CollectionDefinition）
  对应 csproj                                     ← ProjectReference 改指 Extension.Testing.Pg + 各加 TKWF.Domain.Testing.xUnit 双模式引用块（C-4）
```

### 3.2 关键设计决策

| # | 决策 | 理由 |
|---|---|---|
| D1 | PG 基建放**独立项目** `Extension.Testing.Pg`（非 `Extension.Testing.Shared`） | 单一事实源 + **隔离依赖**：Shared 被 **41 个**测试项目引用，若把 PG 依赖放 Shared 会传递污染全部测试项目（Testcontainers/Npgsql/FreeSql.Provider.PostgreSQL/Docker.DotNet 等，code-reviewer 实证 Account 项目 assets 含 Testcontainers 37 处）。独立 Pg 项目仅 OU/FM/Approval 三项目引用；3 测试 csproj 另加 `TKWF.Domain.Testing.xUnit` 双模式引用块（C-4，DLL 模式 raw Reference 不跨 ProjectReference 传递） |
| D2 | 复用框架 `PgContainerTestFixture` + `[PgContainerRequired]`，不自建容器管理 | 框架基座已封装 daemon/容器双事实源 + 独立库 + 发现期 Skip（ADR100 评审闭环），零重复造轮子 |
| D3 | 真实 `FreeSqlTransactionManager` + **单一共享 `UnitOfWorkManager`** | A 级目标 = 物理 Commit/Rollback 闭环，必须真实 TM。**铁律（C-1）**：UoWManager 单例/Scoped，所有 `FreeSqlEntityDAC<T>` 经 `sp.GetRequiredService<UnitOfWorkManager>()` 取同一实例，TM 用同一实例构造（`new FreeSqlTransactionManager(sp.GetRequiredService<UnitOfWorkManager>())`）。**禁止照抄 OU 宿主 per-DAC `new UnitOfWorkManager(...)` 形态**（`OrganizationUnitTestHost.cs` L108-112——每 DAC 分立 UoW，事务永远包不住写入）；生产对齐 `FreeSqlAppBuilderExtensions.cs` L141-149 |
| D4 | PG 建表 `AutoSyncStructure(true)` 在事务外；**跳过视图创建/视图 DataService 注册** | PG 无 SQLite 单写者锁（§二 2.1）；OU 宿主 `CREATE VIEW IF NOT EXISTS`（SQLite 方言，L37-42）PG 不支持、Approval `TKWFV_ApprovalTaskView` 同理——A 级用例不消费视图则最小装配跳过（C-7） |
| D5 | 独立 Category `PgContainer` + 每程序集 `CollectionDefinition(DisableParallelization=true)` | 与 B/C 级分离可 filter；xUnit 集合定义须与使用同程序集（C-6）；DisableParallelization 对齐框架基座（共享宿主静态根） |
| D6 | 不改 CI workflow 加 Docker service | GH-hosted ubuntu runner 原生 Docker daemon，Testcontainers 直连可用；当前 `fw-online=true`（CPM `TKWF.Domain 4.10.156` 已上架）→ CI 必跑新用例。偶发 Docker Hub 拉取限流的对策是重试/镜像预拉，**不是** `services: docker`（那是 DinD/service containers，不对症，C-10③） |

### 3.3 实施步骤

1. **依赖**：新建独立项目 `Extension.Testing.Pg`（csproj 参照 Shared 的双模式引用块）；其 csproj 加 `Testcontainers.PostgreSql`（CPM 4.17.0）、`FreeSql.Provider.PostgreSQL`（CPM 3.5.311）、`TKWF.Domain.Testing.xUnit`（双模式条件化）+ `ProjectReference` 指向 Shared（复用 `TestUserInfo`/`StubDomainUser` 等）。**Shared 项目恢复原状**（移除本轮 PG 相关依赖，避免污染 41 个引用项目）。CPM `Directory.Packages.props` 加这 3 个 PackageVersion（C-5）+ `xunit.v3.extensibility.core`（`ICollectionFixture` 类型来源）
2. **Pg 项目 PG 宿主基类**：`PgTransactionTestBase`——ctor 注入 `PgContainerTestFixture` → `FreeSqlBuilder.UseConnectionString(DataType.PostgreSQL, fx.TestConnectionString)` → 建**单一** UoWManager + `FreeSqlTransactionManager` → 装配目标门面（复用各扩展 `TestHost` 的 Initializer `ConfigureServices` 形态）。**禁用钉子（C-9）**：① 不用 `DomainHost<T>`/`ConfigTestDomainAsync`/`DomainXunitTestBase`（进程级静态根与同程序集并行 SQLite 测试冲突；沿用现有 `DomainUser<TestUserInfo>.BindScope` AsyncLocal + 测试方法内 Bind/UnBind，已证并行安全）；② 无需 TestMetaContext/ProjectMetaContext（直调 Initializer 不解析 meta，OU 宿主 L122 先例）；③ 视图按 D4 跳过
3. **3 个测试类 + csproj**：每项目 `ProjectReference` 从 Shared 改指 `Extension.Testing.Pg`（仍保留对 Shared 的引用以复用 TestUserInfo 等——或经 Pg 项目传递，按编译结果定）+ `CollectionDefinition("PgContainer", DisableParallelization=true)` + `ICollectionFixture<PgContainerTestFixture>`（C-6）+ `TKWF.Domain.Testing.xUnit` 双模式引用块（C-4）；测试类按 §2.2 骨架各写 A 级用例；每 Fact 前 TRUNCATE/清表数据隔离（框架冒烟 `ClearTables` 先例，C-10②）
4. **OU 冒烟先行**：先只做 OU 的 Commit + Rollback 两 Fact（C-8 自检门），构建+运行打通后再扩至 FeatureManagement/Approval；失败即止损回退
5. **验证**：Docker 可用 → 3 类全绿；无 Docker → Skip 且无 Fail；`dotnet build TKWF.Extensions.slnx` 0 错误；全量回归 B/C 级零影响

### 3.4 验收标准

- 4 条 A 级 PG 物理事务 Fact 存在且语义正确（OU Commit + OU 回滚自检 + FM Commit + Approval 回滚）
- Docker 可用时全绿；Docker 不可用时 Skip 且无 Fail
- `dotnet build TKWF.Extensions.slnx` 0 错误；全量测试 0 失败（Skip 合法）
- **变更范围**：CPM（`Directory.Packages.props`）+ Shared csproj/基类 + 3 测试 csproj + 3 测试类 + 本文档/审核报告；**生产代码 / 扩展版本 / NuGet 包零改动**（C-10①）

---

## 四、风险与边界

| 风险 | 缓解 |
|---|---|
| 本地无 Docker | `[PgContainerRequired]` 发现期 Skip（合法三态，非失败）；CI 有 Docker 必跑 |
| PG 容器启动慢（2-5s ×3） | 类级共享 fixture（每项目 1 容器），非每 Fact 独立（ADR100 §五） |
| CPM 版本冲突（新依赖） | CPM 集中版本对齐框架：Testcontainers 4.17.0 / FreeSql.Provider.PostgreSQL 3.5.311 |
| **TM 与 DAC 装配不兼容（最关键）** | C-1 单一共享 UoWManager 铁律 + C-8 OU 冒烟含回滚事实作自检门（只做 Commit 无法发现空转装配错误） |
| csproj 传递性（DLL 模式） | C-4 先构建验证，预期 3 csproj 各加双模式引用块 |
| PG 视图方言 | D4 跳过视图（A 级用例不消费） |
| CI Docker Hub 限流 | 重试/镜像预拉（非 `services: docker`，C-10③） |

---

## 五、交付物

- 本文档 + Oracle 评审记录（§六）
- 代码：Shared PG 基建（基类 + csproj）+ 3 个 A 级测试类 + 3 测试 csproj + CPM
- 验证证据：测试输出（Docker 可用绿 / 不可用 Skip）+ slnx 构建 0 错误
- 审核报告（code-reviewer）+ 审核闭环

---

## 六、评审记录

**Oracle 8 评审（2026-11-30）：PASS WITH CONDITIONS**，10 条条件逐条闭环：

| 条件 | 闭环位置 |
|---|---|
| C-1 单一共享 UoWManager 铁律 | §3.2 D3（含禁止照抄 OU per-DAC 反例 + 生产对齐锚点） |
| C-2 外层事务 scope 骨架 | §2.2 用例骨架 + §3.3 步骤 4 |
| C-3 FeatureManagement 用例改写 | §2.2（多层 FeatureValue，不用"定义+项"口径） |
| C-4 csproj 传递性 | §3.1 + §3.3 步骤 3（预期 3 csproj 各加双模式引用块） |
| C-5 PG provider + 版本 4.17.0 | §3.3 步骤 1 + §四 |
| C-6 xUnit 集合机制 | §3.2 D5 + §3.3 步骤 3 |
| C-7 PG 视图方言 | §3.2 D4（跳过视图） |
| C-8 OU 冒烟含回滚自检 | §2.2 + §3.3 步骤 4 |
| C-9 禁用/无需钉子 | §3.3 步骤 2 |
| C-10 验收自洽/数据隔离/CI 注记 | §3.4 + §3.3 步骤 3 + §3.2 D6 |

→ Oracle 条件全闭环，进入实施。

**code-reviewer 审核（2026-11-30）：附条件通过（PASS WITH CONDITIONS，无 BLOCKER）**，2 项重要条件闭环：

| 条件 | 闭环 |
|---|---|
| ① 验收证据（Docker 可用→全绿）缺失 | 本机 Docker 不可用，4 条 A 级 Fact 本地实测全 Skip（0 Fail）+ 68/131/83 B/C 级通过；Docker 可用证据留 CI 首跑（方案 §3.4 验收标准注明） |
| ② PG 依赖加在 Shared 被 41 项目引用致传递膨胀 | **D1 改为独立项目 `Extension.Testing.Pg`**——PG 依赖仅该项目 + 3 目标测试项目引用，Shared 恢复原状（§3.1 架构 + §3.2 D1 + §3.3 步骤 1/2/3 已修订） |

次要项：方案计数改 4 条（§3.4）；`EnsureAvailable` 冗余保留注释说明；`healthcheck-history.jsonl` 不入库。

---

## 七、双模式改造（2026-12-24，env-first 本机 PG + Docker fallback）

**动机**：A 级测试的设计意图是「真实 PG 引擎 + 独立隔离 + 可重复/CI 强制」，Docker 容器只是隔离载体；本机已有 PG（DMP-Lite 使用 `localhost:5432`）却因 Docker daemon 未启动而长期 Skip，导致物理事务真实缺陷在本地不可见。

**实现**（`_Tests/Extension.Testing.Pg`）：
- 新增 `PgTestFixture`（`IAsyncLifetime`）+ `ExtPgRequiredAttribute`；`PgTransactionTestBase` 与 3 个测试类改注入 `PgTestFixture`。
- **模式 1（优先）· env-first 本机/外部 PG**：设置 `TKWF_TEST_PG_CONNECTION`（与框架 v4.10.187 `EFCoreNpgsqlEnvGatedTests` 同名约定）→ 复用已有 PG，创建唯一临时库 `tkwf_ext_pg_{guid}` 执行用例，`DisposeAsync` 终止连接并 `DROP DATABASE ... WITH (FORCE)`；不改动既有库表。显式配置失败 → `Assert.Fail`（不静默降级）。
- **模式 2（fallback）· Docker 容器**：未设置环境变量且 Docker daemon 可用 → 复用框架 `PgContainerTestFixture`（Testcontainers）。
- **模式 3 · 不可用**：未设置环境变量且无 Docker → 本地 `Assert.Skip`；CI → `Assert.Fail`。

**实证**：
- v4.10.187 + 本机 PG：FeatureManagement 1/1 通过；OrganizationUnit 2 Fail、Approval 1 Fail（`组织单元/审批实例不存在`）→ 根因定位为框架 `FreeSqlEntityDAC.GetRepo()` 新建 repository 未绑定 UoW（写路径 autocommit 脱离事务），Docker Skip 掩盖了该 P0 缺陷。
- v4.10.188（框架修复 `GetRepo()` 每次写新建 repo + `UnitOfWork = Current`）后重跑：**OrganizationUnit 2/2 + FeatureManagement 1/1 + Approval 1/1 全绿**；临时库残留 0。
- 无 env 且无 Docker 时仍保持原语义 4 Skip / 0 Fail（3 测试项目定向验证）。
