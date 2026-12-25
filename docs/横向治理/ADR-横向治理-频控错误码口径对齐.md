# ADR-横向治理-频控错误码口径对齐

> **日期**：2026-12-26｜**状态**：已批准（待 Oracle 评审复核）｜**阶段**：内部测试期（扩展 P11）
> **关联**：`docs/技术债与边界台账.md` D-001；`docs/MFA/ADR/ADR-MFA-频控异常类型化.md` D2；`docs/横向治理/2026-12-26-频控口径与测试宿主生产路径对齐-开发方案.md`

## 目的与目标

把本仓所有手工频控拒绝统一到框架 `RateLimitedException` 的单一协议：`ErrorCode=RATE_LIMITED`、`RetryAfterSeconds` 为真实剩余等待秒（Ceiling + 下限 1）、`Scope` 承载诊断维度。读者 3 句话内明白：① 频控 429 语义由异常类型映射，不由错误码字符串决定；② 不新增游离错误码、不要求框架 `ErrorCodeMetadata` 扩容；③ 内部测试期直接断代，消费方按适配通知改造，不留兼容别名。

## 问题

### 问题现象

`AuthCenter`、`Captcha` 与 `AuthSurface` 共 **11 处**频控抛点口径不一：其中 8 处在 `RateLimitedException` 上覆写 6 个专属 `ErrorCode`（`CAPTCHA_RATE_LIMITED` / `PASSWORD_RATE_LIMITED` / `TICKET_RATE_LIMITED` / `EXTERNAL_IDP_RATE_LIMITED` / `SMS_RATE_LIMITED` / `SMS_VERIFY_ATTEMPT_LIMIT`），且除 `SmsCodeSendResult` 透传外均传 `retryAfterSeconds=0`；另 3 处（`PasswordResetService` 2 处、`RedemptionCommandService` 1 处）更以 BCL `AuthenticationException`(401，旧码 `PASSWORD_RESET_RATE_LIMITED` / `REDEMPTION_TOO_MANY_ATTEMPTS`) 表达频控，HTTP 401 既非 429 也无 `Retry-After`。后果：① `WebExceptionMiddleware` 不写 `Retry-After` 头，客户端无法按 RFC 9110 退避；② 专属码游离于 `ErrorCodeMetadata → error-codes.json → 消费方前端 codegen` 闭合管线，消费方（如 DMP-Lite `TicketLoginService.cs:87`）只能硬编码字符串；③ 与 MFA v0.6.0 的 `RateLimitedException` 口径不一致，形成横向一致性债 D-001；④ `SmsAuthenticationProvider.AuthenticateAsync` 先 `catch (DomainException)`（`RateLimitedException` 为其子类）把频控归为 Provider `FailReason` → `SmsLoginService` 门面转 400 `DomainException`，429 丢失。

### 触发场景

- `PasswordLoginService`（`login-ip:{ip}`、`pwd:login:{identifier}`）、`ExternalTicketLoginService`（`ext:ticket:{ip}`）、`ExternalTicketRedeemService`（`ext:ticket-redeem:{ip}`）、`ExternalIdpLoginService`（`ext:login:{ip}`）、`CaptchaService`（`captcha:issue:{ip}`）的 `IRateLimitCheck.TryAcquire` 失败；
- `SmsVerificationService.SendCodeAsync` / `VerifyCodeAsync` 委托 `SmsCode` 引擎返回 `RateLimited`；
- `PasswordResetService`（`pwd:reset:{identifier}`；Email 三桶 `pwd:reset-email:{uid}` / `pwd:reset-email-hour:{uid}` / `pwd:reset-email-day:{uid}`——任一桶失败时**仅已满（阻断）桶**计入最大真实剩余秒，未满桶 `GetRetryAfter` 亦可能非零故不计入）与 `AuthSurface` `RedemptionCommandService`（`redemption:redeem:{userId}`）的 `IRateLimitCheck` 频控失败（原抛 `AuthenticationException` 401）；
- `SmsAuthenticationProvider` 调 `SmsVerificationService.VerifyCodeAsync` 遇频控：须原样传播 `RateLimitedException`（不得被 Provider `FailReason` 化）；
- 消费方 HTTP 边界解析 429：期望统一 `errorCode=RATE_LIMITED` + `Retry-After` 整数秒 + `translationKey=Exception_RateLimited` + `messageArgs=[N]`。

### 现有方案的不足

- **专属码 + 0 秒**：错误码不在闭合管线、无 `Retry-After`、客户端退避不可操作（违反 P2/P7）；
- **补专属码进 `ErrorCodeMetadata`**：须跨仓改框架并等发布，且 6 个码表达的信息已由 `Scope` 与 `Message` 承载，属于重复语义源（违反 P2）；
- **保留双发/别名**：内部测试期不背兼容包袱（违反 P11），且双源长期漂移。

## 使用场景

| 场景 | 使用方式 |
|---|---|
| 消费方捕获频控 | `catch (RateLimitedException ex)` → `ex.RetryAfterSeconds`（≥1）与 `ex.Message`；HTTP 边界自动 429 + `Retry-After` + `errorCode=RATE_LIMITED` |
| 消费方区分频控维度 | 读 `ex.Scope`（频控 key，不上 wire），或使用对应门面/端点上下文区分；不按 `errorCode` 字符串细分 |
| SmsCode 引擎透传 | `SmsCodeSendResult.RetryAfterSeconds` 归一 ≥1；`SmsCodeVerifyResult` 增 `int? RetryAfterSeconds`，由 SmsCode 自身 `IRateLimitCheck.GetRetryAfter` 计算（单一权威） |
| 换算公式 | 本仓共享源码 `_Framework/_Shared/RetryAfterSeconds.cs`（5 处 `<Compile Include>` 链接：AuthCenter / Captcha / SmsCode / MFA / AuthSurface），与框架 `PartitionedRateLimiterExtensions.EnforceAsync` 同源 |

> **SMS 两点 `Scope` 说明**：`SmsVerificationService` 的 SendCode/VerifyCode 频控 `Scope` 为 `sms:{phone}:{scene}`——既有合成诊断维度（按请求面区分），**不是** SmsCode 实际 limiter key（`smscode:ip:{scope}:{ip}` / `smscode:verify:{scope}:{scene}:{subject}` 保留在 SmsCode 内部，不越界外泄——P2/P5 单一权威）。

### 不适用边界

- 不改频控窗口 / 阈值 / key 命名 / 算法；
- 不改非频控异常语义（业务失败仍 `DomainException` 400、未装配仍 `ServiceNotConfiguredException` 503）；
- 不做消费方 UI 倒计时与展示策略；
- 不处理 D-003（`IRateLimitCheck` 内置 helper —— 转框架组评估）；
- 不承诺二进制/源码兼容，不留 `[Obsolete]` 或专属码别名。

## 决策

| # | 决策 | 理由 |
|---|------|------|
| D1 | **删除 6 个专属 `ErrorCode` 覆写，统一框架默认 `RATE_LIMITED`** | 429 由类型映射；`RATE_LIMITED` 已在闭合管线；与 MFA v0.6.0 ADR D2 一致（P2/P7/P9） |
| D2 | **`RetryAfterSeconds` 一律真实剩余秒（≥1，Ceiling，int 上界裁剪）** | 中间件据此写 `Retry-After`；0 会静默丢失退避提示（P7） |
| D3 | **秒数由持有频控 key/window 的一方计算** | 6 处 `IRateLimitCheck` 抛点直接 `GetRetryAfter(key, window)`；多桶点（`PasswordResetService` Email 三桶）**仅已满（阻断）桶**（`GetRemaining(key, max, window) <= 0`）计入并取最大——`MemoryRateLimitCheck.GetRetryAfter` 只要桶内有计数即返回非零（与 `maxAttempts` 正交），未满桶不得计入；SmsCode 两处频控分支由 SmsCode 计算并经 `SmsCodeVerifyResult` 透传，AuthCenter 不越界读 SmsCode 内部 key（P2 单一权威 / P5） |
| D4 | **共享换算公式用源码链接（不新增扩展运行期包/项目）** | 避免 4 份复制漂移，同时不引入新的跨扩展程序集依赖或 SG1 元数据面（P1/P2/P5） |
| D5 | **破坏性断代 + 单文档适配通知 + 文字通知项目组** | 内部测试期阶段策略（P11）；消费方无需回执（纪律裁定） |
| D6 | **11 处抛点统一保持框架默认 `message`（按 `Scope` 生成），不覆写中文文案** | 11 处均无第三参默认文案（#9–#11 由 `AuthenticationException(旧 401 码)` 改抛默认 `RateLimitedException`，`MessageKey=Exception_RateLimited`、`MessageArgs=[N]`）；消费方按 `RateLimitedException` 类型 + 文案展示，避免自造文案与框架口径分叉（P2） |
| D7 | **原 401 频控点断代迁 429（`PasswordResetService` 2 处、`RedemptionCommandService` 1 处）** | 频控语义统一归 `RateLimitedException`（429 + `RATE_LIMITED` + 真实秒）；旧 `PASSWORD_RESET_RATE_LIMITED` / `REDEMPTION_TOO_MANY_ATTEMPTS` 删除不保留别名。**属消费方语义变更**：原按 401/旧码捕获的调用方须改按 429/`RATE_LIMITED`；无效码/已兑/过期/吊销等业务失败**仍为** `AuthenticationException`（`RedemptionErrorCodes.CodeInvalid` 等）不迁移（P11 断代） |

## 后果

- **正向**：11 处频控 wire 统一 `RATE_LIMITED` + `Retry-After`；错误码前端 codegen 闭合；`SmsLoginService` 频控 429 不再被 Provider 吞为 400；测试宿主与生产装配同源（D-007）；
- **破坏性**：消费方按 `TICKET_RATE_LIMITED` 等 6 个码精确匹配的分支须改造（DMP-Lite 已实证 `TicketLoginService.cs:87`）；密码找回 / 兑换尝试频控的 HTTP 语义由 **401（`PASSWORD_RESET_RATE_LIMITED` / `REDEMPTION_TOO_MANY_ATTEMPTS`）变为 429 `RATE_LIMITED`**——按 401 或旧码捕获的消费方须同步改造；
- **遗留**：D-003 仍转框架组评估 `IRateLimitCheck` helper；一旦框架落地，本仓 `_Framework/_Shared/RetryAfterSeconds.cs` 可删除并改调框架 helper（本迭代不预支）。
