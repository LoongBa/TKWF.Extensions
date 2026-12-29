# TKWF.Ext.Permissions 权限扩展技术规范

**状态**: 核心业务扩展 (Core Business Extension) | **版本**: V0.9.10（已发布 tag `Permissions/v0.9.10`，2026-11-23——建表脚本表名对齐 + 写授予入口 `Admin.All` 门；v0.9.0~v0.9.9 沿革：**V0.9.0** = 多用户批量权限检查（`IPermissionBatchChecker` 单权限×多用户 + `GetGrantedPermissionsByProviderKeyAsync` 按 ProviderKey 分组归因）；**V0.9.1** = 领域自治根治 ADR90——删 `EntityDACPermissionStore`，`PermissionChecker` 继承 `DomainServiceBase<TUserInfo>` + `AddConstructibleService`；**V0.9.2/0.9.3** = IDomainService 契约补标 / CPM lockstep 配套发布版；**V0.9.4** = Development 启动崩溃修复——`InitializeAsync` 的 `BeginSystemScopeAsync(sp)` 传 root 不建子 scope → 改不传参；**V0.9.7/0.9.8** = GEN007/WARN007 同源暴露面修复——`GetGrantedNamesByProviderKeyAsync` 排除 + v4.10.113 ADR129 后回退纯 ExcludeMethods；**V0.9.9**（2026-11-07）= 暴露面收敛补全——`GetGrantedNamesByProviderAsync`（HashSet 返回）亦经 `ExcludeMethods` 排除出 ExtI/管理面（DMP 裁定）；早期功能线 V0.7.0（建表迁移工具 + 消费方集成验证 + Admin.All 种子高级化）沿革见 §六.1d） | **框架**: .NET 10

**核心约束**: 细粒度权限、fail-closed 安全语义、ORM 无关持久化、SG1 声明式实体

---

## 一、需求分析 (Demand Analysis)

在领域驱动设计 (DDD) 的应用层中，常需对业务操作进行细粒度权限控制——超越角色级授权（`[RequireRole]`），精确到具体操作（如 `"Order.Create"`、`"Invoice.Approve"`）。

- **角色粒度不足**：`[RequireRole("Admin")]` 无法区分"管理员可删除订单"与"管理员可审批发票"——需要操作级权限。

- **权限声明分散**：权限名硬编码在过滤器参数中，拼写错误只能运行时发现。

- **持久化耦合**：权限授予存储直接依赖特定 ORM（FreeSql/EF Core），扩展无法做到 ORM 无关。

- **配置割裂**：权限配置（默认策略、缓存 TTL 等运行时参数）散落在代码中，无法通过 `appsettings.json` 统一管理。注：`PermissionOptions.DefaultPolicy`/`CacheTtlSeconds` 目前为**预留未消费**（全仓零消费，勿依赖），实际生效配置项仅 `SeedAdminRoleName`（见 §四）。

---

## 二、设计原理 (Design Principles)

本扩展采用 **"声明式权限定义 + 运行时 fail-closed 检查 + ORM 无关持久化"** 架构。

### 1. 结构分层

- **声明级 (`IPermissionDefinitionContributor`)**：业务模块实现贡献者接口，`Define()` 方法声明权限定义（名称 + 显示名 + 分组）。SG1 编译期接口判定（v4.10.31 A+ 阶段 3 起不再用 `[PermissionContributor]` 特性）→ 生成 `GeneratedPermissionContributors` → 启动时实例化收集。

- **检查级 (`IPermissionChecker`)**：运行时判断当前用户是否拥有指定权限。默认 `PermissionChecker<TUserInfo>` 继承 `DomainServiceBase<TUserInfo>`（V0.9.1 ADR90 领域自治），经基类 `User` 取当前用户上下文；**V0.8.1 起批量加载 + Scoped 授权集缓存**——按 provider 一次性批量查询已授予权限名（用户级 + 角色级各 1 次），后续检查 `HashSet.Contains` 内存判定（角色变更需新请求生效）。fail-closed：未知权限名 → 拒绝。

- **持久化级 (`IPermissionStore`)**：权限授予的**领域服务契约**（`: IDomainService`），不是实体契约。扩展自带 `NoOpPermissionStore`（默认回退，读恒拒绝）——**V0.9.1（V4.10.53 ADR90）起 `EntityDACPermissionStore` 已删除**（伪 Store 层，职责与 `PermissionGrantEntityDataService` 重叠）；真实持久化由消费方实现 `IPermissionStore`（继承 `DomainServiceBase` + `AddConstructibleService` 注册，方案见 §三.4）。**实体不得实现 `IPermissionStore`**：实体只承载持久化字段，Store 是服务行为；自有表场景先用 `tkwf-entity` 声明实体、`tkwf-service` 生成 DataService，再由桥接 Store 委托该 DataService。

- **过滤器级 (`PermissionFilterAttribute`)**：`[RequirePermission]` 标记方法/控制器，PreProceed 阶段调 checker 检查。无标记 → 短路跳过（零开销）。

### 2. 安全语义

- **fail-closed**：权限名未定义 → 拒绝；用户未认证 → 拒绝；store 未注册 → 拒绝（NoOp 恒拒绝）。

- **TryAdd 语义**：DI 注册用 `TryAddScoped`——消费方自定义实现优先；扩展默认实现不覆盖消费方。

- **Scoped 生命周期**：`IPermissionStore`/`IPermissionChecker` 均 Scoped，自动参与当前请求 UoW 事务。

---

## 三、使用说明 (Usage Guide)

### 1. 宿主集成 (Hosting)

消费方引用 `TKWF.Ext.Permissions` 包，扩展经 `[TKWFExtension]` 被 SG1 编译期发现（生成能力清单）。**V4.9.85 起发现不自动启用**——消费方须在自身领域初始化器上声明白名单，三钩子才接线：

```csharp
[TKWFEnabledExtension(typeof(PermissionExtensionInitializer<>))]
public class XxxDomainInitializer : DomainHostInitializerBase<XxxUserInfo> { ... }
```

白名单声明后自动注册：`IPermissionChecker`（默认 `PermissionChecker<TUserInfo>`）+ `IPermissionStore`（默认 NoOp）+ `IPermissionDefinitionRepository` + `PermissionFilterAttribute`（Tier-S）。

### 2. 声明权限定义（贡献者）

业务模块实现 `IPermissionDefinitionContributor` 接口（v4.10.31 A+ 阶段 3 起纯接口判定，无需特性）：

```csharp
public class OrderPermissions : IPermissionDefinitionContributor
{
    public void Define(PermissionDefinitionContext context)
    {
        context.Add(new PermissionDefinition
{
            Name = "Order.Create",       // 点分层级约定
            DisplayName = "创建订单",
            Group = "Order"
        });
        context.Add(new PermissionDefinition
        {
            Name = "Order.Delete",
            DisplayName = "删除订单",
            Group = "Order"
        });
    }
}
```

### 3. 方法级权限门

在服务接口方法或控制器接口上标记 `[RequirePermission]`：

```csharp
public interface IOrderService
{
    [RequirePermission("Order.Create")]
    Task CreateOrderAsync(CreateOrderInput input);

    // 多权限 + 任一逻辑（Any）：销售或管理员任一权限即可
    [RequirePermission("Order.Delete", "Order.ForceDelete", Logic = PermissionLogic.Any)]
    Task DeleteOrderAsync(long id);
}
```

无权限时抛 `DomainException`（`ErrorCode = FORBIDDEN`）。

> **已知框架缺陷（Async 方法名匹配）**：部分框架版本 `DomainHost.PopulateFlagsFromInterface` 以 StripAsyncSuffix 后的短名匹配接口方法（`Get` vs `GetAsync`）失败，导致方法级 flags 为空、扩展 Filter 短路放行。消费方若实测“标注未拦截”，不要压诊断/改生成物；临时用直读真实控制器特性的自定义过滤器绕行，并转达框架组。

### 4. 真实启用权限（注册持久化）

默认 NoOp store 恒拒绝——**V0.9.1（V4.10.53 ADR90）起 `EntityDACPermissionStore` 已删除**（伪 Store——DataService 薄包装）。真实启用权限必须由消费方注册一个**接线型** `IPermissionStore`：

```csharp
using System.Transactions;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.Permissions;
using TKWF.Ext.Permissions.Abstractions;
using TKWF.Ext.Permissions.DTOs;

internal sealed class MyDbPermissionStore : DomainServiceBase, IPermissionStore
{
    private PermissionGrantEntityDataService? _ds;
    private PermissionGrantEntityDataService Ds => _ds ??= User.Use<PermissionGrantEntityDataService>();

    public MyDbPermissionStore(IDomainUser user) : base(user) { }

    public async Task<PermissionGrantResult> GetAsync(
        string permissionName, string providerName, string providerKey)
    {
        var dto = await Ds.GetGrantAsync(permissionName, providerName, providerKey);
        return dto is { IsGranted: true }
            ? PermissionGrantResult.Granted
            : PermissionGrantResult.Denied;
    }

    public async Task SetAsync(
        string permissionName, string providerName, string providerKey, bool isGranted)
    {
        using var ts = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
        await Ds.SetGrantAsync(permissionName, providerName, providerKey, isGranted);
        ts.Complete();
    }

    public async Task<HashSet<string>> GetGrantedPermissionNamesAsync(
        string providerName, IEnumerable<string>? providerKeys = null)
        => await Ds.GetGrantedNamesByProviderAsync(providerName, providerKeys);

    public async Task<Dictionary<string, HashSet<string>>> GetGrantedPermissionsByProviderKeyAsync(
        string providerName, IEnumerable<string>? providerKeys = null)
        => await Ds.GetGrantedNamesByProviderKeyAsync(providerName, providerKeys);
}

// DomainInitializer.OnRegisterDomainServices（在扩展 ConfigureServices 之后执行）：
services.AddConstructibleService<IPermissionStore, MyDbPermissionStore>();
```

要点：

1. **不要**用 `AddSingleton`/`AddScoped` 直接注册 Store。`IPermissionStore : IDomainService`，必须经 `AddConstructibleService` 的守卫工厂 + `User.Use<IPermissionStore>()` 解析；Scoped 生命周期参与 UoW。
2. **不要**让 `PermissionGrantEntity` 实现 `IPermissionStore`。实体是持久化模型，Store 是服务契约；正确分工是「实体 + 生成 DataService + 桥接 Store」。
3. 扩展已有 `PermissionGrantEntity` + `PermissionGrantEntityDataService`，通常直接用上述桥接即可，不需要新建实体。
4. 若确实需要消费方自有表：用 `tkwf-entity` 声明实体、`tkwf-service` 生成 DataService，再由 `MyDbPermissionStore` 委托该 DataService；桥接层仍只是适配，不是新的 CRUD Store。
5. 真实持久化需注册 `IEntityDAC<PermissionGrantEntity>`（如 `UseFreeSqlEntityDAC()`）；未注册时初始化器跳过种子，NoOp 继续 fail-closed。
6. 种子角色要生效，消费方登录用户必须填充 `IUserInfo.Roles`，且 `TKWF:Permissions:SeedAdminRoleName` 与该角色名一致；非 Web/无 `TKWFRole` 宿主须显式 `Bind` `PermissionOptions`，否则回退默认 `admin`。
7. 方法级 `[RequirePermission]` 如遇框架 `PopulateFlagsFromInterface` 的 Async 方法名匹配缺陷，可在消费方用直读真实控制器特性的自定义过滤器绕行；不要压诊断或改生成物。

### 5. 消费方接入最小清单

| # | 动作 | 判据 |
|:-:|---|---|
| 1 | 引主包 + `Abstractions` | `TKWF.Ext.Permissions` + `TKWF.Ext.Permissions.Abstractions` 双模式成对引用 |
| 2 | 白名单 + Enable | `[TKWFEnabledExtension(typeof(PermissionExtensionInitializer<>))]` + `registry.Enable("Permissions")` |
| 3 | 声明权限定义 | 实现 `IPermissionDefinitionContributor`，覆盖所有 `[RequirePermission]` 名称 |
| 4 | 注册桥接 Store | `services.AddConstructibleService<IPermissionStore, XxxPermissionStore>()` |
| 5 | 真实持久化 | 注册 `IEntityDAC<PermissionGrantEntity>`（`UseFreeSqlEntityDAC()`） |
| 6 | 填充用户角色 | `IUserInfo.Roles` 包含 `SeedAdminRoleName`（SuperAdmin/admin）才命中 `Admin.All` |
| 7 | 绑定 Options | 非 Web/无 `TKWFRole` 宿主显式 `Bind` `TKWF:Permissions`；否则默认 `admin` |
| 8 | 验证三态 | 未登录 401 / 有权限通过 / 无权限 FORBIDDEN |

### 6. 权限检查 API

`IPermissionChecker : IDomainService`，**不要构造函数注入**（DI004）；在领域服务内用 `User.Use<T>()` 懒加载：

```csharp
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKWF.Ext.Permissions.Abstractions;

internal sealed class MyService : DomainServiceBase
{
    private IPermissionChecker? _checker;
    private IPermissionChecker Checker => _checker ??= User.Use<IPermissionChecker>();

    public MyService(IDomainUser user) : base(user) { }

    public async Task DoSomethingAsync(CancellationToken ct = default)
    {
        if (await Checker.IsGrantedAsync("Order.Create"))
        {
            // 有权限
        }

        var results = await Checker.IsGrantedAsync("Order.Create", "Order.Delete");
    }
}
```

> ⚠️ 代码级检查是**软判断**（不抛异常）——只做业务分支。真正的**安全门**用 `[RequirePermission]`（fail-closed 抛异常）。

---

## 四、核心组件清单 (Component List)

| **组件** | **职责** | **默认实现** |
|----------|---------|------------|
| **`IPermissionDefinitionContributor`** | 业务模块声明权限定义的接口 | 消费方实现接口（v4.10.31 A+ 阶段 3 起纯接口判定，无特性） |
| **`IPermissionDefinitionRepository`** | 权限定义仓库（查询/校验） | `InMemoryPermissionDefinitionRepository`（内部） |
| **`IPermissionChecker`** | 运行时权限检查（fail-closed；V0.8.1 批量加载 + Scoped 授权集缓存） | `PermissionChecker<TUserInfo>`（内部，泛型化，继承 `DomainServiceBase<TUserInfo>`） |
| **`IPermissionStore`** | 权限授予持久化**领域服务契约**（`: IDomainService`；Get/Set/批量归因四方法） | `NoOpPermissionStore`（内部，读恒拒绝）+ **消费方接线型实现**（V0.9.1 起 `EntityDACPermissionStore` 已删除——继承 `DomainServiceBase` + `AddConstructibleService` 注册，方案见 §三.4；**实体不得实现此接口**） |
| **`PermissionFilterAttribute<TUserInfo>`** | 方法级权限门（`[RequirePermission]`） | 内置，注册到 Tier-S |
| **`PermissionExtensionInitializer<TUserInfo>`** | 扩展初始化器（三钩子） | 内置，`[TKWFExtension]` SG1 发现（能力清单）+ 消费方 `[TKWFEnabledExtension]` 白名单启用 |
| **`PermissionGrantEntity`** | 权限授予表实体（SG1 声明式） | 内置，`partial class` + `[DomainGenerateCode]`（SubDomain=Permissions） |
| **`PermissionGrantEntityDto`** | 权限授予 DTO（xCodeGen 生成 record） | 内置，`IDomainDto<PermissionGrantEntity>` 实现 |
| **`PermissionGrantEntityDataService`** | 权限管理 DataService（CRUD + 自定义查询 + REST 管理 API；**V0.9.7/V0.9.9 暴露面收敛**——`GetGrantedNamesByProviderKeyAsync`（Dictionary 返回）+ `GetGrantedNamesByProviderAsync`（HashSet 返回，V0.9.9 DMP 裁定）经 `ExcludeMethods` 排除：GraphQL 不可映射（消费方 GEN007）+ 内部归因查询本不应对管理面暴露；v4.10.113 ADR129 后纯 ExcludeMethods 生效；消费方 Store 经 `User.Use<...>()` 直调不受影响） | 内置，`DomainDataServiceBase<,>` 非泛型版 + `[GenerateController(FromDataService=true)]` |
| **`PermissionOptions`** | 配置（`TKWF:Permissions` 节，含 `SeedAdminRoleName`；⚠️ `DefaultPolicy`/`CacheTtlSeconds` 为**预留未消费**（全仓零消费，勿依赖）） | 内置，SG1 `GeneratedOptionsBindings` 自动绑定 |
| **`IRoleProvider<TUserInfo>`** | 角色提供者——为权限检查器解析用户角色列表（V0.6.0） | `DefaultRoleProvider<TUserInfo>`（内部，从 `IUserInfo.Roles` 解析；消费方可 DI 覆盖） |
| **`PermissionNames`** | 系统权限名常量（V0.7.0，含 `Admin.All` 通配） | 内置，静态常量 |

---

## 五、扩展与维护规范 (Extension & Maintenance)

### 1. 新增权限定义

在消费方业务模块中创建实现 `IPermissionDefinitionContributor` 的类（v4.10.31 A+ 阶段 3 起无需 `[PermissionContributor]` 特性）：

1. 实现 `IPermissionDefinitionContributor`。
2. 在 `Define()` 中调用 `context.Add(new PermissionDefinition { ... })`。
3. SG1 编译期自动发现（源码 + 引用程序集）。

### 2. 自定义权限存储（V0.9.1 起——EntityDACPermissionStore 已删除，此为唯一真实持久化路径）

若需替换默认 NoOp store（使用不同 ORM 或缓存层）——**实现为领域服务**（继承 `DomainServiceBase`，经 `User.Use<PermissionGrantEntityDataService>()` 组合 DataService；禁直接 IEntityDAC/IFreeSql——数据访问红线）：

1. 实现 `IPermissionStore`（接口已标 `: IDomainService`）——类继承 `DomainServiceBase`（ctor `(IDomainUser user) : base(user)`）。
2. 在 `ConfigureServices` 中 `services.AddConstructibleService<IPermissionStore, MyCustomStore>()`（接口守卫工厂 + 实现 throw-factory；消费方经 `User.Use<IPermissionStore>()` 链路由 checker 内部懒加载）。

### 3. 扩展 Provider 模型

当前 providers 约定主谓用户权限 `("User", UserIdString)`。若需支持角色/成员 providers：

1. `IPermissionStore` 实现中按 `providerName` 路由查询逻辑。
2. `IPermissionChecker` 已支持传入 `providerName`/`providerKey`（当前默认 "User"）。

### 4. 生产部署（建表迁移）

`TKWF_PermissionGrant` 扩展实体的建表由**主框架统一托管**（**V4.9.92 ADR49**）——SG 编译期 `EntityAssemblies` 清单（消费方 + 框架内置 + 已启用扩展程序集）经 `SyncTables` 统一遍历建表，消费方经 `[TKWFEnabledExtension(typeof(PermissionExtensionInitializer<>))]` 白名单声明后扩展程序集自动进入清单。**扩展初始化器不再自建表**（弃用 V0.7.0 W1）。**生产部署仍建议用迁移脚本**（V0.7.0 W2，随 NuGet 发布至 `scripts\PermissionGrant.sql`，DBA/CI 执行）：

```sql
-- TKWF_PermissionGrant 表结构（参考，完整脚本见包内 scripts\PermissionGrant.sql）
CREATE TABLE [TKWF_PermissionGrant] (
    [Id] BIGINT IDENTITY(1,1) PRIMARY KEY,
    [PermissionName] NVARCHAR(200) NOT NULL,
    [ProviderName] NVARCHAR(64) NOT NULL,
    [ProviderKey] NVARCHAR(128) NOT NULL,
    [IsGranted] BIT NOT NULL DEFAULT 0,
    CONSTRAINT [TKWFIX_PermissionGrant_Provider] UNIQUE ([PermissionName], [ProviderName], [ProviderKey])
);
```

**V0.7.0 W1 扩展自建表**（**V4.9.92 ADR49 已废弃**）：原 `InitializeAsync` 复用 `ITableStructureSynchronizer` 对扩展程序集主动 `SyncStructure`（幂等建表）——主框架 SG `EntityAssemblies` 清单统一托管建表后，此做法已删除，扩展零建表代码。

---

## 六、架构演进路线 (Architecture Roadmap)

### 1. V0.3.0 / V0.4.0：权限管理 Service（已实施）

- **V0.3.0**：手写 `PermissionGrantDto` + `PermissionGrantEntityDataService`（DMP-Lite `.cs` 骨架模式）已实施。
- **V0.4.0（G1）**：xCodeGen 环境修复，生成 `PermissionGrantEntityDto`（record）+ `.g.cs`（CRUD）；业务方法迁入 `.cs` 骨架，手写 DTO/DataService 移除。`.cs` 骨架入库、`.g.cs` 不入库（Debug 构建自动重新生成）。
- **V0.4.0（G2）**：`[GenerateController(FromDataService=true)]`——消费方 SG1 自动生成 REST 管理 API（subdomain `Permissions`）。
- **V0.4.0（G3）**：种子初始化——`PermissionOptions.SeedAdminRoleName` 幂等预置 admin 角色全权限。

### 1b. V0.5.0：编译期权限名校验（已由独立分析器扩展 `Permissions.Validation` 交付）

- **状态**：已交付为独立分析器扩展 `Permissions.Validation`（`PERM001` Warning；已发布 tag `Permissions.Validation/v0.1.0`、`v0.1.2`，catalog 在册）；主包不重复实现。

### 1c. V0.6.0：角色→权限映射内置（已实施）

- **新增 `IRoleProvider<TUserInfo>`**：为权限检查器解析用户角色列表；默认实现 `DefaultRoleProvider<TUserInfo>` 从 `IUserInfo.Roles` 解析（消费方可 DI 覆盖）。
- **`PermissionChecker<TUserInfo>` 改造**：用户+角色双重检查——用户级显式授予优先；未授予时回退角色级判定（任一角色授予即通过）；fail-closed 不变。

### 1d. V0.7.0：建表迁移工具 + 消费方集成验证 + Admin.All（已实施）

- **W1 扩展自建表**（**V4.9.92 ADR49 已废弃**）：原 `InitializeAsync` 复用 `ITableStructureSynchronizer` 对扩展程序集主动 `SyncStructure`（幂等建表）——主框架 SG `EntityAssemblies` 清单统一托管建表后，此做法已删除，扩展零建表代码。
- **W2 SQL 迁移脚本**：`scripts\PermissionGrant.sql` 随 NuGet 发布（生产 DBA/CI 迁移）。
- **W3 Admin.All 系统权限**：`PermissionNames.AdminAll`——用户/任一角色拥有即对所有已定义权限放行；种子预置 admin 角色 Admin.All（替代 V0.4.0 逐权限授予）。
- **W4 消费方集成验证**：`_Tests/Extension.Permissions.Consumer` 激活 SG1b 验证控制器接口名在消费方记录 + 三钩子接线 + TryAdd 语义。

### 1f. V0.9.7/V0.9.9：GEN007/WARN007 同源暴露面修复与收敛补全（已实施，2026-11-06）

- **问题**：消费方 WebApi 引用 Permissions 后，SG2a 扫描 `PermissionGrantEntityDataService` 暴露面 → `GetGrantedNamesByProviderKeyAsync` 返回 `Dictionary<string, HashSet<string>>`（GraphQL 不可映射）→ `GEN007` error 编译阻塞；绕行（WebApi 不引 Permissions）则 `WARN007`（接口解析失败，端点/客户端缺失）。
- **根因（双层）**：① 该方法为消费方 `IPermissionStore` 批量归因的内部能力，本不应暴露为 REST/GraphQL 管理 API；② 扩展 DataService（非泛型 `DomainServiceBase`、无具体 TUser）在 SG1b 走「TUser 推断失败 fallback 路径」，该路径**只认 `[GenerateIgnore]`、忽略 `ExcludeMethods`**（主框架缺陷，已转达框架组）。
- **修复**：`ExcludeMethods` 增 `"GetGrantedNamesByProviderKeyAsync"`——初版同时标 `[GenerateIgnore]` 双保险（SG1b fallback 路径曾只认 GenerateIgnore）；**v4.10.113（ADR129）SG1b fallback 过滤链单源修复后已移除 `[GenerateIgnore]` 回退为纯 ExcludeMethods**（实证：ExtI 接口 7→6 方法、消费方控制器 0 命中、Permissions 51 + Consumer 5 全绿）；消费方 Store 内部直调路径零影响。
- **验证**：Permissions 51 + Consumer 5 全绿；slnx 0 错误；ExtI 接口 7→6 方法、控制器 0 命中。
- **V0.9.9（2026-11-07，DMP-Lite 裁定补全）**：`GetGrantedNamesByProviderAsync`（`HashSet<string>` 返回，同型 GraphQL 不可映射 + 内部归因）一并加入 `ExcludeMethods`——ExtI 接口 6→**5 方法**、消费方控制器 3 生成物双方法 0 命中；`PermissionChecker` 经 `User.Use<PermissionGrantEntityDataService>()` 直调路径零影响。

### 1e. V0.8.1：权限检查 N+1 优化（已实施）

- **问题**：`PermissionChecker` 每次检查逐权限名 × 逐角色单条查询（用户级 1 + 每角色 1）——批量 `IsGrantedAsync(params[])` 对 N 权限 × M 角色 = N×(2+M) 次 DB 往返（热点路径放大）。
- **方案**：`IPermissionStore` 新增 `GetGrantedPermissionNamesAsync(providerName, providerKeys?)` 批量接口（返回已授予权限名集合）；`PermissionChecker` 懒加载 **Scoped 授权集缓存**（用户级 + 角色级各 1 次批量查询，后续检查 `HashSet.Contains` 内存判定）——默认装配下批量查询经 `User.Use<PermissionGrantEntityDataService>()` 直调 `GetGrantedNamesByProviderKeyAsync`/`GetGrantedNamesByProviderAsync`（V0.9.1 起 `EntityDACPermissionStore` 伪 Store 层已删除，消费方自定义 `IPermissionStore` 同样以委托 DataService 形态实现）。
- **语义保持**：fail-closed（未定义权限拒绝 / 未认证拒绝 / Admin.All 放行）不变；角色变更需新请求（Scoped）生效——与 Identity V0.3.0 `IdentityRoleProvider` Scoped 缓存一致。
- **性能**：批量检查从 N×(2+M) → 常数 2 次批量查询（与权限名/角色数无关）；46→49 测试（+2 N+1 专项：批量查询次数 + 缓存命中）。

### 2. 编译期权限名校验（ADR38 D7）

- **当前状态**：贡献者 `Define()` 是运行时方法，SG 看不到体内字符串 → 未知权限名只能运行时 fail-closed 兜底。
- **演进方向**：若需编译期校验，需 SG 扩展（如 Source Generator 扫描 `Define()` 中的字符串常量）或静态分析工具。
- **V0.5.0 状态**：已交付为独立分析器扩展 `Permissions.Validation`（`PERM001` Warning；已发布 tag `Permissions.Validation/v0.1.0`、`v0.1.2`，catalog 在册）；主包不重复实现。

### 3. 种子初始化（V0.4.0 G3 + V0.7.0 W3）

- **当前状态**：`InitializeAsync` 幂等预置 admin 角色 <see cref="PermissionNames.AdminAll"/> 系统权限（V0.7.0 起，替代 V0.4.0 的逐权限授予）——Admin.All 拥有者对全部已定义权限放行，未来新增权限自动覆盖。
- **演进方向**：默认角色授权映射（角色→权限的种子配置化）、成员级权限（Member provider）。

### 4. 后续开发项（待规划）

| 项 | 说明 | 优先级 |
|----|------|:---:|
| ~~**V0.5.0 编译期权限名校验**~~ | ✅ 已交付为独立分析器扩展 `Permissions.Validation`（`PERM001`；tag `Permissions.Validation/v0.1.0`、`v0.1.2`，见 §六.1b/2） | — |
| **成员级权限（Member provider）** | `IPermissionStore` 已支持任意 provider；`PermissionChecker` 扩展成员级判定 | 低 |
| **默认角色授权映射** | 角色→权限的种子配置化（`PermissionOptions` 支持） | 低 |
| **Navigation 迁出** | Navigation 依赖 Permissions，待 Permissions 稳定后迁出至扩展仓库（主框架 `任务看板.md` §3.2） | 待定 |
| **发布 tag** | 已发布 v0.9.10（v0.1.0~v0.6.0 早期线 + v0.9.0~v0.9.10 整改线，见 §八.7）；后续迭代完成须征得同意后打 tag | — |

---

## 七、AI Agent 协作契约 (AI Agent Prompting Guide)

> [!CAUTION]
> 
> **绝对指令：在进行任何代码生成或重构时，严禁触碰以下红线。**

1. **fail-closed 不可妥协**：权限名未定义 → 拒绝；用户未认证 → 拒绝；store 未注册 → 拒绝。永远不要改为 fail-open。

2. **TryAdd 语义不可破坏**：DI 注册必须用 `TryAddScoped`/`TryAddSingleton`——消费方自定义实现优先，扩展默认实现不覆盖。

3. **Scoped 生命周期**：`IPermissionStore`/`IPermissionChecker` 必须 Scoped（参与 UoW 事务），不可改为 Singleton。

4. **扩展实体不指定 UserType**：`PermissionGrantEntity` 的 `[DomainGenerateCode]` 不带 UserType 参数——ADR42 D4 决策，扩展不知道消费方 UserInfo 类型。

5. **FreeSql `[Column]` 全限定**：列映射必须用 `FreeSql.DataAnnotations.Column`（避免与 BCL `System.ComponentModel.DataAnnotations.Schema.Column` 冲突）。

6. **`[Table]` 保留**：BCL `[Table("TKWF_PermissionGrant")]` 不可删除——`FreeSqlTableStructureSynchronizer` 依赖它发现实体建表。

---

## 八、维护备忘与回归防护 (Maintenance Memo)

> 本节记录 V0.3.0/V0.4.0 开发中踩过的坑与关键机制，**修改/重构前必读**，避免回归。

### 1. xCodeGen 双文件模式（DMP-Lite）

| 文件 | 角色 | 入库 | 覆盖策略 |
|------|------|:---:|---------|
| `Entities/**/*.biz.cs`、`DataServices/*.cs` | 业务扩展骨架（partial） | ✅ 入库 | **仅首次生成，绝不覆盖**（`xCodeGen.Core/Engine.cs` L203-204 双保险：存在即跳过 + `Write(overwrite:false)`） |
| `**/*.g.cs` | 机械 CRUD/DTO 逻辑（xCodeGen 生成物） | ✅ 入库 | 本仓库源码库政策（2026-09-14 裁定）：`.g.cs` 作为提交组成部分入库，fresh clone / CI 无前置步骤可构建 |

- **业务方法只写在 `.cs` 骨架**，禁止改 `.g.cs`（会被覆盖）。
- **重生成纪律**：实体/模板变更后运行 `pwsh .xCodeGen/run-xcodegen.ps1 -Ext Permissions`（配置 `.xCodeGen/extensions/permissions.xCodeGen.json`），将更新的 `.g.cs` 一并提交——**禁止**只改实体不重新生成/提交生成物（源码与生成物漂移）。
- 手动强制重新生成：`dotnet run --project "$TKWFSourceRoot_xCodeGen\xCodeGen.Cli" -- gen -j .xCodeGen\permissions.xCodeGen.json --force`。

### 2. DataService 关键约束

- **必须 `public`**：扩展为预编译库，控制器/DataService 由**消费方 SG1** 经 `ReferencedAssemblySymbols` 发现生成（`ControllerGenerator.cs` L1002 设计）——internal 会导致消费方生成代码无法跨程序集引用。
- **`[GenerateController(FromDataService=true)]`**：扩展自身**不生成**控制器（无具体 TUser），由消费方生成；`CTRL003`/`CTRL006` 是**预期诊断**，已在 csproj `<NoWarn>` 抑制，勿移除。
- **主构造函数模式**：生成的骨架用主构造函数 `(IDomainUser user, IEntityDAC<TEntity> dac)`，业务方法直接使用参数 `dac`/`user`（不要另建字段——会被 `.g.cs` 的 `sealed partial` 冲突）。

### 3. DTO 命名与持久状态语义

- 生成 DTO 是 **`PermissionGrantEntityDto`**（record，`init` 属性，`TKWF.Ext.Permissions.DTOs`），**不是**手写 `PermissionGrantDto`——测试/文档引用以 `PermissionGrantEntityDto` 为准。
- **`IsFromPersistentSource` 语义**：由框架**读路径**（`DomainReadOnlyDataServiceBase`）取数后统一置位 true；**写路径（Insert/Update）不置位**。新插入实体返回的 DTO 该标志 = false。测试断言勿硬编码 true。

### 4. SubDomain 传导（管理 API 路由）

- 实体 `[DomainGenerateCode(SubDomain="Permissions", SubDomainRoutePrefix="/Permissions")]` → 消费方生成的 REST 管理 API subdomain。
- 修改 SubDomain 后需 **`dotnet build -t:Rebuild`** 清 obj 缓存（SG 元数据增量缓存可能导致不生效）。

### 5. 骨架文件缺 using

- xCodeGen 生成的 `.biz.cs`/`Dto.cs` 骨架**不自带** `System.Collections.Generic`——含 `List<ValidationResult>` 的 partial 方法实现须手动补 `using`，否则 CS0246 → CS0759 连锁报错（已修，勿删）。

### 6. 测试基线

- **51+5 全绿**（xunit.v3）：单元测试 51（初始化器 + PermissionChecker（含 V0.8.1 N+1 专项）+ PermissionCheckerRoleTests + BatchCheckerTests + DataService + Seed）+ 消费方集成验证 5（`_Tests/Extension.Permissions.Consumer`）。**V4.10.53（ADR90）：`EntityDACPermissionStore` 及其 9 测试删除；checker 继承 `DomainServiceBase<TUserInfo>`（真实 DomainUser + BindScope 生产路径测试）。**
- 测试桩 `InMemoryEntityDac`/`StubDomainUser` 是各测试文件私有内部类——新增测试可复用但需自行内嵌。

### 7. 版本与发布

- 扩展独立版本（MinVer），tag 前缀 `Permissions/v`，**须征得同意**才打 tag。**已发布 v0.9.10**——既有 tag 沿革：v0.1.0~v0.6.0（早期线，README §六.4 历史表述）→ v0.9.0~v0.9.10（V0.9.x 整改线，见 §一 状态行逐版说明）。
- 生产建表：`TKWF_PermissionGrant` 建表由主框架 `SyncTables` 统一托管（V4.9.92 ADR49），生产 DDL 仍建议走迁移脚本（见 §五.4）。

### 文档信息

- **最后同步**: 2026-11-28（V0.9.x：Store 桥接、种子角色/Options 绑定、实体不得实现 Store）
- **维护团队**: play / TKW Framework Team
- **审批状态**: 定稿 (V0.9.x)
