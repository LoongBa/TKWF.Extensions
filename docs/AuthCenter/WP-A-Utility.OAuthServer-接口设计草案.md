# WP-A `TKW.Framework.Utility.OAuthServer` 接口设计草案

> **状态**：📝 **草案（历史设计稿）— 已由框架 v4.10.243 实际交付落实（T1/T2/T3 已交付并本地部署；见 `../_TKWF/docs/02-迭代开发/V4/v4.10.243-AuthCenter标准协议内核与OP归属澄清-框架组回执.md`）**；实际实现与本稿差异以框架回执 §二.2 ★1-★5 与框架源码为准（内核同包 `TKWF.Utility`/`TKW.Framework.Utility.OAuthServer`；SPI 采纳 6/8 + 新增 `ITokenStateInspector`，不含 `ILoginInteractionCoordinator`/`IConsentService`；`SecretHash=sha256:<hex>` 单轮 SHA-256；`ISigningKeyRing`/`SigningKeyRing`+`FileSigningKeySource`；资源服务器 `IssuerJwksMap` + 可选 `IOAuthIssuerJwksResolver`；`RefreshTokenRecord.FamilyExpiresAt`；`IAuthorizationCodeStore.FindAsync`）；本稿保留作设计依据与差异对照，**不再作为待办实施蓝图**。
> **Oracle**：Auto-GLM53 PASS WITH CONDITIONS（2026-12-30，P1 七项全部 + 低成本 P2 采纳；见文末变更记录）。
> **日期**：2026-12-30｜**发起**：扩展模块组｜**性质**：接口设计草案（供框架组回执对齐与 WP-A 实施前参照；**未落代码、未排期、不构成对消费方或框架组的 API 承诺**）
> **前置门禁**：框架转达 [`转达-AuthCenter标准协议内核与OP归属澄清-请框架组实施.md`](../../../_TKWF/docs/03_扩展模块/转达/转达-AuthCenter标准协议内核与OP归属澄清-请框架组实施.md)（T1 归属澄清 + T2 内核/KeyRing 排期 + T3 per-issuer JWKS）**回执前 WP-A 不启动实现**；本草案仅为「回执前允许先写接口设计草案」的产物，落盘后按 `Agents_TKWF_Ext.md` §3 迭代流程转开发方案 + Oracle 评审。
> **依据**：[`AuthCenter可替换性与标准协议支持-需求分析与设计结论-2026-12-30.md`](../AuthCenter可替换性与标准协议支持-需求分析与设计结论-2026-12-30.md) §3.2–§3.4 / §4.2 / §五 WP-A / §六 D2；[`ADR-AuthCenter-OIDC标准协议与可替换性目标架构`](../ADR/ADR-AuthCenter-OIDC标准协议与可替换性目标架构.md) §5.1-2/3、§5.2；[`v0.25.0-接入治理与开发者复用面-开发方案`](../v0.25.0-接入治理与开发者复用面-开发方案.md)（已实施边界：第 1 批只落治理与开发者复用面，标准端点未实现）
> **对称参照**：框架 `TKW.Framework.Utility.OAuthClient`（`_TKWF/_Framework/Utility/OAuthClient/`，`Pkce`/`StateGenerator`/`IdTokenDecoder`/`JwksManager`/`OidcDiscoveryClient`/`OidcDiscoveryResult`/`OAuthProtocolException`/`OAuthTokenResponse`）；资源服务器 `_TKWF/_Domain.Infrastructure/Web/OAuth/OAuthResourceServerOptions.cs`

---
## 一、定位与边界

| 维度 | 归属 | 说明 |
|---|---|---|
| **协议原语内核** | **框架** `TKW.Framework.Utility.OAuthServer` | **类型级纯 BCL 约束**（`Utility.OAuthClient` 先例；即「零框架依赖」口径）：内核**类型**只依赖 BCL（`System.Text.Json` / `System.Security.Cryptography`）与同包 `TKW.Framework.Utility.Cryptography` 原语，不引用 `Microsoft.Extensions.*` / `Microsoft.AspNetCore.*`，不做 DI 注册、不做持久化、不做 HTTP 映射、不含 UI；**不是包级零依赖**——`TKWF.Utility.csproj` 本身引用 Core/Localization（Q1 判定基准即此口径）——与 `Utility.OAuthClient`（客户端侧）**严格对称** |
| **Issuer SPI 接口** | **随内核发布**（同一命名空间/包内） | 纯 BCL 接口（类型级零框架依赖窄面）；**不放 `AuthCenter.Abstractions`**（否则 Federation / 其他 issuer 复用内核须依赖 AuthCenter 契约，反向耦合，评审 P1-3） |
| **端点装配** | **扩展（签发域）** | HTTP 路由/绑定/状态码/CORS/频控/审计/端点开关归扩展（AuthCenter `OnHostRoot()` 下的 `/auth/*`；Web 配置只控暴露面，P13） |
| **签发域** | **扩展（AuthCenter 账号域）** | 账号/因素/凭据/客户端注册表/会话/授权/授权码与 refresh 存储/claims 映射的实现归 AuthCenter；未来 Federation token2 等其他 issuer 复用**同一内核 + 同一套 SPI**，差异只在签发域实例（issuer、client 注册、claims、KeyRing 实例），不平行维护两套协议实现 |
| **密钥签名持有** | **ISigningKeyRing（扩展/框架适配提供）** | 内核只消费 `kid → 签名句柄`；私钥不导出（见 §3.2） |

**内核不做的事**：不读配置、不订阅/推送安全事件（由扩展经 SecurityLog/AuditLogging 承接）、不限流（扩展用 RateLimiting）、不建表（存储全经 SPI）；不依赖任何扩展包。

---
## 二、目标 Profile 对应能力清单（OIDC/OAuth 2.1 Profile v1，仅协议内核视角）

| 能力 | 内核提供 | 关键约束 |
|---|---|---|
| Discovery 元数据 | `DiscoveryDocumentBuilder` | 完整字段（issuer/authorization/token/userinfo/jwks/revocation/introspection/end_session + `*_supported` 列表）；issuer 与发现地址**精确一致**；不伪造未实现端点（由配置注入，扩展只声明真实启用的） |
| JWKS / KeyRing | `JwksBuilder` + `ISigningKeyRing` | active/passive 轮换、kid 路由、不重启生效；重复/空 kid 与加载失败 **fail-loud**；`use=sig`、仅公开部分（`n/e` 或 `crv/x/y`） |
| 授权请求校验 | `AuthorizationRequestValidator` | `response_type=code`（其他 → `unsupported_response_type`）；PKCE S256（公共客户端强制 / 机密客户端按 `RequirePkce`（默认 true））、`state`、`nonce`、`redirect_uri` **精确匹配**（per-client）、`scope` ⊆ client 允许集；先经 `IOAuthClientRegistry.FindAsync` 查 client（异步统一签名 `ValidateAsync`）；失败返回标准错误（含 `state`）；**`redirect_uri` 缺失/失配 → `RedirectAllowed=false`（错误码 `invalid_request`，不得回跳错误码；扩展渲染错误页并记录）** |
| 授权码 | `AuthorizationCodeHandler` | 高熵随机、哈希落库、一次性 CAS 消费（结构化结果，消除 null/耗尽二义）、短 TTL、绑定 client+redirect_uri+PKCE+subject+session+nonce；**nonce 只存于授权码记录、兑换时由记录恢复，不接受 token 请求上下文注入** |
| Token（授权码 / 刷新 / 客户端凭证） | `TokenIssuer` | `authorization_code` / `refresh_token` / `client_credentials`；refresh **rotation + reuse detection**（已消费→reuse→整族吊销；已撤销→直接 `invalid_grant`）；refresh `scope` 只可收窄不可扩大；refresh 的 session 由 refresh 记录恢复（不接受请求上下文注入）；标准错误 `invalid_grant`/`invalid_client`/`invalid_scope`/`temporarily_unavailable` |
| ID Token / Access JWT | `IdTokenIssuer` / `AccessTokenIssuer` | 头部 `kid`+`alg`（白名单 RS256 起步，ES256/PS256 可配；**ES256 签名输出 JWS 原始 64 字节 R‖S，非 DER**）；ID Token `iss/aud/sub/exp/iat/auth_time/nonce/at_hash/sid/azp` 等；Access JWT `iss/aud/sub/exp/iat/nbf/jti/scope/azp/client_id/sid`（RFC 9068 形状，`typ=at+jwt` 可配） |
| 客户端认证 | `OAuthClientAuthenticator` | `client_secret_basic` / `client_secret_post`；**secret 由服务端生成高熵随机值 → 单轮 SHA-256（或 HMAC-SHA256）常量时间比对**；**不使用 `PasswordHasher`/PBKDF2/Argon2id 慢哈希**（防 token 端点高频校验 DoS 放大；慢哈希仅用于用户口令）；basic 按 RFC 6749 §2.3.1 解码；认证方法为集合；多方法同时出现/方法不支持 → `invalid_client` / `unsupported_token_endpoint_auth_method`；`private_key_jwt` 不预留（见 Q7） |
| UserInfo / Introspect（RFC 7662） | `UserInfoHandler` / `IntrospectionHandler` | UserInfo：Bearer access token（RFC 6750 解析）、按 `scope` 裁 claims、`sub` 与 ID Token 一致、失败 `WWW-Authenticate: Bearer`；Introspect：client 认证 + `active:true/false`——状态由 `ITokenStateInspector`（过期/撤销/黑名单/TokenVersion）+ `ISessionStore`（sid 会话状态）+ `IRefreshTokenStore`（refresh 记录状态）联合判定；只回必要字段（`active/scope/client_id/sub/iss/aud/exp/iat/jti/token_type`） |
| Revoke（RFC 7009）/ EndSession | `RevocationHandler` / `EndSessionHandler` | Revoke：client 认证 + 按 client 归属校验；access JWT 撤销经 `ITokenStateInspector.RevokeAsync` 记 jti 撤销、refresh 经 `IRefreshTokenStore` 吊销；未知/已失效 token 仍 200；EndSession：`id_token_hint` 解析（校验 iss/aud/exp）+ `post_logout_redirect_uri` 白名单 + 可选 `state`，返回回跳 URL 或 `invalid_request` |
| 标准错误 | `OAuthError` / `OAuthErrorFactory` / `OAuthErrorCodes` | `{error, error_description, state?}`；错误码含 `invalid_request`/`invalid_client`/`invalid_grant`/`unauthorized_client`/`unsupported_grant_type`/`unsupported_response_type`/`invalid_scope`/`access_denied`/`server_error`/`temporarily_unavailable`/`unsupported_token_endpoint_auth_method`；**无 `invalid_redirect_uri`**（redirect 失配不回跳错误码）；令牌端点 401 错误响应按 **RFC 6749 §5.2**（`WWW-Authenticate: Basic` 仅 basic 认证失败场景）；**RFC 6750 `WWW-Authenticate: Bearer realm=..., error=..., error_description=..., scope=...` 仅用于 UserInfo/受保护资源**；协议违背 fail-fast（抛 `OAuthProtocolException`，错误码命名与 OAuthClient 对齐） |
| 时钟偏差 / claims 映射 | `OAuthServerOptions.ClockSkew`、`IOidcUserClaimsProvider` + scope→claims 映射 | 验 `exp/nbf/iat` 与签发时间基准统一；**claims 保留名常量表 `OidcClaimNames`**（`iss/sub/aud/exp/iat/nbf/jti/auth_time/nonce/at_hash/sid/azp/scope/client_id`），provider 返回保留名一律 fail-loud 不可覆盖 |

---
## 三、接口草图（签名级，非最终实现）

### 3.1 命名空间与包组织（建议）

单包 `TKWF.Utility` 内新命名空间（与 `TKW.Framework.Utility.OAuthClient` 对称、同包 internal 复用 base64url/`Pkce`/`ToBase64Url`/哈希原语可行——**Q1 同包确认**；「零框架依赖」是**类型级纯 BCL 约束**，`TKWF.Utility.csproj` 引 Core/Localization，不要求包级零依赖）：

```
TKW.Framework.Utility.OAuthServer             // 原语入口、错误、选项、模型（record）
TKW.Framework.Utility.OAuthServer.KeyRing     // ISigningKeyRing + 公钥/JWK 描述
TKW.Framework.Utility.OAuthServer.Spi         // Issuer SPI（ClientRegistry/Claims/Stores/Login/Consent）
```
（若框架组倾向独立包 `TKWF.Utility.OAuthServer`，SPI 命名空间不变；见 §六 Q1。）

### 3.2 `ISigningKeyRing`（不复用 `ISymmetricKeyProvider`）

```csharp
public enum SigningKeyState { Active, Passive, Retired }   // Active=签发当前默认；Passive=仍公开可验签；Retired=待摘除
public sealed record JwkPublicKey(
    string Kid, string Algorithm, string Kty, string Use,     // Use = "sig"（固定）
    string? N = null, string? E = null,                       // RSA（RS256/PS256）
    string? Crv = null, string? X = null, string? Y = null);  // EC（ES256，P-256）
public sealed record SigningKeyInfo(
    string Kid, string Algorithm, SigningKeyState State,
    DateTimeOffset? NotBefore, DateTimeOffset? RetireAfter, JwkPublicKey PublicJwk);
/// 签名句柄：只暴露签名函数与公钥描述——私钥永不导出（实现内部持 RSA/ECDsa）
public interface ISigningKeyHandle : IDisposable
{
    string Kid { get; }
    string Algorithm { get; }
    JwkPublicKey PublicJwk { get; }
/// 签名输出：RS256/PS256 为 JWS 签名原文；ES256 必须输出 JWS 原始 64 字节 R‖S（各 32B 大端定长拼接），**非 DER（ASN.1）编码**
    ValueTask<byte[]> SignAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default);
}
public interface ISigningKeyRing
{
    /// 全部可公开验证密钥（JWKS 载荷；Active + Passive，Retired 按 RetireAfter 退出）
    Task<IReadOnlyList<JwkPublicKey>> GetVerificationKeysAsync(CancellationToken ct = default);
    /// 用途：仅轮换工具/健康探针/密钥治理列出全部密钥元数据与状态（含 Retired/RetireAfter）；**不用于签发、不用于 JWKS 构建、不暴露私钥**
    Task<IReadOnlyList<SigningKeyInfo>> GetKeysAsync(CancellationToken ct = default);
    /// 取 active 签发句柄（preferredAlgorithm 为 null 时取默认 active；无 active/算法不支持 → 抛 SigningKeyRingException）
    Task<ISigningKeyHandle> GetActiveSigningKeyAsync(string? preferredAlgorithm = null, CancellationToken ct = default);
    Task<ISigningKeyHandle> GetSigningKeyAsync(string kid, CancellationToken ct = default); // kid 缺失 → fail-loud
}
```

- **轮换语义**：切换 active/passive 后**下一次调用即生效**（实现不得返回陈旧快照超过其自述刷新窗口）；Active 先升 Passive 再 Retired，`RetireAfter` 由配置/运维 runbook 控制；已签发 token 在 `RetireAfter` 前可验签。
- **fail-loud**：加载失败、重复 `kid`、空 `kid`、私钥与公钥不匹配、算法不白名单 → 抛 `SigningKeyRingException`（具体码：`signing_key_load_failed` / `duplicate_kid` / `invalid_key_material` / `signing_key_not_found` / `no_active_key`）；初始化期错误由扩展接线处 fail-fast（对齐 `AC-DIAG-003`）。
- **不复用 `ISymmetricKeyProvider`**：后者只做对称 at-rest 加密（AES-GCM/file/keyed），无 kid、无 active/passive 轮换、无公钥导出与签名语义，职责不同（设计结论 §3.5.2）。
- **密钥源可插拔**：环实现可由文件/DB/KMS/HSM 适配；内核只依赖上述接口（适配器不属本草案默认交付，KMS 适配位见 §六 Q4）。

### 3.3 客户端注册表 SPI

```csharp
public enum OAuthClientType { Confidential, Public }
public enum OAuthClientAuthMethod { ClientSecretBasic, ClientSecretPost, None /* public */ }
/// secret 规则（对上游设计的收窄/优化偏差，见本节末）：服务端生成高熵随机 secret（≥256 bit 熵）→ 单轮 SHA-256（或带服务端密钥的 HMAC-SHA256）摘要落库；
/// 校验用 CryptographicOperations.FixedTimeEquals 常量时间比对。**不使用 PasswordHasher / PBKDF2 / Argon2id 慢哈希**（防 token/introspect/revoke 高频校验处 DoS 放大；慢哈希仅用于用户口令）。
public sealed record OAuthClientCredential(
    IReadOnlyCollection<OAuthClientAuthMethod> Methods,   // 集合：规范允许多种认证方法；不可为空
    string? SecretHash = null);                           // 不落明文；无 secret（public）为 null
public interface IOAuthClient
{
    string ClientId { get; }
    OAuthClientType ClientType { get; }
    OAuthClientCredential Credential { get; }
    IReadOnlyCollection<Uri> RedirectUris { get; }            // 精确匹配（无通配/无前缀）
    IReadOnlyCollection<Uri> PostLogoutRedirectUris { get; }
    IReadOnlyCollection<string> GrantTypes { get; }           // authorization_code / refresh_token / client_credentials
    IReadOnlyCollection<string> Scopes { get; }
    IReadOnlyCollection<string> Audiences { get; }            // 集合：多资源方 audience；空集合回落签发域默认 audience
    bool RequirePkce { get; }                                 // 默认 true（机密客户端亦默认要求）
    bool IsEnabled { get; }
    bool Trusted { get; }                                     // first-party → 免 consent；第三方走 IConsentService
}
public interface IOAuthClientRegistry
{
    Task<IOAuthClient?> FindAsync(string clientId, CancellationToken ct = default); // 未找到/停用 → null（内核映射 invalid_client）
}
```

- **client 结构与启动校验（fail-fast）**：`Public` 客户端必须仅 `Methods=[None]` 且 `SecretHash == null`（**public client 带 secret → fail-fast**）；`None` 不可用于 `Confidential`；`ClientSecretBasic/Post` 必须有非空 `SecretHash`；`Methods` 为空非法；`RequirePkce` 缺省/默认 `true`（public client 恒强制）。校验在扩展把注册表接入时 fail-fast，不在请求期静默降级。
- **对上游设计的收窄/优化偏差（显式记录）**：设计结论 §3.4(5) 与 §3.5 原许可「客户端 secret 哈希（`PasswordHasher` 或 PBKDF2/Argon2id）或密文（`ICredentialProtector`/`ISymmetricKeyProvider`）」；本草案**推翻「PasswordHasher 慢哈希」**，收窄为「**服务端生成高熵随机 secret → 单轮 SHA-256 / HMAC-SHA256 常量时间比对**」：client secret 非低熵用户口令、可由服务端保证足够熵，慢哈希会在令牌端点高频校验处造成 DoS 放大；不以可逆密文作为默认（若个别场景需可逆须单独说明理由）。此偏差供框架组回执与需求分析 §3.4(5) 同步修订时确认。
- **Q7 撤回预留**：v1 **不预留** `private_key_jwt`——删除 `PrivateKeyJwt` 枚举位与 `JwkThumbprints` 字段（P9/P11 YAGNI；内部测试期断代，后续需要时加回零成本）。

### 3.4 用户 claims SPI

```csharp
public interface IOidcUserClaimsProvider
{
    /// ID Token 附加 claims（provider 只回非标准/扩展 claims；标准 claims 由内核组装且不可覆盖）
    Task<IReadOnlyDictionary<string, object?>> GetIdTokenClaimsAsync(string subject, IReadOnlyCollection<string> grantedScopes, CancellationToken ct = default);
    /// UserInfo 载荷（按 scope 裁剪；内核保证 sub 存在且与 ID Token 一致）
    Task<IReadOnlyDictionary<string, object?>> GetUserInfoClaimsAsync(string subject, IReadOnlyCollection<string> grantedScopes, CancellationToken ct = default);
    /// scope → claim 映射声明（用于 Discovery `claims_supported` 与裁剪；可返回空字典使用内核默认）
    IReadOnlyDictionary<string, IReadOnlyCollection<string>> GetScopeClaimMapping();
}
/// 标准 claims 保留名常量表（单一事实源）：provider 返回的同名 key 一律 fail-loud，不得覆盖内核组装值
public static class OidcClaimNames
{
    public const string Iss = "iss"; public const string Sub = "sub"; public const string Aud = "aud";
    public const string Exp = "exp"; public const string Iat = "iat"; public const string Nbf = "nbf";
    public const string Jti = "jti"; public const string AuthTime = "auth_time"; public const string Nonce = "nonce";
    public const string AtHash = "at_hash"; public const string Sid = "sid"; public const string Azp = "azp";
    public const string Scope = "scope"; public const string ClientId = "client_id";
}
```

### 3.5 存储与交互 SPI

```csharp
public sealed record AuthorizationCodeRecord(string CodeHash, string ClientId, string Subject, string RedirectUri,
    string? Scope, string? Nonce, string? CodeChallenge, string? CodeChallengeMethod, string? SessionId,
    DateTimeOffset AuthTime, IReadOnlyCollection<string> Amr, string? Acr, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);
public enum AuthorizationCodeConsumeFailure { None, NotFound, Expired, AlreadyConsumed }
/// 一次性 CAS 消费的结构化结果（消除 null/耗尽二义）：仅 Consumed=true 时携带唯一胜出记录
public sealed record AuthorizationCodeConsumption(bool Consumed, AuthorizationCodeRecord? Record,
    AuthorizationCodeConsumeFailure Failure = AuthorizationCodeConsumeFailure.None);
public interface IAuthorizationCodeStore
{
    Task StoreAsync(AuthorizationCodeRecord record, CancellationToken ct = default);
    /// 一次性原子 CAS 消费：成功 → Consumed=true + Record；已消费/过期/不存在 → 结构化 Failure（实现必须原子）
    Task<AuthorizationCodeConsumption> TryConsumeAsync(string codeHash, CancellationToken ct = default);
    Task RevokeBySubjectAsync(string subject, string clientId, CancellationToken ct = default);
}
public enum RefreshTokenRevokedReason { ReuseDetected, FamilyRevoked, RevokedByClient, SessionTerminated, SubjectDisabled }
public sealed record RefreshTokenRecord(string TokenHash, string FamilyId, string ClientId, string Subject,
    string? Scope, string? SessionId, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt,
    DateTimeOffset? ConsumedAt, string? ReplacedByHash,
    DateTimeOffset? RevokedAt = null, RefreshTokenRevokedReason? RevokedReason = null);
/// refresh 记录状态判定（区分「已消费→reuse」与「已撤销→invalid_grant」）：
/// - RevokedAt != null → `invalid_grant`（**不触发 reuse 告警/重复吊销族**）
/// - ConsumedAt != null 且 RevokedAt == null → **reuse detected**：`RevokeFamilyAsync(familyId, ReuseDetected)` 整族吊销 + `invalid_grant` + `ReuseDetected=true`
/// - ExpiresAt <= now → `invalid_grant`
public enum RefreshTokenRotationConflict { None, NotFound, AlreadyConsumed, Revoked, Expired }
public sealed record RefreshTokenRotationOutcome(bool Succeeded, RefreshTokenRecord? Replacement,
    RefreshTokenRotationConflict Conflict = RefreshTokenRotationConflict.None);
public interface IRefreshTokenStore
{
    Task StoreAsync(RefreshTokenRecord record, CancellationToken ct = default);
    Task<RefreshTokenRecord?> FindAsync(string tokenHash, CancellationToken ct = default);
    /// rotation CAS：原子消费旧记录（写 ConsumedAt/ReplacedByHash）并写新记录；已并发消费/已撤销/过期 → 结构化冲突
    Task<RefreshTokenRotationOutcome> TryRotateAsync(RefreshTokenRecord consumed, RefreshTokenRecord replacement, CancellationToken ct = default);
    Task RevokeFamilyAsync(string familyId, RefreshTokenRevokedReason reason, CancellationToken ct = default);
    Task RevokeBySubjectAsync(string subject, string? clientId, CancellationToken ct = default);
}
public sealed record OidcSession(string SessionId, string Subject, DateTimeOffset AuthTime,
    IReadOnlyCollection<string> Amr, string? Acr, DateTimeOffset LastSeenUtc);
public interface ISessionStore
{
    Task<OidcSession?> FindAsync(string sessionId, CancellationToken ct = default);
    Task SaveAsync(OidcSession session, CancellationToken ct = default);
    Task TouchAsync(string sessionId, DateTimeOffset lastSeenUtc, CancellationToken ct = default);
    Task DeleteAsync(string sessionId, CancellationToken ct = default);
    Task DeleteBySubjectAsync(string subject, CancellationToken ct = default);   // 全端登出 / 停用 / 撤销
}
/// Token 状态查询/撤销 SPI（使 `active:false` 与 access token 撤销可实现）：
/// - 查询维度：过期、撤销、黑名单、TokenVersion、会话状态；实现可读本域实体，内核不关心存储形态
/// - 与 IRefreshTokenStore 关系：refresh token 权威状态 = refresh 记录（ExpiresAt/ConsumedAt/RevokedAt），本 SPI 不重复存 refresh 状态
/// - 与 ISessionStore 关系：sid 生命周期单源 = ISessionStore；内核在 token/记录含 sid 时同时查 `FindAsync(sid)`（缺失/失效 → inactive）；两处语义分离、不得双源冲突
/// - v1 边界：access JWT 资源侧默认本地验签不逐请求查本 SPI；在线检查（Introspect/Revoke/UserInfo/token 端点）经本 SPI
public sealed record TokenInspectionQuery(string? Jti, string? TokenHash, string? ClientId, string? Subject,
    string? SessionId, string? TokenVersion, bool IsRefreshToken);
/// InactiveReasons 取值：`expired` / `revoked` / `blacklisted` / `token_version_stale` / `session_terminated` / `not_found`
public sealed record TokenInspectionResult(bool Active, IReadOnlyCollection<string> InactiveReasons);
public interface ITokenStateInspector
{
    Task<TokenInspectionResult> InspectAsync(TokenInspectionQuery query, CancellationToken ct = default);
    /// access JWT 按 jti 撤销（RevocationHandler 用；撤销记录至少保留至该 token exp）
    Task RevokeAsync(string jti, DateTimeOffset expiresAt, string? reason = null, CancellationToken ct = default);
}
/// 登录交互协调（D3）：auth_request 句柄一次性、短 TTL、绑定 client+redirect+state+nonce+PKCE
public interface ILoginInteractionCoordinator
{
    Task<LoginInteractionHandle> BeginAsync(AuthorizationRequest pending, CancellationToken ct = default);
    Task<LoginInteractionResult> TryCompleteAsync(string handle, CancellationToken ct = default); // 一次性消费；过期/重放 → 失败
}
/// 可选（trusted client 可免；v1 最小实现）
public interface IConsentService
{
    Task<ConsentDecision> CheckAsync(string subject, string clientId, IReadOnlyCollection<string> requestedScopes, CancellationToken ct = default);
    Task GrantAsync(string subject, string clientId, IReadOnlyCollection<string> grantedScopes, CancellationToken ct = default);
}
```

### 3.6 原语入口与模型（签名级）

```csharp
public sealed class OAuthServerOptions
{
    public required Uri Issuer { get; init; }              // 精确一致（末尾斜杠按 RFC 8414 §3 语义规整并在构建校验）
    public TimeSpan ClockSkew { get; init; } = TimeSpan.FromSeconds(30);
    public IReadOnlyCollection<string> SigningAlgorithms { get; init; } = new[] { "RS256" };
    public TimeSpan AuthorizationCodeLifetime { get; init; } = TimeSpan.FromMinutes(2);   // 同类：AccessTokenLifetime(15m) / RefreshTokenLifetime(14d) / IdTokenLifetime(15m)
}
// —— 授权请求 ——
public sealed record AuthorizationRequest(string ClientId, string RedirectUri, string ResponseType, string? Scope, string? State,
    string? Nonce, string? CodeChallenge, string? CodeChallengeMethod, string? Prompt = null, int? MaxAge = null,
    string? LoginHint = null, string? AcrValues = null);
public sealed record AuthorizationRequestValidationResult(bool IsValid, IOAuthClient? Client, OAuthError? Error, string? State,
    bool RedirectAllowed /* false → 扩展直接渲染错误页并记录，禁止回跳 */);
public static class AuthorizationRequestValidator
{
    /// 异步统一签名，与 `IOAuthClientRegistry.FindAsync` 一致；不提供「先同步查 client」的双签名（避免签名分叉）
    public static Task<AuthorizationRequestValidationResult> ValidateAsync(AuthorizationRequest request, IOAuthClientRegistry registry,
        OAuthServerOptions options, CancellationToken ct = default);
}
// —— 授权码 ——
public sealed record AuthorizationCodeIssueRequest(string ClientId, string Subject, string RedirectUri, string? Scope,
    string? Nonce, string? CodeChallenge, string? CodeChallengeMethod, string? SessionId,
    DateTimeOffset AuthTime, IReadOnlyCollection<string> Amr, string? Acr);
public sealed record AuthorizationCodeIssueResult(string Code /* 仅本次返回明文 */, DateTimeOffset ExpiresAt);
public sealed record AuthorizationCodeRedemptionRequest(string Code, string ClientId, string RedirectUri, string? CodeVerifier);
public sealed record AuthorizationCodeRedemption(bool IsValid, string? Subject, string? Scope, string? Nonce,
    string? SessionId, DateTimeOffset AuthTime, IReadOnlyCollection<string> Amr, string? Acr, OAuthError? Error);
public sealed class AuthorizationCodeHandler(IAuthorizationCodeStore store, OAuthServerOptions options)
{
    public Task<AuthorizationCodeIssueResult> IssueAsync(AuthorizationCodeIssueRequest request, CancellationToken ct = default);
    public Task<AuthorizationCodeRedemption> RedeemAsync(AuthorizationCodeRedemptionRequest request, CancellationToken ct = default);
}
// —— Token 端点 ——
/// 调用方 token 请求上下文：**不含 nonce / sessionId**——nonce 只能从授权码记录恢复，refresh 的 session 由 refresh 记录恢复；
/// 禁止调用方注入（防 ID Token nonce 伪造与会话错绑）
public sealed record TokenRequestContext(string GrantType, IOAuthClient Client, string? Code, string? RedirectUri,
    string? CodeVerifier, string? RefreshToken, string? Scope);
public sealed record ServerTokenResponse(string AccessToken, string TokenType /* "Bearer" */, int ExpiresIn,
    string? RefreshToken = null, string? IdToken = null, string? Scope = null);
public sealed record TokenIssuanceResult(ServerTokenResponse? Response, OAuthError? Error, bool ReuseDetected = false);
public sealed class TokenIssuer(ISigningKeyRing keyRing, IOidcUserClaimsProvider claims,
    IRefreshTokenStore refreshStore, ITokenStateInspector tokenStates, ISessionStore sessions,
    AuthorizationCodeHandler codes, OAuthServerOptions options)
{
    public Task<TokenIssuanceResult> IssueAsync(TokenRequestContext context, CancellationToken ct = default);
}
// 内部组件（签名略）：IdTokenIssuer / AccessTokenIssuer（JWT 头 kid+alg、claims 组装、at_hash）= IdTokenIssuer/AccessTokenIssuer；RefreshRotationService（轮换 + 重用检测 + scope 收窄校验）
// —— 其它端点处理器（构造依赖补齐） ——
public static class DiscoveryDocumentBuilder { public static JsonElement Build(DiscoveryConfiguration config); }
public static class JwksBuilder { public static JsonElement Build(IReadOnlyList<JwkPublicKey> keys); }
public sealed class UserInfoHandler(ISigningKeyRing keyRing, IOidcUserClaimsProvider claims,
    ITokenStateInspector tokenStates, ISessionStore sessions, OAuthServerOptions options)
{ public Task<UserInfoOutcome> HandleAsync(string? bearerAccessToken, CancellationToken ct = default); }
public sealed class IntrospectionHandler(ISigningKeyRing keyRing, IRefreshTokenStore refreshStore,
    ITokenStateInspector tokenStates, ISessionStore sessions, OAuthServerOptions options)
{ public Task<IntrospectionOutcome> HandleAsync(IntrospectionRequest request, IOAuthClient client, CancellationToken ct = default); }
public sealed class RevocationHandler(ISigningKeyRing keyRing, IRefreshTokenStore refreshStore,
    ITokenStateInspector tokenStates, OAuthServerOptions options)
{ public Task<RevocationOutcome> HandleAsync(RevocationRequest request, IOAuthClient client, CancellationToken ct = default); }
public sealed class EndSessionHandler(ISigningKeyRing keyRing, IOAuthClientRegistry clients,
    ISessionStore sessions, OAuthServerOptions options)
{ public Task<EndSessionOutcome> HandleAsync(EndSessionRequest request, CancellationToken ct = default); }
/// 客户端认证（client_secret_basic / client_secret_post；basic 按 RFC 6749 §2.3.1：client_id/secret 先 application/x-www-form-urlencoded 解码，
/// 同时出现 basic 与 post → invalid_client；方法不支持或 public 用 secret 认证 → unsupported_token_endpoint_auth_method / invalid_client）
/// ClientAuthenticationOutcome：成功 = (Client, Method) 或 public 无认证；失败 = OAuthError（invalid_client / unsupported_token_endpoint_auth_method）
public static class OAuthClientAuthenticator
{
    public static Task<ClientAuthenticationOutcome> AuthenticateAsync(ClientAuthenticationRequest request, IOAuthClientRegistry registry, CancellationToken ct = default);
}

/// 错误工厂 / 常量（InvalidRequest/InvalidClient/InvalidGrant/UnauthorizedClient/UnsupportedGrantType/UnsupportedResponseType/InvalidScope/AccessDenied/ServerError/TemporarilyUnavailable/UnsupportedTokenEndpointAuthMethod；
/// 注：不再有 invalid_redirect_uri）
public sealed record OAuthError(string Error, string? ErrorDescription = null, string? State = null);
public static class OAuthErrorFactory
{
    public static OAuthError InvalidRequest(string? description = null, string? state = null);
    public static OAuthError InvalidClient(string? description = null);          public static OAuthError InvalidGrant(string? description = null);
    public static OAuthError UnauthorizedClient(string? description = null);     public static OAuthError UnsupportedGrantType(string? description = null);
    public static OAuthError UnsupportedResponseType(string? description = null, string? state = null);
    public static OAuthError InvalidScope(string? description = null);           public static OAuthError AccessDenied(string? description = null, string? state = null);
    public static OAuthError TemporarilyUnavailable(string? description = null);  public static OAuthError UnsupportedTokenEndpointAuthMethod(string? description = null);
    public static OAuthError ServerError(string? description = null);
    /// RFC 6750 资源服务器头（UserInfo/受保护资源用；令牌端点 401 错误响应按 RFC 6749 §5.2 JSON，basic 失败用 `WWW-Authenticate: Basic`）
    public static string BuildWwwAuthenticateBearer(string? realm, OAuthError? error = null, string? scope = null);
}
```

> 说明：`*Outcome` / `*Result` / `*Handle` 等结果类型（`UserInfoOutcome`/`IntrospectionOutcome`/`EndSessionOutcome`/`AuthorizationCodeConsumption`/`LoginInteractionHandle`/`ConsentDecision`/`DiscoveryConfiguration`/`SigningKeyRingException`）统一形态为「成功载荷（标准字段）+ 可空 `OAuthError`」；**CAS/认证/轮换结果已结构化定死**——`AuthorizationCodeConsumption` / `RefreshTokenRotationOutcome` / `ClientAuthenticationOutcome` 均以结构化结果（成功载荷 + 失败原因枚举/错误），不使用 null 或耗尽标志二义；异常类携 `ErrorCode`（对齐 `OAuthProtocolException` 风格）。

**明确复用点（不重复实现）**：

| 复用 | 来源 | 用法 |
|---|---|---|
| `Pkce.CreateS256Challenge` / `Pkce.CreateVerifier` / `ToBase64Url`（同包 internal，Q1 已确认） | `Utility.OAuthClient` | 授权时校验 S256（算 challenge 后 `CryptographicOperations.FixedTimeEquals` 比对）；内核生成 verifier 仅测试/工具用；同包 internal 复用可行 |
| `StateGenerator.Generate` | `Utility.OAuthClient` | `at+jwt`/`jti` 等需要 CSPRNG 随机量处（禁 Guid/时间戳） |
| `IdTokenDecoder` / `IdTokenValidationParameters` | `Utility.OAuthClient` | 服务端侧反解 `id_token_hint` 校验语义对齐 + 自检/互操作测试验签 |
| `OidcDiscoveryResult` | `Utility.OAuthClient` | Discovery 模型形状对照（客户端消费侧结构）；服务端产物以 `DiscoveryConfiguration → JsonElement` 构建，字段命名与之一致 |
| `OAuthProtocolException` | `Utility.OAuthClient` | 内核协议违背 fail-fast 统一异常；错误码命名与客户端侧同体系（`invalid_grant` 等 RFC 码） |
| `HashUtil` / BCL `SHA256` | `Utility.Cryptography` / BCL | **client secret：单轮 SHA-256 或 HMAC-SHA256 常量时间比对（不用 `PasswordHasher`/PBKDF2 慢哈希，见 §3.3 偏差说明）**；授权码/refresh 哈希（SHA-256 + 高熵随机） |
| `JwksManager` | `Utility.OAuthClient` | 不属内核依赖；供 WP-B 互操作测试与资源服务器侧使用 |

**新增（内核侧确实缺失）**：Discovery 构建器、JWKS 构建器、授权请求校验、授权码/refresh/会话/Token 状态 SPI（`ITokenStateInspector`）与一次性 CAS 语义、token/ID Token 签发与 claims 组装、client 认证、UserInfo/Introspect/Revoke/EndSession 处理器、标准错误与 RFC 6750 头、`ISigningKeyRing`/签名句柄。

---
## 四、框架配套扩展草案（资源服务器 per-issuer JWKS）

### 4.1 `OAuthResourceServerOptions` per-issuer JWKS 路由（新增，单 issuer 零破坏）

现状：`TokenIssuers`（`OAuthResourceServerOptions.cs:30`）支持多 issuer，但 `JwksUri`（`:21`）与 `AutoDiscoverJwksUri`（`:47-48`）均单值 → silo 每租户独立 issuer 场景无法分别路由（框架转达 T3-a）。

建议形状（**配置绑定 POCO 保持纯数据，不放委托**）：

```csharp
// 新增（OAuthResourceServerOptions）
/// issuer（精确，或与 TokenIssuers 同形模板 `https://{tenant}.example.com/auth`）→ jwks_uri
public IReadOnlyDictionary<string, string>? IssuerJwksMap { get; set; }
```

- 解析顺序：匹配到的 issuer 在 `IssuerJwksMap` 命中 → 用该 `jwks_uri`；未命中且 `TokenIssuers` 为空（单 issuer）→ 回落既有 `JwksUri` / `AutoDiscoverJwksUri`（**行为完全不变**）；多 issuer 且未命中 → 启动期配置校验 fail-fast（新增诊断码，如 `rs_jwks_uri_unresolved_for_issuer`）。
- **`IssuerJwksMap` 与 `TokenIssuers` 双源风险收口（启动校验 fail-fast）**：`TokenIssuers` 非空时，`IssuerJwksMap` 键集须被 `TokenIssuers` 覆盖（精确值或同形模板一致，不得有 map 键与 `TokenIssuers` 不匹配/不可展开的项）且每个候选 issuer 均可解析 `jwks_uri`；`TokenIssuers` 为空（单 issuer）时 map 至多一项（或直接视为配置错误，视框架组形状而定）；任一不一致 → 启动 fail-fast（如诊断码 `rs_issuer_jwksmap_mismatch`），禁止运行期静默回落。若框架组倾向合并形状（单一 issuer→jwks_uri 映射取代双源），可优先采用。
- 可选高级形态（若框架组希望支持模板 issuer 动态派生）：注册 `IJwksUriResolver`（接口可来自 DI/`IServiceProvider`）优先于静态映射；`JwksManager` 缓存按 `jwks_uri + kid` 隔离（现键空间已是 uri 维度，需确认跨 issuer 复用时不会共享错误缓存项）。
- 归属与最终形态由框架组定（本草案只给需求与建议形状）。

### 4.2 复用 vs 新增边界（摘要；明细见 §3.6 复用表）

- **直接复用**：`Utility.OAuthClient` 原语（`Pkce`/`StateGenerator`/`IdTokenDecoder`/`OidcDiscoveryResult`/`OAuthProtocolException`/同包 internal base64url）；`Utility.Cryptography` 的 `HashUtil`/`RsaUtil`（哈希/签名原语复用；client secret 单轮 SHA-256/HMAC 校验不新建慢哈希）；`OAuthResourceServerWebExtension`（单 issuer 原样复用，仅扩 per-issuer JWKS）；`IProtocolEndpointBuilder.OnHostRoot()`（扩展端点载体）。
- **保留原职责（不挪作他用）**：`ISymmetricKeyProvider` / `ICredentialProtector`（对称 at-rest 加密，secret/敏感列）——**不**充当签名 KeyRing。
- **新增**：`Utility.OAuthServer` 内核 + Issuer SPI + `ISigningKeyRing`（本草案）。

---
## 五、非目标与验收

**非目标（本批不做）**：SAML 2.0 AS、Dynamic Client Registration（RFC 7591/7592）、PAR（RFC 9126）、DPoP（RFC 9449）、mTLS（RFC 8705）、Device Grant（RFC 8628）、CIBA、Token Exchange（RFC 8693，归 AuthCenter 签发域但属后续批次）、Back-Channel Logout、OpenID Federation、同意 UI 产品、账号数据模型 provider 抽象、客户端派生口令哈希（台账 B-013）、`private_key_jwt` 客户端认证（v1 不预留枚举位/凭据位，后续断代加回）。

**WP-A 验收（纯 BCL 单测/向量测试，无 DI/ASP.NET 宿主）**：

| # | 向量 | 断言要点 |
|---|---|---|
| 1 | Discovery 形状 / JWKS 轮换 | 字段完整、issuer 精确一致、`*_supported` 与启用能力一致、不输出未实现端点；active/passive 切换即时生效、retired 摘除、重复/空 kid、加载失败、kid 缺失 fail-loud、JWKS 无私有参数 |
| 2 | 授权请求校验 / 授权码 | 逐项错误码矩阵（`unsupported_response_type`/`invalid_request`/`invalid_scope`/`temporarily_unavailable`；**无 `invalid_redirect_uri`**）；redirect_uri 缺失/失配 → `RedirectAllowed=false`、`invalid_request` 不回跳错误码（扩展渲染错误页并记录）；PKCE 缺失按 client 类型/`RequirePkce`（默认 true）判定；授权码高熵、哈希存储、TTL、一次性 CAS（并发重放仅一次成功；结构化失败区分 NotFound/Expired/AlreadyConsumed）、client/redirect_uri/S256 verifier 绑定 |
| 3 | Token / Refresh 轮换重用 | 三种 grant 的响应字段与 JWT claims（`iss/aud/sub/exp/iat/nbf/jti/scope/azp/sid/nonce/at_hash/auth_time`）、`kid` 匹配、时钟偏差边界；**nonce 仅从授权码记录恢复（`TokenRequestContext` 无 nonce/sessionId 字段）；refresh 的 session 由 refresh 记录恢复**；轮换后旧 token 失效；已消费→reuse → 整族吊销 + `invalid_grant` + `ReuseDetected=true`；**已撤销（`RevokedAt`）→ 直接 `invalid_grant` 不误报 reuse**；过期 → `invalid_grant`；**refresh scope 收窄断言（请求扩大 → `invalid_scope`）**；ES256 签名为 64B R‖S（非 DER） |
| 4 | Client 认证 | basic（含 RFC 6749 §2.3.1 form-urlencoded 解码、禁止 basic+post 并用）/post 正确与错误；public client 无 secret、**public 带 secret 启动 fail-fast**；disabled client 拒绝；未支持认证方法 → `unsupported_token_endpoint_auth_method`；失败为 **RFC 6749 §5.2 令牌端点 401 错误响应**（JSON `{error:"invalid_client"}`，basic 场景 `WWW-Authenticate: Basic`）；`private_key_jwt` 不存在（无枚举位） |
| 5 | UserInfo / Introspect / Revoke / EndSession / 错误模型 | scope 裁剪与 `sub` 一致；`active` 判定（过期/撤销/黑名单/TokenVersion/会话失效，经 `ITokenStateInspector` + `ISessionStore` + `IRefreshTokenStore`）；Revoke access JWT 记 jti 撤销、refresh 按 client 归属校验；`post_logout_redirect_uri` 白名单与 `state` 回传；`{error, error_description, state?}` 形状；**RFC 6750 `WWW-Authenticate: Bearer` 仅 UserInfo/受保护资源，令牌端点 401 按 RFC 6749 §5.2**；协议违背统一 `OAuthProtocolException` |

**后续互操作验收（WP-B）**：真实框架 `OAuthClient` 端到端（`BuildAuthorizeUrl` → 扩展 `/authorize` → `ExchangeCodeAsync` → `ValidateIdTokenAsync` via JWKS → `FetchUserInfoAsync`）、`RequestClientCredentialsTokenAsync`、资源服务器 `OAuthResourceServerWebExtension` 验签（含 per-issuer JWKS）、撤销/内省一致性、CORS 预检。

---
## 六、待框架组确认的开放问题

| # | 问题 | 备选/建议 |
|---|---|---|
| Q1 | 内核落点：`TKWF.Utility` 包内新命名空间，还是独立包 `TKWF.Utility.OAuthServer`？ | 建议同包新命名空间（与 OAuthClient 对称；同包 internal 复用 `Pkce`/`ToBase64Url`/哈希原语可行——已确认）；「零框架依赖」按**类型级纯 BCL 约束**判定（`TKWF.Utility.csproj` 本身引 Core/Localization，非包级零依赖） |
| Q2 | Issuer SPI 是否随内核同版本发布？`ISigningKeyRing` 随内核还是独立小迭代？ | 建议 SPI 随内核同版本发布（避免内核与 SPI 版本错配/双源）；KeyRing 同随内核或紧随（T2-b/T2-c） |
| Q3 | 内核复用 `HashUtil`/BCL 哈希与 OAuthClient 内部原语（`Pkce`/base64url）是否可接受？是否需公开其可见性？ | 建议接受；同包直接 internal 复用，跨程序集则公开为公共原语；**client secret 不使用 `PasswordHasher`**（单轮 SHA-256/HMAC，见 §3.3 偏差） |
| Q4 | `ISigningKeyRing` 是否接受「句柄只暴露签名函数、不导出私钥」形态？KMS/HSM 适配位是否在 v1 就纳入接口（还是仅设计位）？ | 建议接受该形态（最利于 KMS/HSM）；v1 只交付文件/内存实现，KMS 位留接口 |
| Q5 | 资源服务器 per-issuer JWKS 形状：静态 `IssuerJwksMap` 足够，还是需 `IJwksUriResolver`（DI）支持模板 issuer 派生？ | 建议以静态映射为 v1、resolver 为可选；单 issuer 行为不变为硬约束；静态 map 与 `TokenIssuers` 启动一致校验 fail-fast（或合并形状） |
| Q6 | 版本线/排期：并入框架下一个小版本（4.10.x）还是单独迭代？是否需要本仓 CPM lockstep + `-local` Analyzer 包配合？ | 建议 **framework minor（非 patch）** 承载（新增公共命名空间/API 面）；按框架组排期，扩展侧回执后做 CPM lockstep |
| Q7 | `private_key_jwt` 预留粒度：仅枚举+凭据结构位（v1 返 `invalid_client`），还是纳入 v1？ | **已裁定（P9/P11 YAGNI）**：v1 不预留——删除 `PrivateKeyJwt` 枚举位与 `JwkThumbprints` 字段；内部测试期断代，后续需要时加回零成本 |

---
**变更记录**

| 日期 | 变更 |
|---|---|
| 2026-12-30 | 初版草案——WP-A `TKW.Framework.Utility.OAuthServer` 接口设计草案（定位/边界、Profile v1 能力清单、SPI 与原型签名草图和复用点、per-issuer JWKS 配套扩展、非目标与验收向量、开放问题）；**未实施、待框架回执、非承诺 API** |
| 2026-12-30 | **Oracle（Auto-GLM53）PASS WITH CONDITIONS 条件闭环**：**P1 七项**——① `TokenRequestContext` 删 `Nonce`/`SessionId`（nonce 仅由授权码记录恢复、refresh session 由 refresh 记录恢复，禁调用方注入防 nonce 伪造/会话错绑）；② 新增 `ITokenStateInspector`（`InspectAsync`+`RevokeAsync`，查过期/撤销/黑名单/TokenVersion/会话状态，写清与 `ISessionStore`/`IRefreshTokenStore` 关系与 v1 边界）；③ `AuthorizationRequestValidator.ValidateAsync` 异步统一签名（对齐 `IOAuthClientRegistry.FindAsync`，统一结果类型 `AuthorizationRequestValidationResult`）；④ 推翻「PasswordHasher 慢哈希」——client secret 改为服务端生成高熵随机 + **单轮 SHA-256/HMAC-SHA256 常量时间比对**（防 token 端点 DoS 放大；明记为对上游「哈希或密文」的收窄/优化偏差）；⑤ 错误码补 `unsupported_response_type`/`temporarily_unavailable`/`unsupported_token_endpoint_auth_method`、移除 `invalid_redirect_uri`（redirect 失配 `RedirectAllowed=false` 渲染错误页并记录）、令牌端点 401 更正为 RFC 6749 §5.2（RFC 6750 头仅资源侧）、验收向量同步；⑥「零框架依赖」明定为**类型级纯 BCL 约束**（OAuthClient 先例，`TKWF.Utility.csproj` 引 Core/Localization，非包级零依赖；Q1 基准）；⑦ `RefreshTokenRecord` 补 `RevokedAt`/`RevokedReason`（区分「已消费→reuse→吊销族」与「已撤销→invalid_grant」）。**P2 低成本采纳**——结构化 CAS 结果（`AuthorizationCodeConsumption`/`RefreshTokenRotationOutcome`/`ClientAuthenticationOutcome`）；`Methods`/`Audiences` 集合、`RequirePkce` 默认 true、public 带 secret fail-fast；`OidcClaimNames` 保留名常量表；ES256 64B R‖S（非 DER）；`GetKeysAsync` 用途；处理器构造依赖补齐；`IssuerJwksMap` 与 `TokenIssuers` 启动一致校验；basic RFC 6749 §2.3.1 解码与 refresh scope 收窄断言；Q7 撤回 `PrivateKeyJwt`/`JwkThumbprints` 预留；Q1/Q2/Q6 结论更新。**仍为草案/待框架回执/非承诺 API/未实施** |
