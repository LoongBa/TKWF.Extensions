# ADR-MFA-微信口令通道

> **版本**：v0.1
> **状态**：✅ 已实施（`v0.4.0`，2026-12-24）
> **关联**：开发方案 `docs/MFA/v0.4.0-微信口令MFA通道-开发方案.md`；裁定 `docs/MFA/转达回复-微信口令MFA通道-Q1-Q5裁定.md`；既有 ADR `ADR-MFA-独立扩展与零依赖边界.md`、`ADR-MFA-挑战票据与验证模型.md`、`ADR-MFA-原子消费与数据访问红线例外.md`；配套平台库 ADR `docs/Federation.WeChat/ADR/ADR-Federation.WeChat-模板消息出站API.md`
> **日期**：2026-12-24
> **修订注记（2026-12-25，v0.6.0）**：本 ADR 中「频控/重发抑制抛 `InvalidOperationException` → 消费方 429 识别桥」的失败语义已被 `ADR-MFA-频控异常类型化.md` 取代——6 处频控统一抛框架 `RateLimitedException`（`ErrorCode=RATE_LIMITED`，429 + `Retry-After`，`Scope` 为频控键），消费方不再做文案判据。本 ADR 的频控键/发送守卫/TTL/门控等决策继续有效；原记录保留不删（下方相关行已加取代注记）。

---

## 目的与目标

为 `TKWF.Ext.MFA` 增加**微信口令（`wechat_code`）第二因素通道**：复用既有 `IMfaService` 门面，新增第三个 `IMfaMethod` 实现 `WechatCodeMfaMethod`（6 位 CSPRNG 口令、SHA256 落 `TKWF_MfaChallenge`、TTL 复用 `ChallengeTtlSeconds`、`MarkConsumedIfActiveAsync` 单次消费、发送双守卫 + 验证频控沿用既有窗口），口令投递经消费方端口 `IMfaWeChatCodeSender : IDomainService` 注入（零扩展间依赖），通道由领域配置 `TKWF:Mfa:WeChatCode:Enabled`（默认 `false` fail-closed）门控。读者 3 句话内明白：① 不改 MFA 零扩展间依赖边界，也不新增表/列/DDL；② 与 SMS 同型的绑定/挑战/验证生命周期，但方法标识、频控键、发送端口完全独立；③ 未接入的消费方因默认关闭而零影响。

## 问题

### 问题现象

1. **第二因素通道缺口**：DMP 在 `SmsProviderKind=None`（短信不可用）时仍需要第二因素；已绑定公众号的用户应可经模板消息接收 6 位一次性口令。MFA v0.3.0 仅有 `totp` 与 `sms` 两方法，无公众号通道。
2. **零依赖边界与消费方领域解析冲突**：MFA 不得引用 AuthCenter / Federation.WeChat（`ADR-MFA-独立扩展与零依赖边界`）；但消费方 sender 需要 `User.Use<IExternalIdentityService>()`（AuthCenter 门面是 `IDomainService`，只能在领域帧内经 `Use<T>()` 解析）——`IMfaSmsSender` 的「`IServiceProvider.GetService` + 非领域服务端口」形态无法承载 `AddConstructibleService` 守卫工厂（帧外 `CurrentAopUser == null` → `DomainGuardException`）。
3. **默认暴露风险**：新通道依赖消费方 sender 与模板配置就位；未接入的消费方若默认可见/可调，会出现"列表出现但发送必 503"的坏体验与探测面。
4. **不得复用 `"sms"`**：SMS 绑定强制手机、频控键 `mfa:sms:user:{uid}`、文案/渠道/审计语义不同——复用会造成耦合与频控键污染。

### 触发场景

- 消费方（DMP）实现并注册 `IMfaWeChatCodeSender` 领域服务（桥接 AuthCenter openid 解析 + 模板消息出站），开启 `TKWF:Mfa:WeChatCode:Enabled=true`。
- 用户绑定微信口令（`EnrollAsync` → 确认码 → `ConfirmEnrollAsync`）、登录时申请/验证口令（`RequestChallengeAsync` → `VerifyChallengeAsync`）、解绑（`DisableAsync`）。
- 未开启通道的消费方：`GetEnabledMethodsAsync` 不返回 `wechat_code`，直调被拒。
- 通道事后关闭：用户已有绑定仍可 `DisableAsync` 解除，`IsMfaEnabledAsync` 口径不变。

### 现有方案的不足

- **直接复制 `SmsMfaMethod`**：`_serviceProvider.GetService<IMfaSmsSender>()` 对 `IDomainService` 端口不可用（`AddConstructibleService` 工厂要求 `CurrentAopUser` 已设置；`User.Use<T>()` 负责设置并做未注册守卫）；且 SMS 重发文案无剩余秒数，不满足 `wechat_code`「N 秒后重试」的 429 识别桥复用需求。（历史理由；v0.6.0 起信号已改由 `RateLimitedException.RetryAfterSeconds` 承载，文案不再作为识别依据。）
- **扩展 `IMfaSmsSender` 增渠道字段**：端口语义混淆且依然不是 `IDomainService`（无法 `User.Use`）。
- **MFA 直接引用 `Federation.WeChat`/AuthCenter**：破坏零扩展间依赖边界与凭证/模板归属。
- **新建独立 `IWeChatMfaCodeService`**：与 `IMfaService` 的绑定/挑战/恢复码/Disable 级联/防枚举割裂。

## 使用场景

### 场景清单

| 场景 | 使用方式 |
|---|---|
| 微信口令绑定 | 开启门控后 `EnrollAsync(userId, "wechat_code", context)`（忽略 Phone；建 pending + 经 `IMfaWeChatCodeSender` 发确认码）→ `ConfirmEnrollAsync(userId, "wechat_code", enrollToken, code)`（激活 + 返回恢复码） |
| 微信口令登录挑战 | `RequestChallengeAsync(userId, "wechat_code")`（生成 6 位口令 → SHA256 落挑战行 → 经 sender 发送；TTL 复用 300s）→ `VerifyChallengeAsync(userId, "wechat_code", challengeId, code)`（恒定时间比对 + 原子单次消费） |
| 消费方 sender 实现形态 | 继承 `DomainServiceBase` + 构造注入基础设施（`WeChatApiClient`、`IOptions<>`、`ILogger<>`）+ `User.Use<IExternalIdentityService>()` 解析 openid；注册 `AddConstructibleService<IMfaWeChatCodeSender, 实现>()`。无领域依赖的简单实现可用 `TryAddScoped` |
| 失败语义分级（由 sender / MFA 传播） | `MfaMockForbiddenException`（sender 未装配/构造失败 → 503 fail-closed）<br>`ServiceNotConfiguredException`（本地微信凭证未配置 → 503，修配置/告警）<br>`MfaWeChatNotBoundException`（未绑定 openid → 业务提示）<br>`UpstreamServiceException`（微信上游失败 → 502）<br>~~`InvalidOperationException`（频控/重发抑制 → 消费方 429 识别桥，文案含「N 秒后重试」）~~ → **已被 v0.6.0 修订**：`RateLimitedException`（`RetryAfterSeconds`/`Scope`/原中文文案；429 + `Retry-After`；`ADR-MFA-频控异常类型化`） |
| 门控关闭（默认） | `TKWF:Mfa:WeChatCode:Enabled=false`：`GetEnabledMethodsAsync` 不含 `wechat_code`；`Enroll/ConfirmEnroll/RequestChallenge/VerifyChallenge` 直调被拒；`DisableAsync("wechat_code")` 仍允许（清理遗留绑定） |
| 多通道并存 | `totp`/`sms`/`wechat_code` 绑定、挑战、频控键（`mfa:wechat_code:user:{uid}`、`mfa:verify:user:{uid}:wechat_code`）互不干扰；`SmsProviderKind=None` 时微信口令可独立承担第二因素（MFA 不感知 `SmsProviderKind`） |

### 不适用边界

- **不签发令牌/不维护登录会话**：验证成功后的登录编排与 `MustChangePassword`/重定向归消费方（既有 MFA 边界）。
- **不解析 openid/不持有模板配置/不直接调用微信 API**：openid 来源（AuthCenter `IExternalIdentityService`）、模板 ID、字段映射、跳转 URL、公众号通道选择全部归消费方 sender 领域配置（P13）；MFA 只传 `(UserId, Code, ExpiresInMinutes)`。
- **不感知短信可用性（`SmsProviderKind`）**：不隐藏不可用 SMS，UI 过滤归消费方。
- **不做 MFA 侧 IP 维度频控**：属 AuthCenter 登录入口/消费方登录页职责。
- **不新增挑战过期清理后台任务**：MFA 存量待办，不在本迭代范围。
- **无新表/新列/DDL 迁移**：复用 `TKWF_MfaSecret` / `TKWF_MfaChallenge` / `TKWF_MfaRecoveryCode`。

---

## 关键决策记录

| # | 决策 | 理由 |
|---|------|------|
| D1 | **新增独立方法 `Method="wechat_code"`（`WechatCodeMfaMethod : DomainServiceBase, IMfaMethod`），不复用 `"sms"`**；注册 `TryAddEnumerableConstructible<IMfaMethod, WechatCodeMfaMethod>()` | 绑定语义（无 Phone）、频控键、文案、发送端口独立；与既有两方法并存不干扰（Q3 裁定） |
| D2 | **口令规则**：6 位数字 `RandomNumberGenerator.GetInt32(1_000_000).ToString("D6")`；`CodeHash=SHA256 hex` 落挑战行（明文不落库/不写日志）；TTL 复用 `ChallengeTtlSeconds`；`CryptographicOperations.FixedTimeEquals` 比对；`MarkConsumedIfActiveAsync` 原子单次消费 | 与 SMS/TOTP 同量级安全基线；复用既有挑战票据模型 ADR 与原子消费 ADR；零新表新列（Q1 裁定） |
| D3 | **消费方端口 `IMfaWeChatCodeSender : IDomainService`**，方法签名 `Task SendAsync(MfaWeChatCodeMessage message, CancellationToken ct = default)`；载荷 `MfaWeChatCodeMessage(string UserId, string Code, int ExpiresInMinutes)`；`ExpiresInMinutes = Math.Max(1, ChallengeTtlSeconds / 60)` | 保持零扩展间依赖；`IDomainService` 使 DMP sender 可经 `AddConstructibleService` 守卫工厂装配并经 `User.Use<T>()` 解析 AuthCenter 门面（DI004 合规）；普通 `TryAddScoped` 同样可被 `Use<T>()` 取出（两条路兼容） |
| D4 | **MFA 侧 `User.Use<IMfaWeChatCodeSender>()` 解析/构造失败一并转 `MfaMockForbiddenException`（503，保留 inner）**：v4.10.193 起 `DomainUser.Use<T>()` AOP 路径与 `CreateNoAop` 同口径：未注册及 `AddConstructibleService` 守卫工厂构造 DI 解析失败均转 `DomainGuardException`（`InnerException` 保留原始 IOE；业务 ctor 普通 IOE 仍原样传播）——解析失败先清理孤儿挑战行再转 503；`catch (DomainGuardException)` 替代原 `catch (Exception)`；`SendAsync` 独立 try/catch 清理孤儿挑战行后原样传播（不误转 sender 的业务异常）；**孤儿清理用 `CancellationToken.None` 且清理自身异常被吞**（取消/超时下仍可靠执行，且不覆盖原异常） | 未装配/构造失败 fail-closed 503 对齐 `IMfaSmsSender` 契约；`Use` 解析守卫与发送业务异常分离；清理不掩盖原异常；`MfaMockForbiddenException` 单构造 + 可选 inner（仅保留诊断需要，内部测试期不背二进制兼容包袱 P11） |
| D5 | **门控在 `MfaService` 服务层统一生效**：`TKWF:Mfa:WeChatCode:Enabled` 默认 `false`；`GetEnabledMethodsAsync` **先判门控再查库**并过滤；`GetMethod` 对 `wechat_code` 未启用拒绝（`DisableAsync` 例外允许）；`VerifyChallengeAsync` 先 `GetMethod` 再验证频控；`GetDisplayName` 补「微信口令」；门控特判处留演进注释（出现第二个受门控方法应提取通用机制） | 单一权威 P2（方法实现不重复判断）；默认 fail-closed（P7）；不依赖消费方自觉；`Disable` 允许确保事后关闭可解绑；未启用拒绝不消耗验证频控；`IsMfaEnabledAsync` 口径按 Q3 不变；先门控后查库避免默认关闭时多余 DB 查询 |
| D6 | **发送侧双守卫**：①TTL 内活动挑战存在 → 拒绝不覆盖，文案 `微信口令已发送——请 N 秒后重试`（N = 最早活动挑战剩余秒 `Math.Max(1, ceil)`）；②per-user 小时窗口 `IRateLimitCheck` key `mfa:wechat_code:user:{userId}`（`MaxPerHour` 默认 5），超限文案 `微信口令发送过于频繁——请 N 秒后重试`；发送失败（含未装配/未绑定/上游失败）清理孤儿挑战行并传播 | 防发码滥用、不废旧码、不阻塞 TTL 重发；频控原语对齐 SMS/既有约定〔v0.6.0 修订：异常类型改 `RateLimitedException`，不再走文案识别桥——见 `ADR-MFA-频控异常类型化`；频控窗口/键/文案仍按本决策〕；key 与 SMS 独立（Q1 裁定） |
| D7 | **验证频控复用 `MfaService.VerifyChallengeAsync` 既有滑动窗口**：key `mfa:verify:user:{userId}:wechat_code`（`MaxVerifyAttemptsPerWindow`/`VerifyAttemptWindowMinutes` 既有配置） | 零新配置/零新原语；按方法隔离（Q1 裁定） |
| D8 | **新增 `MfaWeChatCodeOptions { bool Enabled = false; int MaxPerHour = 5; }` 挂 `MfaOptions.WeChatCode`**（`TKWF:Mfa:WeChatCode` 领域节） | P13 配置决策权分层——领域行为开关归领域节，无 `:Web` 子节；`BindConfiguration("TKWF:Mfa")` 自动绑定嵌套节 |
| D9 | **无实体变更/无 xCodeGen 重生成/无 DDL**：`wechat_code` 绑定 `Phone`/`SecretEncrypted` 为 null；`Method` 列 `MaxLength(20)` 容纳 11 字符；索引 `(UserId, Method)` 直接覆盖 | 降低发布风险与消费方迁移成本（Q1 裁定） |
| D10 | **新增 ADR 记录；旧 ADR `ADR-MFA-独立扩展与零依赖边界.md` 追加注记（端口形态说明），旧 ADR 保留不删** | ADR 永久记录不可删；边界与端口演进可追溯 |

---

## 验收（开发方案 §四 摘要）

- [x] `WechatCodeMfaMethod` 落地：6 位 CSPRNG 口令、SHA256 落库（明文不落库）、TTL 复用、`MarkConsumedIfActiveAsync` 单次消费、并发验证恰一成功
- [x] 绑定流 `Enroll → ConfirmEnroll → Disable` 与挑战流 `RequestChallenge → VerifyChallenge` 全流程通过；恢复码返回与 Disable 级联保持既有语义
- [x] 发送守卫：TTL 内重发拒绝（文案「微信口令已发送——请 N 秒后重试」，旧码不作废、不覆盖）；小时上限（key `mfa:wechat_code:user:{uid}`，文案含「过于频繁」「N 秒后重试」）；验证频控 key 独立
- [x] 失败分级：sender 未注册/构造 DI 解析失败统一 `DomainGuardException`（v4.10.193）→ `MfaMockForbiddenException`（inner 保留守卫异常，其 inner 保留原始 IOE）+ 孤儿挑战清理；未绑定 → `MfaWeChatNotBoundException` 传播 + 清理；上游失败 → `UpstreamServiceException` 传播 + 清理；未配置 → `ServiceNotConfiguredException` 传播 + 清理；取消 → `OperationCanceledException` 传播且孤儿挑战仍被清理（清理用 `CancellationToken.None`）
- [x] `AddConstructibleService<IMfaWeChatCodeSender, 实现>()` 生产装配形态经 `User.Use<T>()` 协同解析通过；普通 `TryAddScoped` 形态同样通过
- [x] 门控：默认 `Enabled=false` 时 `GetEnabledMethodsAsync` 不含 `wechat_code`、直调 Enroll/ConfirmEnroll/Request/Verify 被拒、Disable 仍允许、Verify 拒绝不消耗频控；开启后显示「微信口令」且 `IsEnabled` 随绑定变化；`totp`/`sms` 零行为变化；`IsMfaEnabledAsync` 口径不变
- [x] `SmsProviderKind=None` / 无 `IMfaSmsSender` 场景下 `wechat_code` 全流程独立可用
- [x] 新 ADR + 旧 ADR 追加注记 + README/使用指南/manifest 同步；无实体变更（xCodeGen 零重生成）
- [x] slnx 构建 0 错误 + `Extension.MFA.Tests` 全绿（微信口令 25 项 + SMS 取消清理回归 1 项 + 既有回归；总计 103）
- [x] tag `MFA/v0.4.0`（经用户同意）+ 本地 refs 刷新；`gen-catalog.ps1 -Check` 零漂移；审核报告适配状态行

---

## 生命周期注记

- 本 ADR 为**新增记录**，不废弃任何既有 MFA ADR（独立零依赖边界、挑战票据与验证模型、原子消费、TOTP 自研与密钥存储全部继续有效）；仅对 `ADR-MFA-独立扩展与零依赖边界.md` 追加「微信口令消费方端口形态」注记。
- 若未来需要：通道级 IP 频控、挑战清理任务、短信可用性隐藏、send 幂等/去重等扩展，应另立 ADR 或修订本 ADR（记录版本与日期），保持决策可追溯。
- 本 ADR 在 Oracle 评审通过并实施完成后更新状态为「已实施（V0.4.0）」并补实施日期。

<!-- EOF -->
