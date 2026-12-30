# ADR-AuthCenter-部署形态与可替换性边界

> **日期**：2026-12-22｜**阶段**：内部测试期（无兼容包袱、允许断代重构）｜**状态**：**活跃**（v0.20.0 Phase 3 P3-4 裁定；Oracle R1/R2 PASS WITH CONDITIONS，随 Phase 3 主方案闭环 C1–C8，本 ADR 对应 C3 开关黑盒策略修订）｜**v4.10.211 / ADR174 修订（2026-12-27）**：协议端点已由 `OnHostRoot()` 锚宿主根（`/auth/.well-known/openid-configuration`、`/auth/jwks`），**脱离 `TKWF:Api:RestBasePath`**；§4.1 已按 v4.10.211 / ADR174 修订为 `/auth` 口径（v0.20.0 的 `/api/auth/...` 与旧 `Issuer=https://auth.example.com/api/auth` 示例为历史快照），现行口径见 `docs/AuthCenter/部署形态与接入方式-使用指南.md` 与 `docs/适配通知/v4.10.211-适配通知.md`（形态 A/B/C 可替换面与绑定面裁定不变）
> **关联**：`docs/AuthCenter/v0.20.0-Phase3-P3-4-部署形态与可替换性-专项方案.md`；`docs/AuthCenter/v0.20.0-Phase3-装配契约收敛-开发方案.md`（§三、§五、§十）；`docs/AuthCenter/认证中心-使用指南.md`；`docs/AuthCenter/消费方认证方式接入-使用指南.md`；`_Framework/AuthCenter/README.md`；`../_TKWF/docs/02-迭代开发/V4/v4.10.178-AuthCenter边界收敛Phase3-装配契约收敛-框架组回执.md`
>
> **修订说明（2026-12-30，用户裁定「历史需求、可变更」）**：本 ADR §4.5 首两条（「不做完整 OIDC Authorization Server（`authorize`/`token`/`userinfo`）」「不新增 `AuthCenter.Client` 包」）与 §三 不适用边界首条中的「不授权任何完整 OIDC Authorization Server 协议实现 / 不授权新增 `AuthCenter.Client` SDK 包」**已由 `ADR-AuthCenter-OIDC标准协议与可替换性目标架构`（D6 边界修订）取代**：标准 OIDC/OAuth 2.1 Profile v1 为**分期目标**（WP-B/WP-C 交付，当前未实现），允许新增极简无状态客户端包 `TKWF.Ext.AuthCenter.Client`；台账 B-002 已落痕销号并拆分为 B-013（高级/非目标边界）+ B-014（过渡窗口私有面边界）。本 ADR 原文作为 v0.20.0 历史快照保留不改，现行口径以新 ADR + `docs/AuthCenter/部署形态与接入方式-使用指南.md` 为准。

## 一、目的与目标

在**不新增包/版本线、不修改框架代码**的前提下，冻结 AuthCenter 的三种部署/接入形态（A 自己部署 / B 接入已有 AuthCenter / C 切换其它 OIDC 发行方或从 AuthCenter 迁移），并明确「框架通用认证验签层可替换」与「AuthCenter 领域绑定面不可替换」的分界线。读者应能在一节内判断：当前系统该选哪种形态、哪些类型属于可替换扩展点、哪些配置归领域层或表现层，以及哪些能力本轮明确不做。

## 二、问题

### 问题现象

- AuthCenter 原仅支持「消费方宿主内嵌启用扩展」一种形态；无 JWKS / OIDC Discovery 协议端点（`AuthCenterWebExtension` 端点清单仅 12 个 REST 端点），远端业务系统接入已有 AuthCenter 只能手工分发公钥 PEM，且联邦 `/feberation/jwks` 仅服务 token2。
- `AuthCenterOptions.VerifyMode` / `VerifyMode.RemoteIntrospection` 为死配置：仅有枚举与注释定义，全仓无实现、无消费；`AuthCenterExtensionInitializer` 固定注册本地验签实现，注释却称「装配层替换」，误导消费方以为存在远程验签/可替换认证中心的现成通道。
- 自部署的集中式/多实例形态（共享 DB、共享签名密钥、Issuer/Audience、频控 SQL 适配）缺指引；切换其它认证系统缺成文边界与迁移口径。

### 触发场景

- 用户补充要求「AuthCenter 从设计角度保持灵活性——某些系统接入已有 AuthCenter，也可以切换为其它、或自己部署」。
- v0.20.0 Phase 3（装配/契约收敛）立项评审 Oracle R1/R2：需要以 ADR 冻结可替换面与绑定面，防止在 P3-4 引入空抽象端口/适配层或伪远程 introspection 实现。

### 现有方案不足

- 框架侧已具备解耦点（`IBearerTokenVerifier`、`BearerTokenAuthenticationMiddleware<TUserInfo>`、`OAuthResourceServerWebExtension`、`OAuthResourceServerOptions`、`IDomainUserRestorer<TUserInfo>`），但 AuthCenter 侧未成文声明哪些属于可替换面、哪些属于 13 实体 + `AuthenticationUserHelperBase` + 领域门面的绑定面。
- 缺少最小互操作元数据发布面，形态 B 无法以标准 JWKS/Discovery 路径接入；缺少死配置断代清理，形态 C 易被误读为「配置一个枚举即可切换认证中心」。

## 三、使用场景

### 适用场景

| 形态 | 场景 | 口径 |
|---|---|---|
| **A. 自己部署** | 任意 TKWF Web 宿主启用 AuthCenter 扩展；或以一实例服务多业务系统的集中式/多实例部署 | **嵌入式自部署为主**：宿主声明 `[TKWFEnabledExtension(typeof(AuthCenterExtensionInitializer<>))]` + `registry.Enable("AuthCenter")` + `AuthCenterWebExtension<TUserInfo>`（`RestoreUser`）+ `UseWebSession`，无需新服务端项目。集中式/多实例须共享数据库（13 表）与同一签名密钥材料（`SigningKeyPath`/`SigningKeys`，生产 fail-fast），集群使用相同 `Issuer` 与 `CurrentKid`/密钥集、`Audience` 按资源服务器配置；默认 `IRateLimitCheck` fallback 为进程内 `MemoryRateLimitCheck`，多实例建议启用 RateLimiting 扩展的 `SqlCountRateLimitCheck`；黑名单/Refresh/TokenVersion 已落库；注意 HTTPS 反代终结与 `Issuer` 对外地址一致性 |
| **B. 接入已有 AuthCenter** | 业务系统不部署 AuthCenter 扩展，只作资源服务器/登录客户端 | 业务服务只引框架 `OAuthResourceServerWebExtension<TUserInfo>` + `OAuthResourceServerOptions`（`Issuer`/`Audiences`/`JwksUri`/`VerificationKeyPem`/`AutoDiscoverJwksUri`），实现并注册 `IDomainUserRestorer<TUserInfo>` 把 claims 映射为本地 `DomainUser`（`RestoreAsync` 非空/已认证契约，禁 `User.Use`）；不启用 `AuthCenterExtensionInitializer`/`AuthCenterWebExtension`，不建 13 张表；前端/客户端直连已有 AuthCenter 现有 REST 端点（路径与 DTO 契约在 `AuthCenter.Abstractions`），不新增 SDK 包 |
| **C. 切换为其它 / 从 AuthCenter 迁移** | 更换 Bearer 令牌验证发行方，或整体替换认证中心 | 只换验证发行方 → 停用 `AuthCenterWebExtension`，改框架 `OAuthResourceServerWebExtension`（Issuer/Audience/JWKS/Discovery/PEM）；整体替换认证中心 → 新提供方登录 + 本地用户映射 + 账号数据迁移（按业务 UId/sub 映射）+ 会话/Refresh/黑名单切换，并逐一改造消费方对 `ITokenService` 等领域门面的调用点 |

### 不适用边界

- 本 ADR 不授权任何完整 OIDC Authorization Server 协议实现，也不授权新增 `AuthCenter.Client` SDK 包、抽象整套账号模型或修改框架代码；相关需求须另立 ADR/转达框架组。
- `IAuthenticationProvider` 属 AuthCenter 内部的登录方式插件（Sms/Password），**不是**整体认证中心替换面。

## 四、决策

### 4.1 形态 A/B/C 的落地契约

1. **形态 A（自己部署）**：保持现有嵌入式自部署行为不变；集中式/多实例按 §三 表格的共享 DB + 共享签名密钥 + `Issuer`/`Audience` + 频控 `SqlCountRateLimitCheck` 适配执行，以文档指引 + 既有消费方回归锁定，不改代码行为。
2. **形态 B（接入已有 AuthCenter）**：AuthCenter 经 `AuthCenterWebExtension.DeclareProtocolEndpoints(IProtocolEndpointBuilder)` 声明两个匿名只读协议端点（非 `MapGenerated`；**v4.10.211 / ADR174 起经 `OnHostRoot()` 挂宿主根 + 模块前缀**，默认 `/auth/...`，与 `TKWF:Api:RestBasePath` 解耦；原 `/api/auth/...` 为 v0.20.0 历史快照）：
   - `GET /auth/.well-known/openid-configuration`（默认；模块前缀可由 `TKWF:Api:Modules:AuthCenter:Prefix` 覆盖）：发布最小互操作元数据子集 `{ "issuer": "<AuthCenterOptions.Issuer>", "jwks_uri": "<对外基址>/auth/jwks" }`，不伪造不存在的端点；`jwks_uri` 按当前请求 scheme/host/path base 计算（反代 `X-Forwarded-*` 由宿主 ForwardedHeaders 处理，不读伪造客户端头）。
   - `GET /auth/jwks`：发布 `{"keys":[{"kty":"RSA","use":"sig","alg":"RS256","kid":"<kid>","n":"<base64url>","e":"<base64url>"}, ...]}`，包含 `SigningKeys` 全部验证密钥（含 `CurrentKid`）按 kid 排序保证确定性；仅 `ExportParameters(false)` 导出 RSA 公钥参数，**绝不导出私钥**。数据源为领域只读契约 `ITokenMetadataService : IDomainService`（独立接口，由 `TokenService` 实现，避免向 `ITokenService` 增方法破坏消费方测试桩），经游客帧 `guest.Use<ITokenMetadataService>()` 读取，复用密钥懒加载与生产 fail-fast 语义。
   - **Discovery 前提**：要使框架 `OAuthResourceServerOptions.AutoDiscoverJwksUri=true` 自动推导 `jwks_uri`，`AuthCenterOptions.Issuer` 必须配置为对外基址 URL（如 `https://auth.example.com/auth`，与 discovery 宿主根路径前缀一致）；既有自验/本地模式不作为硬破坏，但此时外部 discovery 不承诺可发现。
   - 前端登录调用现有 REST DTO 契约（位于 `AuthCenter.Abstractions`）；后端如需代登录由消费方自建 HTTP 适配（YAGNI，按需另立项）。
3. **形态 C（切换其它 OIDC 发行方 / 迁移）**：按 §三 表格的两级切换配方执行；不添加空抽象端口/适配层，若未来确需 provider 级切换 API，按本 ADR + 框架机制单独立项。

### 4.2 可替换面 vs 绑定面（冻结）

| 面 | 类型/资产 | 说明 |
|---|---|---|
| **可替换面（provider-agnostic）** | 框架 `IBearerTokenVerifier`、`BearerTokenAuthenticationMiddleware<TUserInfo>`、`OAuthResourceServerWebExtension<TUserInfo>` + `OAuthResourceServerOptions`、`IDomainUserRestorer<TUserInfo>` | 通用 Bearer 管线、任意合规 OIDC/JWKS/PEM/Discovery 发行方验签与身份映射；消费方在 HTTP 认证/验签层可替换为其它发行方 |
| **AuthCenter 内插件（非整体替换面）** | `IAuthenticationProvider` | AuthCenter 内部登录方式插件集合（Sms/Password），不改变认证中心归属 |
| **绑定面（AuthCenter 域）** | 13 实体表（`AuthAccount`/`AuthFactor`/冻结/授权/票据/登录尝试等）、`AuthCenterWebExtension`、`AuthenticationUserHelperBase`、领域门面（`ITokenService`/`ITokenVerifier` 及账号/因素/冻结/授权/票据门面）与宿主注入契约 | 选择启用 AuthCenter 即绑定该领域模型与门面；整体替换认证中心须连同账号数据迁移与调用点改造，不存在「只换一个配置」的轻量切换 |

### 4.3 死配置清理与远程验签口径（P11 断代）

- **删除** `AuthCenterOptions.VerifyMode` 与 `VerifyMode` 枚举；`ITokenVerifier`/`LocalJwtTokenVerifier`/README/指南注释统一为「本地公钥验签；资源服务器跨实例/远程接入走框架 OAuth 资源服务器 + JWKS/Discovery/PEM」。内部测试期不留 `[Obsolete]` 双通道/垫片。
- 跨系统远程验签**只走框架** `OAuthResourceServer` + JWKS/Discovery/PEM；**不伪造远程 introspection 实现**（不在 AuthCenter 内造 `VerifyMode.RemoteIntrospection` 假开关或空端口）。

### 4.4 配置归属（P13）

- **表现层暴露面**：`TKWF:AuthCenter:Web:DiscoveryEndpointEnabled` / `TKWF:AuthCenter:Web:JwksEndpointEnabled`（`AuthCenterEndpointOptions`，默认 `true`），仅控制两协议端点是否映射，不改变领域能力。
- **领域层决策**：`Issuer`、`Audience`、签名密钥（`SigningKeyPath`/`SigningKeys`/`CurrentKid`）属 `TKWF:AuthCenter`（`AuthCenterOptions`）；Web 层不得镜像或覆盖领域安全/令牌决策，禁止双源。

### 4.5 边界与非目标

- 不做完整 OIDC Authorization Server（`authorize`/`token`/`userinfo`）；Discovery 仅发布 `issuer`/`jwks_uri` 元数据子集供框架 `OAuthResourceServer` 消费。
- 不新增 `AuthCenter.Client` 包（也不新增任何 NuGet 包/版本线）；前端登录走现有 REST 契约。
- 不抽象整套账号数据模型；不修改框架代码（含框架 OAuth 中间件）；若发现框架能力缺口，按转达流程向框架组提出。
- 集成测试按 Oracle C3 策略：默认全开单宿主做黑盒 HTTP 验证（Discovery/JWKS JSON 形状、匿名可访问、JWKS 验真实签发 token 含 `iss`/`aud`/`exp`/`kid`、私钥不泄漏），不建多配置 DomainHost（进程单例约束）；开关矩阵用 fake `IProtocolEndpointBuilder` 调 `DeclareProtocolEndpoints` 作映射层断言，不声称多配置 404 黑盒。

> **修订注记（2026-12-30，用户裁定「历史需求、可变更」；由 `ADR-AuthCenter-OIDC标准协议与可替换性目标架构` D6 取代）**：本节第 1 条「不做完整 OIDC Authorization Server（`authorize`/`token`/`userinfo`）」与第 2 条「不新增 `AuthCenter.Client` 包」**已失效**——现标准 Profile（OIDC/OAuth 2.1：Discovery/JWKS/UserInfo/Introspect/Revoke/EndSession/授权码+PKCE/客户端注册表/SCIM 目标子集）为**分期目标**（WP-A~WP-D 交付；当前仅 WP-F/WP-E 第 1 批在实施，标准端点尚未实现，本 ADR 不宣称可用）；允许新增极简无状态客户端包 `TKWF.Ext.AuthCenter.Client`（不启用扩展/零实体/零 SG1）。**保留**的边界：SAML 2.0 AS / LDAP 服务器 / 账号数据模型 provider 抽象 / 完整 OAuth 同意 UI / 客户端派生哈希标准路径 / 「配置枚举切换 IdP」假切换，以及 CIBA、DCR、PAR、DPoP、back-channel logout 等未入 v1 能力——见新 ADR §三 与台账 **B-013**；过渡期私有面（`SecurePassword`/私有 REST/票据）见台账 **B-014**。本节原文作为 v0.20.0 历史快照保留不改。

## 五、后果

- **正面**：三种部署/接入形态均有明确可验证路径；远端业务系统只需框架资源服务器三件套 + AuthCenter 发布标准 JWKS/Discovery 即可接入，免手工 PEM 分发；死配置清理消除「配置枚举即可切换认证中心」的误导；P13 配置归属防止 Web 层绕过领域安全策略；不新增包/版本线、不改框架代码。
- **负面/约束**：选择 AuthCenter 即接受 13 实体与领域门面绑定，整体迁移认证中心成本较高（需账号数据迁移与消费方调用点改造）；`AutoDiscoverJwksUri` 要求 `AuthCenterOptions.Issuer` 为对外基址 URL；删除 `VerifyMode` 属断代变更，配置中残留该键变为未知键（内部测试期不留兼容垫片，适配通知列自查项）。
- **原则对照**：符合扩展 P1 编译期确定、P2 单一事实源、P5 依赖倒置、P11 断代、P13 配置决策权分层（见 `docs/AuthCenter/v0.20.0-Phase3-装配契约收敛-开发方案.md` §七）。

## 依据与文件路径

- `docs/AuthCenter/v0.20.0-Phase3-P3-4-部署形态与可替换性-专项方案.md`（§一、§二、§三、§四、§五）
- `docs/AuthCenter/v0.20.0-Phase3-装配契约收敛-开发方案.md`（§二 非目标、§三 契约包收口、§五 P3-4 摘要、§七 原则对照、§八 适配影响面、§十 Oracle 条件闭环 C1–C8）
- `docs/AuthCenter/认证中心-使用指南.md`；`docs/AuthCenter/消费方认证方式接入-使用指南.md`；`_Framework/AuthCenter/README.md`
- `_Framework/AuthCenter/AuthCenterOptions.cs`、`_Framework/AuthCenter/AuthCenterEndpointOptions.cs`、`_Framework/AuthCenter/AuthCenterWebExtension.cs`、`_Framework/AuthCenter/ITokenMetadataService.cs`、`_Framework/AuthCenter/TokenService.cs`、`_Framework/AuthCenter/LocalJwtTokenVerifier.cs`、`_Framework/AuthCenter/AuthCenterExtensionInitializer.Token.cs`
- `../_TKWF/docs/02-迭代开发/V4/v4.10.178-AuthCenter边界收敛Phase3-装配契约收敛-框架组回执.md`；`../_TKWF/docs/03_扩展模块/转达/转达-AuthCenter边界收敛Phase3装配契约收敛-请扩展模块组立项实施.md`

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-22 | 初始裁定（v0.20.0 Phase 3 P3-4：三形态 + 可替换面/绑定面冻结 + 死 `VerifyMode` 清理 + 配置归属 P13） |
| 2026-12-30 | 只追加注记（不改原文）：头部修订说明 + §4.5 后修订注记——本节「不做完整 OIDC AS」「不新增 `AuthCenter.Client` 包」条款已按用户 2026-12-30 裁定由 `ADR-AuthCenter-OIDC标准协议与可替换性目标架构`（D6）取代；标准 Profile 为分期目标（当前未实现），高级/非目标边界见台账 B-013，过渡窗口私有面边界见 B-014（B-002 已落痕销号） |
