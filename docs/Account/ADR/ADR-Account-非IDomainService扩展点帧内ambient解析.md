# ADR-Account-非IDomainService扩展点帧内ambient解析

> **状态**：✅ 已接受（2026-11-29，Account V0.6.0 立项，Oracle 重审 PASS）
> **关联**：`docs/Account/v0.6.0-账户锁定与重置流程DataService帧内解析修复-开发方案.md`；DMP-Lite `v0.10.12-待反馈清单` E1/E2/E3；ADR90（领域自治根治）

## 目的与目标

让框架提供的**非 `IDomainService` 扩展点契约**（`IAccountLockoutPolicy` / `IPasswordResetFlow`）在扩展实现中**可靠、fail-closed 地**访问 SG1 DataService——策略实现不再因帧外解析 throw-factory DataService 而静默 fail-open / 失效。读者应在 3 句话内明白：策略方法经 `StaticDomainInterceptor.CurrentContext.DomainUser.Use<具体DataService>()` 在 AOP 帧内取 DataService；帧外直调抛清晰异常（fail-closed）；不新增 Manager/Store 伪层、不改框架契约、不引裸 ORM。

## 问题

- **现象**：`FreeSqlAccountLockoutPolicy.IsLockedAsync` 恒返回 false、失败计数不增长；`DefaultPasswordResetFlow` 重置码读写静默失败（DMP-Lite E1/E2 实证：生产锁定防护全失效）。
- **触发场景**：扩展实现 `IAccountLockoutPolicy`（普通 DI `TryAddScoped`，由 `AuthController.GetOptionalService` 解析），在方法内以 ctor 注入的 `IServiceProvider.GetRequiredService<AccountLockoutEntityDataService>()` 取 DataService。DataService 由 `AddService(Type)` 注册为 throw-factory（`DomainServiceCollectionExtensions.cs:199-209`），DI 直取必抛 `DomainGuardException`；策略自身 `catch (Exception)` 吞掉 → fail-open。
- **现有方案不足**：
  - 方案 A（当前）：ctor `IServiceProvider` + `GetRequiredService<DataService>`——与 ADR90 守卫冲突，必然失败；
  - 方案 B（初版开发方案）：新增 Manager 门面 + `AddConstructibleService`，策略在方法内裸 DI 解析门面——**不成立**：`AddConstructibleService` 守卫工厂读 `CurrentAopUser`，而 `CurrentAopUser` 唯一写入点是 `Use<T>()` 的解析窗口并在 finally 恢复（`DomainUser.cs:285-306`）；策略方法运行在 AOP proceed 阶段（`StaticDomainInterceptor.cs:38-163` 不写 CurrentAopUser），守卫工厂必抛 → deny-all 登录（Oracle 初评 FAIL）；
  - 方案 C（本 ADR）：ambient `CurrentContext.DomainUser.Use<具体DataService>()`——DMP 消费方补偿 `DmpAccountLockoutPolicy.cs:27-36` 已生产实证 GREEN。

## 使用场景

| 场景 | 用法 |
|------|------|
| `IAccountLockoutPolicy` 等框架非 IDomainService 扩展点实现需访问 SG1 DataService | 方法内 `StaticDomainInterceptor.CurrentContext?.DomainUser.Use<具体DataService>()`；`CurrentContext` 为 null → 抛清晰异常（fail-closed） |
| 宿主经 `LoginPipeline` 调用（AuthController AOP 帧内） | 适用；DataService 经 `Use<T>()` NoAop 工厂用 ambient DomainUser 创建（`DomainUser.cs:214-242`） |
| 管理后台/测试**直接调用**策略（帧外） | **不适用**——首调即抛「必须在领域 AOP 帧内调用」；须改经领域门面/控制器方法调用（行为边界，README 同步） |
| 普通 DI 服务（非 DataService，如 `IAccountPasswordManager`） | 保留 `_serviceProvider.GetService<T>()`，无守卫工厂约束 |
| 是否新增 SG / 门面 / 裸 ORM | **否**：零新 SG；Manager/Store 薄包装违反 A5「禁伪层」；禁止直接注入 `IEntityDAC<T>` / ORM |

## 决策与语义

1. **不改框架契约**：`IAccountLockoutPolicy`/`IPasswordResetFlow` 保持非 `IDomainService`，继续 `TryAddScoped`（`AddConstructibleService` 约束 `where TInterface : IDomainService` 不满足）。
2. **ambient 直连 DataService**：`Use<具体DataService>()` 满足 `where T : IDomainService`（`DomainDataServiceBase` 实现）；NoAop 工厂路径已由 `AccountProductionPathTests.cs:53/75` 编译运行实证。
3. **异常语义**：策略永不 `catch (Exception)`；帧外/查询失败外抛，由框架 `LoginPipeline`（`AuthController.cs:388-393`）包装 `InfrastructureInaccessibleException` → 503 fail-closed；计数回调失败由管线记 Warning 并重抛原认证异常（`:411-419`）；成功清理失败由管线降级（`:422-429`）。`IPasswordResetFlow` 保留业务 false（未配置/用户不存在/码无效），装配故障外抛。
4. **测试纪律**：不手工注册 DataService；用真实 `StaticDomainInterceptor.InterceptAsync` 帧（`RunInFrameAsync` 模式）+ 帧外负向用例；注册形态断言。
5. **责任边界**：框架组本轮无必修项（v4.10.151 已有 fail-closed 包装）；DMP 补偿在扩展修复版发布 + refs 刷新 + 测试复核后由 DMP 组移除。

## 后果

- **正面**：fail-open 根除；零新抽象/新 SG；与消费方生产实证同型；异常语义与 v4.10.151 锁定三分支一致。
- **负面**：`IAccountLockoutPolicy`/`IPasswordResetFlow` 的帧外直调从「可用」变为「抛异常」（fail-closed 行为边界）——由 ADR + README 显式登记；属非对外期可接受变更。

## 变更记录

| 日期 | 变更 |
|------|------|
| 2026-11-29 | 初版——Ambient AOP 帧内解析、拒绝伪层与裸 DI 门面、fail-closed 边界登记；Oracle 初审 FAIL → 修订后 PASS |
