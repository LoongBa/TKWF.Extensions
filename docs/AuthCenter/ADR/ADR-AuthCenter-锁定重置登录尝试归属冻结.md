# ADR-AuthCenter-锁定重置登录尝试归属冻结（双模型边界）

## 状态

**活跃**（2026-12-22，Phase 2b 裁定；Oracle R1/R2）

## 一、目的与目标

冻结框架 `Account` 扩展与 `AuthCenter` 扩展在「账户锁定 / 密码重置 / 登录尝试 / 冻结」上的归属边界：**两套账号模型各管各的锁/重置/冻结，不做合并、不做跨扩展写、不新增第二实现**；读者在 3 句话内明确该用哪一套。

## 二、问题

### 问题现象

- `Account` 扩展有 `AccountLockoutEntity`（`TKWF_AccountLockout`）+ `PasswordResetCodeEntity`（`TKWF_Acct_PasswordResetCode`），实现框架 `IAccountLockoutPolicy`/`IPasswordResetFlow`（userName-keyed 框架账户/会话路径）。
- `AuthCenter` 扩展有 `AuthLoginAttemptEntity`（`TKWF_AuthLoginAttempt`）+ `AuthAccountFreezeEntity`（`TKWF_AuthAccountFreeze`）+ `PasswordResetCodeEntity`（`TKWF_PasswordResetCode`），服务 UId-keyed `AuthAccount` 登录/冻结/找回。
- 消费方（DMP-Lite Merchant）还自持 `AdminLoginLockoutEntity`。

### 触发场景

- Phase 2 实体/域收敛评估（2b）：是否合并两套锁定/重置/登录尝试实体与表？
- 消费方选型：项目用框架账户模型还是 AuthCenter 账号模型时，锁定/重置接哪套？

### 现有方案不足

- 无成文边界 → 可能误以为重复可删/可合并；实际双方均被真实消费（框架报告 §2b：Account 服务框架路径；AuthCenter `AuthLoginAttemptEntity` 被 DMP Platform 管理员登录使用；无零引用可删项）。
- 合并需表结构/数据迁移与跨扩展契约，收益低、风险高。

## 三、使用场景

### 适用场景

- 消费方使用 userName-keyed 框架账户（Identity/框架 `DomainUserHelperBase` + `AuthController`）→ 锁定/重置走框架 `Account` 扩展。
- 消费方使用 UId-keyed `AuthAccount`（AuthCenter 短信/密码/联邦/票据）→ 登录尝试/冻结/找回走 AuthCenter 门面。
- 同一项目双模型并存（DMP-Lite Platform/Merchant）：按账号域分别配置，无跨域同步。

### 不适用边界

- 消费方业务自有登录锁定表（如 DMP Merchant `AdminLoginLockoutEntity`）不在本 ADR 归属内（业务自持；需通用化另行立项）。
- 不定义跨扩展锁定/重置契约；不实现 `IAccountPasswordManager` 第二实现（沿用 ADR-AuthCenter-身份域数据模型与密码能力边界 B.10）。

## 四、决策

1. 保留双模型；归属边界：**框架 `Account` = userName-keyed 框架账户锁定/重置**；**AuthCenter = UId-keyed `AuthAccount` 登录尝试/冻结/重置**；两者互不读写对方表、互不实现对方契约。
2. 禁止合并表/数据迁移、跨扩展双写、别名/Obsolete 双通道。
3. 文档双向冻结（README/使用指南 + 本 ADR）；存量表只读观察 SQL 登记（不自动清理）。
4. 无代码/配置/数据变更 → 无需适配通知。

## 五、后果

- 正面：边界清晰、零迁移风险、各扩展保持独立版本/独立装配。
- 负面：同一消费方双模型并存时需分别接两套（合法且与 ADR B.10 一致）；未来若需真正统一账号模型须整体重设计（另立 ADR）。
- 关联：ADR-AuthCenter-身份域数据模型与密码能力边界（B.10）；`v0.19.0-Phase2b-锁定重置登录尝试归属-裁定方案.md`；框架只读报告 §2b。

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-22 | 初始裁定（Phase 2b：保留双模型 + 文档冻结归属边界） |
