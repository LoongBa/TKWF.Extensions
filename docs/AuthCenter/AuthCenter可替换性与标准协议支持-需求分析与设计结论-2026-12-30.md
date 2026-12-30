# AuthCenter 可替换性与标准协议支持——需求分析与目标架构设计（立项依据）

> **日期**：2026-12-30｜**发起**：扩展模块组｜**性质**：需求分析 + **未来优先的目标架构设计** + 立项建议（**未实施**；待 Oracle 评审（Auto-GLM53→Auto-GLM54）与用户裁定后转开发方案/ADR）
> **设计口径（用户裁定）**：**不受现有代码/既有实现与历史归属约束**，以「框架 + 扩展模块最优」和「适应未来应用场景」为准设计；现有代码仅用于差距评估与迁移过渡。B-002「不新增 AuthCenter.Client 包」、ADR §4.5「不做完整 OIDC AS」等历史边界**按最优结论重估，可变更**。
> **调研输入**：4 份并行调研（2 外部标准/行业实践 + 2 AuthCenter/消费方实读），要点：OIDC/OAuth2/SCIM 是企业级 IdP 基线；TKWF 已有 `Utility.OAuthClient`（客户端原语）、`OAuthResourceServerWebExtension`（资源服务器）、扩展组合机制（SmsCode/Captcha/MFA/Federation/SecurityLog/RateLimiting/Permissions/HealthCheck 等）与 `IProtocolEndpointBuilder.OnHostRoot()`、SG1/UoW/AOP/多租户解析等底座。
> **评审状态**：**Oracle R1/R2（Auto-GLM53）PASS WITH CONDITIONS**——条件 **P1-1~P1-5 已闭环进本文档**（§4.2 转达三处边界+client_credentials/token exchange 归属；§五 估时重基线 + 2a/2b 独立迭代 + 安全验收门；§3.4 内核 SPI 落框架纯 BCL；§4.4/§六 D7 过渡窗口债务化；§3.3/§六 配置钉层）；P2-6~P2-8 及 D3 附加条件已纳入验收（§五/§六）。**待用户裁定 D1~D7 后转开发方案/ADR。**
>
> **结论摘要**：
> 1. **需求成立且是企业级基线**：多业务系统共享认证能力 = 你就是一个 IdP，必须承担 OIDC/OAuth 2.1 + Discovery/JWKS + 撤销/内省/登出 + 标准供应（SCIM 或等价）+ 密钥/加密/迁移治理等 IdP 基线能力；这既是标准事实也是主流产品共同能力（Keycloak/Entra/Okta/Auth0/Cognito/Zitadel 等）。
> 2. **目标架构（future-first）**：**「标准协议内核（框架原语）+ 签发域扩展（AuthCenter 身份域）+ 可插拔认证因子扩展 + 标准接入面 + 标准生命周期/迁移」**五层。对外唯一可替换契约 = **标准 OIDC/OAuth2 协议面（及 SCIM 供应面）**；TKWF 私有 REST 仅作为「便捷扩展适配」，由薄客户端包封装，不再承担可替换承诺。
> 3. **不采用现状修修补补的路线**：不是「补几个端点 + 保留现有私有登录协议」，而是把协议层抽成与 `Utility.OAuthClient` 对称的**框架级服务端协议原语**，由扩展承担签发域组合与端点装配；AuthCenter 退回到它真正的领域职责（账号/因素/凭据/授权/会话/客户端注册/供应/迁移）+ 协议适配；认证因子由 SmsCode/Captcha/Federation 等扩展可插拔组合（MFA 作为独立零依赖第二因素扩展衔接）；登录 UI 经**登录交互契约**与领域解耦（UI 包/消费方实现）。
> 4. **需用户裁定的关键决策**（§六）：D1 密码改为服务端盐哈希（标准登录页所需的 OIDC/OWASP/NIST 基线；**既有 PBKDF2 记录可服务端校验并平滑重哈希**，推翻旧「客户端零明文」决策）；D2 协议原语落框架 `Utility.OAuthServer`（对称 OAuthClient，需转达框架组），AuthCenter/Federation token2 共用而非各写一套；D3 `/authorize` 登录 UI 走「宿主/UI 包 + 登录交互契约」；D4 SCIM 2.0 服务端子集纳入生命周期面（外部目录集成标准）；D5 客户端注册表（DB 实体 + 管理 API + 配置 seed）与多租户/多 issuer 模型；D6 边界修订（B-002 销号/改写、ADR §4.5 修订、密码 ADR 决策 1 由 D1 取代）。
> 5. **立项建议**：按 6 个工作包（WP-A~F）与 3 个交付批次推进（详见 §五）：P0 治理/诊断/文档 + 客户端/门面小件可立即并行；P1 核心 = 协议内核 + AuthCenter OIDC Provider v1（Discovery/JWKS/UserInfo/Introspect/Revoke/EndSession + 授权码+PKCE+/token + client 注册表 + 密钥轮换/加密治理）；P2 = 标准登录交互/因子编排 + SCIM/迁移导出 + 多租户落地。
> 6. **已有扩展模块复用检查（§3.5）**：**原样复用 12 项**（框架 `PasswordHasher`/`ICredentialProtector`/`OAuthClient` 原语/`OAuthResourceServer`/`OnHostRoot`、SmsCode/Captcha、Federation ExternalIdp、RateLimiting SQL、SecurityLog、Permissions、HealthCheck、AuditLogging、Emailing 等）、**保持独立+对齐 9 项**（KeyStore 已废弃不复活；TrustCenter/AuthSurface/Federation/Identity/Account/MFA 保持边界并对齐微调）、**确需新增 6 项**（框架 `Utility.OAuthServer` 内核+`ISigningKeyRing`+per-issuer JWKS 扩展；AuthCenter 标准协议面/client 注册表/会话/SCIM/导出/登录交互；`AuthCenter.Client` 薄包；可选 UI 包；既有扩展联动修改）。**无既有扩展被替换/推翻**。

---

## 一、需求判定：可替换性与标准协议是企业级常见需求

**结论：是，且是共享认证组件的表基础（table stakes）。**

| 事实 | 来源要点 | 设计推论 |
|---|---|---|
| OIDC/OAuth2 是 OP↔RP 可替换的协议基础：Discovery 1.0/RFC 8414 锚定 issuer 与元数据；PKCE 强制（OAuth 2.1）；RFC 9700 安全 BCP（refresh rotation/reuse detection、禁 ROPC）；RFC 9068 JWT access token | OIDC Core/Discovery、OAuth 2.1、RFC 7636/9700/9068/8414 | 可替换 = 标准端点 + issuer/audience + JWKS/密钥；任何自定义 REST 主协议都会把替换成本变回「逐个重写」 |
| 主流 IdP 共同能力：完整 Discovery、`/userinfo`、`/revoke`、JWKS+kid 轮换、RP-initiated/back-channel logout、多租户隔离；`/introspect` 强预期（本地 JWT 验签为默认，introspect 为兜底）；`client_credentials`；`private_key_jwt` 企业评审常见 | Keycloak/Entra/Okta/Auth0/Cognito/Zitadel/Authentik 文档 | 目标 profile 必须覆盖这些基础项（可分期，但方向不能缺） |
| 账号生命周期以 **SCIM 2.0**（RFC 7643/7644）为事实标准（Entra/Okta/Workday）；PATCH 原子、ETag/If-Match、`active:false` 即回收并撤销会话；自定义 `/provision` 只属内部即时接口，不能冒充企业标准 | RFC 7643/7644、Entra SCIM 教程、Okta inbound SCIM | 外部企业目录集成必须 SCIM；跨进程供应统一走 SCIM 2.0 端点（领域供应契约仅作实现层，不并行第二对外契约） |
| 密码存储应在验证方做加盐哈希（NIST SP 800-63B / OWASP）；客户端派生哈希（SecurePassword）非标且阻碍策略/泄露库/重哈希/联邦/哈希导出；OAuth 2.1 已移除 password grant | NIST 800-63B、OWASP Password Storage/Authentication、OAuth 2.1 | **标准路径必须是服务端盐哈希**；客户端哈希不得作为标准登录协议 |
| 迁移现实：账号/画像/组可迁；口令哈希仅当目标支持同算法参数编码才可迁；MFA/会话/refresh token 不可迁；**issuer 实际不可变**（精确匹配） | RFC 8414 §3.3、OIDC Core §3.1.3.7、Auth0/Keycloak 导入文档 | issuer 必须按对外稳定 URL 规划；迁移靠标准协议 + 可导出哈希格式 + 明确限制；不承诺零成本 |
| 多个业务系统共享登录 = IdP，不能当「内嵌库」处理（OWASP 新系统不要内嵌认证；Microsoft：共享登录/MFA/SSO/SCIM 需 OIDC server） | OWASP Authentication Cheat Sheet、Microsoft ASP.NET Core Identity 指引 | 嵌入式部署可保留，但产品对外契约必须按 IdP 基线设计 |

**判定输出**：本项目不是「DMP 反馈的 7 个缺口清单」的逐项修补，而是「**让 AuthCenter 成为可被标准客户端/资源服务器接入、可被第三方 IdP 配置级替换、可由多消费方共享复用**」的架构升级；EXT-01~07 是该升级在开发者复用/治理面上的投影（映射见 §四.5）。

---

## 二、未来应用场景分析（设计输入）

| # | 场景 | 关键需求 | 对架构的硬约束 |
|---|---|---|---|
| **F1** | 单应用嵌入式/边缘部署（零外部依赖） | 开箱即用、配置极少、本地账号/因子可用 | 扩展可嵌入任意 TKWF 宿主；标准端点可开关；最小化外部依赖；开发模式安全降级有明确告警 |
| **F2** | 集中式多业务系统（单 issuer 多 RP/多前端/多服务） | SSO、每资源服务器独立 audience/scope、标准 OIDC 客户端接入、集中登出/撤销 | 完整 OIDC/OAuth2 OP；client 注册表；scope/audience/claims 模型；标准错误与元数据 |
| **F3** | 多端形态（SPA/SSR/Blazor/移动/桌面/小程序/H5） | 标准 OIDC 库（oidc-client-ts/AppAuth 等）可直连；公共客户端强制 PKCE；token 存储/刷新安全 | 授权码+PKCE 为一等公民；refresh rotation/reuse detection；CORS/redirect 精确匹配；登录 UI 契约可被任意前端承载 |
| **F4** | 多租户 SaaS：每租户独立（silo）或统一平台（pooled） | 数据/密钥/策略隔离；每租户 issuer 或租户 claim；跨租户不可串号；单租户迁移/归档 | issuer 为安全边界（稳定 URL）；密钥按 issuer/租户隔离或共享策略明确；框架多租户连接串/环境上下文可复用；验证方按可信 issuer 列表/模板校验 |
| **F5** | 第三方 OIDC IdP 替换 AuthCenter（企业 SSO/Keycloak/Entra/Okta/Auth0） | 消费方只改配置（Issuer/Audience/Discovery/客户端凭据）+ 身份映射；不重写登录/验签/登出/刷新；MFA/会话/口令按标准重建或导出可迁哈希 | 标准面为唯一可替换契约；消费方代码不直连私有 `/api/auth/*` 登录流；登录 UI 由 OP 提供或标准重定向；导出格式与迁移指引 |
| **F6** | AuthCenter 接入/联邦外部 IdP（社交/企业/合作伙伴） | 外部 IdP 标准 OIDC client（authorize/code/userinfo/ID Token 校验/discovery/JWKS/client_credentials）；JIT 供应/SCIM；外部身份映射与账号合并 | 框架 `Utility.OAuthClient` 原语复用；Federation 平台库作为外部身份连接层；AuthCenter 只做身份域与签发域；外部身份声明映射到标准 claims |
| **F7** | 服务间/机器身份与委托 | `client_credentials`（服务身份）、token introspection/JWKS 本地验签、token exchange（RFC 8693，委托/降权）、mTLS/DPoP（未来）、服务网格外零自研网关 | 标准 grant/客户端认证；scope/audience 绑定；与框架 ADR105 服务间基线一致；token exchange 归签发域扩展能力（不塞进框架） |
| **F8** | 开放平台/第三方应用（未来） | 第三方应用注册（人工/DCR）、scope 授权与用户同意、逐应用 key/secret、配额/审计 | client 注册表 + consent/scope 模型 + 管理 API；协议内核可支持 consent 步骤；默认安全（trusted first-party 可免同意） |
| **F9** | 渐进式/高安全认证（MFA、Passkey、TOTP、SMS/邮件、风险/step-up） | 认证因子可插拔、可组合、可升级；ACR/AMR 等声明携带认证强度；step-up 重认证；频控/锁定/审计 | 因子 SPI + 登录交互流程（challenge 状态机）与协议层解耦；复用 SmsCode/Captcha/Federation 扩展 + 衔接独立 MFA 扩展；不把因子写进协议内核 |
| **F10** | 生命周期与合规治理（入转调离、导出归档、密钥轮换、审计） | SCIM/HR 同步、离职即撤销全部会话、导出/归档、事件审计、密钥轮换 runbook、健康探针、配置即代码 | 供应契约 + SCIM 适配 + 会话/令牌撤销联动 + 导出工具/格式 + 审计/限流/健康检查/部署模板 |
| **F11** | 迁移/替换演练（任意方向） | 「换供应商」可演练、可验证：标准 RP 库接入、模拟第三方 IdP、替换清单/自评表 | 互操作测试矩阵 + 替换演练 + 文档化边界/限制；不做「配置一个枚举切换」的假抽象 |

---

## 三、目标架构与设计原则（first-principles）

### 3.1 设计原则（按优先级）

1. **标准协议第一（Protocol-first）**：对外可替换契约只由 OIDC/OAuth 2.1/SCIM 等公开标准定义；私有 REST 仅是「扩展便捷适配」，通过客户端包/文档交付，不能成为集成主路径，也不能进入可替换承诺。
2. **协议内核与身份域分离**：协议机制（元数据、授权码/PKCE、令牌/ID Token、introspect/revoke、client auth、错误模型、发现/JWKS、密钥环）是通用纯协议能力，放框架原语层（与 `Utility.OAuthClient` 对称）；账号/因素/授权/客户端注册/会话/供应属签发域，放扩展。
3. **认证因子可插拔、可替代**：密码、SMS、邮件、外部 IdP、风险/step-up 等为第一因素因子 SPI 贡献者，由扩展组合（SmsCode/Captcha/Federation…）；MFA 作为独立第二因素扩展衔接（不交叉依赖）；协议层不感知具体因子。
4. **登录体验与协议解耦（UI 归 UI、领域归领域）**：`/authorize` 不绑定某个页面/框架；定义**登录交互契约**（challenge 句柄/完成回调），由宿主或扩展 UI 包实现；支持未来任意前端与认证步骤演进，不写死登录 UI 进领域扩展。
5. **配置决策分层 + 启动即校验（P13/P7）**：Issuer/Audience/密钥/客户端/因子策略/租户属领域决策；端点暴露面/路径开关属 Web 层；配置错误启动期显式诊断（fail-fast 或明确 Warning），禁止静默埋雷；部署模板即资产（配置即代码）。
6. **加密与密钥默认安全**：口令服务端盐哈希（自描述格式、可重哈希、可导出条件明确）；客户端 secret/敏感列哈希或加密保护；refresh token/授权码/票据/重置码一律哈希存储；签名密钥 active/passive 轮换、不重启生效、加载失败 fail-loud、密钥源可插拔（文件/DB/KMS/HSM 适配位）；传输强制 HTTPS/反代头可信。
7. **可替换性是可测试的**：以标准客户端（框架 `Utility.OAuthClient`、第三方 OIDC/OAuth 库约定、资源服务器中间件）做互操作/一致性测试矩阵；同样支持「AuthCenter 作为 client 接第三方 IdP」与「资源服务器接 AuthCenter」双向验收；替换不改业务映射逻辑。
8. **扩展机制优势最大化**：标准协议端点走 `IProtocolEndpointBuilder.OnHostRoot()`（宿主根稳定协议面）与业务 REST（`MapGenerated`，管理/运维面）分离；契约走 `*.Abstractions`（`TKWF0022` 依赖倒置）；实体/SG1/UoW/AOP 帧/租户解析/过滤器/`User.Use<T>()` 用框架原生；因子与能力复用现有扩展；UI 走 UI 包/页面贡献；运维观测走 HealthCheck/SecurityLog/RateLimiting/Permissions；发布走独立版本线 + catalog + 适配通知；强模型/强审计。
9. **不做伪抽象/不留兼容包袱**：不为「切换 IdP」造空抽象端口/配置枚举（假 provider 切换）；统一在标准协议与 SPIs 上；内部测试期按 P11 断代，不为旧私有协议保留双轨复杂性（过渡期可短期保留旧端点并标注，迁移完成后删除）。

### 3.2 分层目标架构

```
┌────────────────────────────────────────────────────────────────────────────┐
│ L5 治理与运维 配置即代码/部署模板 · 启动诊断 · 健康/就绪探针 · 密钥轮换 · 审计 · 迁移/导出 · 目录/版本线 │
├────────────────────────────────────────────────────────────────────────────┤
│ L4 接入面（标准、可替换）                                                    │
│   前端/移动/第三方  → OIDC/OAuth2 标准库（Discovery/JWKS/授权码+PKCE/UserInfo/Introspect/Revoke/EndSession）│
│   资源服务器/业务服务 → 框架 OAuthResourceServerWebExtension + IDomainUserRestorer；服务间 → client_credentials │
│   企业目录/HR → SCIM 2.0（Users/PATCH active）                              │
│   TKWF 便捷扩展 → TKWF.Ext.AuthCenter.Client（票据/管理/供应/验证门面；无实体无状态，契约源=Abstractions）│
├────────────────────────────────────────────────────────────────────────────┤
│ L3 签发域扩展（AuthCenter 身份域，实现协议内核的 Issuer SPI）              │
│   账号/因素绑定/凭据策略/口令哈希 · 客户端注册表（client_id/secret/redirect/uris/scopes/aud）│
│   会话/refresh/tokenversion/黑名单 · 授权/同意 · 票据 · 供应契约 · 导出 · 多租户 issuer 模型 │
│   （实体/SG1/DataService 生成物/UoW/AOP 帧/租户解析 全部用框架原生）           │
├────────────────────────────────────────────────────────────────────────────┤
│ L2 认证因子与能力扩展（可插拔组合；各自独立版本，白名单+Enable 显式组合）    │
│   密码（服务端哈希） · SmsCode+Captcha（短信 OTP） · MFA（TOTP/SMS/Passkey 演进） │
│   Federation + 平台库（外部 IdP/社交/企业 SSO，框架 OAuthClient 客户端原语）  │
│   SecurityLog（审计） · RateLimiting（SQL 跨实例） · Permissions（管理权限） · Email（通知/重置）│
├────────────────────────────────────────────────────────────────────────────┤
│ L1 协议内核（框架级纯协议原语，对称于 Utility.OAuthClient）                   │
│   Discovery 元数据模型/构建 · JWKS/keyring 抽象 · 授权请求校验（PKCE/state/nonce/redirect 精确匹配）│
│   授权码签发/消费 · token/ID Token 签发与校验 · client auth · introspect/revoke · end_session/backchannel │
│   OAuth 标准错误模型 · claims/scope 映射接口 · 时钟偏差 · 密钥轮换契约（active/passive）│
│   （建议落点：TKW.Framework.Utility.OAuthServer，纯 BCL 无框架依赖；端点仅由扩展装配）│
├────────────────────────────────────────────────────────────────────────────┤
│ L0 框架底座：扩展发现/白名单/Enable · Abstractions 依赖倒置 · SG1/UoW/AOP · 多租户/环境上下文 ·│
│   协议端点钩子 OnHostRoot · 配置分层 P13 · 密钥/加密原语 ICredentialProtector/ISymmetricKeyProvider ·│
│   OAuthResourceServer（资源服务器）· OAuthClient（客户端）· tsclient/codegen/API 基线/目录/健康自检 │
└────────────────────────────────────────────────────────────────────────────┘
```

**分层要点**：

- **L1 协议内核放框架**（对称于现有 `Utility.OAuthClient`）：协议规范是通用逻辑、跨签发域可复用（AuthCenter 用户账号域、未来 Federation/token2 联盟域、未来其他 issuer 域都可用同一内核），避免「AuthCenter 写一套 OIDC、Federation 再写一套」的双实现漂移（P2/P5）。框架 ADR103 原「标准 OAuthServer 端点归扩展」继续成立——**端点装配/签发域在扩展侧**，内核原语在框架；需转达框架组澄清三处边界（ADR103 决策 7、ADR103 §五.8「token2 与标准 OIDC 平行提供不收敛」、ADR105 服务间 OP=Federation v0.2.0），见 §4.2/D2。
- **协议内核 SPI 落点钉死（评审 P1-3）**：Issuer SPI 接口（`IOAuthClientRegistry`/`IOidcUserClaimsProvider`/`IAuthorizationCodeStore`/`IRefreshTokenStore`/`ISessionStore`/`ISigningKeyRing`/`ILoginInteractionCoordinator` 等）**随框架 `Utility.OAuthServer` 走纯 BCL 接口**（零依赖、窄面，P5/P9）——**不放 `AuthCenter.Abstractions`**（否则 Federation/其他 issuer 复用需依赖 AuthCenter 契约，形成反向耦合）。AuthCenter 在扩展侧实现这些 SPI。
- **L3 签发域只实现 Issuer SPI**：协议内核通过 SPI 取用户 claims、客户端注册、密钥环、授权码/refresh/会话、登录结果与登录交互句柄；AuthCenter 以现有身份域演进实现这些 SPI（账号/因素/授权/票据实体可保留并扩展，客户端注册表与会话为新增实体）。这样「换协议实现/加协议特性」不动身份域，「身份域换存储/分租户」不动协议内核。
- **L2 因子扩展与既有能力复用（不重复造）**：第一因素因子 SPI（`IAuthenticationMethod`）定义于 `AuthCenter.Abstractions`（**形态对齐 MFA 扩展的 `IMfaMethod` 独立 SPI 范式**，实现因子扩展依赖契约、AuthCenter 集合/DI 组合，无反向耦合）；内置 Password（服务端校验）与 SMS（委托 SmsCode `ISmsCodeService` + Captcha 门禁）、外部 IdP（委托 Federation `ExternalIdpAuthenticator`/`ISsoChannel`）；**MFA 扩展保持零扩展依赖边界**——它是独立的第二因素挑战服务（`IMfaService`/`IMfaMethod`，TOTP/SMS/wechat_code），AuthCenter 不引用 MFA、MFA 不引用 AuthCenter，step-up/ACR/AMR 由登录交互编排（OP 内部面或消费方装配）衔接；未来 Passkey/WebAuthn、风险引擎作为新因子扩展接入（当前仅保留枚举）。协议内核不感知具体因子。完整复用矩阵见 §3.5。
- **L4 接入面**：外端一律标准协议；TKWF 私有便捷面收缩为薄客户端包（含 std 错误/重试/`IHttpClientFactory`/Fake），且其契约/路由/错误码单一事实源在 `AuthCenter.Abstractions`（必要时由 SG1/代码生成生成常量/客户端，避免双源）。
- **L5 治理**：启动诊断、health/readiness（DB/密钥/写能力）、密钥轮换 runbook/工具、导出/迁移、部署模板、审计留痕、catalog 能力清单/版本线/适配通知；`manifest` 元数据与文档同步。

### 3.3 标准协议目标 Profile（AuthCenter OIDC/OAuth2 Profile v1）

> 准则：只声明真正实现且行为一致的能力；Discovery 不伪造端点（P2/P7）。下为**目标 profile**（分期交付；分期不改变总体目标）。

| 能力 | 目标级别 | 关键要求 |
|---|---|---|
| Discovery 1.0（完整元数据） | **M（v1 必须）** | `issuer`（稳定 URL、与发现地址精确一致）、`authorization_endpoint`、`token_endpoint`、`userinfo_endpoint`、`jwks_uri`、`revocation_endpoint`、`introspection_endpoint`、`end_session_endpoint`、`response_types_supported`、`grant_types_supported`、`subject_types_supported`、`id_token_signing_alg_values_supported`、`scopes_supported`、`token_endpoint_auth_methods_supported`、`claims_supported`、`code_challenge_methods_supported` 等；与实现一致 |
| JWKS / 密钥 | **M** | RSA/EC 可配；active/passive key + kid 轮换、不重启生效；加载/重复 kid fail-loud；缓存头；私钥永不导出；密钥源可插拔（文件/DB/KMS 适配位） |
| 授权码 + PKCE（OIDC Core） | **M** | `/authorize` + `/token` `grant_type=authorization_code`；PKCE S256 强制（公共客户端必须，机密客户端推荐）；redirect_uri 精确匹配（per-client）；`state`/`nonce` 防重放；授权码一次性/短 TTL（哈希存储）；ID Token 规范 claims（`iss/sub/aud/exp/iat/nonce/auth_time/at_hash`） |
| Refresh Token | **M** | `/token` `grant_type=refresh_token`；rotation + reuse detection（BCP）；哈希存储；TokenVersion/会话撤销；标准错误（`invalid_grant` 等） |
| UserInfo endpoint | **M** | OIDC Core §5.3；Bearer access token；按 scope 返回标准 claims；`sub` 与 ID Token 一致；本地 profile/因素派生 claims 映射 |
| Token Introspection (RFC 7662) | **M** | `POST` + client 认证；`active:true/false`（含过期/撤销/黑名单/TokenVersion）；不泄露超出必要信息；限流/审计 |
| Token Revocation (RFC 7009) | **M** | client 认证；撤销 access/refresh（按 client 归属校验）；返回 200/标准错误 |
| RP-Initiated Logout (`end_session`) | **M** | `id_token_hint` + `post_logout_redirect_uri` 白名单；清理 SSO 会话；可选 `state` |
| Back-Channel Logout | **O（后续）** | `backchannel_logout_supported` 等标志 + 通知 client 回调（按 client 配置注册 URI，签名 logout token） |
| Client 注册表与客户端认证 | **M** | `client_id` + secret（哈希/密文存储，支持 `client_secret_basic`/`client_secret_post`；`private_key_jwt` 预留可选）；redirect URIs、post-logout URIs、grant types、scopes、audience、enabled、trusted/consent 标志；管理 API（权限/opt-in）；配置 seed 只读引导（DB 权威单源） |
| Scopes / Audience / Claims 映射 | **M** | scope 到 claims 的映射声明；每资源服务器独立 audience（RFC 8707 资源指示可后续支持）；token 含 `scope`、`azp`、`aud`；**`aud`/`iss` 校验策略只归领域配置节（`TKWF:AuthCenter`）、默认强制、Web 层无对应开关**（评审 P1-5）；`sub` 稳定；token 含 `nbf`、时钟偏差（ClockSkew） |
| `client_credentials` | **M** | **签发归 AuthCenter 签发域**（持有客户端注册表；服务间基线，与框架 ADR105 衔接）；client 认证 + scope/audience；短 TTL。**token exchange（RFC 8693）归属**：AuthCenter 签发域（token 签发/委托与 client/scope/aud 同域；若未来跨联盟委托由 Federation 作为独立 issuer 发布，则在其 issuer 下用同一内核实现）——转达框架组澄清 ADR105 |
| 标准错误与响应 | **M** | 标准端点：OAuth 2.0 错误 JSON（`error`/`error_description`/`state`）与 RFC 6750 `WWW-Authenticate`；私有便捷 REST 可保留既有信封（不混用） |
| SCIM 2.0 供应面（Users 子集） | **O→M（企业目录场景）** | `/scim/v2/Users` CRUD + PATCH（`active:false` 即停用并撤销全部会话/refresh）、过滤（`userName`/`externalId`）、分页、`ServiceProviderConfig`；Bearer/服务凭证鉴权；映射领域供应契约（幂等、冲突、单 UoW）；**跨进程供应单一路径=SCIM 端点**（领域契约是其实现层，不作第二对外契约；评审 P2-7）；新增协议端点（含 SCIM）匿名/公开面按 ADR179 D7/G-05 登记契约公开面（评审 P2-6） |
| `id_token` / JWT access token 规范 | **M** | 访问令牌 JWT（`typ=at+jwt` 可选声明；`iss/aud/sub/exp/iat/nbf/jti/scope/azp` 等）；`RS256` 起步，可扩展 `ES256`/`PS256` 白名单；密钥 kid 匹配；签名校验严格；黑名单/TokenVersion 校验 |
| 授权码/refresh/票据/重置码存储 | **M（加密/哈希基线）** | 全部哈希存储（不存明文票据/token）；一次性 CAS 消费；TTL；日志脱敏 |
| 密码存储 | **M（服务端）** | 服务端盐哈希（PBKDF2-SHA256 自描述多参数可配；后续可扩展 Argon2id）；常量时间比较；支持重哈希升级；策略（复杂度/历史/轮换/泄露库钩子）；不提供客户端派生哈希作为标准路径 |
| 高级/未来能力 | **O（边界外/后续）** | Dynamic Client Registration (RFC 7591/7592)、Token Exchange (RFC 8693)、PAR (RFC 9126)、DPoP (RFC 9449)、mTLS (RFC 8705)、Device Grant (RFC 8628)、CIBA、SAML 2.0（不做，SAML 统一交 Federation 或其他扩展）、OpenID Federation（不做） |

**明确非目标/边界**：不做 SAML AS/LDAP 服务器、不做账号数据模型 provider 抽象（标准 claims 是互操作面，迁移即数据迁移）、不做「一个配置枚举切换 IdP」假切换（替换靠标准协议+配置）、不做要求客户端派生密码哈希的私有口令协议、不做完整 OAuth 同意 UI 产品（第一方 trusted client 可免同意，第三方同意后续可选）、不做第三方 OIDC 认证流程的官方认证（以测试矩阵对标准行为锁定）。

### 3.4 关键支撑设计

**(1) 协议内核 + Issuer SPI（D2）**
- 框架 `Utility.OAuthServer`（纯 BCL、无框架依赖，镜像 `Utility.OAuthClient`）：协议模型/校验/构建/错误/发现/JWKS/keyring/PKCE/ID Token/授权码/客户端认证/内省/撤销/登出原语；不依赖 ASP.NET/DI；调用方（扩展端点）提供 HTTP 映射与存储 SPI。
- **Issuer SPI 接口随框架 `Utility.OAuthServer` 发布（纯 BCL 窄面，评审 P1-3；不放 AuthCenter.Abstractions）**：`IOAuthClientRegistry`、`IOidcUserClaimsProvider`、`IAuthorizationCodeStore`、`IRefreshTokenStore`、`ISessionStore`、`ISigningKeyRing`、`ILoginInteractionCoordinator`（发起登录、完成挑战、续接授权请求）、`IConsentService`（可选）。
- AuthCenter 实现 SPI（基于自身实体/门面）；Federation/token2 未来可复用同一内核/SPI（不各写一套协议）。**框架转达须列全三处既有边界与两处归属裁定**（评审 P1-1）：① ADR103 决策 7（端点面归 Federation v0.2.0）；② ADR103 §五.8（token2 与标准 OIDC 平行提供不收敛）；③ ADR105（服务间 OP=Federation v0.2.0）；并裁定 **client_credentials 与 token exchange 均归 AuthCenter 签发域**（判据：token 签发/委托与 client 注册、scope/audience 同域；Federation 仅联盟外部身份与 token2 issuer，复用同一内核）。**框架组回执前 WP-A 不启动实现**（可先写接口设计草案）。

**(2) 登录交互契约（D3）**
- `/authorize` 校验后若未满足会话/prompt：生成**一次性、短 TTL、绑定 client+redirect+state+nonce+PKCE 的 `auth_request` 句柄**（防 CSRF/会话固定），重定向到配置的 `LoginUiUrl`（或 UI 包路由）；登录 UI 通过**OP 内部登录步骤 API**（因子扩展提供能力；标注为 OP 内部面、**不是可替换契约**，评审 D3）完成密码/SMS/外部 IdP/MFA/step-up，获得「已认证主体」后调用 `complete` 端点（挑战绑定/防 CSRF/一次性消费）换取授权码并回跳 `redirect_uri`（state）。
- UI 可选用扩展 UI 包（如 Blazor/RCL/前端模板）或宿主页面；领域/协议层不含 UI。与第三方 IdP 替换后，消费方应用只走标准 OIDC 重定向（不再自带登录页逻辑）。

**(3) 认证因子 SPI 与策略编排（F9）**
- 第一因素因子 SPI：`IAuthenticationMethod`（`AuthCenter.Abstractions`，范式对齐 MFA 的独立 `IMfaMethod`）经 `TryAddEnumerableConstructible` 注册：Password（框架 `PasswordHasher` 服务端校验，新加登录成功重哈希钩子）、Sms（委托 `ISmsCodeService` + Captcha 门禁）、Email OTP（复用 `IEmailSender`）、ExternalIdp（复用 Federation `ExternalIdpAuthenticator`/`ISsoChannel`）；**MFA 作为独立第二因素扩展保持零依赖**（TOTP/SMS/wechat_code 在 MFA 扩展内；AuthCenter 不引用 MFA，MFA 不引用 AuthCenter）；step-up/ACR/AMR 由登录交互编排衔接（OP 内部面/消费方装配），不交叉依赖。
- AuthCenter 负责：登录挑战状态机（多步/step-up）、账号状态与锁定/频控（`IRateLimitCheck`，多实例 SQL 版；key 约定 `oauth:*`）、审计（SecurityLog）、ACR/AMR/`auth_level`、策略（`EnabledAuthTypes` 领域配置 fail-closed）。Passkey/WebAuthn 当前仅有预留枚举（`AuthFactorTypes.Passkey=6`），将来按新因子扩展接入。
- 登录完成生成标准会话（SSO 会话，供 `prompt=none`/`max_age`/`end_session`/back-channel logout 使用）。

**(4) 客户端注册表 / 多租户与 issuer 模型（D5）**
- 客户端注册表为签发域实体（SG1 实体 + 管理 API（`AuthCenter.Admin` 权限、opt-in）+ 配置 seed 只读、DB 权威单源）。字段：`ClientId` 唯一、`SecretHash`/密文、`RedirectUris`（JSON `[MaxLength(-1)]`）、`PostLogoutRedirectUris`、`GrantTypes`、`Scopes`、`Audience`、`RequirePkce`、`Trusted/ConsentRequired`、`IsEnabled`、时间戳/审计列。
- **issuer = 稳定 URL 的安全边界**：每租户/安全域独立 issuer URL（如 `https://host/{prefix}/auth` 或反代/路径基址）；每 issuer 一套客户端/密钥/策略/会话（silo 模式：每租户库/实例，框架多租户连接串/环境上下文原生支持）；集中式多应用共享一个 issuer（多 client）。pooled 多租户（单 issuer + `tid`/`org` claim）作为可选演进（框架资源服务器已有 `TenantClaimName`/`TokenIssuers` 基础，设计清楚边界，不把租户硬编码进协议内核）。
- 多租户验证方：支持可信 issuer 列表/模板（框架 `TokenIssuers`/`Audience`），避免「任意 issuer 接收」；文档给出每租户 issuer/密钥规划模板。

**(5) 加密与密钥治理（F10/安全基线）**
- 签名密钥：`ISigningKeyRing`（kid→key，active/passive 状态，来源文件/数据库/后续 KMS/HSM 适配器），支持不停机轮换与 JWKS 同步；加载失败、重复 kid、kid 缺失均 fail-loud；私钥仅留签名进程/密钥源。
- 令牌/凭据：access JWT 短 TTL；refresh token/授权码/票据/重置码高熵随机 + SHA-256 哈希落库 + 一次性 CAS 消费；客户端 secret 哈希（`PasswordHasher` 或 PBKDF2/Argon2id）或密文（`ICredentialProtector`/keyed `ISymmetricKeyProvider`），不落明文；审计日志不记凭据/令牌明文。
- 密码：服务端盐哈希自描述格式（`{alg}.{iterations}.{salt}.{hash}` 等可配置；框架 `PasswordHasher` 可复用并演进）；支持重哈希升级；导出加密包（需密钥解包、显式权限、审计）。
- 传输/配置：HTTPS 强制（反代 `ForwardedHeaders` 信任边界）、cookie/redirect/CSRF/state/nonce/PKCE 防护；启动时配置校验（Issuer/Audience/客户端/密钥/限流后端/生产模式）。

**(6) 生命周期与迁移（F10/F11，D4）**
- 领域 `IAccountProvisioning`：单步幂等供应（创建账号、绑定因素、必须改密/一次性激活、停用撤销会话）；**不接收预计算客户端哈希**（仅受 TLS 保护的即时口令或一次性激活令牌/重置流程，服务端哈希）；同 UoW。
- **SCIM 2.0 服务端子集**（外部企业目录/HR 场景）：映射领域供应契约；PATCH 原子、`active:false`⇒停用+撤销全部会话/refresh；过滤/分页；Bearer 服务凭证；`ServiceProviderConfig` 声明支持子集（不伪装全量 SCIM）。**跨进程供应单一路径 = SCIM 2.0 端点**（含平台→租户等内部跨进程场景；领域 `IAccountProvisioning` 是 SCIM 适配的实现层，不作为第二对外契约，评审 P2-7）；新增协议端点（含 SCIM）匿名/公开面按 ADR179 D7/G-05 登记契约公开面（评审 P2-6）。
- **导出/迁移**：标准导出包（JSONL 带 schema 版本/issuer/账号/因素元数据/可导出口令哈希、加密、显式权限+审计）+ 导入工具（AuthCenter 恢复/导入）+ 迁移 runbook（issuer 规划、双跑/切换、MFA/会话/refresh 需重绑/重登、口令哈希可迁条件）；不做通用任意目标 ETL（目标 schema 未知，属替换项目独立方案）。
- **SPA/浏览器端标准端点 CORS**：`/auth/userinfo`、`/auth/token`（及 `/authorize` 重定向交互）在 SPA 场景的 CORS/预检策略纳入 WP-B 验收（评审 P2-8）；`/auth/introspect`、`/auth/revoke` 仅服务端调用按 client 认证，不开放通配 CORS。
- 文档化替换演练清单与接入自评表（反模式：全端点关闭却挂扩展、读凭据存储、手写认证面、多实例进程内频控、Issuer 非 URL、缺 Audience 等）。

**(7) 开发者体验（F5/F8）**
- 接入推荐顺序：标准 OIDC/OAuth2 库（前端/移动）→ 框架 `OAuthResourceServerWebExtension` + `IDomainUserRestorer`（资源服务器）→ 框架 `Utility.OAuthClient`（服务端 client，含 client_credentials）→ 仅私有便捷能力用 `TKWF.Ext.AuthCenter.Client`（薄包，Abstractions 单源，`IHttpClientFactory`/DI/Fake handler；无实体零扩展装配，不要求启用 AuthCenter 扩展即可引用）。
- 既有私有能力（票据 exchange/redeem、SMS 便捷登录、管理端）保留由 Client 包封装；契约变更走 Abstractions/版本线/适配通知。

### 3.5 已有扩展模块复用与协同矩阵（先查已有，不重复造）

> 依据用户要求「注意检查已有扩展模块，是否用已有部分而不必新增，或一起调整、补充」；四路并行盘点（KeyStore/TrustCenter/AuthSurface、Identity/Account/MFA/SmsCode/Captcha、Federation/框架 OAuth、运维/UI）证据锚点见本节及 §七。**原则：能复用原样复用；语义不同的保持独立但对齐；确无能力的才新增；联动修改一并列入工作包。**

#### 3.5.1 直接复用（原样或小幅扩展）

| 现有资产 | 用于目标设计 | 复用方式 | 证据锚点 |
|---|---|---|---|
| 框架 `PasswordHasher`（PBKDF2-SHA256，自描述 `{iterations}.{salt}.{hash}`，16/32 盐、100k~5M、常量时间、fail-closed） | 服务端口令哈希/校验（D1）、客户端 secret 哈希（可选） | **原样复用**；AuthCenter 侧新增登录成功重哈希钩子；不新建哈希器 | `_TKWF/_Framework/Utility/Cryptography/PasswordHasher.cs:10-99` |
| 框架 `ICredentialProtector`/`AesGcmCredentialProtector` + keyed `ISymmetricKeyProvider`/`FileSymmetricKeyProvider` | 客户端 secret 密文、敏感列加密（at-rest） | **原样复用**（注意：对称密钥提供器≠签名密钥环，后者见 §3.5.3 新增） | `_TKWF/_Framework/Core/AuthController/ICredentialProtector.cs:8-34`；`_Framework/Core/KeyManagement/ISymmetricKeyProvider.cs:1-22` |
| 框架 `Utility.OAuthClient` 内部原语：`Pkce.CreateS256Challenge`、`StateGenerator`、`IdTokenDecoder`/`IdTokenValidationParameters`、`OidcDiscoveryResult`、`OAuthProtocolException`、`ClientAuthenticationScheme` | `Utility.OAuthServer` 内核内部复用（不重复实现） | **原样复用**（服务端签发/校验新增部分才新建） | `_TKWF/_Framework/Utility/OAuthClient/{Pkce.cs:14-26,StateGenerator.cs:11-14,IdTokenDecoder.cs:28-84,OidcDiscoveryResult.cs:17}` |
| 框架 `OAuthResourceServerWebExtension`/`OAuthResourceServerOptions`（Issuer/Audiences/TokenIssuers/TenantClaimName/AutoDiscoverJwksUri）/`IDomainUserRestorer`/`IBearerTokenVerifier`/`BearerTokenAuthenticationMiddleware` | 资源服务器标准验签与身份恢复 | **单 issuer 原样复用**；silo 多 issuer 场景需扩展 per-issuer JWKS（见 §3.5.2 调整清单） | `_TKWF/_Domain.Infrastructure/Web/OAuth/OAuthResourceServerOptions.cs:12-49`；`OAuthResourceServerMiddleware.cs:62-105` |
| 框架 `IProtocolEndpointBuilder.OnHostRoot()` + 模块前缀/路由占位注册 | 标准协议端点挂载（`/auth/*`） | **原样复用**（AuthCenter 现有 Discovery/JWKS 已用） | `_TKWF/.../IProtocolEndpointBuilder.cs:10-44`；`AuthCenterWebExtension.cs:167-175` |
| SmsCode `ISmsCodeService`（scenes/scene 门禁/频控/落库）+ Captcha `ICaptchaService` | SMS 登录因子与 CAPTCHA 门禁 | **原样复用**（新 scene 才扩 SmsCode.Abstractions） | `SmsCode.Abstractions/ISmsCodeService.cs:70-82`；`Captcha.Abstractions/ICaptchaService.cs:15-22`；`AuthCenter/SmsVerificationService.cs:58-103` |
| Federation `ExternalIdpAuthenticator`/`ISsoChannel`/平台库 | ExternalIdp 登录因子 | **原样复用**（不另造外部 IdP 通道） | `_Framework/Federation/ExternalIdpAuthenticator.cs:38-48`；`Federation.Abstractions/ISsoChannel.cs:66-83` |
| RateLimiting `IRateLimitCheck` + `SqlCountRateLimitCheck` | 标准端点限流（token/introspect/revoke/login/authorize） | **复用 Domain 点检查原语**（key 约定 `oauth:token:{clientId}` 等；服务端端点不用 Web 中间件按 IP 分区；多实例必须 SQL 版+启动诊断） | `_Framework/RateLimiting/SqlCountRateLimitCheck.cs:10-124`；`_Framework/RateLimiting/README.md:112-123` |
| SecurityLog `ISecurityLogSink` + 事件模型 | 认证/授权安全事件（client 认证失败、token 签发/撤销/重用、consent、登录） | **复用** + 小扩：新增事件常量/启用 `CategoryAuthorization`；如需按 client 取证可扩 Entry 字段（Abstractions 破坏性→更新 API 基线） | `SecurityLog.Abstractions/ISecurityLogSink.cs:11-18`；`SecurityLogEventTypes.cs:11-63`；`SecurityLogEntry.cs:19-28` |
| Permissions `[RequirePermission]` + 权限贡献者 | 管理 API 权限（client/密钥/导出） | **原样复用范式**；新增权限键（`AuthCenter.Clients.Manage`/`AuthCenter.Keys.Rotate`/`AuthCenter.Export` 等）与 opt-in 开关 | `Permissions.Abstractions/RequirePermissionAttribute.cs:23-32`；`AuthCenterPermissionNames.cs:8-12`；`AdminAccountsEndpoints.cs:21-45` |
| HealthCheck `AddDatabaseHealthCheck<TEntity>`/`AddCheck<THealthCheck>` + 单 `/health` | DB/密钥环只绪探针 | **复用扩展机制**（不新造健康端点）；在 AuthCenter 侧新增密钥环/DB 探针；注：无 liveness/readiness 分离（现有边界，另评估） | `_Framework/HealthCheck/HealthCheckWebExtension.cs:32-53`；`DatabaseHealthCheck.cs:32-78` |
| AuditLogging `IBusinessAuditWriter`/`SaveStrictAsync` + `IAuditExportService`（三面统一导出） | 业务事实审计（client 创建/secret 轮换/密钥轮换/consent/导出）+ 合规导出 | **复用**；AuthCenter 目前零 AuditLogging 引用，需新增接线；导出复用 `IAuditExportService`，不自建导出器 | `AuditLogging.Abstractions/IBusinessAuditWriter.cs:14-26`；`IAuditExportService.cs:10-32` |
| Emailing `IEmailSender` | 邮箱 OTP/重置/通知 | **复用为唯一发信通道**（注意失败静默；Email OTP 的码生成/校验/频控/Captcha 由 AuthCenter 因子实现） | `Emailing.Abstractions/IEmailSender.cs:14-18` |
| UI 机制：`UI.Abstractions.IPageContributor` + RCL（组件）+ 消费方页面；`@tkwf/tsclient`（仅业务 REST，不覆盖协议端点） | 登录/同意 UI 与客户端 | 登录 UI 走「`LoginUiUrl`/消费方 UI 或扩展主包 `IPageContributor` + RCL 组件」；**无现成登录 UI/RCL 可复用**；协议端点不经 tsclient；`.NET` 侧仅框架 `TKWF.Domain.Api`，AuthCenter 仍新增薄客户端包 | `UI.Abstractions/IPageContributor.cs:28-35`；`docs/扩展模块通用指南.md:203-217`；`docs/适配通知/v4.10.174-适配通知.md:20-29` |
| Settings/FeatureManagement/DataDictionary | 运行时散值/灰度门 | **不用于客户端注册表**（DB 实体权威）；端点暴露开关仍单源 `AuthCenterEndpointOptions`（P13，不得双源）；`LoginUiUrl` 等归领域 Options | `_Framework/Settings/SettingsOptions.cs:19`；`_Framework/FeatureManagement/FeatureOptions.cs:5-16`；`AuthCenterEndpointOptions.cs:5-16` |

#### 3.5.2 保持独立但对齐/联动修改（不合并/不重复造）

| 现有模块 | 定位与边界 | 本轮动作（对齐/微调） | 证据锚点 |
|---|---|---|---|
| **KeyStore（已废弃/仅文档）** | `_Framework/KeyStore` **已不存在**；仅 `docs/KeyStore/ADR` 记录「签名密钥统一/KeyRing/HSM」为未触发演进（触发条件=独立 OAuth 服务器/HSM） | **不复活 KeyStore 扩展**；本设计即触发条件 → 在新框架 `Utility.OAuthServer` 内新增 `ISigningKeyRing`（纯 BCL）+ 适配器；更新 KeyStore ADR/路线图指针说明已由 OAuthServer 承接；后续将 AuthCenter `TokenService` 与 TrustCenter `Token2Service` 密钥加载迁移到同一 KeyRing | `docs/KeyStore/ADR/ADR-KeyStore-密钥管理抽象上提主框架.md:38-41,88-90`；`docs/KeyStore/v0.2.0-E4密钥管理抽象-开发方案.md:46-52,213-217`；`AuthCenter/TokenService.cs:462-549`；`TrustCenter/Token2Service.cs:181-252` |
| **TrustCenter** | 独立信任/联盟签发域（token2 ES256、accesscode、密封票据、`SsoClientEntity`=SP 注册+origin 白名单+secret/HMAC）；**非** OAuth client 注册表；README 明示不对外/零平台协议实现 | **保持独立**：AuthCenter 新建标准 OAuth client 注册表（不等同 `SsoClientEntity`）；token2 作为第二 issuer 后续复用 `Utility.OAuthServer` 内核/`ISigningKeyRing`（不平行两套 OIDC 协议实现）；复用其 AuthorizationCode/SealedTicket 的 CAS+哈希设计范式（不贸然合并代码/接口） | `_Framework/TrustCenter/SsoClientEntity.cs:17-62`；`TrustCenter/Token2Service.cs:58-164`；`TrustCenter/README.md:3-11`；`docs/TrustCenter/信任中心-使用指南.md:165` |
| **AuthSurface** | 授权面（批次/兑换/我的应用）+ `AuthAppEntity` **仅展示目录**（AppId/AppName/Icon/IsEnabled），自包含分发 ADR | **保持独立**：不以 `AuthAppEntity` 作 client 注册表（无 redirect/secret/grant 字段）；可对齐 `AppId` 命名/未来投影；不得把 AuthSurface 拉进 AuthCenter 代码依赖 | `_Framework/AuthSurface/Entities/AuthAppEntity.cs:10-44`；`_Framework/AuthSurface/README.md:8-16,87-89` |
| **Federation** | 对外身份连接层（10 个 `/feberation/*` 私有端点、外部 IdP channel、sub-app bridge）；无标准 OIDC OP 端点；token2/JWKS 在 TrustCenter | **保持独立/兼容**：`/feberation/*` 保留；不新建第二套 OIDC 实现；后续 token2 按共享内核收敛；复用 `ExternalIdpAuthenticator`/`ISsoChannel` 为 ExternalIdp 因子；框架转达澄清其 OIDC 面只服务 token2 联盟域 | `FederationWebExtension.cs:96-133`；`docs/Federation/联邦互联-使用指南.md:700-716` |
| **Identity** | 独立账号模型 `UserEntity`（userName-keyed long Id）+ `UserManager`/密码哈希（框架 `PasswordHasher`）；与 AuthCenter UId-keyed **平行不互认**（ADR/AuthCenter README 明示）；`IdentityPasswordManager` 仅 Account 用 | **保持独立**：不合并 `UserEntity`/`UserManager`；只复用框架 `PasswordHasher`；密码校验门面 **AuthCenter 域内**（基于 `AuthFactorEntity(FactorType=1)`，不跨模型）；不为 Identity 复用而建第二套抽象 | `Identity/UserManager.cs:132-174`；`AuthCenter/README.md:315`；`IdentityPasswordManager.cs:30-68` |
| **Account** | 框架 userName 账户锁定/重置/登录历史；与 AuthCenter 的 UId 体系**归属冻结**（不读写/不合并/不双写） | **保持独立**：沿用 AuthCenter 自有的 `AuthLoginAttempt`/`AuthAccountFreeze`/`PasswordResetCode`/`PasswordHistory`/`TokenVersion`；不借用 Account 契约（符合冻结 ADR） | `docs/AuthCenter/ADR/ADR-AuthCenter-锁定重置登录尝试归属冻结.md:15-16,44-46` |
| **MFA** | 独立第二因素挑战扩展（TOTP/SMS/wechat_code、恢复码），**零扩展依赖**；`IMfaMethod` 为可扩展因子范式；无 Passkey/WebAuthn | **保持零依赖**：AuthCenter 不引用 MFA、MFA 不引用 AuthCenter；AuthCenter 第一因素 SPI **对齐 `IMfaMethod` 范式**但不共用同一接口；step-up/ACR/AMR 由登录交互编排衔接；Passkey 为将来新因子扩展（现仅预留枚举） | `MFA/IMfaService.cs:24-69`；`MFA/IMfaMethod.cs:14-42`；`TKWF.Ext.MFA.csproj:25-42`；`docs/MFA/转达回复-微信口令MFA通道-Q1-Q5裁定.md:80` |
| **AuthCenter 既有代码（自身演进，不另起炉灶）** | 现有 13 实体、`IAuthAccountService`/`IAuthFactorService`/`AuthGrant`/`OAuthTicket`/`TokenService`、12+6 端点切片、`IAuthenticationProvider` 认证矩阵、`AuthCenter.Abstractions` 契约 | **原地演进**：复用账号/因素/授权/票据/冻结/黑名单/管理端点切片；`IAuthenticationProvider` 收敛为 `AuthCenter.Abstractions` 的因子 SPI（不保留双轨）；新增 client 注册表/SSO 会话/consent 实体；`TokenService` 密钥加载迁 `ISigningKeyRing`；Discovery/JWKS 改读 KeyRing | `AuthCenter/IAuthAccountService.cs:23-49`；`AuthCenter/IAuthenticationProvider.cs`；`AuthCenterWebExtension.cs:125-175` |
| **框架 AuthController/DomainUserHelperBase/ChallengeTokenService/WebSessionManager** | 框架自有 userName 登录/挑战票据/浏览器 Cookie 会话；与 OIDC SSO 会话不是同一物（缺 client/redirect/state/nonce/PKCE 绑定与 `auth_time/acr/amr/sid`） | **保持独立**：不重载 `ChallengeTokenService` 做 `auth_request`；新 OIDC SSO 会话 `ISessionStore` 独立（可引用框架会话 Key）；原框架会话继续服务既有消费方/UserInfo 域；`UseWebSession` 仍由宿主装配 | `_TKWF/.../AuthController/ChallengeTokenService.cs:16-78`；`WebSessionManager.cs:22-268` |
| **框架 `ISymmetricKeyProvider`（KeyManagement）** | 仅对称 at-rest 加密（AES-GCM/file/keyed），无轮换/kid/HSM/签名能力 | **不复用为签名 KeyRing**（职责不同）；保留用于 secret/payload 加密；签名密钥环为新增 `ISigningKeyRing`（见 §3.5.3） | `_TKWF/_Framework/Core/KeyManagement/ISymmetricKeyProvider.cs:1-22` |

#### 3.5.3 确需新增（无现有能力）

| 新增项 | 归属 | 理由（为何不能复用） |
|---|---|---|
| `TKWF.Utility.OAuthServer` 协议内核 + Issuer SPI（纯 BCL）+ `ISigningKeyRing`（+ file/DB/KMS 适配） | 框架（WP-A，转达框架组） | 现有仅客户端原语；服务端协议/密钥环/SPI 全缺；KeyStore 已废弃且其未触发项现由本设计承接 |
| 框架资源服务器 per-issuer JWKS 路由 | 框架（WP-A 附带转达） | 现 `TokenIssuers` 支持多 issuer 但 `JwksUri` 仅单个，silo 每租户 issuer/JWKS 需扩展（单 issuer 仍原样复用） |
| AuthCenter 标准协议端点（authorize/token/userinfo/introspect/revoke/end_session）+ client 注册表实体/管理 API + SSO 会话/consent 实体 + SCIM 端点 + 导出/导入工具 + 口令重哈希迁移 | AuthCenter（WP-B/C/D） | 现有仅 Discovery/JWKS 2 端点与 13 表中无 client/session/SCIM；无既有可替换实体 |
| 登录交互契约（`auth_request`/登录步骤/complete） | AuthCenter + UI 包/消费方（WP-C） | 现有 ChallengeToken 不绑定 client/redirect/state/nonce/PKCE；现无登录 UI 包 |
| `TKWF.Ext.AuthCenter.Client` 薄包 | 扩展新包（WP-E） | 框架仅在 TS 有 tsclient（不覆盖协议端点）/.NET `TKWF.Domain.Api` 非 AuthCenter 便捷契约；无既有等价包；B-002 按用户裁定变更 |
| 可选 UI 包（登录/同意组件，如需要） | 新包（按 UI 机制/规则，WP-C 评估） | 现有仅 `UI.Abstractions`，无任何 UI.RCL；如做必须遵守页面贡献/组件分层；尽量先由消费方 UI/主包贡献，避免不必要的 UI 包 |
| 新增/联动修改已有扩展的配套 | 既有扩展小改（随 WP） | SecurityLog 事件常量/字段；Permissions 新权限键；AuditLogging 接线；HealthCheck 新探针；KeyStore 文档指针；TrustCenter/Federation 后续接入统一内核；AuthSurface `AppId` 约定对齐（后续可选投影）；`AuthCenter/extension.manifest.json` 表数/能力与 `api-baseline` 更新；新增包 manifest→`gen-versions`→`gen-catalog`→slnx→部署前缀→健康自检全链路 |

> **结论**：零个已有扩展被替换/推翻；**原样复用 12 项、保持独立+对齐 9 项、确需新增 6 项**。所有新增均落在「框架协议原语/密钥环」「AuthCenter 签发域标准面」「薄客户端包」三处必要边界内；现有扩展的联动修改纳入各 WP 验收，避免「新增一套、老能力闲置」。

### 3.6 现状差距对照（仅用于迁移过渡，不约束设计）

| 目标要求 | 现状 | 过渡方向 |
|---|---|---|
| 完整 OIDC/OAuth2 OP + 标准端点 | 只有 Discovery（2 字段）+ JWKS；无 authorize/token/userinfo/revoke/introspect/end_session/ID Token/client registry/scope；`/verify` 非 RFC 7662 | 按 WP-A/B 新增标准面；私有端点保留为便捷面并逐一标注、消费者迁移后清理 |
| 协议内核复用 | 协议逻辑散在 AuthCenter；Federation token2 各自规划 | 框架 `Utility.OAuthServer` 原语；AuthCenter/Federation 共享内核与 SPI |
| 服务端密码哈希 | 客户端派生 PBKDF2（SecretHash 被消费方/消费方 helper 直接解密校验，DMP/Edu 两份重复） | D1 服务端哈希 + 既有 PBKDF2 服务端校验并重哈希；验证门面供过渡/内部使用；旧 SecurePassword 标准路径淘汰 |
| 客户端接入 | 消费方手写 2 份兑票客户端 + 10+ 自建认证端点；错误/路由漂移 | `AuthCenter.Client` 薄包 + 标准协议库/框架 OAuthClient/ResourceServer；消费方删除自建认证面 |
| 账号供应 | DMP 自建 `/internal/accounts/provision` 并复制编排；无 SCIM | 领域供应契约 + SCIM 2.0 适配（外部目录）；消费方迁到标准/契约 |
| 多租户/多实例 | 每租户库各自一套，缺选型/issuer 规范；多实例频控内存回退无提示 | 多租户 issuer 规范 + 集中式/每租户选型 + SQL 频控 + 启动诊断 |
| 密钥/加密 | 密钥 `Lazy` 加载不轮换；坏 PEM 报错误导/加载失败静默跳过；票据明文存 | keyring active/passive + fail-loud + 票据哈希化 + secret 哈希/密文 |
| 启动诊断/部署模板/迁移 | 基本缺失（Issuer 非 URL/Audience 缺失无提示；节点清单人工；无导出工具） | WP-F 诊断/模板/迁移 runbook/导出工具 |
| 治理文档 | 无标准面 vs 私有面/多租户/自评 | 指南重写：profile、选型、反模式、自评表、迁移 |

---

## 四、设计结论与边界重估

### 4.1 结论清单
1. **标准协议是产品契约**：AuthCenter 对外提供 OIDC/OAuth 2.1 Provider Profile v1（§3.3 表中 M 项，分期交付）与 SCIM 2.0 Users 子集适配（可选/企业目录场景）；私有 REST 降级为便捷扩展适配。
2. **协议内核标准化到框架原语**（与 `Utility.OAuthClient` 对称）：`Utility.OAuthServer`；端点装配与 Issuer SPI 实现归扩展签发域（AuthCenter / 未来 Federation token2 复用同一内核）。跨组转达框架组（D2）。
3. **AuthCenter 领域职责重构为「签发域」**：账号/因素/凭据/策略/会话/refresh/授权/票据/客户端注册表/供应/导出；第一因素因子经 SPI 组合（Password/SmsCode+Captcha/Email/Federation），MFA 独立零依赖不并入；管理 API 用 Permissions；审计用 SecurityLog（认证/授权事件）+ AuditLogging（业务事实/合规导出）；限流用 RateLimiting（SQL 版）；健康探测用 HealthCheck 扩展；实体/SG1/UoW/租户解析全走框架机制；新增客户端注册表、会话、同意（如需）实体（13→约 15-16 表，迁移脚本/适配通知）。
4. **密码服务端哈希为唯一标准路径**（D1），既有 PBKDF2 服务端重验并重哈希；SecurePassword 不再作为标准协议，客户端派生哈希不进入 Profile。
5. **登录 UI 解耦**（D3）：登录交互契约 + UI 包/宿主实现；`/authorize` 标准重定向；替换第三方 IdP 后消费方无需自带登录页。
6. **生命周期/迁移标准化**：领域供应契约 + SCIM 2.0 适配（外部目录）+ 导出包/导入工具 + 迁移 runbook；不做通用 ETL。
7. **开发者配套**：`TKWF.Ext.AuthCenter.Client` 极简客户端包（仅私有便捷/管理/供应契约；标准协议用标准库/框架原语）；`IPasswordVerificationService`（内部/过渡）；`OAuthClient`/`OAuthResourceServer` 双向互操作测试矩阵。
8. **治理**：启动诊断（分级 fail-fast/warn）、部署模板（集中式/多实例/每租户）、health/readiness、密钥轮换 runbook/工具、catalog/版本线/API 基线、文档反模式/选型/自评/替换演练。
9. **扩展机制利用**：`IProtocolEndpointBuilder.OnHostRoot()`（`/auth/*` 稳定协议面）与业务 REST/管理面（`/api/auth/*`，`MapGenerated`）分离；Abstractions 契约 + `TKWF0022`；扩展独立版本线 + 白名单/Enable 显式组合；SG1/DataService/UoW/AOP 帧/`User.Use<T>()`/租户解析；UI 包与页面贡献；HealthCheck/SecurityLog/RateLimiting/Permissions/Email/SmsCode/MFA/Federation 组合；`tsclient`/codegen/API surface 基线/目录/健康自检。

### 4.2 历史边界修订（D6，按用户「可变更、最优为准」）
| 历史边界 | 新裁定建议 |
|---|---|
| 台账 **B-002**「不新增 AuthCenter.Client SDK 包」 | **销号/改写（销号依据 = 用户 2026-12-30 明示「历史需求、可变更」裁定，按台账纪律落痕不静默删）**：允许新增极简无状态客户端包 `TKWF.Ext.AuthCenter.Client`（不启用扩展/零实体/SG1、纯客户端传输+契约封装）；保留「不做完整 SDK/账号模型抽象」范围边界 |
| ADR「部署形态与可替换性边界」§4.5：不做完整 OIDC AS（authorize/token/userinfo）、不新增包 | **修订**：升级为 OIDC/OAuth 2.1 Profile v1 目标（含 authorize/token/userinfo/revoke/introspect/end_session 等）；删「不新增包」；保留 SAML/CIBA/DCR 等高级边界与非目标（§3.3） |
| ADR「密码策略与口令协议」决策 1：客户端 PBKDF2 SecurePassword（服务端零明文） | **由 D1 取代**（若用户裁定服务端哈希）：标准路径服务端盐哈希；既有 SecurePassword 存储可服务端 PBKDF2 校验并重哈希迁移；SecurePassword 协议退出标准面 |
| 框架 **ADR103 决策 7**（端点面归 Federation v0.2.0）、**ADR103 §五.8**（token2 与标准 OIDC 平行提供不收敛）、**ADR105**（服务间 OP=Federation v0.2.0） | **需框架组澄清（转达三处，评审 P1-1）**：① 协议**原语 + Issuer SPI** 归框架 `Utility.OAuthServer`（纯 BCL 窄面）；② **用户账号签发域**的标准 OP 端点归 **AuthCenter**，Federation/token2 联盟域保留自身 issuer、复用同一内核（不平行两套协议实现）；③ **client_credentials 与 token exchange 归 AuthCenter 签发域**（判据：token 签发/委托与 client 注册、scope/aud 同域）；不设两套用户账号 OP；**框架组回执前 WP-A 不启动实现** |
| 2026-12-25 EXT-04 裁定：不提供跨门面原子写 | **维持**：单写者（AuthCenter 凭据唯一源）；消费方（DMP）改写 ADR16 退出条件；标准面下凭据写/改密归签发域，消费方不再双写 |

### 4.3 与原 EXT-01~07 映射
- **EXT-01 客户端**：从「按需兑票客户端」升级为 `AuthCenter.Client` 薄包（私有便捷+管理+供应契约）；标准协议走标准库/框架原语；B-002 变更。
- **EXT-02 密码校验门面**：过渡/内部使用（复用同一服务端校验核）；标准登录不再经私有存储格式。
- **EXT-03 provisioning**：领域供应契约 + **SCIM 2.0 适配**（外部目录/跨系统）；取消自定义跨进程端点为标准。
- **EXT-04 原子写**：维持单一写者；无扩展新契约。
- **EXT-05 部署模板/迁移**：模板+启动诊断+health/readiness + 导出/导入工具与 runbook（非通用 ETL）。
- **EXT-06 启动校验/协议面**：startup diagnostics + 标准 OIDC/OAuth 协议面全部纳入（推翻旧 Out of Scope）；back-channel 后续。
- **EXT-07 反模式/选型/自评**：扩展为「标准面 vs 私有面」「多租户/集中式」「替换演练/自评」。

### 4.4 对现有消费方的过渡原则（不驱动设计，仅执行安全）

- 内部测试期按 P11 断代：新标准面**增量新增**，旧私有面（票据/短信/密码/verify/grants/管理端/自建 `/auth/*`）仅作**短期过渡**保留并标注「便捷扩展」，**按台账纪律登记 B- 过渡边界条目（内容/清零节点/证据锚点，评审 P1-4）**；不做长期双轨。
- 过渡窗口规则（评审 P1-4）：① 文档只教标准路径（旧面仅标注迁移期可用/退出节点）；② **新接入禁止**走旧私有面；③ `IPasswordVerificationService`（EXT-02）等过渡门面写明退出节点；④ 各消费方迁移完成后逐项删除/断代清理，台账闭环时间盒。
- 迁移顺序建议：先落 WP-A 内核 + WP-B 标准面（含 Discovery/资源服务器互操作）→ 消费方先切验证/登录（可并行过渡）→ WP-C 登录 UI/密码切换 → WP-D 供应/SCIM/导出 → WP-F 文档/诊断/模板收口；每步版本线独立、适配通知+文字通知、台账登记。

---

## 五、立项建议（按设计结论的工作包与批次）

> 说明：均需独立开发方案 + Oracle 评审（Auto-GLM53→GLM54）+ 实施（可并行 Auto-DSF）+ `code-reviewer`（Auto-DSF）+ 适配通知；跨框架项转达框架组；均为内部测试期断代策略（P11），不留双轨补丁。

| 工作包 | 范围 | 对应设计/原项 | 依赖/前置 | 优先级 | 关键交付与验收 |
|---|---|---|---|---|---|
| **WP-F 治理与运维（先行）** | 启动诊断（Issuer URL/Audience/密钥/CurrentKid/kid 重复/RateLimit 内存回退/RedirectUriWhitelist/IsProduction 组合）；部署模板（集中式/多实例/每租户/反代）；**健康/就绪探针复用 HealthCheck 扩展**（DB + 新增密钥环/写能力 `IHealthCheck`，不新增健康端点；liveness/readiness 分离现状缺口后续评估）；manifest/文档校正（含 `extension.manifest.json` 表数/能力、KeyStore ADR 路线图指针）；指南重写（Profile 边界、反模式、多租户 vs 集中式选型、自评表、替换演练清单）；**过渡窗口 B- 条目登记模板**（评审 P1-4） | EXT-05（模板/诊断）、EXT-06 诊断、EXT-07 | 无 | **P0** | 文档+小代码；测试诊断分级；健康自检通过；无需框架改动 |
| **WP-E 开发者复用（可并行）** | `TKWF.Ext.AuthCenter.Client` 薄包（Abstractions 单源、DI/HttpClientFactory、错误契约、Fake/Test handler）；`IPasswordVerificationService`（内部/过渡复用校验核，**写明退出节点**，评审 P1-4）；`IAccountProvisioning` 领域契约（幂等/单 UoW/激活令牌或 TLS 口令服务端哈希）；适配 DMP/Edu 迁移指北 | EXT-01/02/03、文档 | 用户裁定 B-002；D1（验证接口形态） | **P1（并行）** | 新包+门面+测试+适配通知；台账边界更新（B-002 落痕） |
| **WP-A 协议内核（框架转达）** | 框架 `Utility.OAuthServer` 纯 BCL 协议原语与 **Issuer SPI 接口（随内核发布，零依赖窄面）**：discovery/JWKS/keyring/PKCE/授权码/token/ID Token/client auth/introspect/revoke/end_session/标准错误/claims 映射；**内部复用 `OAuthClient` 的 `Pkce`/`StateGenerator`/`IdTokenDecoder`/`OidcDiscoveryResult`/异常模型**；**新增 `ISigningKeyRing`（+文件/DB/KMS 适配位，承接 KeyStore 已废弃的未触发演进；不复用 `ISymmetricKeyProvider`）**；**资源服务器 per-issuer JWKS 路由扩展（silo 多 issuer 场景；单 issuer 复用不变）**；转达框架组列全三处边界与归属裁定（评审 P1-1/P1-3） | D2；标准 Profile；§3.5 | **框架组回执前不启动实现**（可先写接口设计草案）；用户确认 D2 | **P1（核心前置）** | 框架原语单元/向量测试；与 `OAuthClient` 对称；零框架依赖声明保持；KeyRing active/passive 轮换/fail-loud 测试 |
| **WP-B AuthCenter 标准协议面 v1** | 用 WP-A 原语实现 Issuer SPI 与标准端点（`/auth/.well-known/openid-configuration`、`/jwks`、`/userinfo`、`/revoke`、`/introspect`、`/end_session`、`/authorize`、`/token`）；client 注册表实体+管理 API+配置 seed（**新实体，不复用/不改变 TrustCenter `SsoClientEntity` 与 AuthSurface `AuthAppEntity`**）；scope/audience/claims 映射；标准错误；token claims（`nbf/scope/azp/sid` 等）+ clock skew + `aud` 策略（**领域配置节、默认强制、Web 无开关**，评审 P1-5）；keyring active/passive 不重启轮换 + fail-loud（`TokenService` 密钥加载迁 `ISigningKeyRing`）；票据/授权码/refresh 哈希化；会话/SSO/登出（新 SSO 会话 SPI，不复用框架 `ChallengeTokenService`/`WebSessionManager`）；端点开关（Web fail-safe 默认在方案定）；**复用扩展接线**：SecurityLog 事件扩展（client 认证失败/token 签发/撤销/重用/consent，必要时扩 Entry 字段+API 基线）、Permissions 新权限键、RateLimiting `IRateLimitCheck`/SQL（`oauth:*` key）、HealthCheck 密钥环/DB 探针、AuditLogging `IBusinessAuditWriter`/`SaveStrictAsync`；**协议公开面按 ADR179 D7/G-05 登记（评审 P2-6）**；**SPA CORS 纳入验收（评审 P2-8）**；**拆 2a（资源服务器/机器侧）+ 2b（授权码登录流）两个独立迭代** | EXT-06 协议面；§3.3 M 项；§3.5 | WP-A 回执；D1（标准登录）、D3（登录 UI）、D5（client 注册表/租户） | **P1（核心）** | 2a：Discovery/JWKS/UserInfo/Introspect/Revoke/EndSession/token 语义/keyring/客户端注册表/标准错误/互操作（框架 ResourceServer 验签+撤销/内省+CORS）；2b：`/authorize`+`/token` 授权码+PKCE+ID Token+client_credentials+端到端（框架 OAuthClient/标准库约定）；安全验收门（PKCE/轮换/重放/撤销/会话）不可压缩；迁移 DDL/适配通知 |
| **WP-C 标准登录交互与因子编排** | 登录交互契约（`auth_request` 一次性/TTL/防 CSRF + 挑战绑定 → LoginUiUrl/UI 包 → complete）；**登录步骤 API 标注 OP 内部面、非可替换契约**；**UI 走「消费方 UI / 扩展主包 `IPageContributor` + RCL 组件」既有机制，可选 UI 包需按 UI 规则评审**；密码服务端哈希 **复用框架 `PasswordHasher`** + 既有 PBKDF2 校验/重哈希迁移 + 登录成功重哈希钩子；不接明文预哈希；**第一因素因子 SPI 对齐 `IMfaMethod` 范式**接线 Password / SmsCode+Captcha / Emailing / Federation ExternalIdp；**MFA 保持零依赖第二因素（不交叉引用）**，step-up/ACR/AMR 由登录编排衔接；Passkey 预留；登录会话/SSO；替换旧 SecurePassword 标准路径 | §3.3 登录流；EXT-02 过渡说明；§3.5 | WP-B；D1、D3 | **P1/P2** | 登录流程集成测试（密码/短信/外部 IdP；MFA 衔接由消费方/编排测试）；标准 OAuthClient 授权码+PKCE 端到端；安全测试（枚举/频控/PKCE/重放/会话撤销/auth_request 一次性 TTL 防 CSRF） |
| **WP-D 生命周期与迁移** | SCIM 2.0 服务端子集（Users CRUD/PATCH active/过滤/分页/ServiceProviderConfig；映射领域供应；停用撤销会话）；**跨进程供应单一路径=SCIM 端点**（评审 P2-7；不设领域契约第二对外契约）；导出包/导入工具（JSONL schema、加密、权限/审计、口令哈希可迁条件；**合规审计导出复用 AuditLogging `IAuditExportService`，自建仅账号/因素导出**）+ 迁移 runbook；多租户 issuer 规范/模板（每租户/集中式）；替换演练脚本/清单；公开面登记（P2-6） | EXT-03 扩展、EXT-05 迁移、EXT-07 选型、§3.4(6) | WP-B（client/issuer 模型）；D4 | **P2** | SCIM 冒烟/契约测试；导出/导入往返测试；迁移指引；适配通知；TrustCenter/Federation 后续接入统一内核的协调说明（不在本 WP 实施） |
| **跨批决策/ADR** | D1 密码架构 ADR（取代旧决策 1）；D2 协议内核/归属**三处边界**转达 + 框架回执；D3 登录 UI 契约 ADR；D5 客户端注册表/多租户模型 ADR；D6 边界修订（B-002 落痕销号/ADR §4.5）；更新指南/README/catalog/台账/任务看板 | §六 | 用户裁定 + Oracle | 立项前/各批前置 | ADR/转达/台账/边界条目闭环 |

**并行与批次建议（含评审 P1-2 估时重基线）**：
- **第 1 批（可立即并行，不依赖框架/大决策）**：WP-F（治理文档/诊断/模板）+ WP-E（Client 包/验证门面/供应领域契约初版）→ 独立小迭代，互不冲突；同时完成 D1/D2/D5 决策与 WP-A 转达文档。
- **第 2 批（核心，需 WP-A 框架回执先到）**：WP-A（框架原语）→ **2a / 2b 拆为两个独立迭代**（2a 资源服务器/机器侧；2b 授权码+PKCE+ID Token+client_credentials）；可用 Auto-DSF 并行端点/实体/测试子任务；安全验收门（PKCE/轮换/重放/撤销回归）**不可因排期压缩**，Discovery 不得伪端点（P2/P7）。
- **第 3 批**：WP-C（登录交互/密码/因子 UI）+ WP-D（SCIM/导出/多租户落地）+ 消费方适配与替换演练。
- **估量（评审 P1-2 重基线，原先 3~5/5~8 人日严重低估，已上调；单位=人日，按经验范围）**：WP-F 1~2；WP-E 4~8；WP-A 10~18；WP-B 24~40（2a 10~16 + 2b 14~24）；WP-C 10~18；WP-D 8~15；合计约 **57~101 人日**（可并行压缩，但安全门/测试不压缩；各 WP 方案评审后再细化）。

---

## 六、待用户/框架组裁定（立项前置）

| 编号 | 决策 | 推荐结论（理由） | 影响 |
|---|---|---|---|
| **D1** | 密码标准路径 | **改为服务端盐哈希（PBKDF2-SHA256 可配，后续 Argon2id），删除「客户端派生哈希作标准协议」；既有两个消费方的 PBKDF2 存储可服务端校验并重哈希，不需强制全量重置；SecurePassword 退为过渡/非标准**（OIDC 授权码流登录页/标准库要求，NIST/OWASP 基线；迁移哈希才可能导出）——Oracle 同意，须新 ADR 取代旧决策 1 | 推翻 ADR-密码策略决策 1；WP-C/WP-B；需用户明示 |
| **D2** | 协议内核落点/归属 | **框架 `Utility.OAuthServer` 纯原语 + Issuer SPI（随内核发布、零依赖窄面，不放 AuthCenter.Abstractions）+ `ISigningKeyRing`（承接 KeyStore 已废弃的未触发演进，不复用 `ISymmetricKeyProvider`）；扩展负责端点/签发域；AuthCenter 为账号域标准 issuer；Federation/token2 复用同内核、不另写一套；client_credentials 与 token exchange 归 AuthCenter 签发域**；转达框架组**列全三处边界**（ADR103 决策7、ADR103 §五.8、ADR105）+ **资源服务器 per-issuer JWKS 扩展**，**回执前 WP-A 不启动实现**（评审 P1-1/P1-3） | 需**转达框架组**；WP-A/WP-B 路线 |
| **D3** | `/authorize` 登录 UI | **登录交互契约 + 宿主/UI 包实现**（登录页不属领域/协议内核；可选最小内置 UI 包）；消费方应用只做 OIDC 重定向；**`auth_request` 一次性/TTL/防 CSRF 入验收；登录步骤 API 为 OP 内部面、非可替换契约**（评审 D3 条件） | WP-C；影响前端与扩展 UI 包 |
| **D4** | SCIM 范围 | **SCIM 2.0 服务端 Users 子集纳入生命周期面（外部企业目录/HR 必需）**；**跨进程供应单一路径=SCIM 端点**（领域契约仅实现层；评审 P2-7）；新增协议公开面登记（评审 P2-6）；Groups/Bulk 后续按需 | WP-D；可能新增表/端点 |
| **D5** | 客户端注册表/租户模型 | **签发域实体（SG1）+ 管理 API（Permissions/opt-in）+ 配置 seed 只读、DB 权威单源**；**issuer = 安全边界（稳定 URL）**；每租户独立 issuer（silo）与集中式单 issuer（多 client）两模式；pooled 多租户 later 可选；**`aud`/`iss` 校验只归领域配置节、默认强制、Web 无对应开关；端点开关默认值 fail-safe 在 WP-B 方案定**（评审 P1-5） | WP-B/WP-D；多租户文档/配置 |
| **D6** | 边界修订 | **B-002 销号/改写（允许极简 Client 包；销号依据=用户裁定，按台账纪律落痕不静默删）**；**ADR §4.5 修订（纳入 OIDC/OAuth 2.1 Profile v1）**；保留 SAML/CIBA/DCR 等高级边界；密码 ADR 由 D1 取代；台账/指南/目录同步 | 牵涉台账/ADR/适配通知，需用户确认后落盘 |
| **D7** | 过渡策略 | **内部测试期增量新增标准面 + 私有面过渡保留并标注；过渡窗口按台账纪律登记 B- 条目（内容/清零节点/证据锚点）；文档只教标准路径、新接入禁走旧面、EXT-02 门面写明退出节点；旧 SecurePassword/私有协议完成后断代清理**（评审 P1-4）；不做长期双轨 | 影响 DMP/Edu/XiaoShuTong 适配节奏（适配通知+文字通知）；对 P11 现行口径的显式偏离（批准人=用户，时间盒控住） |

> **评审跟进（Oracle 建议）**：建议主框架 P11 阶段策略补一句判据——「数据迁移必需的短期读旧面」与「代码双轨垫片」的区分（本次 D1 密码重哈希正撞此边界）；属框架 AE-Kit/设计原则文档，按跨组转达提出（不代改框架仓）。
> **本文档不修改任何源码/边界台账/ADR**；D6 等裁定落盘后按「开发方案 → Oracle R2（Auto-GLM53→GLM54）→ 实施（Auto-DSF）→ code-reviewer（Auto-DSF）→ 适配通知/台账/任务看板」推进。

---

## 七、证据锚点与参考

### 现状实读（供差距对照/迁移，非设计依据）
- 扩展源码：`_Framework/AuthCenter/AuthCenterWebExtension.cs:125-207`；`AuthCenterOptions.cs:67-129`；`AuthCenterEndpointOptions.cs:16-72`；`TokenService.cs:84-134,142-250,263-418,424-442,471-519`；`PasswordAuthenticationProvider.cs:57-110`；`IAuthAccountService.cs:23-49`；`OAuthTicketService.cs:65-234,286-304`；`ITokenMetadataService.cs:25-36`；`AuthCenterExtensionInitializer.cs:45-117`；`ITokenBlacklistCache.cs:15-58`；`AuthGrantEntity.cs:14-61`；`OAuthTicketEntity.cs:16-78`；`_Framework/AuthCenter.Abstractions/README.md`；`_Framework/AuthCenter/extension.manifest.json:75`。
- 框架能力：`_TKWF/_Framework/Utility/OAuthClient/{OAuthClient.cs:113-360,OidcDiscoveryClient.cs:37-101,IdTokenDecoder.cs:84}`；`_TKWF/_Domain.Infrastructure/Web/OAuth/OAuthResourceServerOptions.cs:12-49`；`_TKWF/_Domain.Infrastructure/Web/OAuth/OAuthResourceServerWebExtension.cs:24`；`_TKWF/docs/02-迭代开发/ADR/ADR103-*.md:41,52-57`；`ADR105-*.md`。
- 消费方：`DMP-Lite/DMP-Lite.Platform.Web/{Program.cs:120-160,209-404,appsettings.json:29-57}`；`DMP-Lite/DMP-Lite.Merchant.WebApi/{AuthCenterTicketClient.cs:21-105,Program.cs:209-241,appsettings.json:229-240}`；`DMP-Lite/DMP-Lite.Merchant.Domain/{DMPUserHelper.cs:237-313,Services/AccountProvisioningService.cs:56-103,DmpDomainInitializer.cs:79,125,172-183}`；`DMP-Lite/DMP-Lite.Platform.Domain/Services/platform/PlatformAdminCredentialService.cs:86-128`；`EduPlatform/src/EduPlatform.Web/{appsettings.json:34-53,EduPlatformWebApp.cs:67-86,EduAuthEndpoints.cs:29-141}`；`EduPlatform/src/EduPlatform.Domain/{EduPlatformDomainInitializer.cs:27-41,Services/EduAuthProxy/DmpTicketRedeemClient.cs:28-92,EduCredentialHelper.cs:22-131}`；`XiaoShuTong/XiaoShuTong.WebApi/{Program.cs:55-58,103-120,appsettings.json:20-34}`。
- 文档/边界：`docs/AuthCenter/部署形态与接入方式-使用指南.md:70-102,150-158,182-200`；`docs/AuthCenter/ADR/ADR-AuthCenter-部署形态与可替换性边界.md:33-53,68-83`；`docs/AuthCenter/ADR/ADR-AuthCenter-密码策略与口令协议.md:56,80`；`docs/技术债与边界台账.md:118`（B-002）；`docs/转达回复-DMP-Lite四项历史转达与跨仓契约裁定.md:9-16,38-44`。

### 参考标准与行业来源
- OIDC Core 1.0 https://openid.net/specs/openid-connect-core-1_0.html ｜ Discovery 1.0 https://openid.net/specs/openid-connect-discovery-1_0.html ｜ OAuth 2.1 https://oauth.net/2.1/ ｜ PKCE RFC 7636 ｜ RFC 7009 https://datatracker.ietf.org/doc/html/rfc7009 ｜ RFC 7662 https://datatracker.ietf.org/doc/html/rfc7662 ｜ RFC 8414 https://datatracker.ietf.org/doc/html/rfc8414 ｜ RFC 8693 https://datatracker.ietf.org/doc/html/rfc8693 ｜ RFC 8707 https://www.rfc-editor.org/rfc/rfc8707 ｜ RFC 9068 https://datatracker.ietf.org/doc/html/rfc9068 ｜ RFC 9700 https://datatracker.ietf.org/doc/html/rfc9700 ｜ RFC 9207 https://datatracker.ietf.org/doc/html/rfc9207 ｜ RFC 7517 JWKS ｜ SCIM 2.0 RFC 7643/7644 + Entra SCIM https://learn.microsoft.com/en-us/entra/identity/app-provisioning/use-scim-to-provision-users-and-groups ｜ OWASP Authentication Cheat Sheet https://cheatsheetseries.owasp.org/cheatsheets/Authentication_Cheat_Sheet.html ｜ OWASP Password Storage https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html ｜ NIST SP 800-63B https://pages.nist.gov/800-63-4/sp800-63b/authenticators/ ｜ Keycloak specifications https://www.keycloak.org/securing-apps/specifications ｜ Okta auth servers https://developer.okta.com/docs/concepts/auth-servers/ ｜ Zitadel back-channel logout https://zitadel.com/docs/guides/integrate/back-channel-logout ｜ Auth0 bulk import https://auth0.com/docs/manage-users/user-migration/bulk-user-imports ｜ Auth0 custom-domain migration https://auth0.com/docs/customize/custom-domains/multiple-custom-domains/migration-guide ｜ Cognito userinfo/revocation https://docs.aws.amazon.com/cognito/latest/developerguide/userinfo-endpoint.html

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-30 | 初版（现状驱动评估）；同日晚修订为 **future-first 目标架构**（按用户裁定：不受现有代码/既有归属约束，发挥框架+扩展机制优势）——五层目标架构、协议内核/Issuer SPI、标准 Profile v1、登录交互/因子 SPI、SCIM/迁移/多租户/加密治理、工作包 WP-A~F 与批次、D1~D7 决策（未实施）。**Oracle R1/R2（Auto-GLM53）PASS WITH CONDITIONS → 条件 P1-1~P1-5 与 P2-6~P2-8/D3 附加条件已全部闭环进本文档**（边界转达三处+归属、估时重基线、SPI 落框架纯 BCL、D7 债务化、配置钉层、SCIM 单一路径/CORS/auth_request/公开面登记）；待用户裁定 D1~D7 后转开发方案/ADR。**补充已有扩展模块复用检查（§3.5）**：四路并行盘点 → 原样复用 12 项 / 保持独立+对齐 9 项 / 确需新增 6 项；KeyStore 已废弃不复活（签名 KeyRing 由框架 `Utility.OAuthServer` 承接其未触发演进）；TrustCenter/Federation/AuthSurface/Identity/Account/MFA 边界保持并微调对齐；SecurityLog/Permissions/AuditLogging/HealthCheck/RateLimiting/Emailing 复用/小扩；无既有扩展被替换/推翻 |
