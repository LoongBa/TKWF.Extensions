# ADR-AuthCenter-外部IdP登录频控归属

> **版本**：v1.0
> **状态**：已实施（AuthCenter v0.21.0，2026-12-24）
> **日期**：2026-12-24
> **关联**：`docs/AuthCenter/v0.13.1-AuthCenter频控接线与签发守卫-开发方案.md`（AC-02 不包含项登记）；`docs/AuthCenter/v0.21.0-遗留契约与安全面收口-开发方案.md`

## 目的与目标

补齐 AuthCenter 内建 `POST /login/external/{channelType}` 无 IP 频控缺口（AC-02 遗留 P1）：在**领域层单一承载**复用 `IRateLimitCheck` 点检查，明确桶 key 与阈值，并与 Federation `/feberation/*` 连接层划清边界避免双源。

## 问题

### 问题现象

- `ExternalIdpLoginService.LoginAsync` 无任何频控；`LoginProtectionOptions.OAuthPerMinutePerIp`（默认 10）仅被 `AuthLoginAttemptService` 后置 COUNT 使用（观察非前置阻断）；
- v0.13.1 方案将「/login/external 频控」登记为不包含项并设想下沉 Federation 连接层，但 Federation 连接层当前无 `IRateLimitCheck` 实现（仅文档建议消费方加 RateLimiting 中间件）——端点长期裸奔。

### 触发场景

- 匿名攻击者/脚本对 AuthCenter 内建 `/api/auth/login/external/{channelType}` 轮换参数爆破桥接认证（认证失败面放大、下游 Federation 认证器压力）。

### 现有方案的不足

- 等待 Federation 连接层补齐：该端点是 AuthCenter 路由域，跨扩展依赖且当前未实现；
- 仅靠 AuthLoginAttempt COUNT：后置计数非前置阻断；
- 双处同时限流：桶语义分裂（双源）。

## 使用场景

| 场景 | 使用方式 |
|---|---|
| 内建外部 IdP 登录端点防护 | AuthCenter 领域门面 `ExternalIdpLoginService` 最前点检查 `ext:login:{ip}`（`OAuthPerMinutePerIp`，1 分钟窗；超限 429 `EXTERNAL_IDP_RATE_LIMITED`） |
| 反代部署 | 服务端 `RemoteIpAddress`；未注册/非 Web → `"unknown"` 兜底；需正确配置 ForwardedHeaders 才能按真实客户端 IP 分桶（fail-closed） |
| Federation `/feberation/*` 端点 | 独立路由域/连接层，本扩展不代管；若未来联邦连接层统一加频控，作用于其自有路由，不复写本端点桶 |

**不适用边界**：不覆盖 `/login/ticket`（已有 `ext:ticket:{ip}`）、`/login/ticket/redeem`（已有 `ext:ticket-redeem:{ip}`）、短信/密码登录（已有各自桶）；不新增 Options 键（复用 `OAuthPerMinutePerIp`）；不改认证器/编排逻辑。

---

## 决策

1. `ExternalIdpLoginService` 注入必需 `IRateLimitCheck` + 可选 `IHttpContextAccessor`；`LoginAsync` 最前（桥接认证前）执行：
   `TryAcquire("ext:login:{ipKey}", LoginProtection.OAuthPerMinutePerIp, TimeSpan.FromMinutes(1), out _)`；失败抛 `RateLimitedException(0, key) { ErrorCode = "EXTERNAL_IDP_RATE_LIMITED" }`（429）。
2. 桶 key 独立：`ext:login:{ip}`（不与 `ext:ticket:{ip}` / `ext:ticket-redeem:{ip}` / `login-ip:{ip}` / `sms-ip:{ip}` 互挤）；`unknown` 兜底防缺失抛。
3. 归属：内建端点安全行为（频控）由 AuthCenter 领域门面单点承载（P13）；Federation 连接层不补点检查（当前亦无该端点限流实现）——单源无双写。
4. `OAuthPerMinutePerIp` 由后置 COUNT 观察激活为领域前置阻断阈值（默认 10/min）；XML doc/指南/适配通知写明语义升级。
5. 测试覆盖同 IP 超限 429 且限流先于认证、不同 IP 独立桶、缺省阈值。

## 影响面

| 面 | 影响 | 处置 |
|---|---|---|
| 行为 | 同一 IP 每分钟超过 `OAuthPerMinutePerIp`（默认 10）次外部 IdP 登录返回 429 `EXTERNAL_IDP_RATE_LIMITED` | 适配通知（正常流量无感；压测/代理集中需调阈值或 ForwardedHeaders） |
| 构造 | `ExternalIdpLoginService` ctor 增 `IOptions<AuthCenterOptions>`/`IRateLimitCheck`/`IHttpContextAccessor?`（仅直接构造测试/内部消费者） | 测试已适配；DI 消费方零改 |
| 配置 | 无新键（既有 `TKWF:AuthCenter:LoginProtection:OAuthPerMinutePerIp` 激活） | 文档 |

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-24 | 初版——AC-02 遗留 `/login/external/{channelType}` IP 频控领域层补齐；Federation 边界单源 |

---

## 修订注记（2026-12-26）

> 横向治理切片 1（D-001，`docs/横向治理/ADR-横向治理-频控错误码口径对齐.md`）：本文正文所述 `RateLimitedException(0, key) { ErrorCode = "EXTERNAL_IDP_RATE_LIMITED" }` 已断代——现已改为框架默认 `ErrorCode=RATE_LIMITED`，秒数取 `IRateLimitCheck.GetRetryAfter("ext:login:{ip}", 1min)` 真实剩余秒（Ceiling + 下限 1 + `int.MaxValue` 上界裁剪），`Scope` 保持 `ext:login:{ip}` 作诊断维度。桶 key、阈值、窗口与边界归属裁定不变。
