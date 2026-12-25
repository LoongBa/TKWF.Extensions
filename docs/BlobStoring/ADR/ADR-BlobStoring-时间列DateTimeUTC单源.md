# ADR-BlobStoring-时间列DateTimeUTC单源 — 审计时间列统一 `DateTime`（UTC）

> **状态**：✅ 已实施（BlobStoring v0.5.0，2026-12-26；推翻 v0.4.0 R1-Q3「保持 `DateTimeOffset`」暂缓裁定）
> **关联**：`docs/BlobStoring/v0.5.0-BlobStoring-时间列DateTimeUTC根治-开发方案.md`、`docs/技术债与边界台账.md` D-002、主框架 `SqliteTypeHandlerRegistrar`、`docs/适配通知/v0.5.0-BlobStoring-时间列DateTimeUTC根治-适配通知.md`

---

## 目的与目标

让 `BlobRecordEntity.CreateTime/UpdateTime` 在 SQLite、PostgreSQL、SQL Server 三个 Provider 下**均建列并持久化 UTC 时刻**，消除 v0.4.0 起「SQLite/PG 静默缺列、读回默认时间」的 P7 静默失败；统一到仓库既有的 `DateTime`（UTC）审计字段约定，不新增框架/扩展级第二套类型处理器。

---

## 问题

1. **现象**：`BlobRecordEntity` 在 v0.4.0 使用 `DateTimeOffset`（默认 `DateTimeOffset.UtcNow`）；FreeSql 3.5.312 的 SQLite 与 PostgreSQL provider 均**不映射 `DateTimeOffset`**，`SyncStructure` 静默跳过两列（本机实测 `pragma_table_info` 与 PG `CREATE TABLE` DDL 均只有其它列），插入/更新的时间值不落库，读回取实体默认 `UtcNow`，且没有任何诊断。
2. **触发场景**：SQLite 开发/Tier 1.5 宿主与 PostgreSQL 宿主启用 BlobStoring 元数据记录；v0.4.0 审核 F6 以「文档限定 + 不验证时间持久化」规避，2026-12-25 用户债务纪律登记为 D-002 并要求下一迭代裁定根治。
3. **现有方案不足**：
   - v0.4.0 R1-Q3「仅改 `UtcNow`、保持 `DateTimeOffset`」只修默认值语义，未修列缺失；
   - v0.4.0 README/指南称「PostgreSQL 正常落 `DATETIMEOFFSET`」经实测证伪（PG 同样缺列）；
   - 测试宿主用 raw `FreeSqlBuilder` + Singleton 手工注册绕过 `RegisterFreeSqlCore`，不命中框架 `SqliteTypeHandlerRegistrar`，112/112 全绿却掩盖生产缺口（P12 违规）。
4. **备选否决**：① 扩展内自建 `DateTimeOffset` TypeHandler — 违反框架 handler 单源（`SqliteTypeHandlerRegistrar` 明令框架级唯一入口、禁消费端直用 `Utils.TypeHandlers`），且与仓库 `DateTime` UTC 约定分叉；② `DateTimeOffset` + `[Column(MapType=string)]` 双属性/兼容垫片 — 本阶段不接受兼容过渡（P11），且无框架 handler 路径、读写语义未验证；③ 消费方自建实体 — 债务转移，违反债务纪律。

---

## 使用场景

- **适用**：BlobStoring 所有 SQLite / PostgreSQL / SQL Server 宿主的主源时间列配置；v0.5.0 起的升级迁移（存量库按适配通知两态 DDL 处置）；经框架标准 `UseFreeSqlEntityDAC(DataType.Sqlite, …)` 装配的宿主（SQLite UTC ISO8601 TEXT 往返保 `Kind=Utc` 与 Ticks）。
- **不适用**：裸 `FreeSqlBuilder` 自建 SQLite 源（不经框架注册 → 按 FreeSql 原生本地墙钟语义，非标准路径）；不引入迁移工具自动执行生产 DDL；不做 `DateTimeOffset` 兼容双字段/`[Obsolete]` 过渡；不修改 `IBlobStorageService`/`BlobInfo`/`BlobStoringOptions` 契约。

---

## 决策

1. **实体与 DTO**：`BlobRecordEntity.CreateTime/UpdateTime` 及 SG1 DTO 属性统一改 `DateTime`（UTC，默认 `DateTime.UtcNow`），xCodeGen 重生成（值类型 DTO 属性不再标 `required`）。
2. **Provider 映射单源**：不加 `[Column(DbType)]` 特例，沿用 FreeSql 默认映射 + 主框架 `SqliteTypeHandlerRegistrar`（SQLite `NVARCHAR(255)` ISO8601 UTC TEXT 往返）、PG `TIMESTAMP`、SQL Server `DATETIME`。
3. **测试走生产路径（P12）**：测试宿主由 raw builder 改 `UseFreeSqlEntityDAC(DataType.Sqlite, …)` + `EntityDACRegistration.ApplyRegistrars` + `IFreeSqlCache.GetOrAdd`；禁止回退 raw builder + 删断言（受阻即转达框架组并暂停迭代）。
4. **破坏性与迁移**：内部测试期直接断代；单文档适配通知（四轴 `[contract, data]`）+ 文字通知；存量库 DDL 两态（开发期结构同步自动补列 / 生产期手工 DDL），旧行 `default(DateTime)` 不回溯；SQL Server 非零偏移先 `SWITCHOFFSET` 归零再 `ALTER COLUMN`，`datetime` 默认占位 `'1753-01-01T00:00:00'`。
5. **文档与债务**：订正 v0.4.0「PG 正常落 DATETIMEOFFSET」漂移；技术债 D-002 闭环；共享 `TestHostBase` 同型隐患登记 D-007 + 注释明示限制。
