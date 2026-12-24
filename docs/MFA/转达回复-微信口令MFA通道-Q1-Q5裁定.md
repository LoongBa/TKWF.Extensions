# 转达回复：微信口令 MFA 通道 Q1–Q5（扩展组裁定与排期）

> **日期**：2026-12-24 ｜ **提交方**：TKWF.Extensions（扩展模块组）
> **回执对象**：DMP-Lite `docs/02-迭代开发/V0.x/微信口令MFA通道-转扩展组.md`
> **结论**：**Q1–Q5 全部裁定**——归属 `TKWF.Ext.MFA`（复用 `IMfaService` 新增 `Method="wechat_code"`）、投递经 `Federation.WeChat` 模板消息出站 + MFA 消费方端口 `IMfaWeChatCodeSender`；**当前尚未实施**，按纪律先落公开开发方案 + Oracle 两轮评审，再实施 `Federation.WeChat v0.19.0` 与 `MFA v0.4.0`。
>
> **✅ 状态更新（2026-12-24 收尾）**：Q1–Q5 已全部落地——`docs/MFA/v0.4.0-微信口令MFA通道-开发方案.md`、`docs/Federation.WeChat/v0.19.0-模板消息出站API-开发方案.md` 经 Oracle R1/R2 PASS WITH CONDITIONS 闭环；生产代码/测试/审核/文档完成；tag `MFA/v0.4.0` + `Federation.WeChat/v0.19.0` 已打并推送、本地 refs 全量刷新（在线 NuGet 未发布）；DMP 侧按 `docs/适配通知/v0.4.0-MFA-微信口令通道-适配通知.md` 自查适配接入。
> **扩展侧零新建协议/零新建表**；DMP 侧只做 sender 桥接 + 模板配置 + UI 接线。

---

## 〇、裁定速览

| # | 问题 | 裁定 |
|---|---|---|
| Q1 | 签发端点/门面、规则、存储、频控、幂等 | **归 MFA 扩展**：不新建 `IWeChatMfaCodeService`，复用 `IMfaService` 新增 `Method="wechat_code"`（`WechatCodeMfaMethod : IMfaMethod`）；6 位数字 CSPRNG + SHA256 落 `TKWF_MfaChallenge`（无新表/无新列/无 DDL）；TTL 复用 `ChallengeTtlSeconds`(300s)；单次消费 `MarkConsumedIfActiveAsync`；发送频控沿用 SMS 双守卫 + 验证频控归 `MfaService`；TTL 内重复申请**拒绝不覆盖**；绑定走 `EnrollAsync` → 确认码 → `ConfirmEnrollAsync`（与 SMS 同型） |
| Q2 | 口令投递通道 | 公众号**模板消息**（`cgi-bin/message/template/send`）；`Federation.WeChat` 增补 `WeChatApiClient.SendTemplateMessageAsync`（当前库无此能力）+ 新 ADR；MFA 定义消费方端口 **`IMfaWeChatCodeSender`**（零扩展间依赖，不引 AuthCenter/Federation）；模板 ID/变量映射归消费方领域配置；投递失败语义分级（未装配 503 / 未绑定业务提示 / 上游失败 502） |
| Q3 | MFA 验证集成 | **新增 `Method="wechat_code"`，不复用 `"sms"`**；`GetEnabledMethodsAsync` 受 `TKWF:Mfa:WeChatCode:Enabled`（默认 `false` fail-closed）门控；`MustChangePassword` 与 token 签发链路**不变**（MFA 不签发令牌）；DisplayName「微信口令」 |
| Q4 | 短信 mock 与口令并行 | `SmsProviderKind=None` 时微信口令**可独立承担唯一第二因素**（绑定/挑战/频控与 SMS 完全独立）；MFA 不感知 `SmsProviderKind`；短信现有语义不变；UI 按 `GetEnabledMethodsAsync` 渲染，SMS 可用性过滤归消费方 |
| Q5 | 装配与配置分层 | 新增领域配置 `TKWF:Mfa:WeChatCode`（`Enabled` 默认 `false`、`MaxPerHour` 默认 `5`；TTL 复用 `ChallengeTtlSeconds`）；公众号凭证继续用 `TKWF:Federation:WeChat:Channels` / `TKWF:WeChatChannels`（不重复建节）；模板配置归 DMP 领域层；扩展分工见 §一 |

---

## 一、总体裁定与职责边界

| 模块 | 裁定职责 | 本迭代动作 |
|---|---|---|
| `TKWF.Ext.MFA` | 口令签发/校验/绑定/挑战/TTL/单次消费/频控/配置；`IMfaService` 新增方法 `wechat_code`；消费方投递端口 `IMfaWeChatCodeSender` | **实施 `v0.4.0` 目标线**（当前已发布 `MFA/v0.3.0`） |
| `TKWF.Federation.WeChat` | 公众号模板消息出站 API（纯库，零持久化） | **实施 `v0.19.0` 目标线**（当前 `Federation.WeChat/v0.18.0`）：`WeChatApiClient.SendTemplateMessageAsync` + 新 ADR |
| `TKWF.Ext.AuthCenter` | openid 绑定已是 Federated 因素（`IExternalIdentityService` 既有） | **零改动**（无新契约/无新版本要求） |
| `TKWF.Ext.WeChatChannels` | 公众号管理入口（凭证/通道配置） | **零改动** |
| DMP-Lite（消费方） | `IMfaWeChatCodeSender` 领域服务桥接（查 openid → 调 `SendTemplateMessageAsync`）、模板 ID/字段映射配置、UI 与登录编排接线、频控异常识别适配 | 待扩展本地 refs 刷新后接入 |

> 平台库现状核实：`WeChatApiClient` 现有公开方法仅 `GetAccessTokenAsync` / `GetOpenIdAsync` / `GetUserInfoAsync` / `GetFollowStateAsync` / `CreateMenuAsync` / `GetCurrentSelfMenuInfoAsync` / `DeleteMenuAsync`；ADR `docs/Federation.WeChat/ADR/ADR-Federation.WeChat-菜单出站API与凭证解析可插拔.md` 明确把"群发/**模板消息**/客服消息"列为**不适用边界（延后）** → 本次需增补并新 ADR 记录边界收窄（旧 ADR 不删除，新 ADR 注明演进）。

---

## 二、Q1 — 口令签发/绑定/校验契约

### 2.1 归属与门面

- **归 `TKWF.Ext.MFA`**，不新建 `IWeChatMfaCodeService`。
- 复用 `IMfaService`：新增 `Method = "wechat_code"`（实现 `WechatCodeMfaMethod : DomainServiceBase, IMfaMethod`），与 `totp`/`sms` 同级注册（`TryAddEnumerableConstructible<IMfaMethod, WechatCodeMfaMethod>()`）。
- 对外调用面全部走既有契约：
  - 绑定：`EnrollAsync(userId, "wechat_code", context)`（下发确认码）→ `ConfirmEnrollAsync(userId, "wechat_code", enrollToken, code)`（激活 + 返回恢复码）。
  - 登录挑战：`RequestChallengeAsync(userId, "wechat_code")`（自动下发口令）。
  - 验证：`VerifyChallengeAsync(userId, "wechat_code", challengeId, code)`。
  - 解绑：`DisableAsync(userId, "wechat_code")`（级联删绑定 + 未消费挑战 + 恢复码，沿用既有语义）。
- **绑定必要性**：`MfaService.RequestChallengeAsync` 要求该用户该方法存在 `IsConfirmed=true` 的绑定（否则统一返回假 challengeId 防枚举）；因此 `wechat_code` 与 SMS 同型——`EnrollAsync` 建 pending 行并发确认码 → `ConfirmEnrollAsync` 激活。**openid 不落 MFA 表**：MFA 只认 `UserId`，由消费方 sender 负责 `UserId → openid` 解析（AuthCenter Federated 因素为权威）。

### 2.2 口令规则

| 项 | 裁定 |
|---|---|
| 长度/字符集 | **6 位数字**，`RandomNumberGenerator.GetInt32(1_000_000).ToString("D6")`（CSPRNG；对齐 SMS/TOTP 6 位与微信模板消息展示习惯） |
| 存储 | `MfaChallengeEntity.CodeHash` 落 **SHA256 hex（小写）**，明文不落库、不写日志；比对用 `CryptographicOperations.FixedTimeEquals` |
| TTL | 复用 `MfaOptions.ChallengeTtlSeconds`（默认 **300s**），不新增 TTL 键（避免双源） |
| 一次性消费 | 成功验证原子翻转 `IsConsumed`（`MarkConsumedIfActiveAsync` WHERE `IsConsumed=false`，并发恰一成功）；同票据/同码重放拒绝 |
| 新表/清理任务 | **无新表、无新列、无 DDL 迁移**（`TKWF_MfaSecret`/`TKWF_MfaChallenge` 复用；`Method` 列 `MaxLength(20)` 足以容纳 `wechat_code`（11 字符）；`wechat_code` 绑定的 `Phone`/`SecretEncrypted` 为 null）；挑战表定期清理属 MFA 存量待办，本迭代不新增清理任务 |
| 幂等/重复申请 | **TTL 内存在活动挑战 → 拒绝重发（不覆盖旧码、不作废旧码）**，文案含剩余等待秒（`…请 N 秒后重试`）；TTL 过期或已消费 → 可重新申请生成新码（对齐 SMS 发送守卫） |

### 2.3 频控（三层，沿用 MFA 现有原语）

| 层 | 规则 | 实现 | Key |
|---|---|---|---|
| 发送① | TTL 内存在未消费/未过期挑战 → 拒绝重发 | `WechatCodeMfaMethod`（同 `SmsMfaMethod`） | 按 `(UserId, Method)` 查活动挑战 |
| 发送② | per-user 小时上限（`TKWF:Mfa:WeChatCode:MaxPerHour`，默认 **5**） | `IRateLimitCheck.TryAcquire`（`MemoryRateLimitCheck` fallback / 消费方 `SqlCountRateLimitCheck` 替换） | `mfa:wechat_code:user:{userId}` |
| 验证 | per-user×method 滑动窗口（`MaxVerifyAttemptsPerWindow` 默认 5 / `VerifyAttemptWindowMinutes` 默认 5min） | `MfaService.VerifyChallengeAsync` 既有逻辑自动覆盖 | `mfa:verify:user:{userId}:wechat_code` |

- 发送失败（含 sender 未装配/未绑定/上游失败）→ **清理孤儿挑战行**并异常自然传播（码未发出，挑战无意义，不阻塞 TTL 重发）。
- **MFA 频控非 IP 维度**（现有 SMS MFA 亦如此）；`sms-ip:{ip}` 类 IP 维度频控属 AuthCenter 登录入口/首因素及消费方登录页职责，MFA 不重复实现。
- 频控文案沿用 MFA 既有约定（含「过于频繁」与「N 秒后重试」尾串），便于消费方现有 429 识别桥复用；DMP `MfaLoginFacade.IsThrottleException` 当前只列了「短信验证码已发送」签名，接入 `wechat_code` 时需同步补该方法的识别文案（见 §八 消费方适配）。

---

## 三、Q2 — 口令投递通道

### 3.1 零扩展间依赖 + 消费方端口 `IMfaWeChatCodeSender`

- 维持 MFA **零扩展间依赖**（ADR-MFA-独立扩展与零依赖边界）：MFA 不引 AuthCenter / Federation / Federation.WeChat；口令投递经消费方实现端口注入（同 `IMfaSmsSender` 思路，但按领域服务形态定义）。**MFA 契约（目标定稿，实施以开发方案为准）**：

```csharp
namespace TKWF.Ext.MFA;

/// <summary>MFA 微信口令发送端口（消费方实现——无默认）。</summary>
public interface IMfaWeChatCodeSender : IDomainService
{
    Task SendAsync(MfaWeChatCodeMessage message, CancellationToken ct = default);
}

/// <summary>微信口令消息载荷（openid 由消费方 sender 按 UserId 解析；模板映射归消费方）。</summary>
public sealed record MfaWeChatCodeMessage(string UserId, string Code, int ExpiresInMinutes);

/// <summary>用户未绑定公众号 openid（业务提示，非 5xx）。</summary>
public sealed class MfaWeChatNotBoundException : InvalidOperationException
{
    public MfaWeChatNotBoundException(string message) : base(message) { }
}
```

- 为什么接口标 `IDomainService`：DMP 的 sender 需要 `User.Use<IExternalIdentityService>()`（AuthCenter 契约是 `IDomainService`，只能在领域帧内经 `Use<T>()` 解析），因此 sender 实现本身应为领域服务（`DomainServiceBase` + `AddConstructibleService<IMfaWeChatCodeSender, …>` 守卫工厂）。MFA 侧在自身领域帧内以 `User.Use<IMfaWeChatCodeSender>()` 解析（守卫工厂由 `CurrentAopUser` 供给 `DomainUser`）；**未装配 → `MfaMockForbiddenException`（503 语义 fail-closed，沿用短信同型）**。若消费方 sender 无领域依赖，普通 `TryAddScoped<IMfaWeChatCodeSender, …>` 亦可被 `User.Use<T>()` 取出（两条路都兼容）。
- 失败语义分级：

| 场景 | 异常 | 语义 |
|---|---|---|
| 消费方未装配 sender | `MfaMockForbiddenException` | fail-closed 503（与 `IMfaSmsSender` 一致） |
| 用户未绑定公众号 openid | `MfaWeChatNotBoundException` | 消费方可直接提示"请先绑定公众号"（业务失败，非 5xx、非频控） |
| 微信接口失败（errcode≠0/网络/超时） | `UpstreamServiceException`（`upstreamName="wechat:template"`，`upstreamStatusCode=errcode`） | 502 语义（与短信上游失败对齐；消费方宿主映射） |
| 发送频控/重发抑制 | `InvalidOperationException`（沿用 MFA 现有文案约定） | 消费方 429 识别桥（见 §八） |

> 上述异常类型与 `WeChatApiClient.SendTemplateMessageAsync` 的落型在开发方案中定稿（Oracle 评审）；方向即上表（未装配 fail-closed / 未绑定业务提示 / 上游 502）。

### 3.2 载荷与模板配置

- 载荷固定 `MfaWeChatCodeMessage(UserId, Code, ExpiresInMinutes)`（`ExpiresInMinutes = ChallengeTtlSeconds / 60`，即 5）。
- **openid 来源**：消费方 sender 经 `User.Use<IExternalIdentityService>().GetByAccountAsync(userId)` 取 Federated 映射，按 DMP 配置的公众号 `ChannelId` 匹配 `ExternalIdentityDto.ChannelId` → `ExternalUserId` 即 openid；无匹配 → `MfaWeChatNotBoundException`。
- **模板 ID / 变量映射（`{code}` / `{expiresInMinutes}`）由消费方领域配置**（如 DMP 自建 `PlatformLogin:WeChatCode` 或专属 Options，承载 `TemplateId` / `ChannelId`；字段映射与跳转 URL 由 sender 组装成 `WeChatTemplateMessage.Data`）；**不得放在 Web 表现层**（P13：领域策略归领域层，由 sender 领域服务读取）。
- 多公众号：由 DMP 配置选定发送通道（`ChannelId` → `AppId` 映射取 `WeChatOptions.Channels`/通道配置）；MFA 不感知通道。

### 3.3 平台库缺口：`Federation.WeChat` 模板消息出站（目标 `v0.19.0`）

- 新增 `WeChatApiClient.SendTemplateMessageAsync`（**自实现零第三方 SDK**，沿用菜单三件套风格）：
  - 端点：`POST https://api.weixin.qq.com/cgi-bin/message/template/send?access_token=…`；
  - typed 请求（目标形态）：`WeChatTemplateMessage(string ToUserOpenId, string TemplateId, IReadOnlyDictionary<string, string> Data, string? Url = null)`；方法签名（目标）：`Task SendTemplateMessageAsync(string appId, WeChatTemplateMessage message, CancellationToken ct = default)`（内部经既有 `GetAccessTokenAsync(appId, appType)` 取 token / 复用 L1 缓存与并发锁）；
  - `errcode=40001/42001` → 清对应 appId token 缓存并**重试一次**；仍失败或其它 `errcode≠0` → 抛 `UpstreamServiceException`（`wechat:template`，含 errcode）；
  - 凭证据既有 `IWeChatCredentialResolver`（缺省 Options 解析器）——凭证自持不变、零持久化。
- 文档：**新增 ADR** `docs/Federation.WeChat/ADR/ADR-Federation.WeChat-模板消息出站API.md`（三问必填；说明旧 ADR "模板消息延后"边界收窄，旧 ADR 保留不删）；README/使用指南补 API 表。
- 版本：`Federation.WeChat` 当前 `v0.18.0` → 目标 **`v0.19.0`**（独立版本线；tag 须经用户同意）。

---

## 四、Q3 — MFA 第二因素集成

| 项 | 裁定 |
|---|---|
| 方法标识 | **新增 `Method="wechat_code"`**，**不复用** `"sms"`（绑定/挑战/频控/发送渠道/审计语义完全独立；复用 sms 会与短信可用性耦合、频控键污染、文案与排障混淆） |
| `GetEnabledMethodsAsync` | 受 **`TKWF:Mfa:WeChatCode:Enabled`** 门控（默认 **`false` fail-closed**）：关 → 列表中**不出现** `wechat_code`（不提供绑定/登录入口），直接以 `"wechat_code"` 调 `Enroll/Request/Verify` 被拒绝；开 → 返回 `MfaMethodInfo("wechat_code", IsEnabled=用户是否已绑定, DisplayName="微信口令")`，与 `totp`/`sms` 同构 |
| DisplayName | 「微信口令」；`MfaService.GetDisplayName` 补 `wechat_code => "微信口令"`；消费方 UI 优先直接用 `MfaMethodInfo.DisplayName`（DMP `MethodLabel` 当前仅 sms/TOTP，见 §八） |
| 登录编排 | `VerifyChallengeAsync(..., "wechat_code", …)` 成功后消费方签发链路**完全不变**；`MustChangePassword` 信号与 token 签发沿用 DMP 现有 `CompleteLoginAsync` / `RedirectIfMustChangePassword`（MFA 不碰令牌/会话） |
| 原有方法 | `totp`/`sms` 行为与暴露语义**零变化**；仅新增受门控的 `wechat_code`（不改 `IsMfaEnabledAsync` 口径：任一方法已激活即启用 MFA） |
| 前置校验 | 门控在 MFA 服务层统一生效（枚举过滤 + 方法名入口拦截），不依赖消费方自觉；`WeChatCode` 未启用时行为等同"方法不存在"（fail-closed） |

---

## 五、Q4 — 短信 mock 与微信口令并行

- **`SmsProviderKind=None` 时，微信口令可作为唯一可用第二因素**：`wechat_code` 的绑定、挑战、TTL、频控、投递完全不依赖 `IMfaSmsSender` 与 AuthCenter 短信引擎；两方法绑定/挑战/频控键（`mfa:wechat_code:user:{uid}` vs `mfa:sms:user:{uid}`；`mfa:verify:user:{uid}:wechat_code` vs `:sms`）互不干扰。
- **MFA 不感知 AuthCenter `SmsProviderKind`**：短信现有暴露语义不变（DMP 已注册 `MfaSmsSenderBridge`——`Merchant.WebApi/Program.cs:54`、`Platform.Web/Program.cs:96`——开发 mock / 生产 503 的现有行为不改）；本轮不在 MFA 侧"隐藏不可用短信"。
- **UI 枚举**：消费方按 `GetEnabledMethodsAsync` 渲染；`IsEnabled` 表示用户是否已绑定该方法；SMS 是否展示/可用的消费方过滤由 DMP 负责（扩展不硬编码微信口令业务规则）。两通道并存时由 UI 提供选择（DMP `Login.razor.cs` 当前只选 `totp` → 回退 `sms`，接入时需支持 `wechat_code`）。

---

## 六、Q5 — 配置分层与装配

### 6.1 配置键（全部领域节，P13 合规）

| 键 | 层 | 默认 | 说明 |
|---|---|---|---|
| `TKWF:Mfa:WeChatCode:Enabled` | 领域（`TKWF:Mfa`，`MfaOptions.WeChatCode`） | **`false`**（fail-closed） | 微信口令通道总开关；关闭时不出现在 `GetEnabledMethodsAsync`、直调拒绝 |
| `TKWF:Mfa:WeChatCode:MaxPerHour` | 领域 | **`5`** | 每用户每小时发送上限（`IRateLimitCheck` key `mfa:wechat_code:user:{userId}`） |
| `TKWF:Mfa:ChallengeTtlSeconds`（既有） | 领域 | `300` | 口令 TTL/挑战 TTL 复用，不新增 TTL 键 |
| `TKWF:Mfa:MaxVerifyAttemptsPerWindow` / `VerifyAttemptWindowMinutes`（既有） | 领域 | `5` / `5` | 验证尝试频控（含 `wechat_code`，key `mfa:verify:user:{userId}:wechat_code`） |
| 公众号凭证（`TKWF:Federation:WeChat:Channels` / `TKWF:WeChatChannels`，既有） | 领域 | — | 不重复建节；sender 按通道解析凭证 |
| 模板 ID / 字段映射（`{code}`/`{expiresInMinutes}`）/ 通道选择 | **DMP 领域配置**（消费方自有，如 `PlatformLogin:WeChatCode`） | — | 由 DMP sender 领域服务读取（非表现层） |

- 无 `:Web` 节、无表现层开关（对齐 P13 与既有 MFA 配置分层口径）。
- 新增 `MfaWeChatCodeOptions { bool Enabled = false; int MaxPerHour = 5; }` 挂在 `MfaOptions.WeChatCode`；使用指南配置表示例同步补 `TKWF:Mfa:WeChatCode` 块。

### 6.2 消费方最小装配步骤（DMP 接入清单）

1. **引用与版本**：`TKWF.Ext.MFA` **`v0.4.0`+**、`TKWF.Federation.WeChat` **`v0.19.0`+**（AuthCenter 不变；两包就地升级/本地 refs 就绪后重编）。
2. **扩展启用**（现有已接线，核对即可）：领域初始化器 `[TKWFEnabledExtension(typeof(MFAExtensionInitializer<>))]` + `registry.Enable("MFA")`（Platform / Merchant 两端均已存在）；`AddWeChatFederationChannels(...)` 已在宿主 `Program.cs` 接线（Platform.Web、Merchant.WebApi 均有）。
3. **配置**：`TKWF:Mfa:WeChatCode:Enabled=true` + `MaxPerHour`（可选）；DMP 领域配置补模板 ID/字段映射/公众号通道。
4. **实现并注册 `IMfaWeChatCodeSender`**（见 §七）。
5. **UI 接线**：按 `GetEnabledMethodsAsync` 渲染方法与 `DisplayName`；补 `wechat_code` 绑定/确认/解绑入口与登录 MFA 方法选择（不硬编码 TOTP/SMS）；`MethodLabel` 补映射或改用 `DisplayName`。
6. **频控异常识别**：`MfaLoginFacade.IsThrottleException` 补 `wechat_code` 发送频控/重发抑制文案识别（或改用类型化判别，见 §八）。

---

## 七、DMP 侧 `IMfaWeChatCodeSender` 领域服务装配指引（目标形态，开发方案验证）

> 原因：`IExternalIdentityService` 是 AuthCenter 扩展门面（`IDomainService`），只能在领域帧内经 `User.Use<IExternalIdentityService>()` 解析（DMP 先例：`PlatformFederationAdminService.cs:147,155`，经 `PlatformDomainInitializer.cs:138` `AddConstructibleService` 注册）。普通 `TryAddScoped` 桥接类无法 `User.Use`，也不能构造注入 `IDomainUser`（DI004）。

```csharp
// DMP Domain 层（示例，目标形态；DI004/DI006 守卫在开发方案中复核）
public sealed class DmpMfaWeChatCodeSender(
    DomainUser<DmpPlatformUserInfo> user,
    WeChatApiClient weChatApiClient,
    IOptions<DmpWeChatCodeOptions> options,   // 模板 ID / 通道 ChannelId / AppId —— 领域配置
    ILogger<DmpMfaWeChatCodeSender> logger)
    : DomainServiceBase<DmpPlatformUserInfo>(user), IMfaWeChatCodeSender
{
    public async Task SendAsync(MfaWeChatCodeMessage message, CancellationToken ct = default)
    {
        var ident = (await User.Use<IExternalIdentityService>().GetByAccountAsync(message.UserId, ct))
            .FirstOrDefault(x => x.ChannelId == options.Value.ChannelId)
            ?? throw new MfaWeChatNotBoundException("当前账号未绑定公众号，请先绑定后再申请微信口令");

        var template = new WeChatTemplateMessage(
            ident.ExternalUserId,
            options.Value.TemplateId,
            new Dictionary<string, string>
            {
                ["code"] = message.Code,
                ["expiresInMinutes"] = message.ExpiresInMinutes.ToString(),
            });

        await weChatApiClient.SendTemplateMessageAsync(options.Value.AppId, template, ct);
    }
}

// DomainInitializer：
services.AddConstructibleService<IMfaWeChatCodeSender, DmpMfaWeChatCodeSender>();
```

- 约束提醒：
  - 构造注入仅限基础设施/配置（`WeChatApiClient`、`IOptions<>`、`ILogger`）；**不得构造注入任何 `IDomainService`**（`IExternalIdentityService` 等一律 `User.Use<T>()`；DI004 零豁免）；不得注入 `IFreeSql`/ORM/UoW（DI006）。
  - `WeChatApiClient` 由宿主 `AddWeChatFederationChannels()` 注册的 typed client 提供；sender 领域服务由 `DomainInitializer` 的 `AddConstructibleService` 注册即可（在两个宿主均生效）。
  - 未绑定异常用 `MfaWeChatNotBoundException`（业务提示）；微信上游失败由 `SendTemplateMessageAsync` 抛 `UpstreamServiceException`（502）。
  - 以上装配形态（含 MFA 内 `User.Use<IMfaWeChatCodeSender>()` 帧内解析与守卫工厂协同）列入开发方案专项验证点（Oracle 评审 + 测试宿主覆盖）。

---

## 八、前端 enabled methods 与 DMP 适配注意

1. **数据源**：一律以 `GetEnabledMethodsAsync(userId)` 返回为准（`(Method, IsEnabled, DisplayName)`）：
   - `TKWF:Mfa:WeChatCode:Enabled=false`（默认）→ 返回列表**不含** `wechat_code`（fail-closed）；
   - `Enabled=true` → 返回 `("wechat_code", 是否已绑定, "微信口令")`，与 `totp`/`sms` 并列。
2. **`MethodLabel`**：DMP `MfaSettings.razor.cs:202-203` 当前仅 `sms`/TOTP 两分支；改为优先使用 `MfaMethodInfo.DisplayName`（或补 `"wechat_code" => "微信口令"`）。
3. **登录方法选择**：`Login.razor.cs:141-144` 目前只取 `totp` 优先 → `sms` 回退；接入 `wechat_code` 时按 enabled methods 扩展（建议支持用户选择；若临时保持自动选择，需含 `wechat_code` 回退并避免在 `TKWF:Mfa:WeChatCode:Enabled=false` 时选择它）。
4. **频控识别桥**：`MfaLoginFacade.IsThrottleException` 现识别「过于频繁」/「短信验证码已发送」/「N 秒后重试」；`wechat_code` 发送重发抑制文案将与现有约定一致（含「N 秒后重试」尾串）——接入时请复核/补齐签名覆盖（目标 `WechatCodeMfaMethod` 重发抑制：`微信口令已发送——请 N 秒后重试`）。
5. **新增绑定 UI**：`MfaSettings` 现仅 TOTP/SMS 表单；按 `GetEnabledMethodsAsync` 动态渲染/或新增 `wechat_code` 绑定确认表单（`EnrollAsync` → 提示已发送 → 输入 6 位码 `ConfirmEnrollAsync`）；未绑定公众号时 sender 抛 `MfaWeChatNotBoundException` → UI 提示先绑定。
6. **`MfaWeChatNotBoundException` 宿主映射**：业务提示（400/界面提示），不要映射为 500/503。
7. **模板配置（DMP 领域层）**：如 `PlatformLogin:WeChatCode:{ChannelId, AppId, TemplateId}` 或 DMP 自建 Options；由 sender 领域服务读取，**表现层不读**（P13）。

---

## 九、验收口径（在 DMP 原 §五 基础上补齐）

| # | 验收项 | 判据 |
|---|---|---|
| 1 | UI 选项 | `TKWF:Mfa:WeChatCode:Enabled=true` 时管理端 MFA 阶段显示「微信口令」选项（来自 `GetEnabledMethodsAsync`，不硬编码） |
| 2 | 全链路 | 申请口令 → 公众号模板消息下发 → 输入 6 位码验证 → 登录成功；不经过 DMP 私有口令逻辑（无 DMP 自建口令 Store/协议） |
| 3 | 短信不可用并行 | `SmsProviderKind=None`（或短信未接通）时 `wechat_code` 独立承担第二因素；短信既有 mock/503 语义不变 |
| 4 | 不代替密码 | 仅持口令调用登录首因子必失败（首因子仍账号+密码） |
| 5 | 默认 fail-closed | 默认 `Enabled=false`：`GetEnabledMethodsAsync` 不含 `wechat_code`；直调 `Enroll/Request/Verify("wechat_code")` 被拒绝；页面无口令入口 |
| 6 | 绑定态 | 未绑定用户申请口令：统一防枚举行为（`RequestChallengeAsync` 返回假 challengeId，验证必败）；绑定流程需 `ConfirmEnrollAsync` 后才可挑战；未绑定公众号 openid 时 sender 抛 `MfaWeChatNotBoundException` 并提示绑定 |
| 7 | 口令安全 | 6 位数字 CSPRNG；DB 仅 SHA256 哈希（明文不落库/日志）；TTL 5min；成功一次后同码/同票据重放失败；过期失败 |
| 8 | 频控 | TTL 内重复申请被拒（不覆盖旧码）；每用户每小时上限 5 次；验证尝试 5 次/5min 窗口；发送失败（未绑定/上游错误）清理孤儿挑战行且可重新申请 |
| 9 | 投递失败语义 | 未装配 sender → `MfaMockForbiddenException`（503 fail-closed）；微信 errcode≠0 → `UpstreamServiceException`（502）；未绑定 → 业务提示 |
| 10 | 登录信号不变 | `MustChangePassword` 与 token 签发链路与现状一致；`wechat_code` 不改变 `IsMfaEnabledAsync` 语义（任一方法已激活即启用） |
| 11 | 配置分层 | 新增配置仅在 `TKWF:Mfa:WeChatCode`（领域节）；无 `:Web` 开关；模板配置在 DMP 领域层（表现层无读取） |
| 12 | 编译/回归 | slnx 0 错误；MFA + Federation.WeChat 受影响面测试全绿；DMP 双 slnx 0 错误 / 0 新增告警 |

---

## 十、实施排期与前置（扩展侧）

| 阶段 | 动作 | 产出 |
|---|---|---|
| P0 方案 | 落**公开开发方案**：`docs/MFA/v0.4.0-微信口令MFA通道-开发方案.md` + `docs/Federation.WeChat/v0.19.0-模板消息出站API-开发方案.md` + 新 ADR `docs/Federation.WeChat/ADR/ADR-Federation.WeChat-模板消息出站API.md` | 方案 + ADR（含三问） |
| P0 评审 | **Oracle 两轮评审**（R1 求最优 / R2 合规复审，加载 `tkwf-ext-design-principles` + 本仓 P1–P13）；条件闭环后进入实施 | 评审报告（结论 + 条件逐条闭环） |
| P1 实施 | `Federation.WeChat v0.19.0`（`SendTemplateMessageAsync` + token 失效重试 + 错误分类 + 测试/README/指南/清单）**可与** `MFA v0.4.0`（`wechat_code` 方法 + `IMfaWeChatCodeSender` + `MfaWeChatCodeOptions` + 门控 + 测试/指南/README/清单）**并行** | 代码 + 测试 + 文档 + manifest |
| P2 审核/自检 | code-reviewer 迭代级审核 + 审核报告（适配状态行）+ `build-ext-healthcheck.ps1` P0/P1 清零 + `gen-versions`/`gen-catalog -Check` 零漂移 | 审核报告 + 健康自检 |
| P3 交付 | 本地 refs 刷新（`build-ext-deployment.ps1`）；**tag 须经用户同意**（`Federation.WeChat/v0.19.0`、`MFA/v0.4.0`）；**当前不发在线 NuGet 包**（内部测试期）；适配通知落 `docs/适配通知/` 并文字通知消费方 | refs 就绪 + 文字通知 DMP |
| P4 消费方 | DMP 按 §六/§七/§八 接入并验收 | DMP 侧适配完成 |

- 依赖顺序：`Federation.WeChat` 与 `MFA` 可并行开发；DMP 接线需两者版本就绪（`IMfaWeChatCodeSender` 契约来自 MFA，模板发送 API 来自 Federation.WeChat）。
- 版本口径：当前 MFA `v0.3.0`、Federation.WeChat `v0.18.0`；目标 `MFA v0.4.0`、`Federation.WeChat v0.19.0`（独立版本线，互不影响）；**不以 refs DLL `FileVersion` 反推**，以 git tag / `docs/versions.json` 为准。

---

## 十一、边界与备注

- DMP "不要求 DMP 自建协议/Store" 的承诺与本裁定一致：口令规则/存储/频控/校验全在 MFA，DMP 仅做 sender（查 openid + 模板消息调用）+ 模板配置 + UI。
- 本轮不新建独立的微信口令扩展/表/管理端；若未来需要跨项目复用不同投递渠道，仍由消费方实现 `IMfaWeChatCodeSender`（端口已在 MFA）。
- 方案评审 / 实施期间如需调整契约细节（异常类型、`IMfaWeChatCodeSender` 方法签名、配置键名），以公开开发方案 + Oracle 评审结论为准，方向性裁定不变；如有变化将另行通知 DMP。
- 本回复为文字通知，不设回执门禁；DMP 接入中遇阻塞/疑问可在任务看板直接反馈。
