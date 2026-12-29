# MFA 多因素认证扩展 使用指南

> `TKWF.Ext.MFA`——在既有主认证（密码/短信/微信等）之上提供**第二因素验证服务**：TOTP（RFC 6238 自研）+ 短信验证码 + 微信口令（`wechat_code`，V0.4.0）三方法，含绑定/解绑、挑战-验证流、尝试频控与恢复码。
> **独立扩展零依赖**（ADR-MFA-独立扩展与零依赖边界）：不引 Authentication、不改主框架——登录编排归消费方。

---

## 1. 定位

  项   说明  
 ---- ------ 
  包名   `TKWF.Ext.MFA`  
  版本   V0.6.2（已发布 tag `MFA/v0.6.2`，2026-12-26；前版 V0.6.0 已打并推送 tag `MFA/v0.6.0`；前序 v0.5.0）——V0.6.0 破坏性类型化：6 处频控升级为框架 `RateLimitedException`（`RetryAfterSeconds` / `Scope` / 原中文文案，`ErrorCode` 保持 `RATE_LIMITED` → 429 + `Retry-After`；非频控 IOE 不变）（历史线：V0.1.2 V4.10.53 领域自治根治 / V0.1.3 V4.10.55 ADR92——IMfaMethod 双实现 TryAddEnumerableConstructible 集合版守卫工厂 / V0.2.0 E4 密钥管理抽象——删 `MfaSecretKeyStore`、`TotpMfaMethod` 注入 keyed `ISymmetricKeyProvider` / V0.2.1 v4.10.67 IRateLimitCheck 迁移 / V0.2.2 v4.10.66 表名前缀 `TKWF_*` / V0.3.0 安全加固 / V0.4.0 微信口令通道 / V0.4.1 补丁加固：`MfaWeChatCodeMessage.ToString` 遮蔽口令 + 清理失败 `LogWarning` + `MaxPerHour <= 0` 按 1 / V0.4.2 三方法 UTC 同源归一 + 注释对齐 / V0.5.0 兼容断代清理 + 生成物 CPM lockstep）  
  依赖   主框架 `TKWF.Domain`（CPM）+ SG1（框架既有）；**零扩展间依赖**（短信渠道经消费方抽象 `IMfaSmsSender` 注入；微信口令渠道经消费方抽象 `IMfaWeChatCodeSender` 注入）  
  数据   表 `TKWF_MfaSecret` + `TKWF_MfaChallenge` + `TKWF_MfaRecoveryCode`（框架 `SyncTables` 统一建表）  
  职责   第二因素验证服务（绑定管理 + 挑战验证 + 频控 + 恢复码）；**不签发令牌、不维护登录状态、不做主认证**  

## 2. 启用与配置

> 📌 **公共接线机制**（发现≠启用 / 三钩子 / Web 钩子正交 / 启动期安全解析）见 [《扩展模块通用指南》](../扩展模块通用指南.md) §二/§四——以下仅列本扩展特有接线。

### 2.1 白名单声明 + 依赖

```csharp
using TKWF.Ext.MFA;

[TKWFEnabledExtension(typeof(MFAExtensionInitializer<>))]
public class MyDomainInitializer : DomainHostInitializerBase<MyUserInfo> { ... }
```

- **短信方法**：必须实现 `IMfaSmsSender`（TryAdd 注册）——未装配时发送抛 `MfaMockForbiddenException`（503 语义 fail-fast）。
- **微信口令方法（V0.4.0，可选）**：必须实现 `IMfaWeChatCodeSender`（`IDomainService` 契约——推荐 `AddConstructibleService<IMfaWeChatCodeSender, 实现>()` 注册；方法内经 `User.Use<IMfaWeChatCodeSender>()` 解析，未装配/构造失败 → `MfaMockForbiddenException` 503 语义，InnerException=`DomainGuardException`（v4.10.193 起 AOP/NoAop 同口径：未注册及守卫工厂 DI 解析失败统一转该异常，其 InnerException 保留原始 IOE；业务 ctor 普通 IOE 原样传播），并同步清理孤儿挑战行）；并配置 `TKWF:Mfa:WeChatCode:Enabled = true`（默认 false 门控 fail-closed）。典型消费方（DMP）实现形态：

```csharp
// 消费方 sender——继承 DomainServiceBase（IDomainUser 经基类 User，禁构造注入领域服务 DI004）
// 方法内经 User.Use<T>() 解析 AuthCenter IExternalIdentityService 取 openid，
// 再经 DMP 领域配置（AppId/TemplateId/ChannelId/Url）调 Federation.WeChat V0.19.0 WeChatApiClient.SendTemplateMessageAsync
public sealed class DmpMfaWeChatCodeSender : DomainServiceBase, IMfaWeChatCodeSender
{
    private readonly WeChatApiClient _weChatClient;   // DMP 既有接线注入（AddHttpClient<WeChatApiClient> + IWeChatCredentialResolver）
    private readonly DmpMfaWeChatCodeOptions _options; // DMP 领域配置（P13 归领域层：ChannelId/AppId/TemplateId/Url）

    public DmpMfaWeChatCodeSender(
        IDomainUser user, WeChatApiClient weChatClient, IOptions<DmpMfaWeChatCodeOptions> options) : base(user)
    {
        _weChatClient = weChatClient;
        _options = options.Value;
    }

    public async Task SendAsync(MfaWeChatCodeMessage message, CancellationToken ct = default)
    {
        var identity = User.Use<IExternalIdentityService>(); // AuthCenter 领域服务（IDomainService——须在领域帧内 Use 解析）
        var links = await identity.GetByAccountAsync(message.UserId, ct);
        var openId = links.FirstOrDefault(x => x.ChannelId == _options.ChannelId)?.ExternalUserId
            ?? throw new MfaWeChatNotBoundException("用户未绑定公众号");

        var data = new Dictionary<string, string>
        {
            ["code"] = message.Code,
            ["expiresInMinutes"] = message.ExpiresInMinutes.ToString(),
        };
        await _weChatClient.SendTemplateMessageAsync(
            _options.AppId,
            new WeChatTemplateMessage(openId, _options.TemplateId, data, _options.Url),
            ct);
    }
}

// 注册（领域初始化器 ConfigureServices）
services.AddConstructibleService<IMfaWeChatCodeSender, DmpMfaWeChatCodeSender>();
```

- **TOTP 方法**：必须配置 `TKWF:Mfa:SecretEncryptionKeyPath`（生产缺密钥 fail-fast 拒启动）。

### 2.2 配置选项（`TKWF:Mfa` 节）

```jsonc
{
  "TKWF": {
    "Mfa": {
      "ChallengeTtlSeconds": 300,            // 挑战票据/SMS 码 TTL（5min）
      "TotpTimeStepSeconds": 30,             // TOTP 时间步（RFC 6238）
      "TotpDigits": 6,                       // TOTP 码位数
      "TotpClockSkewWindows": 1,             // TOTP ±容差窗口（防时钟漂移）
      "MaxVerifyAttemptsPerWindow": 5,       // 验证尝试频控上限（5 次）
      "VerifyAttemptWindowMinutes": 5,       // 验证尝试频控窗口（5min）
      "SmsMaxPerHour": 5,                    // 短信发码每用户小时上限
      "RecoveryCodeCount": 8,                // 恢复码数量（8 位字母数字）
      "SecretEncryptionKeyPath": "/keys/mfa-aes.key",   // TOTP secret AES-GCM 密钥（前 32 字节；生产必填）
      "IsProduction": true,                  // 生产门（密钥缺失 fail-fast）
      "WeChatCode": {                        // 微信口令通道（V0.4.0——默认关闭 fail-closed）
        "Enabled": false,                    // 开启前须先注册 IMfaWeChatCodeSender
        "MaxPerHour": 5                      // 每用户每小时发码上限
      }
    }
  }
}
```

  键   默认   说明  
 ---- ------ ------ 
  `ChallengeTtlSeconds`   `300`   挑战票据/SMS 码 TTL（对齐 OAuthTicket 同窗）  
  `TotpTimeStepSeconds`   `30`   TOTP 时间步（RFC 6238 标准）  
  `TotpDigits`   `6`   TOTP 码位数（RFC 6238 标准）  
  `TotpClockSkewWindows`   `1`   TOTP 前后容差窗口（±1 步，对齐 Google Authenticator）  
  `MaxVerifyAttemptsPerWindow`   `5`   验证尝试频控上限（滑动窗口，按用户×方法）  
  `VerifyAttemptWindowMinutes`   `5`   验证尝试频控窗口  
  `SmsMaxPerHour`   `5`   短信发码每用户小时上限（`<=0` 按 1 处理；⚠️ 多实例见 §6）  
  `RecoveryCodeCount`   `8`   恢复码数量（8 位字母数字，去易混淆字符）  
  `SecretEncryptionKeyPath`   `null`   TOTP secret AES-GCM 密钥文件路径（前 32 字节；生产必填）  
  `IsProduction`   `false`   生产门——true 时密钥缺失 fail-fast 拒启动  
  `WeChatCode:Enabled`   `false`   微信口令通道门控（fail-closed——关闭时不列出 `wechat_code`、直调拒绝、`DisableAsync` 允许）  
  `WeChatCode:MaxPerHour`   `5`   微信口令发码每用户小时上限（⚠️ 多实例同 SMS 边界见 §6）  

## 3. 快速开始

### 3.1 TOTP 绑定（验证器扫码）

```csharp
// 门面经 User.Use<T>() 帧内解析（IMfaService : IDomainService，AddConstructibleService 守卫工厂；禁止构造注入/sp 直取）
var mfa = User.Use<IMfaService>();

// 以下示例中 userId 均为 string（用户标识，非自增 Id）
string userId = "u_123";
string userName = "alice";

// ① 发起绑定——生成 secret + provisioning URI（前端转 QR）
var enroll = await mfa.EnrollAsync(userId, "totp", new MfaEnrollContext(Issuer: "MyApp", DisplayName: userName));
//   enroll.ProvisioningUri → 二维码（otpauth://totp/...）

// ② 用户用验证器 App 扫码 → 输入 6 位码
var recoveryCodes = await mfa.ConfirmEnrollAsync(userId, "totp", enroll.EnrollToken, code);
//   ⚠️ recoveryCodes 一次性明文返回——提示用户保存（丢失后经 GenerateRecoveryCodesAsync 再生成）
```

### 3.2 登录流编排（主认证 → MFA 挑战 → 签发）

```csharp
// ① 主认证（消费方既有：框架 AuthController / Authentication 扩展 / 自有）——成功后拿到 userId

// ② 判定是否需要第二因素
if (await mfa.IsMfaEnabledAsync(userId))
{
    // ③ 发起挑战（TOTP：前端引导输入验证器码；SMS：自动发码）
    var challenge = await mfa.RequestChallengeAsync(userId, "totp");   // 或 "sms"

    // ④ 用户提交码 → 验证（失败统一 false——不区分挑战不存在/码错/过期，防枚举）
    bool verified = await mfa.VerifyChallengeAsync(userId, "totp", challenge.ChallengeId, userCode);

    // ⑤ 验证通过 → 消费方签发令牌/会话（既有流程——MFA 不签令牌）
    if (verified) { /* tokenService.IssueTokenAsync(...) 或登录会话 */ }
}
```

### 3.3 SMS 方法

```csharp
// 绑定：EnrollAsync(userId, "sms", new MfaEnrollContext(Phone: "138xxxx")) —— 自动发码到手机
var enroll = await mfa.EnrollAsync(userId, "sms", new MfaEnrollContext(Phone: phone));
var codes = await mfa.ConfirmEnrollAsync(userId, "sms", enroll.EnrollToken, smsCode);

// 挑战：RequestChallengeAsync(userId, "sms") —— 自动发码（经消费方 IMfaSmsSender）
//       ⚠️ 挑战手机恒为绑定手机——MfaChallengeContext 无 Phone 槽位；换号走 Disable+Enroll（V0.3.0）
// 验证：VerifyChallengeAsync(userId, "sms", challenge.ChallengeId, smsCode)
```

### 3.4 微信口令方法（`wechat_code`，V0.4.0）

> 前置：消费方已注册 `IMfaWeChatCodeSender`（见 §2.1）且 `TKWF:Mfa:WeChatCode:Enabled = true`。默认关闭（fail-closed）——未启用时 `GetEnabledMethodsAsync` 不列出 `wechat_code`，`Enroll`/`ConfirmEnroll`/`RequestChallenge`/`VerifyChallenge` 直调抛 `InvalidOperationException`（含「未启用」），`DisableAsync` 仍允许。

```csharp
// ① 绑定——EnrollAsync 发 6 位确认码（经消费方 IMfaWeChatCodeSender；context 不要求 Phone——openid 归 sender 解析）
var enroll = await mfa.EnrollAsync(userId, "wechat_code", new MfaEnrollContext());
//   用户查收公众号模板消息，回填 6 位确认码
var recoveryCodes = await mfa.ConfirmEnrollAsync(userId, "wechat_code", enroll.EnrollToken, wechatCode);

// ② 挑战——生成 6 位 CSPRNG 口令（SHA256 落库、TTL 复用 ChallengeTtlSeconds）经 sender 下发
var challenge = await mfa.RequestChallengeAsync(userId, "wechat_code");
// ③ 验证——单次消费（MarkConsumedIfActiveAsync），失败统一 false
bool verified = await mfa.VerifyChallengeAsync(userId, "wechat_code", challenge.ChallengeId, userCode);
// ④ 解绑——级联删绑定 + 未消费挑战 + 恢复码（门控关闭后仍可解绑）
await mfa.DisableAsync(userId, "wechat_code");
```

**失败语义与文案**：

  场景   异常/结果   文案要点  
 ------ ---------- --------- 
  TTL 内重发（绑定/挑战）   `RateLimitedException`（429 + `Retry-After`）   `RetryAfterSeconds=N`（真实剩余秒 1..TTL）、`Scope=mfa:wechat_code:user:{userId}`；`微信口令已发送——请 N 秒后重试`（不覆盖旧码、不作废旧码）  
  小时频控（`mfa:wechat_code:user:{userId}`）   `RateLimitedException`（429 + `Retry-After`）   `RetryAfterSeconds` 建议等待秒、`Scope=mfa:wechat_code:user:{userId}`；含「微信口令发送过于频繁」+「秒后重试」（`MaxPerHour` 默认 5）  
  验证频控（`mfa:verify:user:{userId}:wechat_code`）   `RateLimitedException`（429 + `Retry-After`）   `Scope=mfa:verify:user:{userId}:wechat_code`；含「MFA 验证尝试过于频繁」+「秒后重试」（5 次/5min）  
  sender 未装配/构造失败   `MfaMockForbiddenException`   消息含「IMfaWeChatCodeSender 未装配或构造失败」，InnerException=`DomainGuardException`（v4.10.193 统一守卫语义，其 InnerException 保留原始 IOE），孤儿挑战行同步清理（503 语义）  
  sender 抛 `MfaWeChatNotBoundException`（用户未绑公众号）   原样传播   孤儿挑战行已清理（`CancellationToken.None`）→ 可立即重试  
  sender 抛 `UpstreamServiceException` / 取消 / 其他异常   原样传播   同上——孤儿挑战行清理后原样传播  
  验证码错/过期/他人/跨方法   `false`   统一 false（防枚举）  
  门控关闭后直调   `InvalidOperationException`   含「未启用」；不消耗验证频控窗口  

> **频控异常语义（V0.6.0）**：以上频控场景统一为框架 `RateLimitedException`（`ErrorCode` 默认 `RATE_LIMITED` → HTTP 429 + `Retry-After`；`RetryAfterSeconds` 为 Ceiling 后的建议等待秒数、`Scope` 为触发频控键且不上 wire；原中文文案保留）。非频控异常（门控关闭、绑定确认失败、`MfaMockForbiddenException`、`MfaWeChatNotBoundException`、sender 失败）保持原样（`InvalidOperationException`/派生或原样传播）——消费方**不要**再以文案正则识别频控。

**已知边界（通道事后关闭）**：用户已绑定 `wechat_code` 后运营关闭 `WeChatCode:Enabled` → `IsMfaEnabledAsync` 仍为 `true`（口径不变，Q3 裁定），`wechat_code` 不可用于验证；恢复路径 = 恢复码验证 / 消费方引导改用其他方法 / `DisableAsync(userId, "wechat_code")`（门控关闭仍允许解绑）后重绑。消费方应在运维/登录页文案披露。

### 3.5 恢复码

```csharp
// 验证器/手机丢失——凭恢复码解绑重绑（防锁死）
bool ok = await mfa.VerifyRecoveryCodeAsync(userId, recoveryCode);
if (ok) await mfa.DisableAsync(userId, "totp");   // 解绑后重新绑定

// 再生成（全量替换旧码——消费方提示用户保存新码）
var newCodes = await mfa.GenerateRecoveryCodesAsync(userId);
```

### 3.6 解绑

```csharp
await mfa.DisableAsync(userId, "totp");   // 级联删除：绑定 + 未消费挑战 + 恢复码
```

## 4. 服务契约速查

  API   说明  
 ----- ------ 
  `IsMfaEnabledAsync(userId)`   用户是否已启用 MFA（任一方法已激活）  
  `GetEnabledMethodsAsync(userId)`   方法启用列表（含未启用方法信息；`wechat_code` 受 `WeChatCode:Enabled` 门控——关闭时不列出）  
  `EnrollAsync(userId, method, context)`   发起绑定——TOTP 返回 ProvisioningUri；SMS 存绑手机 + 发码；`wechat_code` 发确认码（不要求 context 字段）；已启用返回统一形态（防枚举）  
  `ConfirmEnrollAsync(userId, method, enrollToken, code)`   确认绑定（校验 EnrollToken 单次消费 + 一次码）→ 激活 + **首次生成恢复码返回**  
  `DisableAsync(userId, method)`   解绑（级联删挑战 + 恢复码）——门控关闭时 `wechat_code` 仍允许解绑  
  `RequestChallengeAsync(userId, method, context?)`   发起挑战——TOTP 票据句柄 / SMS 发码落库 / `wechat_code` 6 位口令 SHA256 落库 + 经 sender 下发；未启用返回统一"已发起"（防枚举）；**SMS 挑战手机恒为绑定手机（MfaChallengeContext 无 Phone 槽位——换号走 Disable+Enroll）**  
  `VerifyChallengeAsync(userId, method, challengeId, code)`   验证挑战——TOTP 时窗 / SMS 与 `wechat_code` 落库比对；失败统一 false；门控校验先于频控  
  `GenerateRecoveryCodesAsync(userId)`   再生成恢复码（全量替换）  
  `VerifyRecoveryCodeAsync(userId, code)`   验证恢复码（SHA256 + 单次消费 + 频控）  

## 5. 与既有扩展划界

  扩展   边界  
 ------ ------ 
  `TKWF.Ext.AuthCenter`   认证中心做主认证 + 令牌——MFA **不引**其契约（零扩展间依赖，ADR48 D7 L2 门控零违规）；短信渠道经消费方 `IMfaSmsSender` 抽象（可包装 AuthCenter 的 `ISmsSender` 或自有短信）；微信口令渠道经消费方 `IMfaWeChatCodeSender` 抽象（消费方 sender 内部可 `User.Use<IExternalIdentityService>()` 取 openid 并调 `Federation.WeChat` 模板消息出站）  
  `TKWF.Ext.Account`   账户锁定/密码重置（首因素域）——MFA 是第二因素，正交  
  主框架 `AuthController.RequestChallengeAsync`   ⚠️ 是**密码传输加固**（PBKDF2/HMAC 防重放），非第二因素——MFA 挑战用独立方法/独立票据，勿混用  

## 6. 生产注意事项

- **多实例部署 ⚠️（Oracle C8）**：频控为**内存单实例**（验证尝试 + 短信发码 + 微信口令发码，`IRateLimitCheck` 默认 `MemoryRateLimitCheck`）——SMS/微信口令 MFA 多实例 = 5×N 条/小时/用户（计费/骚扰滥用），**须外部限流器（Redis 等）或单实例部署**；TOTP MFA 无此限制（不发码）。
- **微信口令通道边界（V0.4.0）**：① 门控默认关闭——开启前必须已注册 `IMfaWeChatCodeSender`（否则发送时 503 语义 `MfaMockForbiddenException`）；② 已绑定后关闭门控 → `IsMfaEnabledAsync` 仍 true 但 `wechat_code` 不可验证（恢复路径 = 恢复码 / 换绑 / `DisableAsync("wechat_code")` 允许关闭后解绑）；③ 发送失败/取消清理孤儿挑战行用 `CancellationToken.None`（同型修正 `SmsMfaMethod`）；④ `MfaMockForbiddenException` 构造为 `(string message, Exception? innerException = null)`。
- **TTL 内重发拒绝（理论 TOCTOU）⚠️**：活动挑战检查与建行非原子——单实例**极端并发**下两请求可同时通过检查、同时创建挑战双发 SMS（理论窗口）；`SmsMaxPerHour` 频控器提供二级防护（至多 5 条/小时/用户）；v0.2.0 拟加 DB 唯一约束无条件消除。
- **换号路径（V0.3.0）⚠️**：SMS 绑定激活后 `phone` 不可变（`CanUpdate=false`）——挑战手机恒为绑定手机（`MfaChallengeContext` 无 Phone 槽位，挑战期不可指定手机）；换绑新手机走 **Disable + Enroll 重绑**（Disable 级联清绑定 + 未消费挑战 + 恢复码，重绑激活后恢复码重新生成）。
- **密钥 fail-fast**：`SecretEncryptionKeyPath` 生产缺失 → 拒启动（对齐 Authentication 密钥策略）；密钥文件前 32 字节为 AES-GCM 密钥，**不进代码库**。
- **加密边界（实施注记）**：TOTP secret 的 AES-GCM 加解密在**方法实现层**（`TotpMfaMethod` 注入 keyed `ISymmetricKeyProvider`——框架 TKW.Framework.Domain.KeyManagement v4.10.61，`SymmetricKeyProviderKeys.Mfa`，E4 V0.2.0）；密文落库、DB 无明文、生产缺密钥 fail-fast（`FileSymmetricKeyProvider` 自 `TKWF:Mfa:SecretEncryptionKeyPath` 派生密钥），与方案"DataService 边界"（Oracle C6 意图）安全语义等价。**解密异常语义**：格式非法（单段 blob 结构损坏）/认证失败（tag 不匹配）抛 `CryptographicException`（`AuthenticationTagMismatchException` 为其派生）；非法 base64 抛 `FormatException`。
- **防枚举**：`VerifyChallengeAsync` 失败统一 `false`（不区分原因）；`RequestChallengeAsync` 对未启用用户返回统一"已发起"——日志层自行区分。
- **恢复码保存**：激活/再生成时一次性明文返回——消费方提示用户保存；丢失后凭已保存恢复码解绑重绑（无恢复码 + 设备丢失 = 锁死，防锁死是恢复码的意义）。
- **UTC 时间**：挑战 TTL/过期经 `DateTime.UtcNow` 判定；消费方时区无关。
- **建表**：三表由框架 `SyncTables` 统一托管（ADR49），无手工 DDL 前置。

## 7. 边界与语义速查

  场景   行为  
 ------ ------ 
  绑定 TOTP   `EnrollAsync` 生成 secret（AES-GCM 密文落库）+ provisioning URI → `ConfirmEnrollAsync` 输一次码激活  
  绑定 SMS   `EnrollAsync` 存绑手机 + 自动发码 → `ConfirmEnrollAsync` 输码激活  
  已启用用户重复绑定   统一形态返回（不抛——防枚举）  
  挑战验证失败   统一 `false`（挑战不存在/码错/过期不区分）  
  验证尝试超限   `RateLimitedException`（429 + `Retry-After`；含剩余等待；5 次/5min 滑动窗口按用户×方法；`Scope=mfa:verify:user:{userId}:{method}`）  
  SMS 发码超限   `RateLimitedException`（429 + `Retry-After`；5 条/小时/用户；`Scope=mfa:sms:user:{userId}`；TTL 内重发拒绝同样为 `RateLimitedException`，`RetryAfterSeconds` 按真实剩余 TTL 计算）  
  短信渠道未装配   `MfaMockForbiddenException`（503 语义 fail-fast）  
  短信发送失败（渠道异常）   孤儿挑战行清理 + 异常自然传播（消费方可感知失败立即重试——无 TTL 阻塞；Oracle7 C1；V0.4.0 起清理用 `CancellationToken.None`，取消场景亦可靠）  
  微信口令未启用（默认）   `GetEnabledMethodsAsync` 不列出；`Enroll`/`ConfirmEnroll`/`RequestChallenge`/`VerifyChallenge` 直调抛 `InvalidOperationException`（含「未启用」）；`DisableAsync` 仍允许  
  微信口令 TTL 内重发   `RateLimitedException`（429 + `Retry-After`）：`RetryAfterSeconds=N`、`Scope=mfa:wechat_code:user:{userId}`，文案 `微信口令已发送——请 N 秒后重试`（N=真实剩余秒数；不覆盖旧码）  
  微信口令发码超限   `RateLimitedException`（429 + `Retry-After`）：`Scope=mfa:wechat_code:user:{userId}`，文案含「微信口令发送过于频繁」+「秒后重试」（`WeChatCode:MaxPerHour` 默认 5/小时/用户）  
  微信口令 sender 未装配/构造失败   `MfaMockForbiddenException`（503 语义；消息含「IMfaWeChatCodeSender 未装配或构造失败」，InnerException=`DomainGuardException`（v4.10.193 统一守卫语义）；孤儿挑战行同步清理）  
  微信口令 sender 抛 `MfaWeChatNotBoundException`   原样传播（用户未绑公众号）；孤儿挑战行已清理可重试  
  微信口令 sender 抛上游异常/取消   原样传播；孤儿挑战行已清理（`CancellationToken.None`）可重试  
  微信口令通道事后关闭   `IsMfaEnabledAsync` 仍 true（口径不变）但不可验证；恢复路径 = 恢复码 / 换绑 / `DisableAsync("wechat_code")`  
  TOTP secret 密钥缺失（生产）   fail-fast 拒启动  
  恢复码   8 位字母数字 × 8 枚，SHA256 落库，单次消费，验证纳入频控，再生成全量替换  
  解绑   级联删绑定 + 未消费挑战 + 恢复码  
  TOTP 同一步码重放（同窗新挑战）   拒绝——`last_used_totp_step` 记账（RFC 6238 §5.2）：同一步码只接受一次（V0.3.0）  
  pending 滞留重绑   替换语义——自动物理删 pending 再发起（不再 500）；**SMS：发码成功后 5min 内重绑被"验证码已发送"拦截（TTL 过后或发送未成功时替换生效）**（V0.3.0）  
  SMS 挑战手机指定（context.Phone）   不支持——恒发绑定手机（`MfaChallengeContext` 无 Phone 槽位）；换号走 Disable+Enroll（V0.3.0）  
  多实例 SMS 频控   ⚠️ 内存单实例——外部限流器或单实例部署  

## 8. 变更记录

  日期   版本   变更内容  
 ------ ------ --------- 
  2026-12-25   V0.6.0   **频控异常类型化（破坏性——ADR-MFA-频控异常类型化；方案/审核报告 `docs/MFA/v0.6.0-MFA频控异常类型化-*.md`）**：6 处频控（验证尝试/恢复码验证 / SMS 与微信口令 TTL 内重发与小时窗口）由裸 `InvalidOperationException` 升级为框架 `RateLimitedException`（`RetryAfterSeconds` 统一 Ceiling、`Scope` 频控键、保留原中文文案；`ErrorCode` 保持 `RATE_LIMITED` → 429 + `Retry-After`；消费方删除文案判据桥改按异常类型处理）；SMS/微信 TTL 重发按真实剩余秒（先逐项归一 UTC 再取最早）；非频控 IOE 原样保留；测试 **110 用例全绿**（新增 SMS 小时频控拒绝、Ceiling 换算与混合 DateTimeKind 最早时刻用例）  
  2026-12-25   V0.5.0   **兼容断代清理（仓级）**：移除 `MfaChallengeContext.Phone` 废弃槽位；生成物随框架 CPM lockstep 刷新；无新表/新列/DDL  
  2026-12-24   V0.4.2   **同源 UTC 归一收口（非破坏）**：抽共享 `MfaUtcNormalizer`（Utc 原样 / Local 转 UTC / Unspecified 视为 UTC，对齐框架 `UtcKindNormalizer`），`TotpMfaMethod`/`SmsMfaMethod`/`WechatCodeMfaMethod` 三方法统一 `EnrollExpireAt` 与重发剩余秒归一；生成物/骨架注释对齐「三方法一实体 / `wechat_code`」；新增 `MfaUtcNormalizerTests` Theory×4；测试 **108 用例全绿**   **补丁加固（非破坏）**：`MfaWeChatCodeMessage.ToString()` 遮蔽口令 `***`（防日志/诊断泄露明文）；`WechatCodeMfaMethod`/`SmsMfaMethod` 增可选 `ILogger`——孤儿挑战行清理失败 `LogWarning`（不含手机号/验证码/口令）不覆盖原异常；`WeChatCode:MaxPerHour <= 0` 按 1 处理；`extension.manifest.json` 修正 `tables=3` / `entryPoints=["IMfaService"]`；测试 **104 用例全绿**（+1 `MfaWeChatCodeMessage_ToString_MasksCode`）  
  2026-12-24   V0.4.0   **微信口令 MFA 通道（`wechat_code`——方案 `docs/MFA/v0.4.0-微信口令MFA通道-开发方案.md` + ADR-MFA-微信口令通道）**：新增 `WechatCodeMfaMethod`（6 位 CSPRNG 口令 + SHA256 落库 + TTL 复用 `ChallengeTtlSeconds` + 单次消费）与消费方端口 `IMfaWeChatCodeSender`/`MfaWeChatCodeMessage`/`MfaWeChatNotBoundException`；门控 `TKWF:Mfa:WeChatCode:Enabled` 默认 false fail-closed（`GetEnabledMethodsAsync` 先门控后查库 + 过滤；直调拒绝；`DisableAsync` 允许解绑）；发码小时频控 `mfa:wechat_code:user:{userId}`（`MaxPerHour` 默认 5）；TTL 内重发文案带剩余秒「微信口令已发送——请 N 秒后重试」；发送失败/取消清理孤儿挑战行（`CancellationToken.None`）；`MfaMockForbiddenException` 构造改 `(string message, Exception? innerException = null)`；**同迭代顺手修 `SmsMfaMethod` 孤儿清理取消令牌**（`ct`→`CancellationToken.None`，补取消/失败回归测试）；无新表/新列/DDL；测试 **103 用例全绿**（含微信口令 25 项 + SMS 取消回归）  
  2026-11-09   V0.3.0   **安全加固（三 P0 闭环——方案 `docs/MFA/v0.3.0-MFA安全加固-开发方案.md`）**：①**TOTP 同窗重放防护**——`MfaSecretEntity` 增 `last_used_totp_step`（RFC 6238 §5.2 last-used-step 记账，CAS 条件更新）——**同一时间步码只接受一次**（存量 NULL 零迁移首验放行）；②**pending 滞留重绑替换语义**——再 Enroll 自动物理删未确认 pending 行（不再撞 UX 唯一约束 500）；⚠️ SMS 发码成功后 5min TTL 内重绑仍被"验证码已发送"拦截（TTL 过后或发送未成功时替换生效）；③**SMS 挑战手机恒为绑定手机**——`MfaChallengeContext.Phone` 废弃（`[Obsolete]` 传入忽略），换号走 Disable+Enroll  
  2026-11-08   V0.2.2   **表名前缀对齐（v4.10.66 框架批次）**：实体表名 `MfaSecret`/`MfaChallenge`/`MfaRecoveryCode` → `TKWF_MfaSecret`/`TKWF_MfaChallenge`/`TKWF_MfaRecoveryCode`，索引 `UX_*`/`IX_*` → `TKWFIX_*`——消费方零配置变更（框架 `SyncTables` 统一建表）  
  2026-11-08   V0.2.1   **频控 Contract 迁移（v4.10.67 IRateLimitCheck）**：验证尝试/发码频控改经 DI 注入 `IRateLimitCheck`（Initializer fallback `MemoryRateLimitCheck` 滑动窗口），消费方显式注册 `SqlCountRateLimitCheck` 时窗口边界行为由 sliding 变为 fixed（差异见指南 §6/README 注记）  
  2026-10-06   V0.2.0   **E4 密钥管理抽象（框架 v4.10.61 配套）**：删 `MfaSecretKeyStore` 静态密钥类——`TotpMfaMethod` ctor 注入 keyed `ISymmetricKeyProvider`（`SymmetricKeyProviderKeys.Mfa`，消费点即注入点）；`MfaService` 构造不再有 Initialize 密钥副作用；测试去反射（`ResetMfaSecretKeyStore` 改注入式 internal Reset）；修正 `MfaSecretEntityDataService` 陈旧注释；AES-GCM 单段规范格式（AeadEncryptionUtil）。消费方零配置变更。65 用例全绿  
  2026-10-01   v0.1.0   首版——TOTP（RFC 6238 自研）+ 短信验证码双方法：绑定/解绑 + 挑战-验证流 + 尝试频控 + 恢复码；独立扩展零依赖（消费方编排）；Oracle 评审 PASS WITH CONDITIONS 11 条件全吸收（方案 `docs/MFA/v0.1.0-MFA多因素认证-开发方案.md`）  
  2026-10-01   —（v0.1.0 后置补丁）   Oracle7 审核 C1 修复 + C2/C3 文档对齐——SMS 发送失败清理孤儿挑战行（`SendCodeAsync` 发送 try/catch → 物理删除挑战 + 再抛，防 TTL 内孤儿阻塞重发）；新增 2 测试用例（失败清理无残留 + 渠道恢复立即重发）；文档修正解密异常语义（`CryptographicException`/`FormatException`）并补充 TTL 重发 TOCTOU 边界  
