# ADR-AuthCenter-OIDC标准协议与可替换性目标架构

> **日期**：2026-12-30｜**阶段**：内部测试期（P11 断代优先，不留兼容垫片）｜**状态**：**活跃**（Oracle R1/R2（Auto-GLM53）**PASS WITH CONDITIONS 已闭环**；**第 1 批**（WP-F 接入治理 + WP-E 开发者复用面）实施中；**标准协议目标按 WP-A~WP-D 分期交付**——Profile v1 端点当前未实现，本文不宣称已可用）
> **裁定依据**：用户 2026-12-30 明示「**不受现有代码/既有实现与历史归属约束**，以框架 + 扩展最优、适应未来应用场景为准」及 D1/D6 裁定（密码改服务端盐哈希、B-002 可变更）；设计结论［`AuthCenter可替换性与标准协议支持-需求分析与设计结论-2026-12-30.md`](../AuthCenter可替换性与标准协议支持-需求分析与设计结论-2026-12-30.md)（§3.3 Profile / §4.2 边界修订 / §五 工作包 / §六 D1~D7）；第 1 批治理落盘［`v0.25.0-接入治理与开发者复用面-开发方案.md`](../v0.25.0-接入治理与开发者复用面-开发方案.md) §四
> **关联**：`ADR-AuthCenter-部署形态与可替换性边界`（§4.5 已由本 ADR 修订）｜`ADR-AuthCenter-密码策略与口令协议`（决策 1 已由本 ADR D1 取代）｜[`ADR-KeyStore-密钥管理抽象上提主框架`](../../KeyStore/ADR/ADR-KeyStore-密钥管理抽象上提主框架.md)（未触发演进由本 ADR 承接）｜[`技术债与边界台账`](../../技术债与边界台账.md)（B-002 落痕销号、B-013 / B-014）｜框架转达 `../_TKWF/docs/03_扩展模块/转达/转达-AuthCenter标准协议内核与OP归属澄清-请框架组实施.md`
> **本 ADR 不修改任何源码/契约**；实施按工作包分批（WP-F/E 第 1 批、WP-A/B 第 2 批、WP-C/D 第 3 批），每批独立开发方案 + Oracle 评审 + 适配通知 + 台账登记。

## 一、目的与目标

把 AuthCenter 从「私有 REST 认证扩展」升级为「**标准协议第一、可被标准客户端/资源服务器接入、可被第三方 IdP 配置级替换、可由多消费方共享复用**」的目标架构：对外唯一可替换契约 = **OIDC/OAuth 2.1 协议面**（及 SCIM 2.0 供应面），协议原语与签名密钥环上提为框架 `TKW.Framework.Utility.OAuthServer`（对称既有 `Utility.OAuthClient`，纯 BCL 零框架依赖），AuthCenter 退回它真正的领域职责——**签发域**（账号/因素/凭据/授权/会话/客户端注册/供应/迁移），成为用户账号域的标准 issuer。读者应在三句话内明白：① **标准协议第一**，私有 REST 降级为「便捷扩展适配」；② **协议内核 + Issuer SPI 落框架**、**端点装配与签发域落 AuthCenter**；③ **目标 Profile v1 分期交付**——第 1 批只落治理与开发者复用面（诊断/文档/客户端包/校验门面/供应门面），标准端点属 WP-B/WP-C。

## 二、问题

### 问题现象

1. **协议面残缺**：AuthCenter 仅有 Discovery（`issuer`/`jwks_uri` 两字段）+ JWKS 两个匿名只读端点；**无** `authorize`/`token`/`userinfo`/`introspect`/`revoke`/`end_session`/ID Token/客户端注册表/scope/claims 模型；`/verify` 非 RFC 7662；外部标准 OIDC 客户端（oidc-client-ts、AppAuth 等）无法直连。
2. **客户端派生口令哈希作标准路径**：`SecurePassword`（客户端 PBKDF2，`AuthAccount.PasswordHash` 存 `{iterations}.{salt}.{hash}`）由消费方/消费方 helper **直接解密并校验**（DMP-Lite / EduPlatform 两份重复实现），服务端零明文；该形态与 NIST SP 800-63B / OWASP「验证方加盐哈希」基线、OAuth 2.1 移除 password grant、标准登录页/重哈希/泄露库钩子/哈希可导出迁移均冲突。
3. **协议逻辑散落、无共享内核**：AuthCenter 自持协议逻辑，Federation token2 / TrustCenter 各自规划；框架仅提供客户端原语（`Utility.OAuthClient`）与资源服务器中间件（`OAuthResourceServerWebExtension`），**服务端协议原语、Issuer SPI、签名密钥环全缺**；已废弃的 `KeyStore` 扩展其「签名密钥统一/KeyRing/HSM」演进一直未触发。
4. **开发者接入面漂移**：消费方手写 2 份兑票客户端 + 10+ 自建认证端点（`/auth/*`），错误/路由漂移；无薄客户端包；无标准接入面（Discovery/JWKS/授权码+PKCE）可用。
5. **密钥/加密治理不足**：签名密钥 `Lazy` 加载**不轮换**；坏 PEM 报错误导、加载失败静默跳过；票据明文存储；缺 active/passive 轮换与 fail-loud。
6. **多租户/多实例缺规范**：每租户各自一套库、缺 issuer 选型口径；多实例频控落进程内 `MemoryRateLimitCheck` 无提示；Issuer 非 URL / 缺 Audience 无启动诊断。
7. **历史边界相互矛盾且已过期**：台账 **B-002**、旧 ADR §4.5「不做完整 OIDC AS / 不新增 `AuthCenter.Client` 包」把可替换性与标准协议直接判死；框架 ADR103 决策 7 / ADR105 又把「标准 OAuthServer 端点面」归 Federation v0.2.0 且「token2 与标准 OIDC 平行提供不收敛」——与「共享一套协议实现」的最优结论冲突。

### 触发场景

- 用户立项要求「AuthCenter 从设计角度保持灵活性（接入已有/切换其它/自己部署）」并追加「**不受现状与历史归属约束**，按框架 + 扩展最优设计」；DMP-Lite 反馈 7 项缺口（EXT-01~07）经分析为同一架构升级在开发者复用/治理面上的投影。
- 多业务系统共享登录与多端形态（SPA/SSR/Blazor/移动/桌面/小程序/H5）需标准 OIDC 客户端直连、集中登出/撤销、每资源服务器独立 audience/scope。
- 企业 SSO（Keycloak / Entra / Okta / Auth0）替换 AuthCenter，或 AuthCenter 以标准 client 接外部 IdP（社交/企业/合作伙伴）；企业目录/HR 需 SCIM 2.0 供应。
- 服务间/机器身份与委托（`client_credentials`、token exchange）与框架 ADR105 服务间基线衔接。

### 现有方案不足

- **现状修补路线（补端点、保留私有登录协议为主）**不解决「可替换」：私有 REST 主协议使每次替换仍需逐个重写消费方；客户端派生哈希使标准登录页/重哈希/迁移不可行；协议逻辑双实现（AuthCenter OIDC、Federation token2）必然漂移（违反 P2/P5）。
- **旧边界条款（B-002 / ADR §4.5 / 密码 ADR 决策 1 / ADR103 决策 7）已与最优结论冲突**：它们是在「不新增包、不改框架、不做完整 OIDC AS」的前提下的裁量，该前提已被用户 2026-12-30 裁定解除（历史需求可变更）。
- **缺少「协议内核」这一层**导致：认证因子、登录 UI、签发域、协议层四者耦合——换协议实现要动身份域，换身份域存储要动协议；登录 UI 无法被任意前端承载。
- **无过渡治理口径**：私有面与新标准面若长期双轨即违反 P11；若直接断代又会打断 4 个消费方的迁移——需显式边界登记（B-014）与清零节点，而非口头承诺。

## 三、使用场景

### 适用场景

- **多消费方共享认证（集中式单 issuer 多 RP / 单租户 silo 每租户独立 issuer）**：标准 OIDC/OAuth 2.1 OP 端点 + client 注册表 + scope/audience/claims 映射；每租户 issuer 为安全边界（稳定 URL），密钥按 issuer 隔离。
- **标准客户端与资源服务器接入**：前端/移动/第三方用标准 OIDC/OAuth2 库（授权码 + PKCE 强制）；资源服务器用框架 `OAuthResourceServerWebExtension` + `IDomainUserRestorer`；服务端 client 用框架 `Utility.OAuthClient`（含 `client_credentials`）。
- **替换与迁移两方向**：消费方以标准协议把 AuthCenter 换为第三方 IdP（只改配置 + 身份映射，不重写登录/验签/登出/刷新）；AuthCenter 以标准 client 接外部 IdP（`ExternalIdpAuthenticator`/`ISsoChannel` 复用）；导出包 + 迁移 runbook（含口令哈希可迁条件，不做通用 ETL）。
- **企业目录生命周期**：SCIM 2.0 Users 子集（`/scim/v2/Users` CRUD + PATCH `active:false` ⇒ 停用 + 撤销全部会话/refresh）；领域 `IAccountProvisioning` 作为其实现层。
- **渐进认证强度**：第一因素因子 SPI（Password / SmsCode+Captcha / Emailing OTP / Federation ExternalIdp）+ MFA 独立零依赖第二因素 + step-up/ACR/AMR（由登录交互编排衔接）。
- **开发者复用与治理**：`TKWF.Ext.AuthCenter.Client` 极简无状态客户端包（**v0.1.0 当前仅业务兑票 typed client**；管理/供应/标准协议客户端能力随 WP-B/WP-D 扩展，当前不是完整 SDK）、`IPasswordVerificationService` / `IAccountProvisioningService` 领域门面、启动诊断、部署模板、接入自评表与替换演练清单。

### 不适用边界

- **不做 SAML AS / LDAP 服务器**（SAML 交 Federation 或其他扩展）；**不做 OpenID Federation**。
- **未入 Profile v1 的高级能力**：Dynamic Client Registration（RFC 7591/7592）、PAR（RFC 9126）、DPoP（RFC 9449）、mTLS（RFC 8705）、Device Grant（RFC 8628）、CIBA、back-channel logout（**O/后续**）；token exchange（RFC 8693）归属 AuthCenter 签发域但同属后续批次。→ 台账 **B-013**。
- **不做账号数据模型 provider 抽象**（标准 claims 是互操作面，迁移即数据迁移）；**不做「一个配置枚举切换 IdP」假切换**；**不做完整 OAuth 同意 UI 产品**（第一方 trusted client 可免同意）；**不做第三方 OIDC 认证流程的官方认证**（以互操作测试矩阵锁定标准行为）；**不提供客户端派生哈希作为标准登录路径**。
- **不改** Federation `/feberation/*` 联邦端点、TrustCenter `SsoClientEntity`/token2、AuthSurface `AuthAppEntity`、Identity `UserEntity`、Account 锁定/重置模型、MFA 扩展（各自保持独立与边界，仅文档/指针与后续共享内核对齐）。
- **过渡期私有面**（`SecurePassword` 登录协议、`/login/password`、`/refresh`、`/verify`、`/ticket/*` 等）**不是对外契约**，仅作迁移期便捷面 → 台账 **B-014**（WP-C/WP-D 迁移完成后逐项断代清理）。
- **不复活 KeyStore 扩展**（签名密钥环归框架 `Utility.OAuthServer` 的 `ISigningKeyRing`）。

## 四、选项

### 选项 A：现状修补（补若干端点 + 保留私有登录协议为主）

- 描述：在既有 12 个私有 REST 端点旁补几个 OIDC 端点，登录仍走 `SecurePassword` + `/login/password`，协议逻辑继续散在 AuthCenter。
- 优点：改动最小；不动消费方。
- 缺点：**不构成可替换契约**（私有面仍是集成主路径）；协议双实现漂移；客户端派生哈希使标准登录页/重哈希/迁移不可能；登录 UI 与领域耦合。**否决。**

### 选项 B：标准协议第一 + 协议内核上提框架 + AuthCenter 退回签发域（选定）

- 描述：五层目标架构（L0 框架底座 / L1 协议内核 `Utility.OAuthServer` + Issuer SPI / L2 因子与能力扩展可插拔 / L3 AuthCenter 签发域 / L4 标准接入面 / L5 治理运维）；对外唯一可替换契约 = OIDC/OAuth 2.1 Profile v1（分期）+ SCIM 2.0 Users 子集；私有 REST 降级为便捷扩展。
- 优点：标准客户端/资源服务器可直接接入；协议内核与身份域解耦（换任一侧不动另一侧）；AuthCenter / Federation token2 共用一套协议实现；口令走服务端盐哈希（合规基线 + 可重哈希 + 可条件导出）；因子与 UI 可插拔；「已有扩展零替换」——**原样复用 12 项 / 保持独立对齐 9 项 / 新增 6 项**。
- 缺点/代价：需框架组实施 `Utility.OAuthServer` 内核 + `ISigningKeyRing` + per-issuer JWKS（转达框架组，回执前 WP-A 不启动）；需分期（WP-A~WP-D 估 57~101 人日）；标准面与私有面共存期需显式过渡边界（B-014）。

### 选项 C：整套换成外部 IdP（Keycloak / Entra / Okta）

- 描述：AuthCenter 不演进为标准 OP，改由消费方部署第三方 IdP，AuthCenter 退役。
- 缺点：与「TKWF 扩展机制优势最大化、多消费方共享可嵌入」目标冲突（嵌入式/边缘零外部依赖场景 F1 丢失）；不解决本仓各消费方仍需标准接入面的问题；运营成本转移给每个消费方。**否决（外部 IdP 仍是可替换方向之一，不是替代方案）。**

## 五、决策

选定：**选项 B**。核心决策如下（编号 ①~⑨ 对应设计文档 §4.1 结论；D1~D7 为用户 2026-12-30 裁定项）。

### 5.1 核心决策（①~⑨）

1. **标准协议第一（Protocol-first）**：对外可替换契约只由公开标准定义——**OIDC/OAuth 2.1 Profile v1**（§5.2，分期）+ **SCIM 2.0 Users 子集**；**私有 REST 降级为便捷扩展适配**（薄客户端包封装，不承担可替换承诺）。
2. **协议内核标准化到框架原语（D2）**：`TKW.Framework.Utility.OAuthServer`（纯 BCL、零框架依赖，镜像 `Utility.OAuthClient`）+ **Issuer SPI**（`IOAuthClientRegistry`/`IOidcUserClaimsProvider`/`IAuthorizationCodeStore`/`IRefreshTokenStore`/`ISessionStore`/`ISigningKeyRing`/`ILoginInteractionCoordinator`/可选 `IConsentService`）**随内核发布、不放 `AuthCenter.Abstractions`**（避免 Federation 等其他 issuer 复用需依赖 AuthCenter 契约的反向耦合）；AuthCenter 在扩展侧实现 SPI；内部复用 `OAuthClient` 的 `Pkce`/`StateGenerator`/`IdTokenDecoder`/`OidcDiscoveryResult`/异常模型。**待框架组回执**（转达 `转达-AuthCenter标准协议内核与OP归属澄清-请框架组实施.md`）。
3. **密钥环 `ISigningKeyRing`（D2 附带）**：kid→key、**active/passive 轮换**、不重启生效、加载失败/重复 kid fail-loud、私钥永不导出、密钥源可插拔（文件/DB/KMS 适配位）；**承接 `docs/KeyStore/ADR` 记录已废弃 KeyStore 的未触发演进**，**不复用** `ISymmetricKeyProvider`（仅对称 at-rest 加密，职责不同）；`TokenService` 密钥加载迁入。
4. **密码改服务端盐哈希（D1，推翻旧 ADR 决策 1）**：标准路径 = 服务端加盐哈希（PBKDF2-SHA256 自描述多参数可配、常量时间比较、可重哈希、后续可扩 Argon2id），复用框架 `PasswordHasher`；**既有客户端派生 PBKDF2 记录可服务端校验并平滑重哈希**（无需强制全量重置）；**SecurePassword 退出标准面**，只作过渡面。**分阶段：本批（第 1 批）先加服务端校验门面 `IPasswordVerificationService` + 供应服务端哈希 `IAccountProvisioningService`；标准登录协议切换与旧面断代归 WP-C。**
5. **登录交互契约（D3）**：`/authorize` 校验后未满足会话/prompt 时生成**一次性、短 TTL、绑定 client+redirect+state+nonce+PKCE 的 `auth_request` 句柄**（防 CSRF/会话固定）→ 重定向到配置 `LoginUiUrl`（或 UI 包路由）→ 登录 UI 经 **OP 内部登录步骤 API**（**标注为 OP 内部面、非可替换契约**）完成因子挑战 → `complete` 端点一次性消费换授权码并回跳 `redirect_uri`。登录 UI 走「消费方 UI / 扩展主包 `IPageContributor` + RCL 组件」既有机制；**领域/协议层不含 UI**。
6. **SCIM 2.0 服务端子集（D4）**：`/scim/v2/Users` CRUD + PATCH（`active:false` ⇒ 停用 + 撤销全部会话/refresh）、过滤（`userName`/`externalId`）、分页、`ServiceProviderConfig`（声明支持子集，不伪装全量）；Bearer/服务凭证鉴权；**跨进程供应单一路径 = SCIM 端点**（领域 `IAccountProvisioning` 仅其实现层，不作第二对外契约）；Groups/Bulk 后续按需。
7. **客户端注册表 / issuer 安全边界 / 多租户两模式（D5）**：client 注册表 = **签发域实体（SG1）+ 管理 API（Permissions/opt-in）+ 配置 seed 只读、DB 权威单源**（**不复用/不改变** TrustCenter `SsoClientEntity` 与 AuthSurface `AuthAppEntity`）；字段含 `ClientId`/`SecretHash`（哈希或密文）/`RedirectUris`（JSON `[MaxLength(-1)]`）/`PostLogoutRedirectUris`/`GrantTypes`/`Scopes`/`Audience`/`RequirePkce`/`Trusted`/`IsEnabled`；**issuer = 稳定 URL 的安全边界**；两模式——**silo（每租户独立 issuer/库/密钥/策略）**与**集中式单 issuer（多 client）**；**pooled 多租户（单 issuer + `tid`/`org` claim）为可选演进**（不把租户硬编码进协议内核）；**`aud`/`iss` 校验策略只归领域配置节 `TKWF:AuthCenter`、默认强制、Web 层无对应开关**（P13）。
8. **边界修订（D6）**：见 §5.4（B-002 落痕销号、B-013 高级/非目标边界、B-014 过渡窗口私有面边界、旧 ADR §4.5 修订、密码 ADR 决策 1 由本 ADR D1 取代）。
9. **复用矩阵结论（先查已有、不重复造）**：**原样复用 12 项 / 保持独立并对齐 9 项 / 确需新增 6 项**；**无既有扩展被替换或推翻**。要点：框架 `PasswordHasher`/`ICredentialProtector`+keyed `ISymmetricKeyProvider`/`Utility.OAuthClient` 原语/`OAuthResourceServer`/`IProtocolEndpointBuilder.OnHostRoot()`、SmsCode+Captcha、Federation `ExternalIdpAuthenticator`/`ISsoChannel`、RateLimiting `IRateLimitCheck`+`SqlCountRateLimitCheck`、SecurityLog、Permissions、HealthCheck、AuditLogging（含 `IAuditExportService`）、Emailing `IEmailSender` **原样复用/小扩**；**KeyStore 已废弃不复活**；**TrustCenter / AuthSurface / Federation / Identity / Account / MFA 保持边界并对齐**（不合并代码、不建第二套抽象、MFA 保持零扩展依赖）；新增集中在「框架协议内核 + 密钥环」「AuthCenter 标准面 + client 注册表/会话/SCIM/导出」「`AuthCenter.Client` 薄包」「可选 UI 包」与既有扩展联动小改。

### 5.2 目标 Profile 摘要（OIDC/OAuth2 Profile v1，分期交付；只声明真正实现且行为一致的能力，Discovery 不伪造端点）

| 能力 | 级别 | 要点 |
|---|---|---|
| Discovery 1.0（完整元数据） | M | `issuer`（稳定 URL，与发现地址精确一致）/`authorization_endpoint`/`token_endpoint`/`userinfo_endpoint`/`jwks_uri`/`revocation_endpoint`/`introspection_endpoint`/`end_session_endpoint`/`response_types_supported`/`grant_types_supported`/`id_token_signing_alg_values_supported`/`scopes_supported`/`token_endpoint_auth_methods_supported`/`code_challenge_methods_supported` 等，与实现一致 |
| JWKS / 密钥 | M | RSA/EC 可配；active/passive + `kid` 轮换不重启；重复/缺失 `kid` fail-loud；私钥永不导出 |
| 授权码 + PKCE | M | `/authorize` + `/token` `grant_type=authorization_code`；PKCE S256（公共客户端必须）；`redirect_uri` per-client 精确匹配；`state`/`nonce`；授权码一次性短 TTL + 哈希存储；ID Token 规范 claims（`iss/sub/aud/exp/iat/nonce/auth_time/at_hash`） |
| Refresh Token | M | rotation + reuse detection；哈希存储；TokenVersion/会话撤销；标准错误 |
| UserInfo / Introspect（RFC 7662）/ Revoke（RFC 7009）/ `end_session` | M | UserInfo 按 scope 返回标准 claims 且 `sub` 与 ID Token 一致；Introspect 返回 `active`（含过期/撤销/黑名单/TokenVersion）且不泄露多余信息；Revoke 与 EndSession 的 client 归属与白名单校验 |
| Client 注册表与客户端认证 | M | `client_id`/secret（哈希或密文）+ `client_secret_basic`/`client_secret_post`（`private_key_jwt` 预留）；管理 API + 权限 + opt-in；配置 seed 只读 |
| Scopes / Audience / Claims 映射 | M | scope→claims 声明；每资源服务器独立 audience；token 含 `scope`/`azp`/`aud`/`nbf`/`sid` + 时钟偏差；`aud`/`iss` 仅在领域配置节强制 |
| `client_credentials` | M | **归 AuthCenter 签发域**（持有 client 注册表；与框架 ADR105 衔接）；token exchange 同域（后续批次） |
| 标准错误 | M | OAuth 2.0 错误 JSON + RFC 6750 `WWW-Authenticate`；私有便捷 REST 可保留既有信封（不混用） |
| 协议端点存储加密基线 | M | 授权码/refresh/票据/重置码一律高熵随机 + 哈希落库 + 一次性 CAS 消费；日志脱敏 |
| 密码存储 | M | 服务端盐哈希（D1），常量时间比较，支持重哈希；不提供客户端派生哈希标准路径 |
| SCIM 2.0 Users 子集 | O→M（企业目录场景） | 见 §5.1-6 |
| Back-Channel Logout / DCR / PAR / DPoP / mTLS / Device Grant / CIBA / token exchange | O（边界外/后续） | 台账 B-013，真实需求独立立项 |

### 5.3 工作包与批次（分期，不改变总体目标）

| 批次 | 工作包 | 内容摘要 |
|---|---|---|
| **第 1 批（本批，实施中）** | **WP-F 接入治理与运维** + **WP-E 开发者复用面** | WP-F：`AuthCenterStartupDiagnostics`（`AC-DIAG-001~006`，重复 `kid` 为 Error fail-fast、Issuer 非 URL/缺 Audience/内存频控/空白名单为 Warning）、部署配置模板（集中式/多实例/每租户+反代）、指南重写（诊断/反模式/选型/自评/迁移指引）、manifest 表数校正、KeyStore ADR 指针；WP-E：`TKWF.Ext.AuthCenter.Client` 薄包、`IPasswordVerificationService`（内部/过渡，写明退出节点）、`IAccountProvisioningService`（单 UoW 幂等供应、服务端哈希初始密码）、契约基线重生成 |
| **第 2 批（框架回执后）** | **WP-A 协议内核（框架转达）** → **WP-B AuthCenter 标准协议面 v1** | WP-A：`Utility.OAuthServer` 纯 BCL 原语 + Issuer SPI + `ISigningKeyRing` + 资源服务器 per-issuer JWKS；**框架组回执前不启动实现**（可先写接口草案）。WP-B：用 WP-A 原语落 `/auth/.well-known/openid-configuration`、`/jwks`、`/userinfo`、`/revoke`、`/introspect`、`/end_session`、`/authorize`、`/token`；**拆 2a（资源服务器/机器侧）+ 2b（授权码+PKCE 登录流 + client_credentials）两个独立迭代**；安全验收门（PKCE/轮换/重放/撤销/会话）不可压缩 |
| **第 3 批** | **WP-C 标准登录交互与因子编排** + **WP-D 生命周期与迁移** | WP-C：登录交互契约 + 因子 SPI（Password/SmsCode+Captcha/Email/Federation）+ 服务端哈希与旧 PBKDF2 校验重哈希 + 旧 SecurePassword 标准路径退出；WP-D：SCIM 2.0 子集 + 导出/导入工具 + 多租户 issuer 规范/模板 + 替换演练清单 |

> 估量（评审 P1-2 重基线）：WP-F 1~2；WP-E 4~8；WP-A 10~18；WP-B 24~40（2a 10~16 + 2b 14~24）；WP-C 10~18；WP-D 8~15；合计约 **57~101 人日**（可并行压缩，安全门/测试不压缩）。

### 5.4 决策项（D1~D7，用户 2026-12-30 裁定）与边界修订落点

| 编号 | 决策 | 落点 |
|---|---|---|
| **D1** | 密码标准路径改**服务端盐哈希**（推翻旧 ADR 决策 1）；既有 PBKDF2 记录服务端校验并重哈希；SecurePassword 退为过渡/非标准 | §5.1-4；旧 ADR 头部 + 决策 1 注记；WP-C 切换标准登录，本批仅校验门面/供应服务端哈希 |
| **D2** | 协议内核落**框架 `Utility.OAuthServer`**（+Issuer SPI + `ISigningKeyRing`）；AuthCenter 为账号域标准 issuer；Federation/token2 复用同一内核；`client_credentials`/token exchange 归 AuthCenter 签发域 | §5.1-2/3；框架转达（三处边界 + 实现/排期请求）；**回执前 WP-A 不启动** |
| **D3** | `/authorize` 登录 UI 走**登录交互契约 + 宿主/UI 包**；登录步骤 API 为 OP 内部面、非可替换契约；`auth_request` 一次性/TTL/防 CSRF 入验收 | §5.1-5；WP-C |
| **D4** | SCIM 2.0 Users 子集纳入生命周期面；**跨进程供应单一路径 = SCIM 端点**；新增协议公开面登记（ADR179 D7/G-05） | §5.1-6；WP-D |
| **D5** | client 注册表（实体 + 管理 API + 配置 seed 只读）；**issuer = 安全边界（稳定 URL）**；silo/集中式两模式 + pooled 可选；`aud`/`iss` 只归领域配置节 | §5.1-7；WP-B/WP-D |
| **D6** | 边界修订：**B-002 落痕销号**并拆分为 **B-013**（Profile v1 高级/非目标边界）+ **B-014**（过渡窗口私有面边界）；旧 ADR **§4.5 修订**；密码 ADR 决策 1 由 D1 取代；台账/指南/目录同步 | `docs/技术债与边界台账.md` §二/§四/顶部；旧 ADR 注记；本 ADR §5.1-8 |
| **D7** | 过渡窗口债务化：标准面**增量新增**、私有面短期保留并标注「便捷扩展」、按台账纪律登记 B- 条目（内容/清零节点/证据锚点）；**文档只教标准路径、新接入禁走旧面、`IPasswordVerificationService` 等门面写明退出节点**；迁移完成后**逐项断代清理**；不做长期双轨 | B-014；WP-C/WP-D；适配通知 |

**边界修订事实（D6 落盘，详见台账）**：
- **B-002 销号**（原「形态 C 不做完整 OIDC AS（`authorize`/`token`/`userinfo`）、不新增 `AuthCenter.Client` SDK 包、不抽象整套账号数据模型」）：依据 = 用户 2026-12-30 明示「历史需求、可变更」裁定 + 本 ADR；销号**落痕不静默删**，拆分为 B-013 + B-014；「不做完整 SDK / 账号模型 provider 抽象」保留进 B-013。
- **B-013**：目标 Profile v1 的高级/非目标边界（SAML AS/LDAP、CIBA/DCR/PAR/DPoP/token exchange/back-channel logout 等未入 v1、账号模型 provider 抽象、完整 OAuth 同意 UI、客户端派生哈希标准路径、假枚举切换）；触发条件 = 真实需求独立立项。
- **B-014**：过渡窗口私有面边界（`SecurePassword`/私有 REST/票据等保留为便捷扩展至消费方迁移完成；清零节点 = WP-C/WP-D 消费方迁移完成后逐项断代清理）。
- **旧 ADR 注记**：`ADR-AuthCenter-部署形态与可替换性边界` §4.5 首两条已由本 ADR 修订（历史快照保留）；`ADR-AuthCenter-密码策略与口令协议` 决策 1 已由 D1 取代；`ADR-KeyStore-密钥管理抽象上提主框架` 未触发演进由本 ADR 的 `ISigningKeyRing`（框架 `Utility.OAuthServer` 提案，待框架组回执）承接，**不复活 KeyStore 扩展**。

## 六、后果

### 正面影响

- **对外契约可替换、可测试**：标准 OIDC/OAuth 2.1 面 + 互操作矩阵（框架 `Utility.OAuthClient`、资源服务器中间件验签、标准库约定）双向验收；替换第三方 IdP 只需改配置 + 身份映射。
- **协议内核单一事实源**：AuthCenter 与 Federation token2 共用 `Utility.OAuthServer`，消除双实现漂移；框架客户端原语与服务端原语对称。
- **口令合规基线与可迁移**：服务端盐哈希满足 NIST/OWASP、可重哈希、可条件导出；旧记录零强制重置平滑迁移。
- **密钥治理闭环**：active/passive 轮换、不重启生效、fail-loud、私钥不出签名进程；承接已废弃 KeyStore 的未触发演进。
- **复用优先**：原样复用 12 项、保持独立对齐 9 项、新增仅 6 项，无既有扩展被替换；AuthCenter 领域职责更清晰（签发域）。
- **过渡可控**：过渡边界与清零节点入台账（B-014），不是口头承诺。

### 负面影响 / 风险

- **分期交付的中间态**：Profile v1 端点（WP-B/WP-C）当前**未实现**，文档/指南/README 不得宣称已可用（WP-F 指南已声明）；单点「只有 Discovery 两字段」仍是最长过渡。
- **跨组依赖**：WP-A（`Utility.OAuthServer` 内核 + Issuer SPI + `ISigningKeyRing` + per-issuer JWKS）与框架归属澄清（ADR103 决策 7/§五.8、ADR105）**未回执前 WP-A/WP-B 不能实施**；框架发布节奏影响本仓 CPM lockstep。
- **过渡期双面共存**：私有面与新标准面并存（B-014）须严格守「文档只教标准路径、新接入禁走旧面」，否则 P11 长期双轨风险；清零节点须在 WP-C/WP-D 完成后执行。
- **消费方适配**：DMP-Lite / EduPlatform / XiaoShuTong 需按适配通知迁移（登录改标准重定向、`SecretHash` 直读校验移除、自建 `/auth/*` 面删除、自建 provisioning 迁 SCIM/契约）；改造量与节奏受 WP-C/WP-D 排期约束。
- **数据/迁移限制披露**：会话/MFA/refresh 不可迁，issuer 实际不可变（精确匹配），口令哈希仅在同算法参数可解析时可迁——须写入迁移 runbook，不承诺零成本。

### 后续待办

- **第 1 批（WP-F/WP-E）**：诊断接线与测试、部署模板/指南/反模式/自评表、manifest/目录重生成、`AuthCenter.Client` 薄包、`IPasswordVerificationService`、`IAccountProvisioningService`、契约与 API 基线、适配通知、审核报告、任务看板。
- **第 2 批**：等框架组回执 → WP-A（框架侧）→ WP-B 2a/2b（标准端点、client 注册表、SSO 会话、标准错误、CORS 验收、密钥环接线）。
- **第 3 批**：WP-C（登录交互契约、因子 SPI、D1 服务端哈希切换、旧 SecurePassword 退出）+ WP-D（SCIM、导出/导入、多租户规范）+ 消费方迁移与替换演练。
- **治理**：`aud`/`iss` 配置钉层不得被 Web 层开关绕过；新增协议端点公开面按 ADR179 D7/G-05 登记；每批适配通知 + 台账登记 + 审核报告。

## 七、关联文档

- 设计结论（立项依据）：[`docs/AuthCenter/AuthCenter可替换性与标准协议支持-需求分析与设计结论-2026-12-30.md`](../AuthCenter可替换性与标准协议支持-需求分析与设计结论-2026-12-30.md)（Oracle R1/R2（Auto-GLM53）PASS WITH CONDITIONS，条件 P1-1~P1-5 / P2-6~P2-8 / D3 附加条件已闭环）
- 第 1 批（v0.25.0 功能线）：[`docs/AuthCenter/v0.25.0-接入治理与开发者复用面-开发方案.md`](../v0.25.0-接入治理与开发者复用面-开发方案.md) §四（治理落盘）
- 被本 ADR 修订/注记的旧 ADR：[`ADR-AuthCenter-部署形态与可替换性边界`](./ADR-AuthCenter-部署形态与可替换性边界.md) §4.5｜[`ADR-AuthCenter-密码策略与口令协议`](./ADR-AuthCenter-密码策略与口令协议.md) 决策 1｜[`ADR-KeyStore-密钥管理抽象上提主框架`](../../KeyStore/ADR/ADR-KeyStore-密钥管理抽象上提主框架.md)
- 台账：[`docs/技术债与边界台账.md`](../../技术债与边界台账.md)（B-002 落痕销号 → B-013 / B-014）
- 框架转达：`../_TKWF/docs/03_扩展模块/转达/转达-AuthCenter标准协议内核与OP归属澄清-请框架组实施.md`（D2；三处边界 + `Utility.OAuthServer`/`ISigningKeyRing`/per-issuer JWKS）
- 框架参照：`../_TKWF/docs/02-迭代开发/ADR/ADR103-OAuthClient引擎OIDC增强-边界扩展与client_credentials新能力决策.md:41`（决策 7）｜`ADR105-服务间认证形态基线-mTLS与TokenExchange归属.md:23,40`｜`_TKWF/_Framework/Utility/OAuthClient/`（客户端原语）｜`_TKWF/_Domain.Infrastructure/Web/OAuth/OAuthResourceServerOptions.cs:12-49`

## 变更记录

| 日期 | 变更 |
|------|------|
| 2026-12-30 | 初始版本——确立 AuthCenter OIDC/OAuth2 标准协议与可替换性目标架构（标准协议第一、私有 REST 降级为便捷扩展；协议内核 `Utility.OAuthServer` + Issuer SPI + `ISigningKeyRing` 落框架、签发域归 AuthCenter；Profile v1 分期）；记录 D1~D7 决策（D1 密码服务端盐哈希推翻旧 ADR 决策 1；D3 登录交互契约；D4 SCIM Users 子集；D5 client 注册表/issuer 安全边界/多租户两模式；D6 边界修订 B-002 落痕销号 + 拆分 B-013/B-014 + 旧 ADR §4.5 修订；D7 过渡窗口债务化）；记录复用矩阵结论（原样复用 12 / 保持独立对齐 9 / 新增 6；KeyStore 已废弃不复活）；工作包 WP-A~F 与三批次路线、估量 57~101 人日；状态：Oracle R1/R2（Auto-GLM53）PASS WITH CONDITIONS 已闭环，第 1 批（WP-F/WP-E）实施中，标准协议目标分期交付 |
