# TKWF.Ext.TrustCenter 信任中心技术规范

**状态**: 核心业务扩展 (Core Business Extension) | **版本**: V0.6.0（已发布 tag `TrustCenter/v0.6.0`，2027-01-02；V0.6.0 FR-28：`AuthorizationCodeChannelUsageGuard` 结构化升级（`ChannelUsageReport`，Domain=TrustCenter，AuthorizationCode 计数项），`IChannelUsageGuard` 依赖 MinVersion 升至 0.4.0-preview.0；依赖 WeChatChannels.Abstractions 0.4.0）；前版 V0.5.1（已发布 tag `TrustCenter/v0.5.1`，2026-12-30——`SealedTicketService` 更新使用入参 `now`（时钟一致，D-008））；前版 V0.5.0（2026-12-25——E8 新增通道在用守卫 `AuthorizationCodeChannelUsageGuard`；前版 V0.4.0/V0.3.3 信任内核发布链） | **发布状态**: **已发布**（v0.4.0，`TrustCenter/v0.4.0`；V0.5.0 tag `TrustCenter/v0.5.0` 随 E8/E9 批次） | **框架**: .NET 10 | **依赖**: 主框架 TKWF.Domain + FreeSql + Microsoft.Extensions.Caching.Memory + Microsoft.AspNetCore.App（JWKS 端点装配保留）+ 信任契约包 `TKWF.Ext.TrustCenter.Abstractions`（ProjectReference）+ **`TKWF.Ext.WeChatChannels.Abstractions`（E8 通道在用守卫 SPI 契约）**

**中文名**: **信任中心**（2026-10-09 三层架构裁定——认证体系三层化：`AuthCenter` 身份认证（内网）＋ `TrustCenter` 应用间信任（内网）＋ `Federation` 对外连接层（外网统一出口）；TrustCenter = 纯信任内核，内网中枢零外部协议依赖）

**核心约束**: 手写 ES256 JWT（零第三方 JWT 库）/ **独立密钥域**（ECDSA P-256 PEM + kid 轮换 + JWKS，与 AuthCenter RS256 完全独立）/ accesscode（单次原子 CAS + SHA256 存储 + PKCE 可选 + **安全数据投递增强**（Payload AES-GCM 密文 + ExpectedClaimant 原子核销））/ 应用注册（origin 白名单防开放重定向 + scope + client credential AES-GCM + per-channel HMAC）/ 数据访问红线合规（全走 SG1 DataService）/ **信任内核纯签发零编排**（SsoLogin/ISsoChannelFactory 归 Federation——方案 §5.2/§5.3，TrustCenter 不编排、不连接）

---

## 一、定位

信任中心——认证体系三层中的**应用间信任层**（纯信任内核）。**内网中枢**：签发/验证跨应用统一断言（token2），管理下游 SP 应用注册，提供 accesscode 联邦授权 + 安全数据投递；**不对外**——零平台协议实现，`ISsoChannel` 契约（Federation.Abstractions——I2-1 迁出）只定义"外部如何接入信任网络"，具体平台连接经 Federation 连接层完成。

| 能力 | 说明 |
|------|------|
| 应用注册 | `SsoClientEntity`（app_id + origin 白名单 + scope + client credential + per-channel HMAC 密钥，AES-GCM 加密落库）；`RegisterAsync` 返回 `SsoClientRegistrationResult`（**一次性明文 client_secret**——OAuth 动态注册 RFC 7591，注册响应即取，服务端不提供恢复接口） |
| token2 签发/验证 | `Token2Service`——手写 **ES256**（BCL ECDsa，P-256 曲线强制）+ kid 轮换 + 独立密钥域（生产 PEM fail-fast / 开发临时密钥 `DevKeyCache<Token2Service.EcKeySet>`——框架 Utility.Caching）+ JWKS 分发 |
| 面① 密封票据（安全数据投递） | `SealedTicketService<T>`（表 `TKWF_SealedTicket`）——Payload AES-GCM 密文落库（明文不落库，容量上限 ~4068 字节）+ ExpectedClaimant 进原子 CAS（无 TOCTOU）+ `IssueAsync(payload,ttl,options)`/`RedeemAsync(ticket,context)`/`CleanupExpiredAsync`（**旧 `IAccessCodeService` 通路 B 迁移**，2026-10-16 拆分命名 ADR109 D4） |
| 面② OAuth 授权码（联邦流） | `AuthorizationCodeService`（表 `TKWF_AuthorizationCode`）——CSPRNG 32B base64url / 默认 120s TTL / **单次原子 CAS**（ADR89 条件 UPDATE）/ 只存 SHA256(code) / **PKCE 可选**（defense in depth）（**旧 `IAccessCodeService` 通路 A 迁移**，2026-10-16 拆分命名 ADR109 D4） |
| 通道契约 | `ISsoChannel`——IdP 适配器接口（**契约在 Federation.Abstractions**，I2-1 2026-10-20 迁出），供 `TKWF.Federation.{平台}` 平台网关库实现；TrustCenter **不承载通道契约也不实现任何通道**（契约定义归 FA） |
| 清理任务 | `CleanupExpiredAsync`——过期密封票据/授权码行（含 Payload 密文）清理，`SealedTicketRetentionDays`/`AuthorizationCodeRetentionDays` 配置化（默认 7） |
| 通道在用守卫（E8） | `AuthorizationCodeChannelUsageGuard : IChannelUsageGuard`（`TryAddEnumerableConstructible` 注册）——`AuthorizationCodeEntity` 按 `ChannelId` 存任意行（含已用/过期未清理——保守 fail-closed）即阻断 `WeChatChannels DeleteChannelAsync`（`CHANNEL_IN_USE`）；过期行可经 `CleanupExpiredAsync` 清理后放行 |
| 契约包 | `TKWF.Ext.TrustCenter.Abstractions`——信任契约（`IToken2Service`/`IAuthorizationCodeService`/`ISsoClientQueryService` + 不可变 DTO；`ISsoChannel` 已迁 Federation.Abstractions（I2-1）；面① `ISealedTicketService<T>` 在主框架 Domain.Ticket，零实体零 SG1） |

**信任内核纯签发（zero-orchestration）**：编排面（`ISsoChannelFactory`/`SsoLogin`）**不迁入** TrustCenter——归 Federation（方案 §5.2/§5.3 修正，Oracle 复评条件 1）。TrustCenter 消费方（含 Federation）经 `IToken2Service`/`ISealedTicketService<T>`/`IAuthorizationCodeService` 契约调签发，属合法 L2 间接层。

**平台库引目标改 Federation.Abstractions**（I2-1 契约归属纠正后）：9 平台库（`TKWF.Federation.WeChat`/`.QQ`/`.DingTalk`/`.WeCom`/`.Oidc`/`.Google`/`.Microsoft`/`.Alipay` 等）保留包名与命名空间 `TKWF.Federation.*`（大使馆独立资产，不随主包改名），csproj 引目标为 `Federation.Abstractions`（实现 `ISsoChannel`——契约 I2-1 已迁 FA，L2 门控）——避免多库 tag/nuget 全改（评审建议）。

**不包含**：具体平台适配扩展（微信/QQ/Google/Apple/微软 channel 实现，独立立项 `TKWF.Federation.{平台}`）；`/sso/*` 端点映射（装配层职责——Federation `FederationWebExtension` 提供）；AuthCenter 身份认证（token1——独立扩展）。**编排/连接/多通道选区全归 Federation 连接层**。

## 二、安装与接线

### 1. 消费方引用 + 白名单启用

```xml
<!-- 源码模式 -->
<ProjectReference Include="..\_TKWF.Extensions\_Framework\TrustCenter\TKWF.Ext.TrustCenter.csproj" />
<ProjectReference Include="..\_TKWF.Extensions\_Framework\TrustCenter.Abstractions\TKWF.Ext.TrustCenter.Abstractions.csproj" />  <!-- 契约包（消费契约必需） -->
<!-- 组合式：信任中枢实例 = TrustCenter + AuthCenter（身份）——Federation 连接层按需加装（见使用指南 4 档装配梯度） -->
```

```csharp
using TKWF.Ext.TrustCenter;

[TKWFEnabledExtension(typeof(TrustCenterExtensionInitializer<>))]
[TKWFEnabledExtension(typeof(AuthCenterExtensionInitializer<>))]   // 组合式：认证中心实例（信任 + 身份）
public class MyDomainInitializer : DomainHostInitializerBase<MyUserInfo> { ... }
```

> ⚠️ **发现 ≠ 启用**：TrustCenter 三钩子经白名单声明才执行——消费方显式 `[TKWFEnabledExtension(typeof(TrustCenterExtensionInitializer<>))]` 声明。

### 2. 接入平台网关库（可选——需要外部 IdP 时，经 Federation 连接层）

TrustCenter **不直接对接平台库**——`ISsoChannel` 集合由平台网关库（`TKWF.Federation.{平台}`）实现并经其 DI 扩展方法（`AddWeChatFederationChannels()` 等）注册进 `ISsoChannel` 集合，**编排归 Federation `ISsoChannelFactory`/`SsoLogin`**（帧内经 `CurrentAopUser` 供给通道）。未装配任何平台库时 `IEnumerable<ISsoChannel>` 帧内解析为空数组（"未注册通道自然跳过" F5）。详见 [`docs/TrustCenter/信任中心-使用指南.md`](../../docs/TrustCenter/信任中心-使用指南.md) 与 Federation 使用指南。

### 3. 配置 `TKWF:TrustCenter`

```jsonc
{
  "TKWF": {
    "TrustCenter": {
      "Issuer": "https://api.lexue.loongba.cn",       // 必填（生产 fail-fast）
      "SigningKeyPath": "C:\\keys\\sso-ec-private.pem", // EC P-256 私钥 PKCS#8（生产 fail-fast）
      "CurrentKid": "sso-key-1",
      "SigningKeys": [{ "Kid": "sso-key-1", "PrivateKeyPath": "C:\\keys\\sso-ec-private.pem" }],
      "Token2ExpirationSeconds": 300,                  // token2 有效期（秒，默认 300）
      "ClockSkewSeconds": 30,                          // 验签 leeway（秒，默认 30）
      "SealedTicketExpirationSeconds": 120,            // 面① 密封票据 TTL（秒，默认 120——拆分命名 ADR109 D4）
      "SealedTicketRetentionDays": 7,                  // 面① 过期密封票据清理保留天数（默认 7，≤0 跳过清理）
      "AuthorizationCodeExpirationSeconds": 120,       // 面② OAuth 授权码 TTL（秒，默认 120）
      "AuthorizationCodeRetentionDays": 7,             // 面② 过期授权码清理保留天数（默认 7，≤0 跳过清理）
      "SecretEncryptionKeyPath": "C:\\keys\\trustcenter-aes.key",  // client credential/HMAC/Payload AES-GCM（前 32 字节，生产必填）
      "IsProduction": true
    }
  }
}
```

> ⚠️ **配置节变更（TrustCenter 剥离 + 拆分命名）**：原 `TKWF:Federation` 节的 token2/accesscode/签发密钥相关配置**迁移至 `TKWF:TrustCenter` 节**（Issuer/SigningKeyPath/CurrentKid/SigningKeys/SealedTicket*/AuthorizationCode*/SecretEncryptionKeyPath/IsProduction）——消费方须改绑定节；旧 `AccessCodeExpirationSeconds`/`AccessCodeRetentionDays` 键 2026-10-16 v0.3.1 已删（拆 `SealedTicket*`/`AuthorizationCode*` 四键）。Federation 连接层**仅保留** `TKWF:Federation:ChannelRegistry`/`TKWF:Federation:Channels`/`TKWF:Federation:Web`（通道注册表/静态通道/对外端点）——见 Federation README 破坏性变更段。

**生成 EC 私钥 PEM**（生产，PKCS#8）：
```bash
openssl ecparam -name prime256v1 -genkey -noout -out sso-ec-private.pem   # PKCS#8 EC 私钥
openssl ec -in sso-ec-private.pem -pubout -out sso-ec-public.pem
```

> ⚠️ **生产 fail-fast**：`IsProduction=true` 时缺 `Issuer` / `SigningKeyPath` / `SecretEncryptionKeyPath` → 启动拒绝（`InitializeAsync` 预检经系统作用域 `Use<IToken2Service>()` 触发密钥懒加载 `EnsureKeysLoaded`）。开发模式自动生成临时 EC 密钥 + Warning（`DevKeyCache<Token2Service.EcKeySet>` 进程内缓存——框架 Utility.Caching；重启即变，仅限开发联调）。

### 4. 消费（应用端 / Federation 编排面）

```csharp
// 门面帧内解析（AddConstructibleService 守卫工厂——禁止 [FromServices] 预绑定）
public class AppSessionService(DomainUser<MyUserInfo> user)
{
    // token2 验签（应用端离线验证：ES256 + JWKS 公钥；aud 须 == 自身 app_id）
    public async Task<Token2ValidationResult> VerifyAsync(string token2)
        => await user.Use<IToken2Service>().ValidateToken2Async(token2);

    // token2 签发（Federation SsoLogin 编排链末端——经契约调签发，合法 L2 间接层）
    public async Task<Token2IssueResult> IssueAsync(string uid, string appId, string? scope)
        => await user.Use<IToken2Service>().IssueToken2Async(new Token2IssueRequest(uid, appId, scope));
}
```

### 5. 表结构（3 实体——`TKWF_SsoClient`/`TKWF_SealedTicket`/`TKWF_AuthorizationCode`，2026-10-16 拆分命名 ADR109 D4 + 2026-10-17 v4.10.79 ADR110）

| 表 | 关键列/约束 |
|----|-----------|
| `TKWF_SsoClient` | AppId(64 **唯一**——token2 `aud`)/OriginWhitelist(512 JSON——防开放重定向，scheme+host 精确集合)/Scopes(256 JSON，默认 `["profile:basic"]`)/ClientSecretEncrypted(512 AES-GCM)/HmacSecretEncrypted(512 AES-GCM——per-channel + per-app HMAC，`/sso/issue` 验签来源 Oracle P1-4)/IsEnabled |
| `TKWF_SealedTicket`（面①） | CodeHash(64 **唯一**——只存 SHA256(ticket))/ExpectedClaimant(64?——可核销人进 CAS)/**PayloadEncrypted(4096——AES-GCM 密文列，方案 §5.5）**/ExpiresAt/**UsedCount(int——已消费次数，原子逐次 +1）/MaxRedeems(int——有界配额，默认 1）**/CreateTime/UpdateTime（V4.10.79 ADR110：原 `Used` bool 列已替换为计数版，存量表需 `ALTER TABLE` 迁移） |
| `TKWF_AuthorizationCode`（面②） | CodeHash(64 **唯一**——只存 SHA256(code))/ChannelId(64)/TargetAppId(64)/UId(32)/Scope(128?)/CodeVerifierHash(64? PKCE 可选)/IpAddress(45?)/ExpiresAt/Used/CreateTime/UpdateTime |

## 三、令牌契约（token2，ES256，独立密钥域）

```json
{ "alg": "ES256", "kid": "sso-key-2026-10", "typ": "JWT",
  "iss": "https://api.lexue.loongba.cn", "sub": "<uid>", "aud": "<target_app_id>",
  "iat": 1722240000, "exp": 1722240300, "jti": "<32B base64url>", "scope": "profile:basic" }
```

- **明确不放**：openid / phone / channel_id（隐私最小化 + 解耦应用与渠道，设计文档 §6.2）
- **签名**：手写 ES256（BCL `ECDsa`，曲线强制 P-256）；验签加固——alg 强制 / FixedTimeEquals / kid 白名单 / iss 校验 / exp·iat leeway（默认 30s）/ Base64Url 边界
- **独立密钥域**：与 AuthCenter RS256 完全独立（算法/iss/消费方不同，不复用既有 TokenService）；kid 轮换（SigningKeys 遍历验证，旧密钥可验到过期）
- **JWKS**：`GetJwksJson()` 序列化（RFC 7517：kid + x/y 坐标）；`/.well-known/jwks.json` 端点装配层映射（Federation `FederationWebExtension` `GET {prefix}/jwks`）
- **吊销**：短 TTL 为主（默认 300s）；用户封禁/解绑 → jti 吊销列表（profile API 在线校验），app session 周期性 re-check

## 四、accesscode 契约（联邦授权码 + 安全数据投递——**拆分命名 ADR109 D4 落地，旧契约已删**）

> **⚠️ 拆分命名（ADR109 D4，2026-10-16——框架组蓝图落地）：accesscode 概念拆两面并全量替换**——
> - **面① 密封票据 + 安全数据投递**：`ISealedTicketService<T>`（主框架 `TKW.Framework.Domain.Ticket` 契约）→ TrustCenter `SealedTicketService<T>` DB 后端（表 `TKWF_SealedTicket`，**逐 T 注册**——当前仅 `FederatedIdentity` 一例）。方法：`IssueAsync(payload, ttl, options)`/`RedeemAsync(ticket, context)`/`CleanupExpiredAsync`；`PeekAsync` 公开但**不在契约**（Oracle 安全裁定）。Federation 事件链路（图文）+ 子应用委托面消费此契约。配置键 `SealedTicketExpirationSeconds`/`SealedTicketRetentionDays`。
> - **面② OAuth 授权码**：`IAuthorizationCodeService`（`TrustCenter.Abstractions`）→ 独立 `AuthorizationCodeService`（表 `TKWF_AuthorizationCode`，code → token2 联邦流）。方法：`IssueAsync(request)`/`ConsumeAsync(code, verifier, ip)`/`CleanupExpiredAsync`。配置键 `AuthorizationCodeExpirationSeconds`/`AuthorizationCodeRetentionDays`。
> - **✅ 2026-10-16 v0.3.1 删旧过渡（用户裁定：项目组已适配，零兼容层）**：旧 `IAccessCodeService`/`AccessCodeIssueRequest`/`AccessCodeEntity`/`AccessCodeService`/`AccessCodeExpirationSeconds`/`AccessCodeRetentionDays` **全部删除**——消费方按面①/面②新契约接入（原通路 A → 面②；原通路 B → 面①）。

### 面① 密封票据 + 安全数据投递（原通路 B——业务层选用，方案 §5.5）

| 方法 | 语义 |
|------|------|
| `IssueAsync(T payload, TimeSpan ttl, SealedTicketOptions? options, ct)` | 签发密封票据——payload 序列化 JSON 后 **UTF8 明文 ≤ 4068 字节**（4096 - 12 nonce - 16 tag，AES-GCM 密文列 `MaxLength(4096)`；超限抛 `PAYLOAD_TOO_LARGE`）；经 keyed `ISymmetricKeyProvider`（`SymmetricKeyProviderKeys.TrustCenter` 主框架常量）AES-GCM 加密落 `PayloadEncrypted`（**明文不落库**）；`options.ExpectedClaimant` 可空 = 可转让（任意核销人可消费）；`options.MaxRedeems` **有界配额**（V4.10.79 ADR110：默认 1 = 单次消费；`>1` 多次消费；守卫 `<1` 抛 `ArgumentOutOfRangeException`——0 不解释为无限，无限 = 显式大值）；`ttl ≤ 0` → 钳制为 `SealedTicketExpirationSeconds`（默认 120） |
| `RedeemAsync(string ticket, TicketRedeemContext? context, ct)` | **核销取回 + 原子逐次消费（有界配额）**——`EntityUpdateWhereAsync(WHERE CodeHash=? AND UsedCount<MaxRedeems AND (ExpectedClaimant IS NULL OR ExpectedClaimant=claimant), SET UsedCount=UsedCount+1)`（V4.10.79 ADR110）：**核销人 + 并发逐次消费联合判定无 TOCTOU**（并发恰 N 次成功，v4.10.77 TicketRedeemContext + v4.10.79 配额）；影响 0 → 重查判因（**耗尽 UsedCount≥MaxRedeems=重放/竞争败者** / 核销人不符 CAS 不 swap——票据保留、不烧槽位，合法核销人仍可兑换 / 过期）；**契约语义：失败/过期/耗尽/核销人不符 → 返回 null**（不向票据消费方泄露判因码） |
| `CleanupExpiredAsync(ct)` | 清理**不可再兑换**行**含 Payload 密文**（防业务数据残留）——判据 = 过期 `ExpiresAt < UtcNow - retentionDays` **OR 耗尽 `UsedCount>=MaxRedeems`**（V4.10.79 ADR110 语义扩展；默认 `SealedTicketRetentionDays`=7；≤ 0 跳过清理）；**消费方经 `IRecurringBackgroundJobManager` 周期调度**（对齐 Metrics 定时重算范式） |

> **✅ D3 Phase 2 预留字段消费更新（2026-10-17，V4.10.79 ADR110）**：`SealedTicketOptions.MaxRedeems`（有界配额）**已接线消费**——DB 后端 `IssueAsync` 写 `MaxRedeems`（守卫 `<1` 抛）、`RedeemAsync` 原子 `UsedCount+1 WHERE UsedCount<MaxRedeems`、`CleanupExpiredAsync` 判据含耗尽。**仍预留未消费**：`TicketType` / `Extensions`（签发期扩展）与 `TicketRedeemContext.Extensions`（兑换期扩展）未接线（YAGNI）。**一次性（默认 MaxRedeems=1）+ TTL 仍是默认硬语义**；"不限时 / 无限次"票据超出预留能力（`ExpiresAt` 可空 / 无限配额 = 显式大值仍需主框架契约演进，见 ADR110 Phase 2），扩展侧表结构已就绪（`UsedCount`/`MaxRedeems`）。

### 面② OAuth 授权码（原通路 A——SSO 联邦流，`AuthorizationCodeIssueRequest` 重载）

| 字段 | 规格 |
|---|---|
| 生成 | CSPRNG 32 字节 `base64url` |
| TTL | 默认 120 秒（`TrustCenterOptions.AuthorizationCodeExpirationSeconds`；RFC 6749 §4.1.2 auth code TTL 约束） |
| 单次 | **原子 CAS**（`EntityUpdateWhereAsync(Id && used=false, set used=true)`——ADR89 引擎级条件 UPDATE），重放即拒 + Warning |
| 存储 | 只存 `SHA256(code)` 索引，不存原文（防库泄露后 code 盗用） |
| PKCE | 可选（签发时存 code_verifier SHA256 hash；消费必传比对，恒定时间——defense in depth，非强制） |
| 关联字段 | `channel_id, uid, target_app_id, scope, exp, used, ip, code_verifier_hash` |

**错误码（面① SealedTicket 契约不泄露判因——Redeem 失败 null）**：面② `ACCESS_CODE_NOT_FOUND` / `TICKET_EXPIRED` / `TICKET_CONSUMED`（重放）/ `TICKET_STATE_MISMATCH`（PKCE）/ `CLAIMANT_MISMATCH`（核销人不符）/ `PAYLOAD_TOO_LARGE`（明文超 ~4068 字节）。

**用途由业务层决定**（人工核验/自动核验——凭证兑换/链接投递等），TrustCenter 只提供能力不规定用途（开发方案 §二 不包含 #1 落档转告记录）。

**与 AuthCenter `IOAuthTicketService` 边界**（并列不迁移）：既有 = 单应用票据（login/bind + PKCE + TTL 5min，服务认证中心内部"票据换令牌"）；TrustCenter 面①密封票据/面②授权码 = 跨应用联邦票证 + 安全数据投递（channel_id + target_app_id + scope + Payload）——语义不同，各自独立。

## 五、安全边界

- **数据访问红线合规**：全部实体 SG1 + `*EntityDataService` 委托（零 IFreeSql / 零 IEntityDAC 直注入）；TrustCenter 纯签发——不排列、不连接，零外部协议库引用（grep 断言零 `Federation.` 平台库引用，验收 F1）。
- **密钥安全**：EC 私钥 PEM（PKCS#8，chmod 600）/ AES-GCM 密钥文件（前 32 字节）不进代码库；生产缺密钥 fail-fast；kid 轮换支持紧急换钥。**对称密钥经 keyed `ISymmetricKeyProvider`**——✅ **主框架常量 `SymmetricKeyProviderKeys.TrustCenter`**（v4.10.70 C11 第 5 扩展边界兑现——`TrustCenterKeyProviderKeys` 过渡常量已删，单一事实源防 typo 静默解析错 key，1913 用例 0 失败验证切换零行为差异）。
- **防开放重定向**：`target_app_id → 注册精确 origin（scheme+host）` 白名单（`SsoClientService.IsOriginAllowedAsync`，Ordinal 精确匹配）；不接受自由 `redirect_uri` 参数。
- **client credential 校验**：AES-GCM 解密 + `CryptographicOperations.FixedTimeEquals`（防时序攻击）。
- **accesscode 只增语义（拆分后）**：面① `SealedTicketEntity` / 面② `AuthorizationCodeEntity` 均无 Update/Delete 公开业务方法（对齐 SecurityLog 先例）。
- **Payload 密文**：附带信息 AES-GCM 密文落库（明文不落库）；`Peek`/`Redeem` 解密失败（密文被篡改/密钥不匹配）→ `CryptographicException`/`FormatException`——**fail-closed 拒信任，不静默降级**。

## 六、架构决策记录

- 剥离与三层架构开发方案：`docs/TrustCenter/v0.1.0-TrustCenter剥离与三层架构-开发方案.md`（Oracle 初评 PASS WITH CONDITIONS + 批判性复评附条件通过——5 项条件全部吸收后可实施）
- 既有 ADR：`ADR-AuthCenter-归层与命名`（四层归层模型，本方案在三层化演进）；`ADR-SSO-模块立项与契约归属`（令牌契约与密钥管理基础）
- 转告：`docs/TrustCenter/转告-SymmetricKeyProviderKeys申请并入TrustCenter键.md`（C11 第 5 扩展，等框架组并入后统一发布）

## 七、版本记录

| 版本 | 内容 |
|------|------|
| V0.5.1（2026-12-30，tag `TrustCenter/v0.5.1`） | **D-008 时钟一致性**：`SealedTicketService.RedeemAsync` 条件更新 `UpdateTime` 改用入参 `now`（不再内联 `DateTime.UtcNow`；与窗口判断同一时刻源）；本地部署完成，在线未发布 |
| V0.5.0（2026-12-25，tag `TrustCenter/v0.5.0`） | **E8 / CO-EXT-UI1010 通道在用守卫**：新增 `AuthorizationCodeChannelUsageGuard : IChannelUsageGuard`（`AuthorizationCodeEntity` 按 `ChannelId` 任意行保守拦截；空白/无行放行；`TryAddEnumerableConstructible` 注册；`[TKWFExtensionDependency(IChannelUsageGuard, 0.1.2)]`；csproj 引 `WeChatChannels.Abstractions` 契约包——仍零微信协议/实现依赖）；测试 `AuthorizationCodeChannelUsageGuardTests`（TrustCenter 43 全绿）；适配通知 `docs/适配通知/v0.20.0-Federation-E9注册表断代移除与E8守卫覆盖-适配通知.md`（与 Federation v0.20.0 同批） |
| V0.3.3（2026-10-21，当前已发布 v0.3.3） | **随 I2 发布链联动 tag（本包无代码变更——依赖对齐补丁）**：`TrustCenter.Abstractions 0.4.0`（删 `ISsoChannel.cs` 破坏）→ FA 0.2.0 → 平台库 → 本包 0.3.3 → Federation 0.11.0 → WeChatOperations 0.5.0 发布链中的依赖对齐环节；测试受影响面全绿（TrustCenter 35 / Federation 119） |
| V0.3.2（2026-10-17） | **票据有界配额（V4.10.79 ADR110 适配——框架组 Phase 1 发布，扩展组联动）**：CPM 全量 lockstep 4.10.76→**4.10.79**；`TKWF_SealedTicket` 表 `Used` bool → `UsedCount` int + `MaxRedeems` int（存量表 `ALTER TABLE` 迁移）；`SealedTicketOptions.MaxRedeems` 接线——`IssueAsync` 写入 + 守卫 `<1` 抛（0 不解释为无限）+ `RedeemAsync` 原子逐次消费 `SET UsedCount=UsedCount+1 WHERE UsedCount<MaxRedeems`（并发恰 N 次成功，耗尽后返回 null）+ `PeekAsync` 耗尽判据 + `CleanupExpiredAsync` 判据含耗尽（过期 OR 耗尽统一清理）；xCodeGen 重生成实体 .g.cs（DTO/Conditions/DataService）；测试 35 全绿（+5：守卫/多次消费有界/默认单次/错误核销人不烧槽位/耗尽清理）+ Federation 87 全绿 + slnx 0 错误 |
| V0.3.1（2026-10-16） | **拆分命名 ADR109 D4 删旧过渡（用户裁定：项目组已适配，零兼容层）**：旧 `IAccessCodeService`/`AccessCodeIssueRequest`/`AccessCodeEntity`/`AccessCodeService` + 生成物 + `AccessCodeExpirationSeconds`/`AccessCodeRetentionDays` 配置键**全部删除**——生产契约固定为面① `ISealedTicketService<T>`（`SealedTicketService<T>` 表 `TKWF_SealedTicket`）+ 面② `IAuthorizationCodeService`（`AuthorizationCodeService` 表 `TKWF_AuthorizationCode`）；死配置 `AuthorizationCodeEndpointBaseUrl`/`TestAuthorizationCodeEndpointEnabled`（面② 预留端点从未实现，测试端点实际走 Federation）删除；门面注册收敛（删过渡适配器注册，P2 单一事实源）；测试 30 全绿 + slnx 0 错误 |
| V0.3.0（2026-10-16） | **拆分命名 ADR109 D4 Step 4 联动（并行任务收尾批次）**：微信图文事件链路 + 测试端点迁移面① SealedTicket（`v0.3.0/v0.8.0` 联动 tag）；随后 v0.3.1 落地删旧过渡 |
| V0.2.2（2026-10-14，已发布 v0.2.2） | **SsoClient 注册契约缺口修复（方案①——框架组转达，OAuth 动态注册 RFC 7591 §4.3）**：`RegisterAsync` 返回类型 `SsoClientInfo` → `SsoClientRegistrationResult`（`AppId` + **一次性明文 `ClientSecret`** + `Info` 脱敏快照）——动态注册子应用注册时即拿 secret，兑现身份链路（identity/claim）打通；**安全**：明文仅注册响应返回一次、服务端只存 AES-GCM 密文、**不提供恢复接口**（防 appId 枚举）；契约包 `ISsoClientQueryService`/`SsoClientInfo` 零变更（L2 面零破坏）；测试补注册响应 secret 断言（非空 + 可过校验 + 明文≠密文）+ README/使用指南同步 |
| V0.2.0（2026-10-11） | **契约包演进（v4.10.71 批次发布链联动）**：`ISsoClientQueryService` 应用目录查询契约入 Abstractions（`GetInfoAsync`/`ValidateClientCredentialAsync`/`IsOriginAllowedAsync`）+ `ISsoChannel` 面记录补齐——注册查询面与通道契约面过渡期形态（I2-1 后 `ISsoChannel` 迁 FA） |
| V0.1.0（2026-10-09，已发布 v0.1.0） | **TrustCenter 信任内核（自 Federation 剥离，Phase 1-4）**：项目/命名空间/MinVerTagPrefix（`TrustCenter/v`）确立；`SsoClientEntity`（应用注册——origin 白名单 + scope + AES-GCM credential + per-channel HMAC）/ `Token2Service`（手写 ES256 独立密钥域 + kid 轮换 + JWKS + `DevKeyCache<EcKeySet>`）/ `AccessCodeEntity` + `AccessCodeService`（联邦授权码 Issue/Consume + **安全数据投递增强** Payload + ExpectedClaimant + Issue/Peek/Redeem + CleanupExpiredAsync）/ `TrustCenterExtensionInitializer`（AddConstructibleService 三门面 + keyed `ISymmetricKeyProvider` + DevKeyCache + 生产 fail-fast 预检）；`TrustCenter.Abstractions` 契约包（`ISsoChannel`/`IToken2Service`/`IAccessCodeService` + 不可变 DTO，零实体零 SG1）；编排面（SsoLogin/ISsoChannelFactory）与多通道设施归 Federation；25 测试用例 + 全量回归 0 失败（Phase 1-4 累计 1913 用例）。**✅ v4.10.70 适配（2026-10-10）**：CPM 4.10.69→4.10.70 lockstep + 删 `TrustCenterKeyProviderKeys` 过渡类 + 3 处代码点/5 处注释切 `SymmetricKeyProviderKeys.TrustCenter`（C11 第 5 扩展边界兑现，零行为差异）——统一发布待用户同意 |

<!-- EOF -->
