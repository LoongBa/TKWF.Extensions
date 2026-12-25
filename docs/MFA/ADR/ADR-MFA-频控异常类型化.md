# ADR-MFA-频控异常类型化

> **版本**：v1.0
> **状态**：✅ 已实施（`MFA/v0.6.0` 已打并推送，2026-12-25；在线发布未执行）
> **关联**：开发方案 `docs/MFA/v0.6.0-MFA频控异常类型化-开发方案.md`；审核报告 `docs/MFA/v0.6.0-MFA频控异常类型化-审核报告.md`；适配通知 `docs/适配通知/v0.6.0-MFA-频控异常类型化-适配通知.md`；被修订 ADR `ADR-MFA-微信口令通道.md`、`ADR-MFA-挑战票据与验证模型.md`
> **框架依据**：`TKW.Framework.Domain.Exceptions.RateLimitedException`（`_TKWF/_Framework/Core/RateLimitedException.cs`）、`WebExceptionMiddleware`（429 + `Retry-After`）、`PartitionedRateLimiterExtensions`（RetryAfter 取整惯例）
> **日期**：2026-12-25

---

## 目的与目标

将 `TKWF.Ext.MFA` 的全部 6 处频控拒绝从裸 `InvalidOperationException` 升级为框架 `RateLimitedException`（携带 `RetryAfterSeconds` / `Scope` / 原中文文案；`ErrorCode` 保持框架默认 `RATE_LIMITED` → HTTP 429 + `Retry-After`），使消费方按异常类型识别频控、彻底删除文案正则判据桥；非频控异常保持原样。读者 3 句话内明白：① MFA 频控语义进入框架类型协议（429 + `Retry-After` 由异常边界统一映射）；② 刻意不覆写 `ErrorCode`（不新增 MFA 专属码），保持既有消费方 wire 契约与错误码闭合管线；③ 破坏性断代随 `MFA/v0.6.0`（内部测试期，不留兼容分支）。

## 问题

### 问题现象

1. **频控以裸 IOE + 中文文案表达**：`MfaService.cs`（验证尝试 / 恢复码验证）、`SmsMfaMethod.cs`（TTL 内重发拒绝 / 小时窗口）、`WechatCodeMfaMethod.cs`（TTL 内重发拒绝 / 小时窗口）共 6 处抛 `InvalidOperationException`，其中部分文案含「N 秒后重试」、SMS 重发文案无秒数。未接桥时异常边界落 500；消费方（DMP-Lite）被迫维护文案正则判据与过渡桥（`Shared/MfaThrottleSignatures.cs`、`MfaLoginFacade.IsThrottleException/ToRateLimitedException`、`IPlatformMfaThrottleClassifier`、Web 层条件 catch）才能得到 429 语义。
2. **框架已提供类型化协议但 MFA 未采用**：`RateLimitedException` 是框架专为消除字符串判别路径设立的类型（框架 XML 注释明示）；同仓 `AuthCenter`/`Captcha` 已使用；MFA 是手工抛频控异常模块中唯一残留字符串判别路径者。
3. **SMS TTL 重发无真实剩余秒**：原 SMS 文案不含秒数，消费方桥只能以 `ChallengeTtlSeconds` 兜底；且原微信 `NormalizeToUtc(Min(raw))` 在混合 `DateTimeKind` 下会按原始 Ticks 误选最早过期时刻。
4. **仓库自身无设计依据叙事**：是否覆写 `ErrorCode`、为何不新增 `MFA_RATE_LIMITED` 等取舍最初仅记录在消费方仓开发方案，扩展仓无 ADR/方案（P2 单一权威事实源缺口）。

### 触发场景

- 消费方（DMP-Lite 等）经 `User.Use<IMfaService>()` 调用 `EnrollAsync` / `RequestChallengeAsync` / `VerifyChallengeAsync` / `VerifyRecoveryCodeAsync`：
  - 验证尝试超过 `MaxVerifyAttemptsPerWindow`（默认 5 次 / 5min，按 user×method）→ `Scope=mfa:verify:user:{userId}:{method}`；
  - 恢复码验证超过同窗口 → `Scope=mfa:verify:user:{userId}:recovery`；
  - SMS/微信口令 TTL 内存在未消费未过期挑战时重发 → `Scope=mfa:sms:user:{userId}` / `mfa:wechat_code:user:{userId}`，`RetryAfterSeconds` = 最早活动挑战真实剩余 TTL 秒；
  - SMS/微信口令小时发送窗口超限（`SmsMaxPerHour` / `WeChatCode:MaxPerHour`）→ 同名 `Scope`。
- HTTP 边界经 `WebExceptionMiddleware` 输出 429 + `errorCode=RATE_LIMITED` + `translationKey=Exception_RateLimited` + `messageArgs=[retryAfterSeconds]` + `Retry-After` 整数秒头；`Scope` 不上 wire（仅诊断/编排）。
- 消费方（已按 `6f97eae` 断代）在 Web 层 `catch (RateLimitedException)` 展示 `ex.Message` / 倒计时；领域层不再捕获翻译（自然传播至边界）。

### 现有方案的不足

- 保留裸 IOE + 文案判据：每次文案微调都可能静默破坏消费方 429 识别；协议端点无法由生成器直接产出 429 语义。
- 自建 `MfaRateLimitedException` 或覆写 `ErrorCode=MFA_RATE_LIMITED`：前者不被框架异常边界识别（`RateLimitedException` 类型映射 429，`DomainException` 默认 400），后者新增码游离于 `ErrorCodeMetadata → error-codes.json → 消费方前端 codegen` 闭合管线；且消费方既有前端按 `RATE_LIMITED` 精确匹配。
- 返回结果对象（Result 模式）取代异常：与框架「状态码由异常边界按类型映射」契约冲突；防枚举仅针对码错场景（统一 `false`），频控是协议层拒绝。

## 使用场景

### 场景清单

| 场景 | 使用方式 |
|---|---|
| 消费方捕获频控 | `catch (RateLimitedException ex)` → 直接使用 `ex.RetryAfterSeconds`（建议等待秒数，Ceiling，≥1）与 `ex.Message`（原中文文案）；HTTP 路径由 `WebExceptionMiddleware` 自动 429 + `Retry-After` |
| 消费方诊断/日志 | 读取 `ex.Scope`（频控键，含 userId 维度；不上 wire）与 `ex.ErrorCode`（恒为 `RATE_LIMITED`，未覆写） |
| 验证尝试频控（TOTP/SMS/微信口令） | `VerifyChallengeAsync` 第 6 次（默认 5 次/5min）→ `RateLimitedException`，`Scope=mfa:verify:user:{userId}:{method}`（方法名经 `GetMethod` 规范化为小写——大小写变体共享窗口） |
| 恢复码验证频控 | `VerifyRecoveryCodeAsync` 超限 → `Scope=mfa:verify:user:{userId}:recovery` |
| SMS/微信口令发送节流 | TTL 内重发拒绝（`RetryAfterSeconds`=真实剩余 TTL 秒）与小时窗口超限（`RetryAfterSeconds`=窗口剩余秒）均 `RateLimitedException`；`Scope` 为对应 `limiterKey`（两机制同维度共用） |
| 非频控拒绝 | 门控未启用、绑定确认失败、上下文不满足、`MfaMockForbiddenException`、`MfaWeChatNotBoundException`、渠道发送故障仍为 `InvalidOperationException`/派生或原样传播——消费方不得按 `RateLimitedException` 捕获 |
| 依赖/接线 | 零新增依赖（`RateLimitedException` 位于既有 `TKWF.Domain`）；零配置/DDL/生成物变化；`TKWF:Mfa` 领域配置不变（P13） |

### 不适用边界

- **不做消费方 UI/提示文案策略**：只提供 `RetryAfterSeconds`/`Message`/`Scope`；页面倒计时、错误页样式归消费方。
- **不引入 MFA 专属错误码**（如 `MFA_RATE_LIMITED`）：429 语义统一由类型映射；维度区分由 `Scope`/消息/日志承载。
- **不改频控算法/窗口/键名**：仍经 `IRateLimitCheck`（默认 `MemoryRateLimitCheck`；消费方可替换 `SqlCountRateLimitCheck`）；多实例内存单实例边界不变。
- **不改变非频控异常的语义或类型**：不将门控/绑定确认/渠道故障纳管为 `RateLimitedException`。
- **不改挑战 TTL、验证上限、配置默认值**；无实体/表/列/DDL 变更。
- **不承诺二进制/源码兼容**：内部测试期直接断代（P11），不保留返回 IOE 的双抛分支/Obsolete 兼容层。

---

## 关键决策记录

| # | 决策 | 理由 |
|---|------|------|
| D1 | **采用框架 `RateLimitedException(retryAfterSeconds, scope, message)` 替换 6 处频控裸 IOE**（`MfaService` 2 处、`SmsMfaMethod` 2 处、`WechatCodeMfaMethod` 2 处）；保留原中文文案，非频控 IOE 不动 | 框架类型专为消除字符串判别路径设立；中间件统一映射 429 + `Retry-After`；消费方按类型捕获即可断代删桥（P9 类型系统门禁 / P7 可操作诊断） |
| D2 | **不覆写 `ErrorCode`**（保持框架默认 `RATE_LIMITED`）；不新增 `MFA_RATE_LIMITED` | 429 由类型映射而非错误码决定；`RATE_LIMITED` 已在框架 `ErrorCodeMetadata` → 消费方 `error-codes.json` → 前端 codegen 闭合管线；DMP 旧桥 `ToRateLimitedException` 同为默认码，wire 连续；同仓兄弟覆写专属码者均传 `retryAfterSeconds=0`（不写 `Retry-After` 头），且其码不在消费方前端管线内，不构成可仿先例 |
| D3 | **`Scope` 取频控键**：验证 `mfa:verify:user:{userId}:{method}` / `:recovery`；SMS/微信 TTL 重发与小时窗口共用 `mfa:sms:user:{userId}` / `mfa:wechat_code:user:{userId}` | 与 `IRateLimitCheck` key 单一同源（P2）；`Scope` 不上 wire（仅诊断/编排）；两机制同维度共用可接受（机制区分由文案与调用场景承载；拆 `resend` 子键属过度设计） |
| D4 | **`RetryAfterSeconds` 统一由 `MfaRetryAfter.ToSeconds` 换算：`Max(1, (int)Min(Ceiling(TotalSeconds), int.MaxValue))`**；消息内嵌秒复用同一局部变量 | 对齐框架 `PartitionedRateLimiterExtensions` 与同提交 TTL 路径（Ceiling 避免客户端提前 <1s 重试再撞 429；下限 1 保证 `Retry-After` 头有效；上界裁剪防溢出退化 1 秒误导）；单一权威避免 6 处口径分叉 |
| D4 修订注记（2026-12-26，横向治理迭代） | 换算公式上提为本仓共享源码 `_Framework/_Shared/RetryAfterSeconds.cs`（`TKWF.Ext.Shared.RetryAfterSeconds.From(TimeSpan)`），MFA 删除 `MfaRetryAfter.cs` 并切换调用；公式、语义与行为**零变化** | 随 D-001 口径对齐把 AuthCenter/Captcha/SmsCode/MFA 四处重复换算归一为单一源码事实源（扩展 P2）；不新增程序集/包依赖；框架落地 `IRateLimitCheck` helper（D-003）后统一替换。本 ADR 继续有效，仅 D4 载体更新 |
| D5 | **TTL 最早过期时刻先逐项归一 UTC 再取 `Min`**（`MfaUtcNormalizer.MinToUtc`） | `NormalizeToUtc` 对混合 `DateTimeKind` 独立单调；旧 `NormalizeToUtc(Min(raw))` 按原始 Ticks 可能误选 Local 钟面最早值；集中 helper 消除 SMS/微信重复表达式（P2） |
| D6 | **破坏性版本 `MFA/v0.6.0`**（从上一 tag `MFA/v0.5.0` 升 minor）；`extension.manifest.json` 不改内容，`docs/versions.json`/`catalog/v1` 由 `gen-versions.ps1` + `gen-catalog.ps1` 从 tag 重生成（tag `MFA/v0.6.0` 已打并推送，清单已重生成） | 0.x 期破坏性变更 minor 递增（P11 内部测试期直接断代）；manifest 无版本字段（gen 脚本从 tag 派生），能力/选型/成本元数据未变；适配通知 front matter（`versions: ["0.6.0"]`、`breaking: true`）已就位供 tag 后检索 |
| D7 | **配套：开发方案/审核报告/适配通知/使用指南/README/XML 注释同步 + 旧 ADR 修订注记** | P2 文档与代码同步（F1/F2）；旧 ADR 保留并标注被取代部分（ADR 生命周期：不可删，标废弃/替代） |

---

## 后果与边界

- **正面**：消费方删文案判据桥后，频控识别不再依赖中文文案；`Retry-After` 真实可用；`Scope` 提升排查能力；设计依据回归扩展仓单一权威源。
- **负面/约束**：破坏性——消费方必须改 `catch (RateLimitedException)`（DMP-Lite 已同步 `6f97eae`）；未同步的旧消费方会落到未处理异常（内部测试期可接受，适配通知已列动作）；`ErrorCode` 保持通用 `RATE_LIMITED`，若未来需要按维度细分错误码，应按框架错误码贡献/管线机制另行 ADR，不局部覆写。
- **遗留登记（非本 ADR 范围）**：① 兄弟扩展（AuthCenter/Captcha 等）覆写专属频控码但不在消费方 error-codes 闭合管线且丢失 `Retry-After` 头——横向一致性债务，登记于审核报告 §八，责任：扩展模块组/框架组，去向：error-codes 管线对齐专审；② `IRateLimitCheck` 无内置 RetryAfter 秒数换算 helper（各消费点自写）——机制改进建议转框架组评估。

## 生命周期注记

- 本 ADR 为**新增记录**；被修订的 `ADR-MFA-微信口令通道.md`（失败语义/识别桥相关行）已追加 v0.6.0 修订注记，原记录保留不删。
- 若未来引入 MFA 专属错误码或改变频控维度，另行 ADR 并更新本 ADR 状态。
- 本 ADR 在方案评审 + 代码审核条件闭环后生效；`MFA/v0.6.0` tag 须用户明确同意后创建/推送。
