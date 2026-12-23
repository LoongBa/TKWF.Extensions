# ADR-AuthCenter-管理端API与令牌黑名单治理

> **版本**：v1.0
> **状态**：已实施（AuthCenter v0.21.0 / AuthCenter.Abstractions v0.5.0，2026-12-24）
> **日期**：2026-12-24
> **关联**：`docs/AuthCenter/v0.21.0-遗留契约与安全面收口-开发方案.md`；`_Framework/AuthCenter/README.md` §八/§九

## 目的与目标

补齐 AuthCenter 长期挂账的运维治理面：**管理端 API**（账号/因素管理）、**按 UserId 批量黑名单撤销**、**黑名单过期清理周期任务**与**可替换黑名单缓存抽象**——安全默认（权限 fail-closed 双保险、端点默认 opt-in、安全投影不泄密），持久化/清理走 SG1 DataService 红线，Redis 外部依赖诚实划界。

## 问题

### 问题现象

- v0.2.0 规划的管理端 API（账号/凭证管理端点）长期未落地；`AdminDeleteAsync` 不暴露；
- 高安全场景改密/冻结后无「按 UserId 批量撤销全部令牌」入口（仅单 jti RevokeTokenAsync）；
- `AuthTokenBlacklist` 只增不删（过期行永久堆积，无清理任务/调度）；
- 黑名单读缓存直接耦合 `IMemoryCache`，多实例/Redis 无替换抽象。

### 触发场景

- 平台运维需禁用/删除账号、查看账号因素、强制某用户全员下线；
- 长期运行后黑名单表体积增长；
- 多实例部署希望接入分布式黑名单缓存。

### 现有方案的不足

- 无管理端点 → 运维只能直改库（破坏审计/UoW）；
- 仅 `TokenVersion++`/refresh 失效不足以及时使已签发 access token 在验签层失效（黑名单需按 UserId 枚举活跃 jti）；
- Redis 直接硬编码进 TokenService 会引入外部依赖且无法在本仓验证。

## 使用场景

| 场景 | 使用方式 |
|---|---|
| 管理端运维（账号/因素/强制下线） | 启用 `TKWF:AuthCenter:Web:AdminAccountsEndpointsEnabled=true` + 授予权限 `AuthCenter.Admin`（Permissions）→ 6 端点（`GET/POST/DELETE /admin/accounts*`）；C# 可直用 `IAuthAccountAdminService` |
| 按用户批量撤销令牌 | `User.Use<ITokenService>().RevokeAllForUserAsync(userId, reason)` 或管理端点 `POST /admin/accounts/{uid}/revoke-tokens` |
| 周期清理过期黑名单 | 默认 `BlacklistCleanup.Enabled=true`（cron `0 3 * * *`）；装配 Quartz/Hangfire 自动注册；未装配记 Warning；可手工 `User.Use<ITokenBlacklistCleanupService>().CleanupExpiredAsync()` |
| 分布式黑名单缓存（可选） | `services.Replace(ServiceDescriptor.Singleton<ITokenBlacklistCache, RedisTokenBlacklistCache>())`（接口 async；Redis 实现由消费方提供） |

**不适用边界**：不提供 Redis 适配器包（外部依赖不本地验证；DB 表始终唯一真相源，缓存仅 45s 前置过滤）；不提供批量导入/角色管理/业务档案编辑（归消费方或其它扩展）；管理端点默认不挂载（opt-in）。

---

## 决策

1. **权限 fail-closed 双保险**：管理端点切片方法标 `[RequirePermission(AuthCenterPermissionNames.Admin)]`（`AuthCenter.Admin`）+ 领域门面 `EnsureAdminAsync` 经 `User.GetOptionalService<IPermissionChecker>()` 显式校验（未装配/拒绝/异常 → `DomainException { ErrorCode = FORBIDDEN }`，与 `PermissionFilterAttribute` 同码）；未装 Permissions 时属性拦截缺位，门面为权威兜底。
2. **管理端点默认 opt-in**：`AuthCenterEndpointOptions.AdminAccountsEndpointsEnabled` 默认 `false`（P13 仅 HTTP 暴露面；开启仍受领域权限保护）；6 端点全 `ExposeGraphQL=false`；安全投影 DTO（`AdminFactorViewDto` 不含 SecretHash/Metadata）。
3. **级联删除语义**：`DeleteAccountAsync` 顺序 = 撤销全部令牌 → 物理删因素行（释放 Identifier 唯一索引）→ 删档案 → 删账号（可选 `ITransactionManager` UoW）；保留审计/黑名单/登录尝试/因素事件留痕。
4. **批量撤销**：先查询活跃 refresh 行（捕获 jti=access jti）→ 标记全部 refresh 撤销 → jti 逐条幂等写黑名单（`ExpiresAt = now + LongLivedTokenExpirationDays` 保守覆盖；已存在跳过）→ `TokenVersion++`；返回新写条数。幂等、缺失用户返回 0。
5. **过期清理与调度**：`ITokenBlacklistCleanupService` 分批物理删 `ExpiresAt <= UtcNow`，maxRounds 上限防长事务；`AuthTokenBlacklistCleanupJob : IBackgroundJob`（`[BackgroundJob]`）经 Initializer 泛型闭包 `IAuthCenterSystemUserProvider` 取 System 帧用户；`BlacklistCleanupOptions`（`TKWF:AuthCenter:BlacklistCleanup`：Enabled=true/Cron/ BatchSize/MaxRounds）领域节；`InitializeAsync` 经 `TryScheduleBlacklistCleanupAsync` 在 `IRecurringBackgroundJobManager` 可用时 `EnqueueRecurringAsync`，不可用记 Warning（可手工调门面），cron/批次非法 fail-fast。多实例重复注册无害（清理幂等）。
6. **缓存抽象**：`ITokenBlacklistCache`（`ContainsAsync(jti)`/`SetAsync(jti, expiresAtUtc)`；默认 `MemoryTokenBlacklistCache` 用 IMemoryCache，TTL=min(expiresAt-now,45s)）；TokenService 去直接 IMemoryCache 依赖；DB 命中回填、撤销写缓存；Redis 适配器不交付（边界文档化）。

## 影响面

| 面 | 影响 | 处置 |
|---|---|---|
| Abstractions | v0.5.0：新增 `IAdminAccountsEndpoint`/DTO/权限常量/`ITokenBlacklistCleanupService` + Permissions.Abstractions 引用 | 消费方重编；DLL 模式启用管理端点需显式 Reference 两个 Abstractions（ATTR001） |
| 主包公开 API | `ITokenService.RevokeAllForUserAsync`、`IAuthAccountAdminService`、`ITokenBlacklistCleanupService`、`ITokenBlacklistCache`；`TokenService` ctor 去 IMemoryCache 改 ITokenBlacklistCache | 适配通知 |
| 配置 | `AdminAccountsEndpointsEnabled`（Web，默认 false）；`BlacklistCleanup`（领域节，默认 Enabled=true 自动调度） | 适配通知/指南 |
| 数据 | 无新表/新列/DDL；清理 DELETE 过期行 | 无迁移 |

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-24 | 初版——v0.21.0 管理端 API/批量撤销/清理任务/缓存抽象定案（Oracle PASS WITH CONDITIONS C1–C5 闭环） |
