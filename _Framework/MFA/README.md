# TKWF.Ext.MFA

> TKWF 扩展：**多因素认证**——TOTP（RFC 6238 自研，零第三方）+ 短信验证码 + 微信口令（`wechat_code`，V0.4.0，门控默认关闭）三方法：绑定/解绑 + 挑战-验证流 + 尝试频控 + 恢复码。
> **独立扩展零依赖**（ADR-MFA-独立扩展与零依赖边界）：不引 Authentication/不改主框架——短信渠道经消费方抽象 `IMfaSmsSender` 注入（TryAdd 无默认）、微信口令渠道经消费方抽象 `IMfaWeChatCodeSender` 注入（TryAdd 无默认）；登录编排归消费方（MFA 不签令牌/不维护登录状态）。

## 定位

  项   说明  
 ---- ------ 
  包名   `TKWF.Ext.MFA`  
  版本   v0.1.0（独立起点）+ **V0.1.2（V4.10.53 ADR90 领域自治根治，V0.1.1 已为既有 tag——`MfaService` 继承 `DomainServiceBase`（经基类 `User` 取上下文——IDomainUser 永不注册 DI）+ 注册改 `AddConstructibleService`（接口可构造守卫工厂），消费方统一 `User.Use<IMfaService>()` 解析）** + **V0.1.3（V4.10.55 ADR92/T3 闭环——2 Method 改 `TryAddEnumerableConstructible` + 继承 DomainServiceBase，集合版守卫工厂帧内供给）** + **V0.2.0（E4 密钥管理抽象——删 `MfaSecretKeyStore`；`TotpMfaMethod` 注入 keyed `ISymmetricKeyProvider`（`SymmetricKeyProviderKeys.Mfa`）；MfaService 不再 Initialize 密钥副作用；修正 DataService 陈旧注释；格式统一单段）** + **V0.2.1（v4.10.67 IRateLimitCheck 迁移——频控契约迁 DI 注入 `IRateLimitCheck`，Initializer fallback `MemoryRateLimitCheck`）** + **V0.2.2（v4.10.66 表名前缀——`TKWF_MfaSecret`/`TKWF_MfaChallenge`/`TKWF_MfaRecoveryCode` + `TKWFIX_*` 索引）** + **V0.3.0（安全加固：TOTP 同窗重放防护 `last_used_totp_step` + pending 重绑替换 + SMS 挑战手机恒绑定号）** + **V0.4.0（微信口令通道 `wechat_code`——`WechatCodeMfaMethod` + `IMfaWeChatCodeSender` 消费方端口 + `TKWF:Mfa:WeChatCode` 门控默认 false fail-closed；无新表/新列/DDL；同迭代顺手修 SMS 孤儿清理取消令牌 `CancellationToken.None`）** + **V0.4.1（补丁加固——`MfaWeChatCodeMessage.ToString()` 遮蔽口令 `***` 防明文落日志；`WechatCodeMfaMethod`/`SmsMfaMethod` 增可选 `ILogger`（`NullLogger` 兜底）——孤儿清理失败 `LogWarning` 不再静默吞；`WeChatCode:MaxPerHour <= 0` 夹取为 1；manifest cost 修正 `tables=3` / `entryPoints=IMfaService`）** + **V0.4.2（同源 UTC 归一收口——共享 `MfaUtcNormalizer` 统一三方法 `EnrollExpireAt`/剩余秒 UTC 归一；生成物/骨架注释对齐「三方法一实体」；测试 108）** + **V0.5.0（兼容断代清理——移除 `MfaChallengeContext.Phone` 废弃槽位 + 生成物 CPM lockstep）** + **v0.6.2（已发布 tag `MFA/v0.6.2`，2026-12-26——补丁 / CPM lockstep；前版 v0.6.1 同日）** + **MFA/v0.6.0（破坏性类型化，tag `MFA/v0.6.0` 已打并推送；ADR-MFA-频控异常类型化）：6 处频控由裸 `InvalidOperationException` 升级为框架 `RateLimitedException`（`RetryAfterSeconds` 统一 Ceiling + int 上界裁剪、`Scope` 频控键、原中文消息，`ErrorCode` 保持 `RATE_LIMITED` 映射 429 + `Retry-After`；SMS/微信 TTL 重发按真实剩余秒且先逐项归一 UTC 再取最早；消费方删文案判据桥，非频控 IOE 不变；测试 110）**  
  依赖   `TKWF.Domain`（CPM）+ SG1（框架既有）；**零扩展间依赖**  
  数据   表 `TKWF_MfaSecret` + `TKWF_MfaChallenge` + `TKWF_MfaRecoveryCode`（框架 `SyncTables` 统一建表）  

## 架构分层

```
IMfaService / MfaService                      # 门面（绑定管理 + 挑战-验证编排 + 恢复码 + 频控）——继承 DomainServiceBase + AddConstructibleService 注册（V4.10.53 领域自治根治）
├── IMfaMethod（TryAddEnumerableConstructible 多实现——V4.10.55 ADR92 集合版守卫工厂）
│     ├── TotpMfaMethod                       # TOTP（RFC 6238 自研——TotpGenerator，零 NuGet）
│     ├── SmsMfaMethod                        # 短信（SmsMfaMethod + 消费方 IMfaSmsSender 渠道）
│     └── WechatCodeMfaMethod                 # 微信口令（V0.4.0——6 位 CSPRNG + SHA256 落库 + 门控默认关闭；消费方 IMfaWeChatCodeSender 渠道）
├── MfaSecretEntityDataService                # SG1 DataService（secret 密文落库；加解密在方法层 TotpMfaMethod 经 keyed ISymmetricKeyProvider）
├── MfaChallengeEntityDataService             # 挑战票据（一次性 TTL + 单次消费）
└── MfaRecoveryCodeEntityDataService          # 恢复码（SHA256 + 单次消费）

IMfaSmsSender / MfaSmsMessage                 # 消费方实现（TryAdd 无默认——对齐 ISmsSender 先例）
IMfaWeChatCodeSender / MfaWeChatCodeMessage / MfaWeChatNotBoundException   # 消费方实现（V0.4.0——TryAdd 无默认；User.Use<IMfaWeChatCodeSender>() 解析）
IRateLimitCheck（框架 Utility v4.10.67）      # 频控契约（DI 注入 + Initializer TryAddSingleton fallback MemoryRateLimitCheck——
                                               # 消费方显式注册 SqlCountRateLimitCheck 等实现时静默替换；未启用 RateLimiting 扩展频控"始终在"）
```

- **数据访问红线**：Service 层只依赖 SG1 DataService（ADR61 自动注册，零手动注册）——零 IFreeSql/IEntityDAC 直注入。
- **零扩展间依赖（ADR48 D7 L2 门控）**：不引 `TKWF.Ext.Authentication` 本体、不拆其 Abstractions——短信渠道经消费方 `IMfaSmsSender` 注入（对齐 Account「验证码渠道归消费方」裁定）。
- **AES-GCM 加密在方法实现层**：`TotpMfaMethod` 经 keyed `ISymmetricKeyProvider`（框架 TKW.Framework.Domain.KeyManagement v4.10.61，`SymmetricKeyProviderKeys.Mfa`——`FileSymmetricKeyProvider` 自 `TKWF:Mfa:SecretEncryptionKeyPath` 派生密钥，生产缺密钥 fail-fast）加解密 secret——密文落库（明文不落库）。`MfaService` 构造不再有 Initialize 密钥副作用。

## 核心能力

### 绑定管理

  API   说明  
 ----- ------ 
  `IsMfaEnabledAsync(userId)`   用户是否已启用 MFA（任一方法已激活）  
  `GetEnabledMethodsAsync(userId)`   方法启用列表  
  `EnrollAsync(userId, method, context)`   发起绑定——TOTP 生成 secret + provisioning URI；SMS 存绑手机 + 自动发码；**微信口令（`wechat_code`）发确认码经消费方 sender**；**已启用返回统一形态（防枚举）**  
  `ConfirmEnrollAsync(userId, method, enrollToken, code)`   确认绑定（EnrollToken 单次消费 + TTL + 一次码）→ 激活 + **首次生成恢复码一次性返回**  
  `DisableAsync(userId, method)`   解绑（级联删绑定 + 未消费挑战 + 恢复码）——**门控关闭时仍允许（降低安全面例外）**  

### 挑战-验证

  API   说明  
 ----- ------ 
  `RequestChallengeAsync(userId, method, context?)`   发起挑战——TOTP 票据句柄（无码落库）/ SMS 生成码 SHA256 落库 + 发送 / 微信口令（`wechat_code`）生成 6 位 CSPRNG 口令 SHA256 落库 + 经 sender 发送；**未启用返回统一"已发起"（防枚举）**；**SMS/微信口令 TTL 内重发拒绝与小时窗口超限均抛类型化 `RateLimitedException`（429 + `Retry-After`，`Scope` 为频控键）**  
  `VerifyChallengeAsync(userId, method, challengeId, code)`   验证挑战——TOTP RFC 6238 时窗（±1 容差）/ SMS 与微信口令落库比对（恒定时间）；**失败统一 false**；尝试频控（5 次/5min 滑动窗口按用户×方法，超限抛类型化 `RateLimitedException`，429 + `Retry-After`）；**先门控校验后频控（门控关闭拒绝不消耗窗口）**  

### 微信口令方法（`wechat_code`，V0.4.0）

- **门控默认关闭（fail-closed）**：`TKWF:Mfa:WeChatCode:Enabled` 默认 `false`——关闭时 `GetEnabledMethodsAsync` 不列出、`Enroll`/`ConfirmEnroll`/`RequestChallenge`/`VerifyChallenge` 直调拒绝（`InvalidOperationException` 含「未启用」），`DisableAsync` 仍允许（降低安全面例外）。
- **绑定**：`EnrollAsync(userId, "wechat_code", new MfaEnrollContext())`（不要求 Phone——openid 归消费方 sender 解析）→ 发 6 位确认码 → `ConfirmEnrollAsync` 激活（`Phone`/`SecretEncrypted` 均 null）。
- **挑战/验证**：`RequestChallengeAsync(userId, "wechat_code")` 发 6 位 CSPRNG 口令（SHA256 落库、TTL 复用 `ChallengeTtlSeconds`）→ `VerifyChallengeAsync` 单次消费（`MarkConsumedIfActiveAsync`）。
- **频控**：发码小时频控 `mfa:wechat_code:user:{userId}`（`WeChatCode:MaxPerHour` 默认 5，文案含「微信口令发送过于频繁」+「秒后重试」）；验证频控沿用 `mfa:verify:user:{userId}:wechat_code`——两者与 TTL 内重发拒绝均抛类型化 `RateLimitedException`（`Scope` 同名频控键，429 + `Retry-After`）。
- **TTL 内重发拒绝**：不覆盖旧码，抛类型化 `RateLimitedException`（`RetryAfterSeconds=N` 剩余秒数、`Scope=mfa:wechat_code:user:{userId}`，文案「微信口令已发送——请 N 秒后重试」；消费方直接按异常类型处理，无需文案判别）。
- **发送失败语义**：sender 抛任意异常（含取消）→ 孤儿挑战行清理（`CancellationToken.None`；清理自身异常被吞不覆盖原异常）后原样传播；sender 未装配/构造失败统一为 `DomainGuardException`（v4.10.193 起 `Use<T>()` AOP 路径与 `CreateNoAop` 同口径：未注册及守卫工厂 DI 解析失败均转该异常，`InnerException` 保留原始 IOE；业务 ctor 普通 IOE 原样传播）→ `MfaMockForbiddenException`（503 语义，InnerException=`DomainGuardException`，消息含「IMfaWeChatCodeSender 未装配或构造失败」），孤儿挑战行同步清理。
- **已知边界**：已绑定后通道被运营关闭 → `IsMfaEnabledAsync` 仍为 true（口径不变），`wechat_code` 不可用于验证；恢复路径 = 恢复码 / 消费方引导换绑 / `DisableAsync("wechat_code")`。

### 恢复码（防锁死）

  API   说明  
 ----- ------ 
  `GenerateRecoveryCodesAsync(userId)`   生成/再生成（8 位字母数字 × 8 枚，去易混淆字符；全量替换旧码）  
  `VerifyRecoveryCodeAsync(userId, code)`   验证（SHA256 + 单次消费 + 纳入频控）——凭码解绑重绑；验证尝试超限抛类型化 `RateLimitedException`（`Scope=mfa:verify:user:{userId}:recovery`）  

## Options 配置（`TKWF:Mfa`）

  键   默认   说明  
 ---- ------ ------ 
  `ChallengeTtlSeconds`   `300`   挑战票据/SMS 码 TTL（5min，对齐 OAuthTicket）  
  `TotpTimeStepSeconds`   `30`   TOTP 时间步（RFC 6238）  
  `TotpDigits`   `6`   TOTP 码位数  
  `TotpClockSkewWindows`   `1`   TOTP ±容差窗口（防时钟漂移，对齐 Google Authenticator）  
  `MaxVerifyAttemptsPerWindow`   `5`   验证尝试频控上限  
  `VerifyAttemptWindowMinutes`   `5`   验证尝试频控窗口  
  `SmsMaxPerHour`   `5`   短信发码每用户小时上限（`<=0` 按 1 处理；⚠️ 多实例外部限流器/单实例，Oracle C8）  
  `RecoveryCodeCount`   `8`   恢复码数量  
  `SecretEncryptionKeyPath`   `null`   TOTP secret AES-GCM 密钥文件（前 32 字节；生产必填 fail-fast）  
  `IsProduction`   `false`   生产门（密钥缺失 fail-fast）  
  `WeChatCode:Enabled`   `false`   微信口令通道门控（fail-closed——默认关闭，开启前须先注册 `IMfaWeChatCodeSender`）  
  `WeChatCode:MaxPerHour`   `5`   微信口令发码每用户小时上限（⚠️ 多实例同 SMS 边界）  

## 约束与语义

- **挑战票据模型（ADR-MFA-挑战票据与验证模型）**：`MfaChallengeEntity` 一次性 TTL + `IsConsumed` 原子翻转单次消费（防重放）；TOTP 无码落库（票据仅句柄 + 频控挂点）；不设 Attempts 列（频控归内存窗口）。
- **防枚举（Oracle Q6）**：验证失败统一 `false`；未启用挑战返回统一"已发起"；已启用重复绑定返回统一形态。  
- **频控异常（V0.6.0，ADR-MFA-频控异常类型化）**：6 处频控（`MfaService` 验证/恢复码 `mfa:verify:user:{userId}:{method|recovery}`、`SmsMfaMethod`/`WechatCodeMfaMethod` 的 TTL 内重发拒绝与小时窗口 `mfa:sms:user:{userId}` / `mfa:wechat_code:user:{userId}`）统一抛框架 `RateLimitedException`：`RetryAfterSeconds`（Ceiling，≥1）、`Scope`（频控键，不上 wire）、原中文文案；`ErrorCode` 保持默认 `RATE_LIMITED`（HTTP 429 + `Retry-After`）。非频控 `InvalidOperationException`（门控未启用、`Mfa 绑定确认失败`、上下文不满足、`MfaMockForbiddenException`、`MfaWeChatNotBoundException`、渠道发送故障）保持不变。消费方按类型捕获，禁止再以文案正则识别频控。  
- **恒定时间比较**：SMS 码/恢复码/TOTP 比对经 `CryptographicOperations.FixedTimeEquals`。
- **secret 加密（ADR-MFA-TOTP自研与密钥存储）**：TOTP 自研 RFC 6238（HMAC-SHA1 + 30s + 6 位 + Base32 + ±1 窗口，附录 B 向量锚定）；secret AES-GCM 密文落库（`SecretEncryptionKeyPath` 派生密钥，生产缺密钥 fail-fast）；解密异常语义：**格式非法（单段 blob 结构损坏）/认证失败（tag 不匹配）抛 `CryptographicException`（`AuthenticationTagMismatchException` 为其派生）；非法 base64 抛 `FormatException`**。
- **激活流与验证流记账分离（V0.3.0——安全已知边界披露）**：`ConfirmEnrollAsync` 激活码（确认码）校验**不写 last-used-step**（激活流与验证流语义分离）——激活码为一次性消费挑战码且 TTL 短窗，实时截获激活码仅可作一次首验（窄窗：须在确认流同时截获；激活码一经确认即消费失效）；正常验证路径仍受挑战单次消费 + last-used-step 双守卫，风险极窄。
- **TOTP 同窗重放防护（V0.3.0——RFC 6238 §5.2 last-used-step）**：验证成功按**匹配步**落库记账（`last_used_totp_step`，CAS 条件更新 `WHERE LastUsedTotpStep IS NULL OR LastUsedTotpStep < matchedStep`）——**同一步码只接受一次**（拒绝 `matchedStep <= LastUsedTotpStep`）；NULL = 存量/首验放行；与挑战票据单次消费**双守卫**（同票据重放仍由 `IsConsumed` 守，同步新票据重放由 last-used-step 守），DB 列权威**跨实例生效**。
- **重绑替换语义（V0.3.0——pending 自动清理）**：再次 `EnrollAsync` 发现同 (userId, method) 滞留 **pending**（未确认）绑定行 → 物理删除后替换发起（不再撞 `TKWFIX_MfaSecret_User_Method` 唯一约束 500）——"再次发起绑定 = 重新开始"。**SMS 方法附注**：发码成功后 TTL 5min 内重绑仍被"短信验证码已发送"拦截（刻意防发码滥用，属预期语义）；TTL 过后或发送未成功时替换语义照常生效（pending 清除 + 重新发码）。
- **挑战手机恒绑定号（V0.3.0）**：SMS 挑战手机恒为绑定 `phone`（`active.Phone`——手机所有权仅绑定验证一次，挑战期可覆盖 = SMS 绑定语义绕过）；`MfaChallengeContext` 已无 `Phone` 槽位（仅 `DeviceInfo`），挑战期不可指定手机；**换号走 Disable+Enroll**。
- **频控单实例（Oracle Q3/C8）**：v0.1.0 内存滑动窗口仅本实例生效——TOTP/SMS 验证暴力多实例可忽略（6 位码 + 单次消费）；**SMS 发码多实例 = 短信计费滥用 → 外部限流器/单实例前置**；DB 化跨实例频控 v0.2.0 候选。⚠️ **TTL 内重发拒绝在单实例极端并发下存在理论 TOCTOU 窗口**（两并发请求可同时过活动挑战检查 → 同时创建挑战双发 SMS）——`SmsMaxPerHour` 频控器提供二级防护（至多 5 条/小时/用户）；v0.2.0 拟加 DB 唯一约束无条件消除。
- **频控 Provider 切换注记（V4.10.67 R3，Oracle7 RC2）**：频控经 DI 注入 `IRateLimitCheck`（Initializer fallback `MemoryRateLimitCheck` 滑动窗口）——消费方显式注册 `SqlCountRateLimitCheck` 时窗口边界行为由 sliding 变为 fixed，窗口边界突发差异（fixed 窗口边界重计可能瞬时放行）MFA 验证低频可接受；R4 文档统一成文。
- **恢复码**：SHA256 落库（明文不落库）、单次消费、验证纳入频控、再生成全量替换；丢失恢复码 + 设备丢失 = 锁死（防锁死是恢复码的意义）。
- **微信口令通道（V0.4.0，ADR-MFA-微信口令通道）**：`wechat_code` 复用既有三表（无新表/新列/DDL）——绑定行 `Phone=null` + `SecretEncrypted=null`；6 位 CSPRNG 口令 SHA256 落库；门控 `TKWF:Mfa:WeChatCode:Enabled` 默认 false；发送经消费方端口 `IMfaWeChatCodeSender`（`IDomainService`，方法内 `User.Use<IMfaWeChatCodeSender>()` 解析；未装配/构造失败统一为 `DomainGuardException`（v4.10.193 AOP/NoAop 同口径）一律清理孤儿挑战行并转 `MfaMockForbiddenException` 503，InnerException=`DomainGuardException`（其 InnerException 保留原始 IOE））；`MfaMockForbiddenException` 单构造 `(string message, Exception? innerException = null)`。已知边界：已绑定后关闭门控 → `IsMfaEnabledAsync` 仍 true 但不可验证（恢复路径 = 恢复码 / `DisableAsync`）。
- **SMS 孤儿清理取消令牌（V0.4.0 顺手修复）**：`SmsMfaMethod.SendCodeAsync` 发送失败/取消清理孤儿挑战行改用 `CancellationToken.None`（此前传调用方 `ct`——取消场景清理会被同一取消打断，留下孤儿挑战阻塞 TTL 内重发）。
- **V0.4.1 补丁加固（非破坏）**：① `MfaWeChatCodeMessage.ToString()` 遮蔽口令（输出 `Code = ***`——异常/诊断/日志不得输出明文口令）；② `WechatCodeMfaMethod` / `SmsMfaMethod` 构造增可选 `ILogger<...>`（`NullLogger` 兜底，DI 默认注入）——孤儿挑战行清理失败 `LogWarning`（仅 `challengeId`，不含手机号/验证码/口令）而非静默吞；③ `WeChatCode:MaxPerHour <= 0` 按 1 处理（防御性夹取）；④ `extension.manifest.json` cost 修正 `tables=3`、`wechat-code.entryPoints=["IMfaService"]`（原误标 `tables=1` / `IMfaWeChatCodeSender`）。
- **零扩展间依赖**：`SmsMfaMethod` 与 Authentication `SmsVerificationService` 逻辑重叠但语义不同（第二因素 per-user×method vs 首因素 per-phone×scene + IP）——独立实现正确（Oracle Q1 裁决）；收敛出口 = 后续评估 `Authentication.Abstractions` 拆包（独立迭代）。

## 启用方式（v4.9.85+）

```csharp
using TKWF.Ext.MFA;

[TKWFEnabledExtension(typeof(MFAExtensionInitializer<>))]
public class MyDomainInitializer : DomainHostInitializerBase<MyUserInfo> { ... }

// 短信方法——消费方实现 IMfaSmsSender（TryAdd 注册；未装配 → MfaMockForbiddenException 503 fail-fast）
services.TryAddScoped<IMfaSmsSender, MySmsSender>();

// 微信口令方法（V0.4.0，可选）——消费方实现 IMfaWeChatCodeSender（IDomainService，经 User.Use<T>() 解析；
// 推荐 AddConstructibleService 注册；未装配 → MfaMockForbiddenException 503）+ 配置 TKWF:Mfa:WeChatCode:Enabled=true
services.AddConstructibleService<IMfaWeChatCodeSender, MyWeChatCodeSender>();

// V4.10.53（领域自治根治，ADR90 正确路线）：门面经 User.Use<IMfaService>() 消费
//（禁构造注入——DI004 零豁免；领域服务继承 DomainServiceBase 经基类 User 取上下文）
public class LoginService : DomainServiceBase
{
    public LoginService(IDomainUser user) : base(user) { }

    public async Task<bool> RequireSecondFactorAsync(string userId, string code)
    {
        var mfa = User.Use<IMfaService>();
        var challenge = await mfa.RequestChallengeAsync(userId, "totp");
        return await mfa.VerifyChallengeAsync(userId, "totp", challenge.ChallengeId, code);
    }
}
```

三钩子自动接线。DI 注册形态（V4.10.53 → V4.10.55）：`IMfaService` 经 `AddConstructibleService`（接口可构造守卫工厂 + 实现类 throw-factory——域作用域外解析即抛）；`IMfaMethod` 三实现 **`TryAddEnumerableConstructible`**（V4.10.55 ADR92 集合版守卫工厂——`MfaService` 经 `User.Use<IMfaService>()` 帧内创建时枚举集合，守卫工厂经 CurrentAopUser 供给 ctor IDomainUser；帧外枚举抛守卫；消费方自定义实现优先）；`IMfaSmsSender`/`IMfaWeChatCodeSender` 消费方注册（无默认实现——未装配发送时 503 语义 fail-fast）。

## 数据模型

```sql
TKWF_MfaSecret(id BIGINT PK, user_id VARCHAR(128), method VARCHAR(20), secret_encrypted VARCHAR(512) NULL,
          phone VARCHAR(32) NULL, is_confirmed BOOLEAN, enroll_token_hash VARCHAR(64) NULL,
          enroll_expire_at TIMESTAMP NULL, create_time TIMESTAMP, update_time TIMESTAMP,
          last_used_totp_step BIGINT NULL)
TKWF_MfaChallenge(id BIGINT PK, user_id VARCHAR(128), method VARCHAR(20), code_hash VARCHAR(64) NULL,
             expire_at TIMESTAMP, is_consumed BOOLEAN, create_time TIMESTAMP)
TKWF_MfaRecoveryCode(id BIGINT PK, user_id VARCHAR(128), code_hash VARCHAR(64), is_consumed BOOLEAN, create_time TIMESTAMP)
-- 索引：TKWFIX_MfaSecret_User_Method（user_id,method 联合唯一）/ TKWFIX_MfaSecret_User
--      TKWFIX_MfaChallenge_User_Method / TKWFIX_MfaChallenge_Expire
--      TKWFIX_MfaRecovery_User_CodeHash（user_id,code_hash 联合唯一）/ TKWFIX_MfaRecovery_User
```

- 删除语义：**物理删除**（不声明 `IsDeleted`，`hasSoftDelete:false`）——Disable 解绑删绑定 + 未消费挑战 + 恢复码（级联）。
- `secret_encrypted` 为 AES-GCM 密文（单段 `base64(nonce[12]‖cipher‖tag[16])`——明文不落库，`DtoFieldIgnore` 不入 DTO）；`code_hash`/`enroll_token_hash`/`recovery code_hash` 为 SHA256 十六进制小写（明文不落库）。
- 绑定激活后 `secret_encrypted`/`phone` 不可变（`CanUpdate=false`）——解绑重绑走 Disable+Enroll。
- `last_used_totp_step`（V0.3.0——TOTP 同窗重放防护）：最近一次**验证成功**所匹配的 RFC 6238 时间步（`unixSeconds / TotpTimeStepSeconds`；时窗容差匹配时记录**匹配步**而非当前步）；TOTP 激活绑定首次验证前为 NULL（**NULL = 从未使用 → 存量行/首验无条件放行**，零迁移），SMS 方法恒 NULL；验证成功按匹配步 CAS 条件更新（`WHERE LastUsedTotpStep IS NULL OR LastUsedTotpStep < matchedStep`），拒绝 `matchedStep <= LastUsedTotpStep`——同一步码只接受一次。
- 生产建表：框架 `SyncTables` 统一托管（ADR49），**无手工 DDL 前置**。

## 后续演进（v0.2.0+ 候选）

跨实例 DB 频控（对齐 SecurityLog 清理范式）；挑战票据过期清理任务（对齐 BackgroundJobs 清理）；SecurityLog 挑战事件接入（独立安全事件类型——框架 `Challenge` 事件是密码传输加固，勿混用）；TOTP 算法收纳主框架 `TKW.Framework.Utility`（ADR52 先例）；设备可信/记住设备；多因子组合（TOTP + SMS 同时要求）。

<!-- EOF -->
