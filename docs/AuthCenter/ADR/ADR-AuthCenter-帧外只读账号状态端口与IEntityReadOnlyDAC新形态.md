# ADR · 帧外只读账号状态端口与 IEntityReadOnlyDAC 新形态（C4）

> **状态**：已采纳（2026-12-31，Oracle R1/R2 PASS WITH CONDITIONS；用户授权立项）｜**扩展版本**：`AuthCenter.Abstractions v0.9.0`、`AuthCenter v0.31.0`｜**关联**：EduPlatform C4 转达（`F:\LoongBa_Git\EduPlatform\docs\feedback\转达-扩展组-无AOP帧只读账号冻结状态查询契约-C4.md`）、审核报告 `docs/AuthCenter/v0.31.0-AuthCenter-无帧只读状态端口-审核报告.md`

## 目的与目标

为无 AOP 域帧的 Web 身份恢复点（框架 `BearerTokenAuthenticationMiddleware` restorer，A″ 形态）提供**只读、fail-closed、单源**的账号状态查询端口 `IAccountStatusReadPort`（返回 `AccountStatus(Exists, IsEnabled, IsFrozen)` 与组合 `IsActive`），使消费方无需直读 `AuthAccountFreezeEntity` 复刻活跃冻结谓词；同时把 `AuthCenterTokenClaimKeys` 公开并上移 typed claims 转换 helper 供消费方复用（`AuthCenterBearerClaimMapper`）。目标状态：活跃冻结谓词单源 `AccountFreezePredicates`、域内热路径继续 `IFreezeStateProvider` 快照、Web 注入点用本端口。

## 问题

1. 现有 `IFreezeStateProvider : IDomainService`（`FreezeStateProvider : DomainServiceBase`，内部 `User.Use<IFreezeService>()` + per-instance 快照）依赖域帧；框架 DataService 为 throw-factory 守卫（`AddService`），无帧不可解析（`DomainServiceCollectionExtensions.cs:199-258`）。
2. restorer 运行于 HTTP 管线无域 AOP 帧；若消费方直读 `AuthAccountFreezeEntity` 自行写 `ReleasedAt == null && (FreezeEnd == null || FreezeEnd > now)` 即复制谓词，违反 P2 单一事实源（指南 §五反模式 #4 同类）。
3. `AuthCenterTokenClaimKeys` 为 `internal`、`AuthCenterWebExtension.ToTokenValidationResult` 为私有 fail-closed 转换——消费方 restorer 只能散写字面量/复刻解析逻辑（P2 缺口）。
4. **前提修正（R1）**：G18/WEBEXT_001 禁的是 Web 钩子**注册**领域服务，不禁止请求期 guest frame（`UseWebSession` 下 restorer 可经 `ctx.Items["DomainUser"]` 调 `IAuthAccountQueryService`/`IFreezeStateProvider`）。本 ADR **记录该 guest-frame 备选并否决**：它需消费方依赖 `Items` 魔法串、多次领域调用组合、typed 快照契约缺失、且快照/编排逻辑散落消费方；端口仍为最优（typed 契约、免魔法串、三查组合单源、谓词不进消费方）。

## 使用场景

- **适用**：A″ 薄 `IWebExtension` 挂框架通用 `BearerTokenAuthenticationMiddleware<TUserInfo>` 的 restorer（无域帧）；任何无 AOP 帧的只读账号状态判定（如自定义认证中间件）。
- **不适用**：域内登录/校验/业务热路径（继续用 `IFreezeStateProvider`——帧内快照缓存，避免每请求额外查库）；需要写账号/冻结状态的操作（走领域门面 `IFreezeService`/`IAuthAccountService`）。

## 决策

1. **契约（AuthCenter.Abstractions v0.9.0，加性）**：`IAccountStatusReadPort`（读端口命名，非 `IDomainService`，普通 DI Scoped）+ `AccountStatus(bool Exists, bool IsEnabled, bool IsFrozen)`（纯函数 `IsActive`）。
2. **实现（AuthCenter 主包 internal `AccountStatusReadPort`）**：ctor 直接注入框架 `IEntityReadOnlyDAC<AuthAccountEntity>` + `IEntityReadOnlyDAC<AuthAccountFreezeEntity>`（DI forwarder，只读两查投影）；无 `User.Use`/无 `IDomainUser`/无写入/频控/审计；`uid` 空白 fail-loud；不存在的账号返回 `Exists=false`。
   - **数据访问红线判定**：`IEntityReadOnlyDAC<T>` 为框架公开只读契约（VEntity 只读 DataService 先例），本端口为 Abstractions 契约实现（契约锚定，非伪层/零 CRUD 镜像），帧外只读注入为**新形态**；`AuthAccountEntity`/`AuthAccountFreezeEntity` 无租户/软删列，读结果与 DataService 路径等价。
   - **SG1a 构建门实测**：`dotnet build TKWF.Extensions.slnx -c Release` 0 错误，无新增 SG1a DI 告警（CS1734 已随接口 XML 修订清零；仅既有零星告警）；实现类标 `[DiContractIgnore]` 以防后续分析器口径收紧。
3. **谓词单源**：internal `AccountFreezePredicates` 表达式工厂（核心 `ReleasedAt == null && (FreezeEnd == null || FreezeEnd > now)`，组合 `ForUid/ForUidScope/ForUidReason/ForUidReasonScope/ForUidReasonScopeOrId` + 内存 `IsActive`）；`FreezeService` 六处查询全部改用；契约测试锁 port ≡ FreezeService 语义。
4. **TokenClaimKeys/helper**：`AuthCenterTokenClaimKeys` 由 `internal` 改 `public`（主包原位）；新增 public `AuthCenterBearerClaimMapper.ToTokenValidationResult(BearerTokenVerificationResult)`（吸收原 WebExtension 私有 fail-closed 逻辑，缺键抛 `AuthenticationException(TOKEN_CLAIMS_INVALID)`）。
5. **注册**：`AuthCenterCapabilityGroups` Account 组新增 `TryAddScoped<IAccountStatusReadPort, AccountStatusReadPort>()`（能力组 72→73，Account 16→17）。

## 影响与偏离登记

- **P4 偏离（登记）**：接线型组件在帧外解析（"帧内解析"字面偏离）——结构性必须（restorer 无帧），不涉及 `IDomainUser` 注入/域服务构造注入，DI004 不适用；批准=Oracle R1/R2 + 本 ADR，风险=无。
- **红线新形态（登记）**：帧外 `IEntityReadOnlyDAC` 注入（VEntity 先例之外）；闭环门=本 ADR + port≡FreezeService 契约测试。
- **适配影响面**：① 对外契约命中（Abstractions 加性接口+DTO、主包 public 常量/helper）；② SG 生成物无变更，消费方重编；③ 无配置键；④ 无数据迁移。需适配通知（`docs/适配通知/v0.9.0-AuthCenter-无帧只读账号状态端口与TokenClaim公开-适配通知.md`）：EduPlatform 切 `IAccountStatusReadPort` + `AuthCenterBearerClaimMapper`/`AuthCenterTokenClaimKeys`，核对 `UseWebSession` 装配；DMP-Lite additive 无必改。
- **不转达框架组**：无框架机制缺口；使用指南 §2.3 restorer 样板（`IsAuthenticated` internal setter）订正依赖框架组 C1/C5（用户已立项，目标 v4.10.249 候选批），由主协调统一协调样板订正，不属本 ADR 范围。
