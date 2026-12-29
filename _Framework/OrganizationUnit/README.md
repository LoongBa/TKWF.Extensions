# TKWF.Ext.OrganizationUnit

> TKWF 扩展：**组织单元管理**——树形部门/团队/分组定义、维护与用户归属管理（对标 ABP OrganizationUnits）。
> 零第三方依赖（FreeSql/SG1 为框架既有），数据访问全部委托 SG1 DataService（红线合规）。

## 定位

| 项 | 说明 |
|----|------|
| 包名 | `TKWF.Ext.OrganizationUnit` |
| 版本 | **v0.6.0（已发布 tag `OrganizationUnit/v0.6.0`，2026-12-30——A5 删除 internal Store + 表/视图 `TKWF_`/`TKWFV_` 前缀迁移 + DataService 查询方法）**；前版 v0.2.0（VEntity 下推）+ **V0.5.0（V4.10.53 领域自治根治，ADR90——正确路线：OrganizationUnitStore 改内部接线型（ctor IServiceProvider + C1 延迟解析 DataService）+ OrganizationUnitManager 继承 `DomainServiceBase` + `[DiContractIgnore]` + 注册改 `AddConstructibleService`；测试宿主走生产路径；V0.3.0 已为既有 tag，整改发布版升 V0.5.0）+ A5 Store-debt 清理：thin Store 删除、门面直调 DataService）** |
| 依赖 | `TKWF.Domain` + SG1（框架既有） |
| 数据 | 表 `TKWF_OrganizationUnit` + `TKWF_OrganizationUnitUser`（框架 `SyncTables` 统一建表） |

## 架构分层

```
OrganizationUnitEntity / OrganizationUnitUserEntity     # SG1 声明式实体（partial + [DomainGenerateCode]）
├── OrganizationUnitEntityDataService                   # SG1 DataService 骨架（GetByCode/GetAll/GetByIds）
├── OrganizationUnitUserEntityDataService               # SG1 DataService 骨架（关联 CRUD/查询）
├── UserOrganizationUnitViewDataService                 # VEntity 只读 DataService（V0.2.0 视图 JOIN 单查询下推）
├── （A5：internal thin Store 伪层已删——门面经 User.Use<XxxDataService>() 懒加载数据访问）
└── IOrganizationUnitManager / OrganizationUnitManager  # 门面（V0.3.0 internal sealed 继承 DomainServiceBase + AddConstructibleService 注册——业务规则 + 事务包裹 + 引用守卫）
```

- **数据访问红线**：Manager 不注入 `IFreeSql`/`IEntityDAC`——经 `User.Use<XxxDataService>()` 懒加载（A5 清理）；事务由 Manager 层统一管理。
- **事务包裹（C1）**：`CreateAsync`/`MoveAsync`/`DeleteAsync` 多步写路径经 `ITransactionManager` `BeginAsync → CommitAsync / 失败 RollbackAsync`（using scope 范式，对齐 Approval CONDITION-1）。Move 子树重算与 Delete（前置检查 + 清 junction + 物理删）要么全提交要么全回滚，无半更新。
- **异常语义**：数据访问异常自然传播（不静默）；Manager 将唯一约束冲突转业务异常、将业务规则违反抛 `InvalidOperationException`。

## 核心能力

### 树形 OU（`IOrganizationUnitManager`）

| API | 说明 |
|-----|------|
| `CreateAsync(code, name, parentId?, sortOrder?)` | 创建根/子 OU；Level/Path 自动计算（根=0、`/Code/`；子=父+1、`父Path+Code/`）；SortOrder 默认同级末尾 max+1 |
| `UpdateAsync(id, name?, sortOrder?, isEnabled?)` | 更新名称/排序/启停；**Code 不可改**（路径不变量） |
| `DeleteAsync(id)` | **删除保护**：有子节点或有关联用户 → 拒绝（`InvalidOperationException`）；空 OU 事务内清 junction + 物理删除 |
| `MoveAsync(id, newParentId?)` | 移动（null=设为根）；**循环防护**（移入自身/后代拒绝）；BFS 重算整棵子树 Level/Path；移动节点追加新父末尾 |
| `GetTreeAsync()` | 全树组装（内存，SortOrder 升序）；孤儿节点（父不存在）抛异常 |
| `GetSubTreeAsync(id)` | 子树（**含自身**，物化路径精确前缀匹配——V0.2.0 SQL 下推，非全量拉取内存过滤） |
| `GetAncestorsAsync(id)` | 祖先链（根→直接父，不含自身；面包屑——V0.2.0 Code IN 单查询下推，缺失段抛异常） |

### 用户关联

| API | 说明 |
|-----|------|
| `AssignUserAsync(ouId, userId)` | 分配用户；重复分配 → 业务异常"该用户已在此组织单元"（唯一约束转换） |
| `UnassignUserAsync(ouId, userId)` | 解除（幂等，不存在静默成功） |
| `GetUserIdsInOrganizationUnitAsync(ouId, includeDescendants)` | 双向查询①：OU（含/不含子孙）下用户 Id 列表——**V0.2.0 双模式**：`includeDescendants=true` 走 `TKWFV_UserOrganizationUnitView` 视图单查询（JOIN OU→OUUser + OUPath 精确前缀，替代两步）；`false` 保留 junction 单查 |
| `GetOrganizationUnitIdsForUserAsync(userId)` | 双向查询②：用户所属 OU Id 列表 |

## 约束与语义

- **Code 白名单（C3）**：`[A-Za-z0-9_.-]`（拒绝 `%`/`_` 之外的 LIKE 通配符与空白——从源头保证 Path 前缀匹配无字符歧义）；拒绝纯点组合 `.`/`..`。Name 可含任意字符（不进 Path）。
- **Path 长度守卫（C3）**：Create/Move 路径重算后断言 ≤1024（列 MaxLength），超限抛 `InvalidOperationException`（非 DB OverflowError）。
- **删除语义（C2）**：物理删除（`hasSoftDelete:false` + 实体不声明 `IsDeleted`）——已删 Code 可复用；已删 OU 的引用守卫：建子/分配用户/子树查询 → 拒绝。
- **并发边界（P2）**：并发 Create/Move 交叠可能产生基于过期 parent 快照的 Level/Path 偏差——低风险低频场景，依赖库级唯一约束（Code/junction）+ 最后写入者生效，不保证读-改-写原子（组织架构百级、写频次低）。
- **`includeDescendants` 语义（P3）**：`true` 含 OU 自身 + 全部子孙。

## 启用方式（v4.9.85+）

扩展 DLL 被引用后 SG1 发现，但**发现 ≠ 启用**——消费方须在自身领域初始化器上白名单声明：

```csharp
using TKWF.Ext.OrganizationUnit;

[TKWFEnabledExtension(typeof(OrganizationUnitExtensionInitializer<>))]
public class MyDomainInitializer : DomainHostInitializerBase<MyUserInfo> { ... }
```

三钩子（`ConfigureServices`/`ConfigureFilters`/`InitializeAsync`）自动接线。自动注册（V0.3.0 领域自治根治，ADR90——按"正确路线"注册形态）：

| 接口 | 实现 | 注册形态 | 消费方式 |
|------|------|---------|---------|
| `IOrganizationUnitManager` | `OrganizationUnitManager`（internal sealed，继承 `DomainServiceBase`） | **`AddConstructibleService`**（接口可构造守卫工厂 + 实现类 throw-factory） | `User.Use<IOrganizationUnitManager>()` |
| （A5 清理——原 thin Store 已删） | `OrganizationUnitEntityDataService` / `OrganizationUnitUserEntityDataService` / `UserOrganizationUnitViewDataService` | SG1 ADR61 自动注册 | `OrganizationUnitManager` 内 `User.Use<XxxDataService>()` 懒加载 |

> **V0.3.0（V4.10.53 领域自治根治）**：`IOrganizationUnitManager` 门面消费方统一经 `User.Use<IOrganizationUnitManager>()` 解析（AOP 路径——IDomainUser 永不注册 DI，经基类 `User` 取上下文）；数据访问经门面内 `User.Use<XxxDataService>()` 懒加载（A5 清理）。

## 数据模型

```sql
TKWF_OrganizationUnit(id BIGINT PK, code VARCHAR(128) UNIQUE, parent_id BIGINT NULL, name VARCHAR(128),
                 sort_order INT, level INT, path VARCHAR(1024), is_enabled BOOL,
                 create_time TIMESTAMPTZ, update_time TIMESTAMPTZ)
TKWF_OrganizationUnitUser(id BIGINT PK, organization_unit_id BIGINT, user_id VARCHAR(128),
                     create_time TIMESTAMPTZ, update_time TIMESTAMPTZ,
                     UNIQUE(organization_unit_id, user_id))
```

- `parent_id` 自引用（null=根）；`level`/`path` 为物化路径冗余（写入维护，读取零写）。
- `UserId` 为 **string**（对齐 `IUserInfo.UserIdString`，跨 Identity 兼容）。
- 唯一约束：`TKWFIX_OrganizationUnit_Code`（Code）+ `TKWFIX_OrganizationUnitUser_User_OU`（防重复关联）。
- 生产建表：两业务表框架 `SyncTables` 统一托管（V4.9.92 ADR49），**无手工 DDL 前置**；`TKWFV_UserOrganizationUnitView` 视图（V0.2.0）框架 `SyncViewsAsync` **仅开发环境自动建**——**生产需 DBA 手动执行 ViewSql**（见 `UserOrganizationUnitView.ViewSql` / `ViewSqlSQLite`）。

## 后续演进（v0.3.0+ 候选）

OU 软删除 + 回收站；多租户隔离；岗位/职级语义；`DeleteAsync` 子节点计数改 `CountByParentIdAsync` 下推（语义确认后）。

> **v0.2.0 已实施**：`TKWFV_UserOrganizationUnitView` VEntity（JOIN OU→OUUser，7 投影列，`ExposeGraphqlQuery=false` 敏感视图经门面）+ `GetSubTreeAsync`/`GetAncestorsAsync` 单表 SQL 下推（物化路径精确前缀/Code IN——P3 实证：FreeSql `StartsWith` SQLite 走 `instr` 无通配符歧义、PG 翻译未实证可能走 LIKE，故统一改 `substr`/`substring` 精确比较保证双方言安全）+ `GetUserIdsInOrganizationUnitAsync` 双模式（oracle3 C-5/M2）。**生产部署**：框架 SyncViewsAsync 仅开发环境建视图；**生产需 DBA 手动执行 ViewSql**（见 `UserOrganizationUnitView.ViewSql` / `ViewSqlSQLite`）。
