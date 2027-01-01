# ADR-AuthCenter-找回完成服务端明文契约

> **状态**：已批准（2027-01-01，用户授权 BD-014 / AuthCenter v0.32.0 断代替换；Oracle R1/R2 附条件通过、条件全闭环）
> **关联**：`docs/AuthCenter/v0.32.0-AuthCenter-服务端明文找回完成契约-开发方案.md`；`docs/技术债与边界台账.md` B-014；`ADR-AuthCenter-密码策略与口令协议`（修订注记 + 决策 5）；`ADR-AuthCenter-OIDC标准协议与可替换性目标架构` D1/D7；`docs/适配通知/v0.32.0-AuthCenter-服务端明文找回完成契约-适配通知.md`

## 一、目的与目标

把 `IPasswordResetService` 三个完成方法从 B-014 过渡面的客户端派生哈希契约（`newClientHash + newSalt`）改为**服务端明文 `newPassword`** 契约：找回门面只保留「账号解析 → 冻结互斥 → 验证码/重置码单次消费」领域编排，设密统一委托 D1 单一服务端写核 `IAccountCredentialService.SetPasswordAsync`（服务端 PBKDF2 哈希 + 复杂度策略 + 历史防重用 + TokenVersion++ + 审计）。目标状态：消费方（如 DMP-Lite 商户短信找回）调用找回完成时无需客户端派生哈希、无需复制找回编排；找回路径与标准登录（WP-C 服务端写核）同源，B-014 过渡入口收窄一项。

## 二、问题

1. **消费方依赖 B-014 过渡面**：DMP-Lite v0.10.40 收尾登记边界 BD-014——商户短信找回密码完成依赖扩展 `IPasswordResetService.CompleteResetSmsAsync(identifier, phone, code, clientHash, salt)`（仅接受 clientHash+salt，无服务端明文完成 API）。DMP 自组合（`ISmsVerificationService` + `IAccountCredentialService`）会复制扩展找回编排（账号解析、冻结互斥、验证码单次消费、错误语义与审计），违反单一权威（P2）被否决。
2. **SMS 完成存在跨账号接管面（R1-1）**：旧签名按 `identifier` 解析账号，却以**客户端自报 `phone`** 验码——攻击者可用自己手机收到的 Reset 码 + 受害者 identifier 重置受害者密码（SmsCode 引擎按 `(phone, scene)` 绑定，无 uid 绑定）。
3. **认证加密性能与策略不一致**：legacy clientHash 写路径不做服务端复杂度校验，且客户端派生哈希与 D1 长期形态相悖。

## 三、使用场景

- **适用**：消费方在域帧内 `User.Use<IPasswordResetService>()` 调用三个完成方法：
  - `CompleteResetSmsAsync(identifier, code, newPassword)`——SMS 通道：服务端按解析账号主手机（`IAuthFactorService.GetPrimaryPhoneAsync`）派生验码目标（无手机 → `PHONE_NOT_BOUND`），不接受客户端自报 phone。
  - `CompleteResetWithCodeAsync(identifier, resetCode, newPassword)`——Email/重置码通道（Email 重置码定时散列比对 + CAS 单次消费）。
  - `CompleteResetVerifiedAsync(uid, newPassword)`——扫码/OAuthTicket 等已完成身份持有证明后，冻结互斥 + 设密薄包装（找回域不变量 vs 写核职责差）。
- **不适用**：不新增找回 HTTP 端点（找回仍为领域门面，消费方自建）；不改变发起路径/重置码表/DDL；不清理 B-014 其它过渡入口（`IAuthAccountService.SetPasswordAsync(clientHash)`、`IPasswordLoginService`/`/login/password`、`IAuthFactorService.ResetAsync` 等——清零节点仍为消费方迁移完成后逐项断代）；`IPasswordVerificationService` 仍为 B-014 过渡门面（有退出节点，终态推荐 WP-C 登录交互 `PasswordFactor`）。

## 四、决策

1. **断代替换（无兼容双轨，P11）**：删除 `newClientHash+newSalt` 旧重载，三方法改为 `newPassword` 明文；`CompleteResetSmsAsync` 同时删除 `phone` 参数（服务端派生主手机验码，闭环 R1-1 跨账号接管面）。
2. **单一写核委托（P2）**：设密调用 `IAccountCredentialService.SetPasswordAsync(new SetPasswordRequest(uid, newPassword, MustChangePassword: false, Source: AuthFactorSources.Manual, ActorUid: null))`；失败结果（`PASSWORD_REQUIRED` / `PASSWORD_POLICY_VIOLATION` / `PASSWORD_REUSE_REJECTED`）映射为 `AuthenticationException(FailureCode)`（复用 `CredentialWriteFailureCodes`，不新造同义码）。`MustChangePassword:false`/`Source:Manual`/`ActorUid:null` 与旧路径等值（审计语义零回归）。
3. **异常按实际行为分段（P7 不静默）**：账号/冻结/重置码/写核失败 → `AuthenticationException`（`ACCOUNT_NOT_FOUND`/`ACCOUNT_FROZEN`/`PHONE_NOT_BOUND`/`RESET_CODE_*`/凭据失败码）；SMS 验证码失败透传 `DomainException`（`ErrorCode` = `SMS_CODE_MISMATCH`/`SMS_CODE_EXPIRED`/`SMS_CODE_NOT_FOUND` 等）或 `RateLimitedException`（`RATE_LIMITED`）；防御性 `Verified==false` 分支抛 `DomainException("SMS_CODE_MISMATCH"){ErrorCode}`。
4. **顺序与事务语义（R1-4 实证）**：先冻结互斥 + 验码/重置码校验 + 单次消费，再写核（策略拒绝不向未证明身份方泄露）；`IPasswordResetService`/`PasswordResetService` 无 `[Transactional]`（AuthCenter 全域零 `[Transactional]`）→ 无共享事务、各 DataService 写操作自动提交；写核失败时单次消费已持久化不回退（防暴力重试），测试锁定同码二次失败。
5. **指南活文档收窄（R2-1）**：`认证中心-使用指南.md` §0 SecurePassword 协议适用范围收窄为 B-014 过渡面；找回完成改服务端明文并注明复杂度由服务端强制；登录验证影响同步披露。

### 修订注记（2027-01-01，v0.32.1 / D-011 清零）
`CompleteResetWithCodeAsync`（Email 重置码完成）追加 `IRateLimitCheck` 点检查频控（15min 窗按账号 `UId` 上限 `PasswordPolicyOptions.ResetEmailVerifyAttemptsPerWindow`，默认 5；成功/失败均计额度；超限抛 `RateLimitedException` `RATE_LIMITED` + 真实 `Retry-After`，`Scope=pwd:reset-email-verify:{uid}`）——决策 3 的异常分段自此 Email 路径亦含 `RateLimitedException`（与 SMS 路径经 `ISmsVerificationService` 透传的 429 同族）。以桶点检查替代原 D-011 登记的"FailedAttempts 作废列"（无 DDL/实体改动；枚举面测算：固定窗 15min×5 次 → 30min TTL 内 ≤10 次/码、日 ~480 次 vs 8 位码 10⁸ 熵，枚举成功概率 ~10⁻⁶/日，密码学不可行）。

### 备选与否决

| 备选 | 否决理由 |
|---|---|
| 加性新增明文方法 + 保留 clientHash 完成重载（Obsolete/双轨） | 内部测试期 P11 断代优先；双轨延续 B-014 债务且需维护两套安全语义；用户明示断代替换。 |
| 保留 `phone` 参数 + 实现内绑定校验 | 签名仍暴露客户端自选标识逃生口（P9）；删除参数与发起通道对称、调用面更小；采纳 R1-1 推荐档。 |
| DMP 自组合 `ISmsVerificationService` + `IAccountCredentialService` | 复制找回编排（账号解析/冻结互斥/单次消费/错误语义/审计），违反单一权威 P2，冻结互斥等不变量可能漂移。 |
| 统一把 SMS 验证码失败包装为 `AuthenticationException` | 掩盖真实异常族与 HTTP/错误码语义（P7 不静默优先）；按实际行为透传并在 XML/适配通知披露。 |

## 五、影响与已知限制

- **破坏性契约**：`IPasswordResetService` 三方法签名变更（主包 public API；`AuthCenter.Abstractions` 不变）；消费方编译期失败 fail-loud，须重编并改调用（DMP `MerchantAuthCenterAdapter.CompleteSmsPasswordResetAsync` 改传 `(identifier, code, newPassword)`，去 phone/clientHash/salt）；适配通知 `breaking: true / status: required`。
- **登录验证影响（R1-2）**：明文重置落库为服务端随机盐 PBKDF2 哈希（`PasswordHasher`，16B 盐）；legacy `IPasswordLoginService`/`/login/password`（clientHash 协议）无法匹配该账号新密码——消费方须同批切换服务端验明文（终态 WP-C 登录交互 `PasswordFactor`；迁移期 `IPasswordVerificationService.VerifyAsync`，其本身亦 B-014 过渡门面有退出节点）。
- **找回路径新增复杂度强制**：`EnforcePolicy` 默认 true，弱口令找回将得 `PASSWORD_POLICY_VIOLATION`（旧 legacy 路径不做复杂度校验；属 ADR-密码策略决策 5 对齐的收紧，已在适配通知披露）；验证码/重置码在策略拒绝时已消费（同前）。
- **已知限制（非债务）**：① 找回完成审计与手动设密同为 `PasswordChange + source=Manual` 不可区分（零回归；后续如需通道取证在 `SetPasswordRequest` 透传通道标注，避免门面二次写审计违 P2）；② 单门面双异常族（`AuthenticationException` vs `DomainException`/`RateLimitedException`），消费方须双 catch，B-014 清零时统一收口；③ 防枚举语义 `ACCOUNT_NOT_FOUND` 与既有登录/发起路径一致，非本批新增。
- **台账**：B-014 过渡入口清单收窄（找回完成入口已迁服务端写核）；条目守恒 开放债 0 / 显式边界 12 / 已闭环 10（无新增 D-/B-）。
