# TKWF.Ext.AuthCenter 认证中心扩展技术规范

**状态**: 核心业务扩展 (Core Business Extension) | **版本**: **V0.32.1（已发布 tag `AuthCenter/v0.32.1`，补丁 2027-01-01——D-011 清零：Email 重置码完成校验频控 15min 窗按账号 UId 上限 `PasswordPolicyOptions.ResetEmailVerifyAttemptsPerWindow` 默认 5、成功/失败均计、超限 `RateLimitedException` RATE_LIMITED + Retry-After；无 Abstractions/DDL/端点变更）**／**前版本**: **V0.32.0（已发布 tag `AuthCenter/v0.32.0`，2027-01-01——BD-014 服务端明文找回完成契约（破坏性断代）：`IPasswordResetService` 三完成方法改 `newPassword` 明文并删除 legacy `clientHash+salt` 重载；`CompleteResetSmsAsync` 删客户端 phone（服务端派生主手机验码）；设密委托 `IAccountCredentialService`；框架基线 4.10.250）**／**前版本**: **V0.31.1（已发布 tag `AuthCenter/v0.31.1`，2026-12-31——简单缺陷修复：短信端点 `/sms/send-code` `/sms/verify` 必填参数缺失（`{}`/phone/scene/code 空白）返回 400 `INVALID_ARGUMENT`（不再 Dictionary null 键 500）；同批 `SmsCode/v0.3.2` 防御性修复）**／**前版本**: **V0.31.0（已发布 tag `AuthCenter/v0.31.0`，2026-12-31——C4 无 AOP 帧只读账号状态端口：`IAccountStatusReadPort` 接线型 Scoped 实现（DI 注入 `IEntityReadOnlyDAC<AuthAccountEntity/FreezeEntity>`）+ 活跃冻结谓词单源 `AccountFreezePredicates` 与 `FreezeService` 共用 + `AuthCenterTokenClaimKeys` 公开 + `AuthCenterBearerClaimMapper` typed 转换；能力组 73/8；同批 `AuthCenter.Abstractions/v0.9.0`；框架基线 4.10.249）**／**前版本**: **V0.30.0（已发布 tag `AuthCenter/v0.30.0`，2026-12-31——业务审计接入 AuditLogging v0.11.0 领域自治：写核/迁移/SCIM 改 `IBusinessAuditWriterAvailability` 投影 + `User.Use<IBusinessAuditWriter>()`、去除 ctor `IServiceProvider`、AC-DIAG-009 探测投影；同批 `AuditLogging`/`AuditLogging.Abstractions`/`WeChatOperations`/`Emailing`；框架基线 4.10.248）**／**前版本**: **V0.29.1（已发布 tag `AuthCenter/v0.29.1`，2026-12-31——简单缺陷修复：`ICredentialProtector` 不可用/`NullCredentialProtector` 时口令校验 fail-closed 归一 `PASSWORD_DECRYPT_FAILED`（不冒泡异常）；同批 `AuthCenter.Abstractions/v0.8.1`；框架基线 4.10.248）**／**前版本**: **V0.29.0（已发布 tag `AuthCenter/v0.29.0`，2026-12-31——合并实施批次：2a+2b 标准协议面 v1（Discovery/JWKS/UserInfo/Introspect/Revoke/EndSession + /authorize /token + client_credentials）/ WP-C 标准登录交互与因子编排 + D1 服务端密码单写核 / WP-D SCIM 2.0 子集 + 账号迁移；表 19；能力组 72/8；已在线发布 run 52862073930）**／**前版本**: **V0.25.0（已发布 tag `AuthCenter/v0.25.0`，2026-12-30——第 1 批接入治理与开发者复用面：启动期诊断 AC-DIAG-001~006 / 部署模板 / 指南治理章节；新契约 IPasswordVerificationService / IAccountProvisioningService；可选薄客户端包 TKWF.Ext.AuthCenter.Client v0.1.0；框架转达 D2 已发；本地部署完成 67 扩展 DLL，在线未发布）**／**前版本**: **V0.24.1（已发布 tag `AuthCenter/v0.24.1`，2026-12-30——v4.10.234 / A-14：`AuthAccountAdminService` 加入式（`IsActive=false`）scope 同样显式 `CommitAsync`/`RollbackAsync`，防外层事务 rollback-only；本地部署完成，在线未发布）**／**前版本**: **V0.24.0（已发布 tag `AuthCenter/v0.24.0`，2026-12-27——对齐框架 v4.10.211 / ADR174：OIDC Discovery/JWKS 经 `IProtocolEndpointBuilder.OnHostRoot()` 挂宿主根 `/auth/*`；`[ExtensionModule("AuthCenter","auth")]` 与 13 处 `MapGenerated`（12 常开 + 1 默认关）留业务 REST 根 `/api/auth/*`；CPM 11 包 `4.10.211` + Analyzer `4.10.211-local` 本地部署，在线未发布；适配见 `docs/适配通知/v4.10.211-适配通知.md`）**／**前版本**: **V0.21.0（已发布 tag `AuthCenter/v0.21.0` + `AuthCenter.Abstractions/v0.5.0`，2026-12-24——遗留契约与安全面收口：① `GetGrantsByUserAsync`/`GetGrantsAsync` 去除 limit:100 静默截断完整返回；② `/login/external/{channelType}` 领域 IP 频控 `ext:login:{ip}`（`OAuthPerMinutePerIp`，429 `EXTERNAL_IDP_RATE_LIMITED`；Federation 连接层边界单源）；③ `ExchangeAsync` authLevel 改 `IAuthFactorService` 派生（去硬编码 Phone）；④ 管理端 API `IAdminAccountsEndpoint` 6 端点 + `IAuthAccountAdminService` 权限 `AuthCenter.Admin` fail-closed 双保险（默认 opt-in）、`ITokenService.RevokeAllForUserAsync` 按 UserId 批量黑名单撤销、`ITokenBlacklistCleanupService` + `AuthTokenBlacklistCleanupJob`（`IRecurringBackgroundJobManager` 周期调度）、`ITokenBlacklistCache` 可替换缓存抽象（Memory 默认，Redis 适配器边界））**〔2026-12-26 横向治理修订注记：上行为 V0.21.0 已发布快照（当时频控错误码为 `EXTERNAL_IDP_RATE_LIMITED`）；当前未发布代码已按 `docs/横向治理/ADR-横向治理-频控错误码口径对齐.md` 断代为统一 `RATE_LIMITED` + 真实 `Retry-After` 秒，消费方适配见 `docs/适配通知/频控错误码口径对齐-适配通知.md`〕**／
**前版本**: V0.20.0（功能线 2026-12-22——边界收敛 Phase 3 装配/契约收敛 + 部署形态专项：P3-1 wire DTO/12 端点切片迁 `AuthCenter.Abstractions`；P3-2 逐端点独立门控；P3-3 initializer 按 Token/Account/Login/Authorization/Ticket 能力组拆组；P3-4 新增 Discovery/JWKS 公钥元数据端点、删除死 `VerifyMode`）／
**前版本**: V0.19.0（Phase 2a/2b/2c：PlatformCredential 下线 15→14 + 锁定/重置归属冻结 + SMS 委托 SmsCode 唯一引擎 14→13）／
**历史**: V0.18.0（功能线 2026-12-22——边界收敛 Phase 1，对齐框架 v4.10.176：删 `JwtAuthenticationMiddleware`/`AuthCenterMiddlewareOptions`/死键；新增 `AuthCenterBearerTokenVerifier : IBearerTokenVerifier`（Domain 钩子注册）+ `AuthCenterTokenClaimKeys`；`TokenService` 缺规范键 fail-closed `TOKEN_CLAIMS_INVALID`；`ConfigureMiddlewareOptions` 改 `Action<BearerTokenAuthenticationOptions>?`）｜V0.17.0（功能线 2026-12-07——短信接入模块：`ISmsSender` 内建腾讯云/阿里云提供方）**V0.16.0（2026-12-01 已发布，tag `AuthCenter/v0.16.0`——EduPlatform B1 真门面第 3 项：`IAuthGrantQueryService.GetGrantsByUserAsync(userId, appId?, ct)` 任意用户授权查询门面，REST+GraphQL 双通道关闭；已知边界底层 `limit:100` 静默截断）**／**V0.14.2（2026-11-17 已发布，tag `AuthCenter/v0.14.2`——含 V0.14.0/V0.14.1 全部功能线 + CPM lockstep 4.10.121**）／**V0.14.1（功能线 2026-11-17——AuthSurface V0.3.0 批次管理端协同〔T-7〕）**：`IAuthGrantCommandService.RecordGrantAsync(userId, appId, source, validUntilUtc, ct)` 泛化（Source/ValidUntil 参数化——redeem 源授权写入由**消费方兑换编排**调用，两扩展零互引）；冲突路径以传入 ValidUntil **覆写**（`RefreshActiveWithValidUntilAsync`——修复 `RefreshActiveAsync` 不动 ValidUntil 缺口）；`RecordLoginGrantAsync` 委托保留行为不变；覆写=last-writer-wins（并发叠加防丢失归消费方串行化）／V0.14.0（**功能线 2026-11-11——业务兑票端点**：DMP ADR05 方案 B 冻结契约落地——`POST {prefix}/login/ticket/redeem` 纯兑票端点（`IExternalTicketRedeemService` 独立门面：验票 P1-3 统一 `TICKET_INVALID` → ChannelId 空白 fail-closed → L2 账号状态检查（PlatformUid 直读 → 反查 fallback → 二跳账号行 → 禁用/冻结 `ACCOUNT_DISABLED`/`ACCOUNT_FROZEN` 400，与编排守卫同序）→ 返回 payload 明文 11 字段 + extensions，**不建会话不发 token 不触编排**）；频控独立桶 `ext:ticket-redeem:{ip}`（服务间调用 IP 集中——`TicketRedeemServicePerMinutePerIp` 默认 60，防重试风暴 + DoS 纵深）；**F1 闭环（v4.10.118 框架类型化守卫基类）**：`ExternalTicketRedeemService`/`ExternalTicketLoginService` catch 改 `DomainGuardException` 类型判定（字符串匹配退役）；覆盖既有 V0.13.1 频控接线与签发守卫功能线（未发布，一并随 v0.14.0 发布））／V0.13.1（**功能线 2026-11-09——频控接线与签发守卫**：五条评审闭环——AC-02 登录门面 IP 频控接线（`login-ip:{ip}`/`sms-ip:{ip}` 单桶）/ AC-04 票据换发冻结+禁用双守卫（`ACCOUNT_DISABLED`/`ACCOUNT_FROZEN`）/ AC-08 Long-lived 契约实现（`IsLongLived` + `long_lived` claim + 黑名单 TTL 适配）/ AC-14 `ResetAsync` 补 TokenVersion++ / AC-10 票据 authType 归因保留）／V0.13.0（**已发布 2026-10-30**——D03 1.4：事件链 L2 预置 `IExternalIdentityProvisioningService`（Provision + 档案合并 `MergeProfileAsync` §5.2 优先级）+ 弱身份清理 `IWeakIdentityCleanupService`（Query/Purge/Stats + PurgeMode）；含 V0.12.0 端点契约化 B3a/B3b / V0.11.0 认证关系模型与冻结解绑；历史已发布 v0.10.1 后的中间功能线 V0.11.0/V0.12.0 一并入选本版本）／历史已发布 v0.10.1（2026-10-20；功能线 V0.10.0 外部 IdP 票据 SPA 兑现——方案 `docs/AuthCenter/v0.10.0-外部IdP票据SPA兑现-开发方案.md` Oracle PASS WITH CONDITIONS，用户裁定全局最优解：**① 独立路由端点** `POST {prefix}/login/ticket`（事件取 OpenId 链路"票 → token1"前端兑换面——不挂 external 前缀，兑现方式与平台通道解耦，未来票据兑现面归 `login/ticket/*` 路由族）；**② 共享编排抽取** `IFederatedLoginOrchestrator`（code 通道 `ExternalIdpLoginService` 与票据通道 `ExternalTicketLoginService` 统一委托"identity → 账号回读/建号 → 签发"子编排——P1-1 fallback：UId 非空直读优先/映射 fallback/建号兜底；接口签名不变向后兼容）；**③ 票据门面** `IExternalTicketLoginService`（`ISealedTicketService<FederatedIdentity>.RedeemAsync` 验票——P1-3 统一 `TICKET_INVALID` 不泄露判因；P2-4 强制 `IRateLimitCheck` 频控 `ext:ticket:{ip}`）；**④ 安全边界**（P1-2 仅消费 null-claimant 票、P2-3 channel_type null 不写 claim、P2-5 票消费→建号失败边缘补偿流程文档化）；测试 177 用例全绿（+31））** + 迭代注记（2026-10-09 三层边界桥接 T5——微信双源已删，`authType=wechat`→`federated` + `channel_type`；已发布，见 §四之三 破坏性变更）** + **V0.12.0（2026-10-25 端点契约化 B3a/B3b——MapGenerated 生成化，Oracle1 §9.18/9.19 裁定实施，方案 `docs/v1.2.0-端点契约化与路径所有权-开发方案.md`；破坏性）**：**① 9 门面契约下沉**——请求 DTO 作门面方法首参（body 绑定，单一 snake_case wire 键）、6 令牌响应方法改返 `Task<TokenResponse>`（**`LoginResult` 删除**）、`VerifyCodeAsync`→`Task<SmsVerifyResponse>`、`GetCurrentTokenInfoAsync`→`Task<VerifyResponse>`（ambient 读）、`RevokeCurrentSessionAsync`→`Task`（void 204→200）、`GetGrantsAsync(appId?, ct)`（ambient userId + Scope 拆分进门面）、`ExchangeAsync(TicketExchangeRequest)`；**② 失败语义类型化**——门面抛 `DomainException`（400）/`RateLimitedException`（429）/`ServiceNotConfiguredException`（503）+ **ctor 后覆写 `ErrorCode` 保活既有业务码**（中间件 `errorCode=domainEx.ErrorCode`）；**③ 11 端点 `[ApiExpose]`**（8 匿名 + 3 非匿名依赖框架 401 gate）+ 非端点方法 `[ApiExpose(ExposeRest=false)]` 防默认暴露；**④ `DeclareEndpoints` + `MapGenerated<TFacade>`**（11 手写 handler 删除，端点开关塌缩门面级门控）；**⑤ `EndpointContracts.cs` 13 Web DTO 迁主包**；`RoutePrefix` Options `[Obsolete]`；**⑥ 破坏性**——错误体 `ErrorResponse{code,message}` → RFC 9457 `ProblemDetails` 信封（`errorCode` 值存活）/`logout` 204→200/`grants` `?app_id`→`?appId`（生成器不透传 [FromQuery]）；测试 198 用例全绿（+errorCode 存活断言 + 门控锁定 2）；框架 B4 生成器三连修 v4.10.82/83 + 门控精化 v4.10.84（DataProtection 误判 CS0234 修复）** | **框架**: .NET 10 | **依赖**: 主框架 TKWF.Domain + FreeSql + Microsoft.Extensions.Caching.Memory + FrameworkReference Microsoft.AspNetCore.App（路径 B 中间件 + 内建端点）+ **Emailing.Abstractions（V0.9.0 可空依赖——Email 找回通道）** + **SecurityLog.Abstractions（V0.9.0 可空依赖——冻结/解冻 SecurityLog 直写）** + **Sms.Abstractions / Sms.TencentCloud / Sms.Aliyun（V0.17.0——短信渠道纯协议库，零第三方 SDK）** | **表名前缀简称**: `AuthC`（扩展仓命名规则 §8.3 自声明——本表名前缀批次为先规范化者保留默认名；`AuthC` 预留备未来追尾场景）

**核心约束**: 手写 RS256 JWT（零第三方 JWT 库）/ 密钥持久化 PEM + kid 轮换 / 黑名单落库 + IMemoryCache 短 TTL / Refresh rotation + TokenVersion 闭环 / Provider 认证矩阵（fail-closed）/ 数据访问红线合规（全走 SG1 DataService）/ 身份适配层 AuthorityFilter 零改动

---

## 一、定位

认证中心——从 DMP-Lite AuthCenter 抽取的 TKWF.Extension 通用认证组件，多业务线（生活服务电商 + 教育工具系列 + 并行业务系统）独立装配部署复用；**完成后 DMP-Lite 改用本扩展**（用户裁定 2026-09-30）。

| 能力 | 说明 |
|------|------|
| 令牌体系 | `TokenService`（手写 RSA RS256 + kid 轮换 + 持久化密钥 fail-fast + 黑名单落库 + Refresh rotation + TokenVersion 闭环） |
| 认证矩阵 | `IAuthenticationProvider` Provider 框架（`EnabledAuthTypes` 配置化启用，fail-closed）+ **短信验证码**（v0.19.0 Phase 2c：委托 **SmsCode 唯一引擎** `ISmsCodeService`——场景/门禁/频控/落库/发送渠道归 SmsCode v0.2.0；缺引擎 503 `SMS_CODE_ENGINE_NOT_ENABLED`）+ **密码**内置（`PasswordAuthenticationProvider`）+ **外部 IdP 桥接**（T5：`IExternalIdpLoginService` 借道 Federation 平台库通道——微信/QQ/支付宝等，协议单源归平台网关库） |
| 登录保护 | `AuthLoginAttemptEntity` 限流/审计 + 策略配置（OAuth 10 次/分钟/IP + 口令兑换 5 次/小时 + 密码/票据频控）/**V0.13.1 IP 频控点检查接线（AC-02）：`login-ip:{ip}`（密码登录，`PasswordPerHourPerIp` 20/h）+ `ext:ticket:{ip}`（V0.10.0）**。**v0.19.0 Phase 2c：短信频控与 `sms-ip:` 桶已移除，统一归 SmsCode 引擎（`SmsCodeOptions` / `smscode:ip:{scope}:{ip}`）** |
| 票据换令牌 | `OAuthTicketEntity` TTL 5min 单次 + **PKCE** + app_id/redirect_uri 白名单 + state 防重放 + **V0.8.0 签发即绑/BindTicket 补绑** + **V0.13.1 双守卫（AC-04：禁用 `ACCOUNT_DISABLED`/冻结 `ACCOUNT_FROZEN` 400 拦截换发——票不消耗）+ AuthType 归因必填（AC-10：签发必填落票 → 换发沿用原始 authType；缺失 fail-loud TICKET_AUTH_TYPE_MISSING）** |
| 身份适配层 | `JwtDomainUserParser`（Parse 内部强制 Verify）/ `ITokenVerifier` / `IAuthorizationMapper<TUserInfo>` / `AuthenticationUserHelperBase<TUserInfo>` / **`AuthCenterBearerTokenVerifier`（v0.18.0 实现框架 `IBearerTokenVerifier`，由框架 `BearerTokenAuthenticationMiddleware<TUserInfo>` 执行路径 B Bearer 恢复）**——**AuthorityFilter 零改动** |
| 跨系统映射 | `PlatformAccountMapEntity`（平台内部 id ↔ 业务 app + 业务本地 id + UnionId——统一 DMP 双机制） |
| 平台账号 | `AuthAccountEntity`（手机号主键 + 微信绑定 + 认证声明 teacher_verified/auth_level，**不含业务角色**） |
| 账号查询契约（V0.2.0） | `IAuthAccountQueryService`——对外只读查询（ByUId/ByPhone/档案/微信绑定），委托 DataService（红线合规） |

**用户中心（档案面）退役（2026-10-08）**——`TKWF.Ext.UserCenter` 基础功能已并入本扩展（`UserProfile` 1:1 档案表 + `IAuthAccountQueryService.GetProfileByUIdAsync` 档案查询门面——原 `AuthAccountUserProfileSource` 实现 `IUserProfileSource` 承接已**删除**，本扩展**不再引用** `UserCenter.Abstractions`；消费方档案读直接经 `IAuthAccountQueryService` 或业务扩展 VEntity）。

## 锁定/重置/登录尝试归属冻结（v0.19.0 Phase 2b）

- 认证中心（UId-keyed `AuthAccount`）自有：`AuthLoginAttemptEntity`（`TKWF_AuthLoginAttempt`，登录尝试/频控窗口）、`AuthAccountFreezeEntity`（`TKWF_AuthAccountFreeze`，多原因冻结）、`PasswordResetCodeEntity`（`TKWF_PasswordResetCode`，多通道找回）及门面 `IAuthLoginAttemptService`/`IFreezeService`/`IFreezeStateProvider`/`IPasswordResetService`。
- 框架 `Account` 扩展（userName-keyed 框架账户/会话）自有：`AccountLockoutEntity`（`TKWF_AccountLockout`）、`PasswordResetCodeEntity`（`TKWF_Acct_PasswordResetCode`），实现框架 `IAccountLockoutPolicy`/`IPasswordResetFlow`。**两域互不读写对方表、不实现对方契约、不合并/不迁移/不双写**；AuthCenter 不实现 `IAccountLockoutPolicy`/`IAccountPasswordManager` 第二实现。
- 消费方业务自有锁表（如 DMP Merchant `AdminLoginLockoutEntity`）不并入。
- 权威裁定：`docs/AuthCenter/ADR/ADR-AuthCenter-锁定重置登录尝试归属冻结.md`（Phase 2b 方案 `docs/AuthCenter/v0.19.0-Phase2b-锁定重置登录尝试归属-裁定方案.md`）。

## 二、令牌契约（冻结）

```json
{ "iss": "<auth-instance-id>", "sub": "user:<平台内部id>", "userId": "u_xxxx",
  "authType": "sms | federated | password | redeem", "auth_level": 1,
  "channel_type": "wechat_oauth | qq_oauth | ...（外部 IdP 登录非空）",
  "aud": "<资源服务器 client_id/实例资源标识——AuthCenterOptions.Audience 非空时写>",
  "exp": 1722243600, "iat": 1722240000,
  "jti": "unique-token-id", "kid": "rsa-key-2026-07" }
```

- **⚠️ Iter-6（2026-10-11 v4.10.71）契约增补**：`aud` claim（`AuthCenterOptions.Audience` 非空时写）——框架 OAuth 资源服务器中间件强校验 aud（缺失 `missing_aud` 拒，A1），补后独立服务可统一经框架中间件验 AuthCenter token；空配置不写（向后兼容既有契约）。

- **不含业务角色**——令牌只回答「你是谁」；业务角色由各业务系统 `IAuthorizationMapper.MapRoles(sub, claims)` 本地映射。
- **⚠️ T5（2026-10-09 三层边界）契约变更**：`authType` 值 `"wechat"` → **`"federated"`**（与 `AuthLevel.Federated=2` 语义一致——微信/QQ/支付宝/OIDC 等外部 IdP 统一）；新增 **`channel_type`** claim（外部 IdP 登录时非空，写平台库 channelType 如 `wechat_oauth`/`qq_oauth`；`TokenValidationResult.ChannelType` 回读，`TokenIssueRequest.ChannelType` 末位可选参数签发）。
- **⚠️ V0.9.0 契约变更（ADR-AuthCenter-身份域数据模型与密码能力边界 A.4）**：`teacher_verified` claim 已移除——令牌不再携带业务声明（教师核实迁出至教育线业务扩展，自建声明/表）。存量 token 仍可解析（Claims 通配容错），新 token 不含该键；消费方从 `Claims["teacher_verified"]` 取值将得 null（V1.0.0 前建议过渡期发 `false` 占位，见开发方案 P2-8）。
- **签名**：RS256（RSA PKCS#1 v1.5 SHA-256）；`kid` 标识密钥版本（JWK RFC 7517 语义），支持轮换。
- **生命周期**：Access 2h / **Long-lived 7d（壳端低敏）** / Refresh 30d rotation（SHA256 落库，新旧不可复用）/ 一次性票据 5min 单次。
  - **V0.13.1 Long-lived 实现（AC-08）**：`TokenIssueRequest.IsLongLived=true` 显式请求 → access exp = `LongLivedTokenExpirationDays`（天）+ payload 恒写 **`long_lived`** claim（验签 `Claims["long_lived"]` 回读，旧 token 无该键容缺失）；Refresh 生命周期不变（30d rotation 仍是收权点）；无新端点/无新 Web 开关（领域决策 `TKWF:AuthCenter:LongLivedTokenExpirationDays` 配置分层合规）。
  - **⚠️ V0.13.1 黑名单撤销语义（评审 P1-3）**：`RevokeTokenAsync` 黑名单行 `ExpiresAt` 按 token 实际生命覆盖——logout 链路 ambient 透传 token `exp`（长时态 7d 撤销后黑名单行存 7d）；纯 jti 撤销（无载荷）缺省保守回退 `LongLivedTokenExpirationDays`（多留不早删——黑名单行 jti 唯一只增，防清理任务提前删失效行）。
- **🔒 验签安全加固（Oracle C1）**：alg 强制 RS256（拒 none/HS256）/ `CryptographicOperations.FixedTimeEquals` / RSA≥2048 fail-fast / exp·iat 校验 / kid 白名单（防注入）/ iss 校验（多实例隔离）/ Base64Url 边界。

## 三、安装与接线

### 1. 消费方引用 + 白名单启用（V4.9.85 必需）

```xml
<!-- 消费方 .csproj -->
<ProjectReference Include="..\..\_Framework\AuthCenter\TKWF.Ext.AuthCenter.csproj" />
<!-- ⚠️ V0.6.0 契约包拆分（SSO 消费面）：使用 Federation/SSO 联邦契约（ISsoAccountQueryService /
     ISsoChannelMapService / ISsoAccountLinkService + 不可变 DTO）的消费方须**同时**引用独立契约包
     TKWF.Ext.AuthCenter.Abstractions——SSO 契约已迁出主 DLL，只引主 DLL 会致接口继承解析断裂误报
     （DI005，EduPlatform 实证 2026-10-05）；仅内部认证（不消费 SSO 契约）可不引。
     契约包零实体零 SG1，命名空间保持 TKWF.Ext.AuthCenter -->
<ProjectReference Include="..\..\_Framework\AuthCenter.Abstractions\TKWF.Ext.AuthCenter.Abstractions.csproj" />
```

```csharp
using TKWF.Ext.AuthCenter;

[TKWFEnabledExtension(typeof(AuthCenterExtensionInitializer<>))]
public class MyDomainInitializer : DomainHostInitializerBase<MyUserInfo>
{
    // 自动注册（V4.10.53 领域自治根治，ADR90——正确路线三态；V4.10.55 ADR92/T3 闭环增强）：
    //   门面（AddConstructibleService——接口可构造守卫工厂 + 实现类 throw-factory，消费方 User.Use<接口>() 解析；
    //     v0.20.0 起 42 项（29 原有接口/Provider + 12 端点切片适配器 + ITokenMetadataService），单源表 AuthCenterCapabilityGroups 驱动 5 能力组 partial 注册：
    //       基础门面：ITokenService / IAuthLoginAttemptService / IOAuthTicketService / ISmsVerificationService /
    //         IPlatformAccountMapService / ITokenVerifier /
    //         IAuthAccountQueryService / IAuthAccountService
    //       + SSO 账号快照（V0.6.0，契约包）：ISsoAccountQueryService（实现复用 AuthAccountQueryService）
    //       + 应用授权双门面（V0.8.0）：IAuthGrantQueryService / IAuthGrantCommandService
    //       + 登录编排门面（V0.5.0/V0.9.0/T5/V0.10.0）：ISmsLoginService / IPasswordLoginService / IExternalIdpLoginService /
    //         IFederatedLoginOrchestrator（V0.10.0 共享编排——code 通道 + 票据通道统一委托）/
    //         IExternalTicketLoginService（V0.10.0 票据 SPA 兑现——POST {prefix}/login/ticket）/
//         IExternalTicketRedeemService（V0.14.0 业务兑票——POST {prefix}/login/ticket/redeem）
    //       + 身份域门面（V0.9.0/V0.11.0）：IPasswordResetService（找回多通道 B.10/B.11）/ IAuthFactorService（认证因素权威）/
    //         IFreezeService（多原因冻结）/ IFreezeStateProvider（帧内快照缓存）/ IExternalIdentityService
    //         （V0.11.0 合并契约——实现 PlatformAccountMapService，四方法全委托 IAuthFactorService）
    //       + D03 1.4（V0.13.0，L2 预置 + 档案合并 + 弱身份清理）：IExternalIdentityProvisioningService / IWeakIdentityCleanupService
    //         ——控制器经此编排，禁 [FromServices] 集合（T5：IWechatLoginService 已删，外部 IdP 经 IExternalIdpLoginService 桥接）
    //   多 Provider（TryAddEnumerableConstructible——V0.5.0 集合版守卫工厂）：IAuthenticationProvider（短信 + 密码）
    //   + 14 实体 DataService（ADR61 消费方聚合自动注册——Initializer 零手动注册）
}
```

> **⚠️ V0.5.2 消费约束（fcbffd1 受理终态，Oracle 裁决——Bearer 受保护端点 500 修复）**：`ITokenVerifier` 为**守卫工厂**（`AddConstructibleService`——帧内 `CurrentAopUser` 供给 ctor `IDomainUser`，帧外解析抛守卫）。**两条无 AOP 帧消费路径已修复**：
> - `JwtAuthenticationMiddleware`（路径 B Bearer 恢复）——中间件内改经**游客帧**解析：`context.Items["DomainUser"]` 的游客 `DomainUser` → `guest.Use<ITokenVerifier>()`（验签 = 匿名请求者证明身份，与 LoginAs 同属 Guest 行为，非 System 操作）。原裸 `GetService` 帧外抛守卫 → 带 Bearer 受保护端点 500。**⚠️ 装配约束：`AuthCenterWebExtension` 须与 `UseWebSession` 同装配**（ContextExtraction 阶段 2 才写入游客 DomainUser；未装配则无游客 → 降级裸 GetService 抛守卫 = 正确 fail，非静默降级）。
> - `AuthenticationUserHelperBase.RestoreFromTokenAsync`（登录票据换令牌）——改 `user.Use<ITokenVerifier>()`（AOP 帧内，设 CurrentAopUser=user）。原 `DomainUser.GetService` 直通不设帧 → 同样 500。
> **消费方（EduPlatform 等）注意**：控制器**禁止** `[FromServices] ITokenVerifier` 预绑定（模型绑定阶段无帧 → 帧外抛守卫）——验签归中间件/登录门面链路，表现层无需直取。
>
> **⚠️ V0.5.1（过渡形态，未发布）**：曾以 System 作用域（`BeginSystemScopeAsync` + `System.Use`）实现——语义错置（验签是 Guest 行为非 System 操作），经 Oracle 评审否决，V0.5.2 定稿游客帧。
>
> **⚠️ V0.5.0 消费约束（EduPlatform 3 端点修复，ADR92/T3 闭环）**：控制器**禁止**
> `[FromServices] IEnumerable<IAuthenticationProvider>` 预绑定（帧外枚举抛守卫）——短信/外部 IdP 登录改经登录编排门面：
> `User.Use<ISmsLoginService>().LoginAsync(phone, code)` / `User.Use<IExternalIdpLoginService>().LoginAsync(channelType, parameters)`
> （门面 ctor 帧内枚举 Provider 集合，守卫工厂经 CurrentAopUser 供给）——见使用指南 §登录。
>
> **⚠️ V0.12.0（B3a/B3b 端点契约化）签名变更**：登录编排门面方法签名改**请求 DTO 首参**——`User.Use<ISmsLoginService>().LoginAsync(new SmsLoginRequest(phone, code))` / `User.Use<IPasswordLoginService>().LoginAsync(new PasswordLoginRequest(identifier, clientHash, salt))` / `User.Use<IExternalIdpLoginService>().LoginAsync(channelType, parameters)`（channelType 路由参数 + Dictionary body——保持原形态）；返回改 `Task<TokenResponse>`（`LoginResult` 已删除）；失败抛类型化异常（`DomainException` 400 / `RateLimitedException` 429 / `ServiceNotConfiguredException` 503，ErrorCode 保活既有业务码）。
>
> **⚠️ T5（2026-10-09 三层边界破坏性变更）**：微信双源（`WeChatAuthenticationProvider`/`IWeChatApiClient`/`IWechatLoginService`/`AuthTypes.Wechat`）**已删除**——微信认证改经 `IExternalIdpLoginService` 桥接借道 Federation（`IExternalIdpAuthenticator` 契约，平台协议单源归平台网关库）；`authType` `"wechat"` → `"federated"`；端点 `/login/wechat` → `/login/external/{channelType}`；`EnabledAuthTypes` 默认 `["sms","password","federated"]`。

### 2. 登录衔接（路径 A——业务系统自己触发登录）

消费方 UserHelper 继承 `AuthenticationUserHelperBase<TUserInfo>`，仅实现两个工厂方法：

```csharp
public class MyUserHelper : AuthenticationUserHelperBase<MyUserInfo>
{
    // 短信登录：AuthAccountEntity + 本地角色 → MyUserInfo（Account.UId / Account.Phone）
    protected override MyUserInfo CreateUserInfoFromAccount(AuthAccountEntity account, IReadOnlyList<string> roles)
        => new MyUserInfo(account.UId, account.Phone ?? account.UId) { Roles = roles.ToList() };

    // 微信/OAuth 恢复：令牌载荷 + 本地角色 → MyUserInfo
    protected override MyUserInfo CreateUserInfoFromToken(TokenValidationResult token, IReadOnlyList<string> roles)
        => new MyUserInfo(token.UserId, token.UserId) { Roles = roles.ToList() };
}
```

### 3. Bearer JWT API 消费（路径 B——框架通用 Bearer 管线）

> **v4.10.176 / v0.18.0 边界收敛 Phase 1（破坏性）**：`JwtAuthenticationMiddleware`、`AuthCenterMiddlewareOptions`、
> 死键 `AuthCenter.TokenValidationResult` **已删除**——HTTP Bearer 管线由框架
> `BearerTokenAuthenticationMiddleware<TUserInfo>` 承载（提取/短路/OPTIONS/401 `WWW-Authenticate`/三件套/
> `HttpAuthCheckPerformed`/ambient `TokenVerificationArtifact`）；本扩展仅注册 `IBearerTokenVerifier` 实现
> （`AuthCenterBearerTokenVerifier`，**Domain 钩子** `AuthCenterExtensionInitializer.ConfigureServices` `TryAddScoped`）
> 与 `RestoreUser` 恢复委托（消费方签名不变；框架传 typed `BearerTokenVerificationResult`，扩展经
> `AuthCenterTokenClaimKeys` 规范键还原 `TokenValidationResult`）。
> 中间件行为 Options 改为框架 `BearerTokenAuthenticationOptions`（`ConfigureMiddlewareOptions` 类型变更）；
> 启动期缺失 verifier 或 `RestoreUser` 未设 → `ConfigureMiddleware` fail-fast。
>
> **⚠️ 消费方 `RestoreUser` 契约（v4.10.176）**：返回的 `DomainUser<TUserInfo>` **必须已认证**（`IsAuthenticated=true`），
> 否则框架 Bearer 中间件恒 401（restorer 失败域）；建议在恢复委托内走 `await user.LoginAsUserAsync(userInfo, EnumLoginFrom.OAuth)`
> 或等价的框架已认证构建路径，不要只赋 `UserInfo`。

```csharp
// Program.cs——Web 装配钩子一次声明（UseWebExtensions；RestoreUser 委托直传，不经 Options）
builder.ConfigWebAppDomain<MyUserInfo, MyDomainInitializer, DomainWebOptions>(...)
    .UseWebSession()
    .UseWebExtensions(e => e.Add<AuthCenterWebExtension<MyUserInfo>>(x =>
    {
        x.RestoreUser = async (httpContext, tokenResult) =>
        {
            var user = CreateUserInstance(); // 消费方 UserHelper 内（protected internal）
            await user.LoginAsUserAsync(new MyUserInfo(tokenResult.UserId, tokenResult.UserId), EnumLoginFrom.OAuth);
            return user; // 必须已认证（IsAuthenticated=true）
        };
    }))
    .BeforeRouting(...)
    .AfterRouting(...)
    .Build(...);
// ITokenVerifier / IBearerTokenVerifier 等业务服务由 Domain 钩子 AuthCenterExtensionInitializer 注册（领域自治，非 Web 钩子职责）
```

> **⚠️ 失败语义（v4.10.176 框架管线）**：验签阶段 `AuthenticationException` 按 `BearerTokenAuthenticationOptions.RejectInvalidToken`
> 401（带 `WWW-Authenticate: Bearer error="invalid_token"`）/透传匿名；验签阶段非认证异常冒泡 5xx；restorer 任何异常/
> 返回 null/未认证 → 恒 401（无视 `RejectInvalidToken`）；缺 `IBearerTokenVerifier` → 503（装配缺失）。
> 已认证会话先到短路（浏览器场景），游客 + Bearer 走验签（API 场景）——由 `JwtAuthenticationWebHookIntegrationTests`
> 黑盒哨兵冒烟锁定（顺序串 ContextExtraction → JwtAuth 验签 → HttpAuthentication）。

### 4. 配置选项（`TKWF:AuthCenter` 节）

```jsonc
{
  "TKWF": {
    "AuthCenter": {
      "Issuer": "auth-instance-1",                 // 必填（生产 fail-fast）
      "SigningKeyPath": "/keys/rsa-private.pem",   // 必填（生产 fail-fast；开发自动生成临时密钥 + Warning）
      "CurrentKid": "rsa-key-1",
      "SigningKeys": [ { "Kid": "rsa-key-1", "PrivateKeyPath": "/keys/rsa-private.pem" } ],
      "EnabledAuthTypes": ["sms", "password", "federated"],  // fail-closed：集合外 Provider 不接线（T5：federated 替代 wechat）
      "RedirectUriWhitelist": ["https://app.example.com/callback"],
      "Audience": "dmp-api",                           // Iter-6（v4.10.71）：aud claim（框架中间件场景必填——非空写 aud，空不写）
      "IsProduction": true,                          // fail-fast 门
      "LoginProtection": { "OAuthPerMinutePerIp": 10 } // v0.19.0 Phase 2c：Sms* 频控键已移除（归 SmsCodeOptions）
      // 短信渠道/频控/门禁：改由 SmsCode 领域节 TKWF:SmsCode（SmsCodeOptions）+ 消费方 ISmsSender（SmsCode.Abstractions）
    }
  }
}
```

### 5. v0.20.0 Phase 3（装配/契约收敛 + 部署形态，F3-1/ADR161）

- **契约包收口（P3-1）**：`AuthCenter.Abstractions` 现承载跨扩展契约 + HTTP wire DTO（`EndpointContracts.cs`/`TokenContracts.cs`/`OAuthTicketContracts.cs`）+ **12 个端点契约切片**（`Contracts/Endpoints/`：`ISmsSendCodeEndpoint`/`ISmsVerifyCodeEndpoint`/`ISmsLoginEndpoint`/`IPasswordLoginEndpoint`/`IExternalIdpLoginEndpoint`/`IExternalTicketLoginEndpoint`/`IExternalTicketRedeemEndpoint`/`ITokenRefreshEndpoint`/`ITokenLogoutEndpoint`/`ITokenVerifyEndpoint`/`IGrantsEndpoint`/`IOAuthTicketExchangeEndpoint`）；主包领域门面保持领域方法签名（无 REST `[ApiExpose]`），端点元数据唯一在契约切片。
- **端点适配器（12 个）**：主包 `EndpointAdapters/` 每切片一个薄适配器类（**`public sealed`**——消费方 SG1b 按能力清单 `ImplementationTypes` 解析实现类要求 `public` + 非抽象 + 继承 `DomainServiceBase`（ADR121），`internal` 会致消费方 12 条 `TKWF_SG1b_EXTIMPL001`；`[GenerateController]` + `[DiContractIgnore]`，`DomainServiceBase` + `User.Use<领域门面>()` 转发）；`AuthCenterWebExtension.DeclareEndpoints` 以 `registry.MapGenerated<TSlice>(typeof(AuthCenterWebExtension<>).Assembly)` 显式注册程序集映射（F3-1）。
- **逐端点门控（P3-2）**：`AuthCenterEndpointOptions` 12 个 `*EndpointEnabled` 一一对应 12 切片（删除 per-facade OR 合并）。
- **能力组拆组（P3-3）**：initializer 拆 5 个 partial 组（Token/Account/Login/Authorization/Ticket）+ 单源清单 `AuthCenterCapabilityGroups`（静态拆组；不提供运行时整组禁用注册）。
- **部署形态专项（P3-4；v4.10.211 / ADR174 宿主根归属）**：新增协议端点 `GET /auth/.well-known/openid-configuration` 与 `GET /auth/jwks`（经 `IProtocolEndpointBuilder.OnHostRoot()` 挂宿主根 + 模块前缀 `auth`，匿名只读公钥 JWK，受 `TKWF:AuthCenter:Web:DiscoveryEndpointEnabled` / `JwksEndpointEnabled` 控制，默认 true；与业务 REST 根 `TKWF:Api:RestBasePath` 解耦）；`ITokenMetadataService` 独立于 `ITokenService`；删除死 `AuthCenterOptions.VerifyMode`/`VerifyMode` 枚举；详见 `docs/AuthCenter/部署形态与接入方式-使用指南.md` 与 `docs/AuthCenter/ADR/ADR-AuthCenter-部署形态与可替换性边界.md`。
- **GraphQL 面**：端点切片保留原 `ExposeGraphQL` 语义（源码核实 9 个默认暴露、3 个显式关闭：`ISmsLoginEndpoint`/`IExternalIdpLoginEndpoint`/`IExternalTicketLoginEndpoint`），resolver 门面名随切片变化；主包领域门面不再携带 `[ApiExpose]`（原 `ExposeRest=false` 内部方法不再进入 SG2 生成面，领域方法签名不变；适配通知列明）。

### 6. v0.25.0（接入治理与开发者复用面，已发布 tag `AuthCenter/v0.25.0`，2026-12-30）

> 本段为 v0.25.0（2026-12-30，**已发布 tag `AuthCenter/v0.25.0`**；本地部署完成 67 扩展 DLL；在线未发布）交付说明；开发方案见 `docs/AuthCenter/v0.25.0-接入治理与开发者复用面-开发方案.md`，目标架构见 `docs/AuthCenter/ADR/ADR-AuthCenter-OIDC标准协议与可替换性目标架构.md`。

- **启动期诊断（WP-F）**：新增 `AuthCenterStartupDiagnostics`（`internal static`，纯领域层只读 `AuthCenterOptions`，不读取 `TKWF:AuthCenter:Web`）；`InitializeAsync` 在 `EnsureKeysLoaded()` 之前调用 `LogAndThrowIfErrors`——`AC-DIAG-001`（生产 Issuer 非绝对 http/https URL）/`AC-DIAG-002`（生产缺 Audience）/`AC-DIAG-005`（生产默认进程内 `MemoryRateLimitCheck`）/`AC-DIAG-006`（生产空白 `RedirectUriWhitelist`）为 Warning；`AC-DIAG-003`（`SigningKeys` 重复非空 `Kid`）为 **Error**（先记日志再 `InvalidOperationException` fail-fast，全模式生效）；`AC-DIAG-004`（空白 `Kid` 条目）为 Warning。诊断码/级别/触发条件/处置明细唯一源见 `docs/AuthCenter/部署形态与接入方式-使用指南.md`「启动期诊断（v0.25.0）」；部署样例见 `docs/AuthCenter/部署配置模板-集中式多实例与每租户.md`。`CurrentKid` 不在 `SigningKeys` 仍合法（自动补入验证集）。
- **新增领域门面契约（WP-E）**：`TKWF.Ext.AuthCenter.Abstractions` 新增 `IPasswordVerificationService`（服务端口令校验门面——复用共享校验核/框架 `PasswordHasher`，不暴露 `SecretHash` 组装格式；过渡门面，退出节点见 B-014）与 `IAccountProvisioningService`（单 UoW 幂等供应：建号/绑手机/服务端哈希初始密码/MustChange；冲突返回结果不静默覆盖）；`IAuthAccountService` 增补 `SetPasswordAsync(uid, newClientHash, salt, mustChange, ct)` 重载（原 3 参重载保留委托 `mustChange:false`）。
- **薄客户端包（WP-E）**：新增可选无状态包 `TKWF.Ext.AuthCenter.Client`（`_Framework/AuthCenter.Client/`，独立版本线 `AuthCenter.Client/v*`；不启用扩展/零实体/零 SG1/不建表）：私有便捷面业务兑票 typed client、RFC 9457 `errorCode` → 类型化异常、DI 注册、测试 handler；用法与契约见 `_Framework/AuthCenter.Client/README.md`。定位为私有便捷面的薄封装——**不是完整 SDK，不代表标准 OIDC/OAuth2 支持**（标准协议接入待 Profile v1 交付后走标准库/框架原语）。
- **边界与过渡面（B-013 / B-014）**：`OIDC/OAuth2 Profile v1` 是分期目标，标准端点（`/authorize`/`/token`/`/userinfo`/`/introspect`/`/revoke`/`/end_session` 等）**尚未实现**；当前仅 Discovery/JWKS 只读元数据端点。过渡期私有面（`SecurePassword`/私有 REST/票据等）按 B-014 保留为**便捷扩展**——文档只教标准路径、新接入禁止走私有面、消费方迁移完成后逐项断代清理。历史边界 B-002 已由新 ADR 修订（拆分为 B-013 / B-014）；明细见 `docs/技术债与边界台账.md`（此处不复制）。
- **消费方适配**：对外契约纯新增（可选采用 Client/门面）+ 启动诊断告警整改建议——**无需强制适配**（建议性适配通知；见 `docs/适配通知/`）；重复 `Kid` 由启动期 Error fail-fast 拦截（原 TokenService dev Warning 仅直构 TokenService 旁路启动时仍存在，属过渡）。

## 四、核心组件清单

| **组件** | **职责** | **默认实现** |
|----------|---------|------------|
| **`ITokenService`** | 签发/验证/刷新/撤销（手写 RS256 + kid + 黑名单 + rotation） | `TokenService`（internal sealed，本扩展） |
| **`ITokenMetadataService`（v0.20.0 P3-4）** | 只读签名验证公钥元数据（JWKS/Discovery 数据源；只导出公钥参数，独立接口护消费方 `ITokenService` 实现） | `TokenService`（本扩展，同实例实现） |
| **`ITokenVerifier`** | 令牌验证（本地公钥验签；跨系统/远程资源服务器验签走框架 `OAuthResourceServerWebExtension` + JWKS/Discovery/PEM）——**守卫工厂注册**（帧内供给）；**消费须在 AOP 帧内**（中间件经游客帧 `guest.Use` / UserHelper 经 `user.Use`，V0.5.2 终态） | `LocalJwtTokenVerifier`（本扩展） |
| **`IAuthenticationProvider`** | 认证矩阵 Provider（EnabledAuthTypes fail-closed；V0.5.0 改 TryAddEnumerableConstructible 集合版守卫工厂——帧内经 CurrentAopUser 供给，禁帧外枚举） | `SmsAuthenticationProvider` + `PasswordAuthenticationProvider`（本扩展） |
| **`ISmsLoginService`（V0.5.0）** | 短信登录编排门面（表现层零编排终态——验证码校验→查/建账号→签发；控制器 `User.Use<>()` 帧内编排，替代集合直注） | `SmsLoginService`（internal sealed，本扩展） |
| **`IExternalIdpLoginService`（T5 2026-10-09）** | 外部 IdP 登录编排门面（替代已删 IWechatLoginService——桥接认证 `IExternalIdpAuthenticator`（fail-hard）→ 构建 FederatedIdentity → **V0.10.0 委托共享编排** `IFederatedLoginOrchestrator`（映射/建号/复用/签发——接口签名不变，内部编排收敛）→ 签 token1（authType=federated + channel_type）） | `ExternalIdpLoginService`（internal sealed，本扩展） |
| **`IFederatedLoginOrchestrator`（V0.10.0）** | **联邦登录共享编排门面（P2-2 全局最优）**——identity（UId/ChannelId/ExternalUserId/ChannelType）→ 账号回读/建号 → 签 token1：P1-1 fallback（UId 非空 → `GetByUIdAsync` 直读复用；未命中/UId 空 → `GetByChannelAsync` 映射复用；无 → 建号 AuthLevel.Federated + LinkAsync）+ 回读守卫（IsEnabled/IsFrozen）→ `IssueTokenAsync`（channel_type=identity.ChannelType，null 不写 claim）；code 通道（ExternalIdpLoginService）与票据通道（ExternalTicketLoginService）统一委托 | `FederatedLoginOrchestrator`（internal sealed，本扩展） |
| **`IExternalTicketLoginService`（V0.10.0）** | 外部 IdP 票据 SPA 兑现门面——`ISealedTicketService<FederatedIdentity>.RedeemAsync(ticket, context: null)` 验票（**P1-3 统一 `TICKET_INVALID`**：失败/过期/已用/篡改/claimant 不符恒 null 不泄露判因）→ 委托共享编排；**P2-4 频控强制**（`IRateLimitCheck` key `ext:ticket:{ip}`，强度归 `LoginProtectionOptions.TicketRedeemPerMinutePerIp` 默认 10）；**P1-2 约束**（仅消费 null-claimant 票——带 claimant 票 CAS 恒败 TICKET_INVALID） | `ExternalTicketLoginService`（internal sealed，本扩展） |
| **`IExternalTicketRedeemService`（V0.14.0）** | 外部 IdP **业务兑票**门面（DMP ADR05 方案 B 冻结契约——`POST /login/ticket/redeem`）——`RedeemAsync` 验票（**P1-3 统一 `TICKET_INVALID`** + P1-2 仅消费 null-claimant 票 + payload.ChannelId 空白 fail-closed）→ **L2 账号状态检查**（禁用 `ACCOUNT_DISABLED`/冻结 `ACCOUNT_FROZEN` 400——PlatformUid 直读 → 反查 fallback（含直读 miss）→ 二跳账号行，与编排守卫 (e)/(f) 同序）→ **返回 payload 明文**（11 字段 + extensions）——**不建会话、不发 token、不触 `IFederatedLoginOrchestrator`**（会员会话由消费方自建）；**频控独立桶**（key `ext:ticket-redeem:{ip}`——服务间调用 IP 集中，阈值 `LoginProtectionOptions.TicketRedeemServicePerMinutePerIp` 默认 60，不联动登录桶）；fail-hard（守卫异常 → 503 `TICKET_SERVICE_NOT_CONFIGURED`，v4.10.118 `DomainGuardException` 类型判定——F1 闭环） | `ExternalTicketRedeemService`（public sealed，本扩展） |
| **`ISmsVerificationService`** | v0.19.0 Phase 2c：**委托 SmsCode 唯一引擎**（`ISmsCodeService`——发送/校验/频控/门禁/落库）；本扩展只做错误映射（SmsCode 类型化结果 → AuthCenter DomainException/RateLimited/503） | `SmsVerificationService`（internal sealed，本扩展，委托层） |ice`（本扩展） |
| **`IAuthorizationMapper<TUserInfo>`** | 业务角色本地映射（sub+claims → 角色；**消费方实现**） | 无默认（TryAdd 语义） |
| **`IOAuthTicketService`** | 一次性票据签发/消费（PKCE + 白名单 + 防重放）+ **V0.13.1 双守卫（AC-04：`ACCOUNT_DISABLED`/`ACCOUNT_FROZEN` 400 拦截换发——对齐 Refresh L240-241 双检语义，票不消耗）+ AuthType 归因（AC-10：`IssueAsync` 必填 AuthType 落票 → 换发沿用；缺失 fail-loud `TICKET_AUTH_TYPE_MISSING`）** | `OAuthTicketService`（本扩展） |
| **`IAuthLoginAttemptService`** | 登录尝试记录 + 限流窗口 | `AuthLoginAttemptService`（本扩展） |
| **`IPlatformAccountMapService`** | 跨系统业务映射（Link upsert / 双向查询）——**V0.11.0：通道三列退役**，`LinkAsync` 双重重载（business / external），external 面委托 `IExternalIdentityService` | `PlatformAccountMapService`（本扩展） |
| **13 实体 + DataService** | AuthAccount/AuthLoginAttempt/AuthRefreshToken/AuthTokenBlacklist/OAuthTicket/PlatformAccountMap/**AuthGrant（V0.8.0 应用授权）**/**UserProfile + PasswordResetCode（V0.9.0 身份域重构）**/**PasswordHistory（ADR-密码策略 决策 5——历史防重用）**/**AuthFactor + AuthFactorEvent + AuthAccountFreeze（V0.11.0 认证关系模型）**——共 15 实体 | SG1 + xCodeGen（.g.cs 入库） |
| **`IAuthAccountQueryService`（V0.2.0）** | 对外只读查询契约（ByUId/ByPhone + **V0.9.0：GetProfileByUIdAsync（档案 1:1）+ IsWechatBoundAsync（PlatformAccountMap 通道行判定）；删 GetByWechat\***——联邦归一化）——返回完整 `AuthAccountEntity` | `AuthAccountQueryService`（internal sealed，本扩展，委托 `AuthAccountEntityDataService` + `UserProfileEntityDataService`） |
| **`IAuthAccountService`（V0.2.0）** | 对外写契约（Create/Update/IncrementTokenVersion/GetByUId + **V0.9.0：SetPasswordAsync/ChangePasswordAsync（SecurePassword 协议）**——DMP 渐进替换影子账号 upsert，ADR-Authentication-账号写契约；**V0.11.0：FreezeAsync/UnfreezeAsync 整删除**——冻结归 `IFreezeService`，未保留委托） | `AuthAccountService`（internal sealed，本扩展，4 参 ctor，委托 `AuthAccountEntityDataService` + `PasswordHistoryEntityDataService` + `IAuthFactorService`） |
| **`IAuthFactorService`（V0.11.0）** | 认证因素（凭据）权威门面——`BindAsync`/`UnbindAsync`/`VerifyAsync`/`ResetAsync`/`ListByUIdAsync`/`HasAnyActiveAsync` + 派生值（`GetPrimaryPhoneAsync`/`GetAuthLevelAsync`/`IsBoundToChannelAsync`）+ 反查（`GetByExternalIdAsync`/`GetByPhoneAsync`）；解绑 = 物理删除 + 最后因素守卫（`LAST_FACTOR_CANNOT_UNBIND`）+ TokenVersion++（同 UoW）；**V0.13.1（AC-14）：`ResetAsync` 补 TokenVersion++（同 UoW）——重置后旧 Refresh 失效（REFRESH_STALE），内链 `WritePasswordAsync` 收敛单点递增（L148 外层 ++ 删除，Bind 分支保留一次）**；每次操作追加 `AuthFactorEvent` + SecurityLog 审计副本（Bind/**Unbind**/**Reset**）；错误码 `FACTOR_ALREADY_BOUND`/`FACTOR_NOT_FOUND`/`IDENTIFIER_TOO_LONG` | `AuthFactorService`（internal sealed，本扩展） |
| **`IFreezeService`（V0.11.0）** | 多原因冻结门面——`FreezeAsync`（同 UId+Reason+Scope 幂等）/`ReleaseFreezeAsync`（按原因部分解除）/`ReleaseAllFreezesAsync`/`IsFrozenAsync`/`ListActiveFreezesAsync`；活跃判据 `ReleasedAt == null && (FreezeEnd == null \|\| FreezeEnd > UtcNow)`（唯一真值）；冻结/解冻 SecurityLog 直写（detail 含 reason） | `FreezeService`（internal sealed，本扩展，3 参 ctor） |
| **`IFreezeStateProvider`（V0.11.0）** | 冻结状态读取提供者——帧内快照缓存（空结果亦缓存）+ 写路径 `Invalidate`；活跃判据零重复（经 `IFreezeService` 单点） | `FreezeStateProvider`（internal sealed，本扩展） |
| **`IExternalIdentityService`（V0.11.0 合并契约）** | 外部身份映射契约（Abstractions 0.2.0）——`GetByExternalIdAsync`/`LinkAsync`/`UnlinkAsync`/`GetByAccountAsync`；**四方法全委托 `IAuthFactorService`**（权威 = `AuthFactor` 行），实现类 `PlatformAccountMapService`（旧 `ISsoChannelMapService`/`ISsoAccountLinkService` 已删除） | `PlatformAccountMapService`（本扩展） |
| **`IPasswordLoginService`（V0.9.0）** | 密码登录编排门面（Identifier+ClientHash+Salt → `PasswordAuthenticationProvider` → 取账号 → 签发——镜像 SmsLoginService，B.9；**SecurePassword 协议：客户端算 clientHash+salt（PBKDF2 600000），服务端零明文**；前缀 `IRateLimitCheck` 频控） | `PasswordLoginService`（internal sealed，本扩展） |
| **`IPasswordResetService`（V0.9.0；V0.32.0 BD-014 断代）** | 找回密码多通道（SMS `SmsScenes.Reset` 现成 / Email `IEmailSender` 可空降级 / 扫码 OAuthTicket 前置——**UId-keyed，不实现 IAccountPasswordManager，自带投递 B.11**）；**v0.32.0 完成方法服务端明文 `newPassword`**：`CompleteResetSmsAsync(identifier, code, newPassword)`（**无 phone，服务端派生主手机验码**）/ `CompleteResetWithCodeAsync(identifier, resetCode, newPassword)` / `CompleteResetVerifiedAsync(uid, newPassword)`——删除 legacy `clientHash+salt` 重载；设密委托 `IAccountCredentialService.SetPasswordAsync`（服务端哈希/复杂度强制/历史/TokenVersion++/审计） | `PasswordResetService`（internal sealed，本扩展） |
| **`IAuthGrantQueryService`（V0.8.0；V0.16.0 补 userId 查询）** | 应用授权**查询**门面（只读——`/grants` 端点数据底座：`GetGrantsAsync(appId?)` ambient Bearer 查当前用户，Status=Active 按 CreateTime 倒序）；**V0.16.0 增 `GetGrantsByUserAsync(userId, appId?, ct)`**——按指定 userId 查询、不经 Bearer、返回 `AuthGrantEntity` 列表，**REST+GraphQL 双通道关闭**（`[ApiExpose(ExposeRest=false, ExposeGraphQL=false)]` 敏感读不生成端点，鉴权归调用方）；V0.21.0 去除 `limit:100` 静默截断（完整返回；唯一索引约束上限） | `AuthGrantQueryService`（internal sealed，本扩展，委托 `AuthGrantEntityDataService`） |
| **`IAuthGrantCommandService`（V0.8.0；V0.14.1 泛化）** | 应用授权**写入**门面——`RecordGrantAsync(userId, appId, source, validUntilUtc, ct)` **upsert 幂等泛化**（AuthSurface V0.3.0 T-7 协同：Source/ValidUntil 参数化，redeem 源授权写入路径由**消费方兑换编排**调用）；复合键命中 → **以传入 ValidUntil 覆写** + 刷新 Active（DataService `RefreshActiveWithValidUntilAsync`——修复既有 `RefreshActiveAsync` 不动 ValidUntil 的缺口）；不存在 → 创建；唯一约束 `TKWFIX_AuthGrant_User_App_Source` 兜底 TOCTOU；⚠️ 覆写=**last-writer-wins**，并发叠加防丢失更新归消费方编排（账号维度串行化）；`RecordLoginGrantAsync` **委托保留**（login 源 ValidUntil 恒 null，行为不变——`OAuthTicketService.ExchangeAsync` 成功经 `User.Use` 落登录授权）；[AllowAnonymousFlag] 匿名面 | `AuthGrantCommandService`（internal sealed，本扩展，委托 `AuthGrantEntityDataService`） |
| **`IExternalIdentityProvisioningService`（D03 1.4 §6.1/§6.2）** | 事件路径 L2 预置门面——`ProvisionAsync`（与登录路径 `FederatedLoginOrchestrator` 共享映射/建号内核：UId 直读→映射→AutoProvision 门控建号+`LinkAsync` 冲突回滚）+ `MergeProfileAsync`（档案合并 §5.2 优先级 user_filled>merchant_set>oauth_userinfo>event；绝不覆盖 user_filled；「微信用户」默认昵称不覆盖真实值；ProfileSource/LastProfileSourceAt 戳仅字段实际写入时落）；契约依赖 FA `FederatedTicketPayload`（AuthCenter.Abstractions→Federation.Abstractions 契约包引用）；`UserProfileEntity` 增 ProfileSource/LastProfileSourceAt 列 | `ExternalIdentityProvisioningService`（internal sealed，本扩展） |
| **`IWeakIdentityCleanupService`（D03 1.4 §6.3 O2）** | 弱身份清理能力门面（能力归 AuthCenter、策略归业务）——Query/Purge/Stats；判据 5 条（无 Password/Sms 因素+无档案+未冻结+InactiveDays 阈值）；PurgeMode SoftDelete（IsEnabled=false 留恢复窗口）/PhysicalDelete（GDPR 级联删+强身份守卫）；Stats 为身份形态基线（忽略 InactiveDays） | `WeakIdentityCleanupService`（internal sealed，本扩展） |

## 四之二、V0.2.0 查询契约与档案能力

**`IAuthAccountQueryService`（查询契约）**——对外只读查询方法（`GetByUIdAsync`/`GetByPhoneAsync` + **V0.9.0** `GetProfileByUIdAsync`（档案 1:1 表）/`IsWechatBoundAsync`（PlatformAccountMap 通道行）），返回完整 `AuthAccountEntity`；实现 `AuthAccountQueryService`（internal sealed）委托 `AuthAccountEntityDataService` + `UserProfileEntityDataService`——**红线合规**（零 ORM 直注入）。**2026-10-08（UserCenter 退役）**：档案读统一经 `GetProfileByUIdAsync`（原 UserCenter `IUserProfileSource` 契约实现已删除，本扩展不再引用 `UserCenter.Abstractions`）。

**`IAuthAccountService`（写契约）**——对外写契约（`CreateAsync`/`UpdateAsync`/`IncrementTokenVersionAsync`/`GetByUIdAsync` + **V0.9.0** `SetPasswordAsync`/`ChangePasswordAsync`——upsert 流单注入便利），实现 `AuthAccountService`（internal sealed）委托 `AuthAccountEntityDataService`；**DMP 渐进替换路径**（ADR-Authentication-账号写契约）：平台管理员影子 AuthAccount（`UId=PlatformAdmin.UId`，`IsEnabled=true`，Phone 可空）由消费端创建/更新/失效——扩展 `TokenService.RefreshTokenAsync` 强依赖 AuthAccount 记录。**`AdminDeleteAsync` 不暴露**（破坏性，管理 API 迭代）。

## 四之三、破坏性变更与消费方适配（2026-10-09 T5 三层边界桥接——已发布，随 v0.9.0+ tag 链）

> **用户裁定（2026-10-10）**：迁移**不必考虑兼容性**——通知各方适配即可；`SymmetricKeyProviderKeys.TrustCenter` 等框架组适配后统一发布。

### 删除清单（AuthCenter 微信双源已删除，根因修复——协议单源归平台网关库）

| # | 删除项 | 替代 |
|---|--------|------|
| 1 | `WeChatAuthenticationProvider`（`IAuthenticationProvider` 实现） | `IExternalIdpLoginService`（桥接借道 Federation 平台库通道） |
| 2 | `IWeChatApiClient`/`WeChatApiClient`（微信 API 出站客户端） | `TKWF.Federation.WeChat` 平台库 `WeChatApiClient`（协议单源） |
| 3 | `IWechatLoginService`/`WechatLoginService`（微信登录编排门面） | `IExternalIdpLoginService`/`ExternalIdpLoginService`（外部 IdP 登录编排门面） |
| 4 | `AuthTypes.Wechat` | **`AuthTypes.Federated`**（`AuthLevel.Federated=2` 语义一致——微信/QQ/支付宝/OIDC 统一） |
| 5 | 端点 `POST {prefix}/login/wechat` | **`POST {prefix}/login/external/{channelType}`**（`channelType` 为平台库通道类型如 `wechat_oauth`/`qq_oauth`；body = 参数字典含 code/channel_id） |
| 6 | token `authType` 值 `"wechat"` | **`"federated"`** + 新增 **`channel_type`** claim（外部 IdP 登录时非空） |
| 7 | `EnabledAuthTypes` 默认值 `["sms","wechat","password"]` | **`["sms","password","federated"]`**（fail-closed：集合外 Provider 不接线） |

### 新契约（消费面）

| # | 契约 | 说明 |
|---|------|------|
| 1 | `IExternalIdpAuthenticator`（AuthCenter.Abstractions） | 外部 IdP 借道验证契约——**实现归 Federation**（`ExternalIdpAuthenticator`，委托平台库通道认证**非双实现**）；**fail-hard**：未装配 Federation → `User.Use<IExternalIdpAuthenticator>()` 抛守卫（不静默降级） |
| 2 | `IExternalIdpLoginService`/`ExternalIdpLoginService`（本扩展） | 外部 IdP 登录编排门面（替代已删 IWechatLoginService）——桥接认证 → 构建 `FederatedIdentity`（UId 空，ChannelId/ExternalUserId 来自认证）→ **V0.10.0 委托共享编排** `IFederatedLoginOrchestrator`（映射/建号/复用/签发；**fail-hard 不 catch 不降级**） |
| 3 | `IFederatedLoginOrchestrator`/`FederatedLoginOrchestrator`（V0.10.0，本扩展） | 联邦登录共享编排门面——identity → 账号回读/建号 → 签 token1（P1-1 fallback：UId 直读优先/映射 fallback/建号兜底 + IsFrozen/IsEnabled 守卫）；code 通道与票据通道统一委托（P2-2） |
| 4 | `IExternalTicketLoginService`/`ExternalTicketLoginService`（V0.10.0，本扩展） | 票据 SPA 兑现门面——`RedeemAsync(ticket, context: null)` 验票（P1-3 统一 TICKET_INVALID）→ 委托共享编排；P2-4 强制频控 `ext:ticket:{ip}`；P1-2 仅消费 null-claimant 票 |

### 消费方适配清单

- **引用**：外部 IdP 场景须装配 **Federation 连接层**（`TKWF.Ext.Federation` + 平台网关库如 `TKWF.Federation.WeChat`）+ 白名单声明 `FederationExtensionInitializer<>`；仅内部认证（短信/密码）场景零改动、无须引 Federation。
- **登录改造**：控制器 `User.Use<IWechatLoginService>()` → `User.Use<IExternalIdpLoginService>().LoginAsync(channelType, parameters)`；禁用 `[FromServices] IEnumerable<IAuthenticationProvider>`（帧外抛守卫）。
- **令牌解析**：`authType=="wechat"` 判断 → `"federated"`（并可用 `channel_type` 区分具体平台，`TokenValidationResult.ChannelType` 回读）。
- **端点**：微信回调改打 `POST /api/auth/login/external/wechat_oauth`（生成 REST 组前缀 = `TKWF:Api:RestBasePath` 唯一全局根〔缺省 `/api`、显式 `""` 空根〕+ `[assembly: ExtensionModule("AuthCenter","auth")]` → 默认 `/api/auth`；`channelType` 按平台库通道类型；v4.10.211 / ADR174 起 OIDC Discovery/JWKS 协议端点独立挂宿主根 `/auth/*`，不受 `RestBasePath` 影响）。
- **DMP 微信凭证存量（历史——v0.19.0 Phase 2a 已下线）**：`PlatformCredential` 整套下线，消费方 DBA 按 `docs/适配通知/v0.19.0-AuthCenter-PlatformCredential下线-适配通知.md` 清点后清理表（代码侧不自动 DROP）。
- **既有测试宿主**：白名单声明补 `FederationExtensionInitializer<>`（桥接契约由 Federation 注册——端到端验证见 `ExternalIdpLoginServiceTests`）。

## 五、实体表结构（13 张——**全部 `TKWF_` 前缀**，ADR100 表前缀批次，迁移范围以源码 `[Table]` 为准）

> 每表标注**最后变更版本**（依据各实体源码 `[Table]`/`[Column]`/索引定义——2026-11-08 全表核校）；§四之三破坏性变更段与 §八 V0.11.0 迁移记录为历史记录，§五 只写当前真实状态。索引名当前均为 `TKWFIX_` 前缀（ADR100）。

| 表 | 关键列/约束 |
|----|-----------|
| `TKWF_AuthAccount`（最后变更 **V0.11.0**——认证关系模型：凭据/冻结/认证强度因子化） | Id(自增主键)/UId(32 **唯一**——`TKWFIX_AuthAccount_UId`)/TokenVersion（密码/绑定变更自增 → 旧 Refresh 失效闭环）/IsEnabled/CreateTime/UpdateTime——**仅 6 列：凭据白名单锚点**（原始身份证锚；手机号/密码/联邦绑定归 `TKWF_AuthFactor`，冻结归 `TKWF_AuthAccountFreeze`，档案归 `TKWF_UserProfile`） |
| `TKWF_AuthFactor`（**V0.11.0 新增**） | Id/UId(32)/FactorType(1=Password/2=Sms/3=Email/4=Federated/5=Totp 预留/6=Passkey 预留)/Identifier(256 规范化：Password=UId、Sms=E.164、Email=小写 trim、Federated=`{channelId}\|{externalUserId}`)/SecretHash?(512——PBKDF2/AES-GCM blob，服务端零明文)/SecretUpdatedAt?/State(0=Active/1=Unverified——解绑=物理删除无 Revoked 态)/MustChange（初始密码强制改密标记）/BoundAt?/VerifiedAt?/LastUsedAt?/Metadata?(1024 扩展 JSON **不参与查询**)/CreateTime/UpdateTime；索引 `TKWFIX_AuthFactor_Type_Identifier`(FactorType,Identifier **唯一**) + `TKWFIX_AuthFactor_UId`(UId,FactorType) |
| `TKWF_AuthFactorEvent`（**V0.11.0 新增**） | Id/UId(32)/FactorType/Identifier(256 标识快照——解绑后可追溯)/EventType(1=Bind/2=Unbind/3=Verify/4=Reset)/Source(1=Manual/2=Business/3=Policy/4=Provisioning)/OccurredAt/ReceivedAt/OperatorUId?(32)/OperatorName?(64)/DedupeKey?(256 幂等去重)**append-only 只增表**；索引 `TKWFIX_AuthFactorEvent_UId`(UId,OccurredAt) + `TKWFIX_AuthFactorEvent_Dedupe`(DedupeKey **唯一**，NULL 多行放行) |
| `TKWF_AuthAccountFreeze`（**V0.11.0 新增**） | Id/UId(32)/Reason(64 机器可读键 manual/wechat_unfollow/risk_control/arrears/violation)/Scope(0=Account 全站登录——V0.11.0 恒 0，1=Login/2=Feature 预留)/Source(32 触发方标识)/FreezeEnd?(自动到期，null=永久)/ReleasedAt?(解冻时刻，null=冻结中)/ReleasedBy?(64)/CreatedAt/CreatedBy?(64)/Note?(512)；**活跃判据 `ReleasedAt == null && (FreezeEnd == null \|\| FreezeEnd > UtcNow)`**——解冻软释放留审计行；索引 `TKWFIX_AuthAccountFreeze_UId`(UId,ReleasedAt) |
| `TKWF_UserProfile`（V0.9.0 新增；最后变更 **V0.13.0**——D03 1.4 增档案来源列） | UId(32 **唯一 1:1**——`TKWFIX_UserProfile_UId`)/Nickname?(128)/Avatar?(512 URL)/Birthday?/Gender?(32 宽松自由文本)/Email?(64 联系方式角色——非登录凭据)/**ProfileSource?(32** user_filled/oauth_userinfo/event/merchant_set——V0.13.0)**/LastProfileSourceAt?（V0.13.0）/CreateTime/UpdateTime |
| `TKWF_PasswordResetCode`（**V0.9.0 新增**） | UId(32——**UId-keyed 自建链路**，Account PasswordResetCode 为 userName-keyed 平行不互认)/Channel(20 SMS/Email/OAuthTicket)/CodeHash(64 SHA256 不存明文)/ExpireAt（v0.9.1 起 `PasswordPolicyOptions.ResetCodeValidityMinutes` 配置化，默认 30）/IsConsumed；索引 `TKWFIX_PasswordResetCode_UId`(UId) |
| `TKWF_PasswordHistory`（**V0.9.0 密码策略 决策 5 新增**） | UId(32)/ClientHash(512 `{iterations}.{b64salt}.{b64hash}` 组装格式——防重用比对源，服务端零明文)/CreateTime——**只增表**（最近 `PasswordPolicyOptions.HistoryRetentionCount` 代保留，门面裁剪；最近改密时间承载：强制轮换判定查最新行）；索引 `TKWFIX_PasswordHistory_UId`(UId) |
| `TKWF_AuthLoginAttempt`（最后变更 **V0.1.0**；值域 T5 2026-10-09 更新） | UserIdentity(100)/AuthType(20 sms/federated/password/redeem——T5 federated 替代 wechat)/IsSuccess/IpAddress?(45)/UserAgent?(500)/FailReason?(100)/AttemptTime；索引 `TKWFIX_AuthLoginAttempt_UserAuthTime`(UserIdentity,AuthType,AttemptTime)——**只增语义** |
> **v0.19.0 Phase 2c**：`TKWF_SmsRecord` 已随 AuthCenter 自有 SMS 引擎下线（验证码落 `TKWF_SmsCode` 归 SmsCode）；存量表由消费方 DBA 按适配通知清点/清理（代码侧不自动 DROP）。
| `TKWF_AuthRefreshToken`（最后变更 **V0.1.0**；值域 T5 更新） | Jti(64)/UserId(32)/AuthType(20)/TokenHash(64 SHA256 **唯一**——`TKWFIX_AuthRefreshToken_TokenHash`)/TokenVersion（刷新时校验不匹配拒绝）/ExpiresAt/IsRevoked/RevokedAt?/DeviceInfo?(200)/CreateTime；索引 `TKWFIX_AuthRefreshToken_UserVersion`(UserId,TokenVersion)——**只增语义** |
| `TKWF_AuthTokenBlacklist`（最后变更 **V0.1.0**） | Jti(64 **唯一**——`TKWFIX_AuthTokenBlacklist_Jti`)/UserId(32)/ExpiresAt/RevokedAt/Reason?(50 logout/revoke/security)——条目 TTL=token 自然过期；**只增语义** |
| `TKWF_OAuthTicket`（最后变更 **V0.1.0**；V0.8.0 补绑定语义） | Ticket(64 **唯一**高熵——`TKWFIX_OAuthTicket_Ticket`)/TicketType(20 login/bind)/AppId(64)/RedirectUri(512)/State?(128)/CodeVerifierHash?(64 PKCE)/UserId?(32 签发即绑 V0.8.0)/ExpiresAt/IsConsumed/ConsumedAt?/CreateTime |
| `TKWF_AuthGrant`（**V0.8.0 新增**） | UserId(50)/AppId(100)/Scopes(500 逗号分隔)/**ValidUntil?（应用授权有效期——null=持续至吊销，非会话有效期）**/Source(20 login/redeem)/Status(0 Active/1 Revoked)/CreateTime/UpdateTime；**唯一索引 `TKWFIX_AuthGrant_User_App_Source`(UserId,AppId,Source)**（防并发 exchange 重复 grant 行） |
| `TKWF_PlatformAccountMap`（最后变更 **V0.11.0**——删 ChannelId/ExternalUserId/UnionId 三列，回归纯业务映射） | PlatformAccountId(32)/BusinessAppId(64)/BusinessLocalId(128)/CreateTime/UpdateTime；**唯一索引 `TKWFIX_PlatformAccountMap`(PlatformAccountId,BusinessAppId,BusinessLocalId)**——联邦通道绑定归 `TKWF_AuthFactor`(Federated) 因素行 |
> **v0.19.0 Phase 2a**：`TKWF_PlatformCredential` 已随 `PlatformCredentialEntity` 下线；表保留存量由消费方 DBA 清点/清理（`SELECT COUNT(*)` → 零存量方可 `DROP TABLE`，非零先迁移/归档；代码侧不自动 DROP）——见适配通知 `v0.19.0-AuthCenter-PlatformCredential下线-适配通知.md`。

> ⚠️ **V0.11.0 破坏性迁移提示（消费方适配）**：`AuthAccount` **删 7 列**（Phone/PasswordHash/FederationAnchorOpenId/AuthLevel/IsFrozen/FreezeEnd/MustChangePassword——凭据/冻结/认证强度因子化）+ `PlatformAccountMap` **删 3 列**（ChannelId/ExternalUserId/UnionId）——**旧表升级需迁移**（SyncStructure 开发环境自动；生产走迁移脚本/DBA：Phone/PasswordHash/FederationAnchorOpenId 迁 `TKWF_AuthFactor` 行（Sms/Password/Federated 因素）、冻结迁 `TKWF_AuthAccountFreeze` 行、通道绑定迁 Federated 因素 `{channelId}\|{externalUserId}` 行；`AuthLevel`/`Phone` 等派生值改经 `IAuthFactorService` 读取）。

> ⚠️ **V0.9.0 破坏性迁移提示（消费方适配，历史）**：`AuthAccount` **表名变更**（→ `TKWF_AuthAccount`）+ **删 6 列**（档案 3 列迁 `TKWF_UserProfile` + 微信 3 列归一化 `PlatformAccountMap`——V0.11.0 后通道绑定再迁 `TKWF_AuthFactor`）+ `teacher_verified` claim 移除——**旧表升级需迁移**（SyncStructure 开发环境自动；生产走迁移脚本/DBA：RENAME 表 + 迁档案数据 + 回填 PlatformAccountMap 微信绑定）；`EnabledAuthTypes` fail-closed 生效（显式配 `["sms"]` 但用 wechat 的消费方须加 `"wechat"`）。

## 六、安全边界

- **数据访问红线合规**：全部实体 SG1 + `*EntityDataService` 委托（非泛型 `DomainDataServiceBase`——ADR61）；扩展零 IFreeSql/IEntityDAC 直注入（Service 层只委托 DataService）。
- **密钥安全**：PEM 私钥（chmod 600）/ AES-GCM 密钥文件（前 32 字节）不进代码库；生产缺密钥 fail-fast 拒绝启动；kid 轮换支持紧急换钥。**对称密钥经框架（v4.10.61）`ISymmetricKeyProvider`/`FileSymmetricKeyProvider`（Domain.KeyManagement）keyed 注册（`SymmetricKeyProviderKeys.AuthCenter`）持有 + `DevKeyCache<T>`（Utility.Caching）缓存开发临时密钥**——开发临时密钥进程内共享（重启即变），生产缺密钥 fail-fast。
- **只增语义**：AuthLoginAttempt/SmsRecord/AuthRefreshToken/AuthTokenBlacklist 无 Update/Delete 公开业务方法（对齐 SecurityLog 先例）。
- **密码修改处置（Oracle C2）**：`TokenVersion++` 后存量 2h access 靠短 TTL 自然失效（不做 access 级主动撤销）；高安全场景 v0.2.0 加"按 UserId 批量黑名单撤销"。
- **微信便捷账号 Phone 可空**（方案偏离登记 2026-09-30）：微信便捷登录无手机号账号 Phone=null（唯一索引对 NULL 放行）；短信路径必填由 SmsAuthenticationProvider 保证；短信绑定补齐后回填。

## 七、与既有扩展划界

| 扩展 | 边界 |
|------|------|
| `TKWF.Ext.Identity`（V0.3.3） | 用户/角色管理 + PasswordHasher——认证中心**不复用**其 UserEntity/RoleEntity（AuthAccount 手机号主键模型根本不同）；两者可共存 |
| `TKWF.Ext.Account`（V0.3.1） | 账户锁定/密码重置——认证中心登录保护 = AuthLoginAttempt 独立实现，语义互补 |
| `TKWF.Ext.SecurityLog` | 安全事件日志——AuthLoginAttempt 是认证中心实例自身库的登录尝试计数，互补不重叠 |
| `TKWF.Ext.RateLimiting` | Web 层限流中间件——认证中心登录保护是 Domain 层窗口计数，双层互补 |

## 八、架构演进路线

- **V0.1.0（已实施）**：令牌体系 / 认证矩阵（短信 + 微信）/ 登录保护 / 票据换令牌（PKCE）/ 身份适配层 / 跨系统映射 / 平台凭证——通用内核 8 组件 + 41 测试全绿。
- **V0.2.0（已实施：查询契约 + UserCenter 承接）**：`IAuthAccountQueryService` 查询契约（只读 4 方法委托 DataService）+ `AuthAccountUserProfileSource` 实现 `IUserProfileSource`（UserCenter 终态落地，装配实例零桥接）；N1-N5 用例全绿。**其余规划项已于 V0.21.0 收口**：管理端 API（账号/因素管理 6 端点，`AdminAccountsEndpointsEnabled` 默认 false opt-in + `AuthCenter.Admin` 权限 fail-closed 双保险）；按 UserId 批量黑名单撤销（`ITokenService.RevokeAllForUserAsync`）；黑名单过期清理任务（`ITokenBlacklistCleanupService` + `AuthTokenBlacklistCleanupJob` 经 `IRecurringBackgroundJobManager` 周期调度，`TKWF:AuthCenter:BlacklistCleanup` 领域节默认 Enabled=true，未装配 Provider 记 Warning）；Redis 分布式黑名单缓存（**边界**：交付可替换抽象 `ITokenBlacklistCache` + 默认 `MemoryTokenBlacklistCache`；Redis 适配器不随仓交付——外部依赖不可本地验证；DB 黑名单为唯一真相源，多实例默认 45s 缓存窗口不变）。**⚠️ 2026-10-08**：UserCenter 退役——`AuthAccountUserProfileSource` 已删除，档案读改经 `IAuthAccountQueryService.GetProfileByUIdAsync`（本条为历史记录）。
- **V0.4.0（V4.10.53 领域自治根治，ADR90——正确路线）**：12 个门面实现继承 `DomainServiceBase`（经基类 `User` 获取用户上下文——**IDomainUser 永不注册 DI**，旧 TryAddScoped 构造注入 IDomainUser 生产解析必失败——v0.3.3 同根缺陷）+ `[DiContractIgnore]` 豁免 DI001；DataService/服务链仍经 `User.Use<T>()` 懒加载（DI004 零豁免）。10 门面注册改 `AddConstructibleService`（接口可构造守卫工厂 + 实现类 throw-factory，消费方统一 `User.Use<接口>()` 解析）；`AuthAccountUserProfileSource` 改**接线型**（ctor `IServiceProvider` + C1 延迟解析 `IAuthAccountQueryService`，修复 UserCenter 门面 GetService 构造失败——真实生产故障；注册保持 TryAddScoped）；两 Provider 保持 TryAddEnumerable（多实现集合）；Initializer 补 `AddOptions<AuthCenterOptions>` + `TryAddSingleton<IMemoryCache>` 兜底（守卫工厂经 ActivatorUtilities 解析剩余参数需可解析）。78 用例全绿（禁止 slnx 构建，仅 Authentication 项目 + 测试项目）。
- **V0.5.0（V4.10.55 多实现集合守卫工厂，ADR92/T3 闭环）**：
  - **两 Provider 注册改 `TryAddEnumerableConstructible`**（集合版守卫工厂）——集合内继承 `DomainServiceBase` 的实现 ctor 注入 `IDomainUser` 由帧内 `CurrentAopUser` 供给（`User.Use` 调用链）；**帧外枚举（如控制器 `[FromServices] IEnumerable<IAuthenticationProvider>` 预绑定）抛守卫**（禁止形态）。修复 EduPlatform 实证 3 认证端点运行时 500（`CallSiteFactory.TryCreateEnumerable`——普通 `GetServices` 裸枚举无法供给 `IDomainUser`，D01 永不注册）。
  - **新增登录编排门面** `ISmsLoginService` / `IWechatLoginService`（`AddConstructibleService` 注册，`[AllowAnonymousFlag]` 匿名面）——**表现层零编排终态**：控制器改 `User.Use<ISmsLoginService>().LoginAsync(phone, code)` / `User.Use<IWechatLoginService>().LoginAsync(code, scope)`，门面 ctor 注入 `IEnumerable<IAuthenticationProvider>`（帧内枚举，守卫工厂供给），选区后委托 `Provider.AuthenticateAsync`，失败语义透传 `ProviderAuthenticateResult`。**⚠️ 破坏性消费约束（评审 P1）**：控制器禁止 `[FromServices] IEnumerable<IAuthenticationProvider>`（帧外抛守卫）——原集合编排消费形态作废，改经登录门面。EduPlatform `sms/login` + `wechat mp/web callback` 3 端点修复路径。
  - 82 用例全绿（新增登录门面 3 用例：建账号成功/错码失败/帧外守卫 + Provider 守卫工厂形态断言）。
- **V0.5.1（过渡形态，未发布——Oracle 评审否决后并入 V0.5.2）**：曾以**系统作用域**修复（`BeginSystemScopeAsync` + `System.Use<ITokenVerifier>()`）——经 Oracle 评审**语义错置**（验签是 Guest 行为非 System 操作；System 作用域本意为系统级后台任务/启动预检，D22 L367"用户请求不可静默提权"）；且若黑名单 DataService 未来加审计，System 路径记 System 而 UserHelper 路径记 Guest，消费链语义分裂。否决并归并至 V0.5.2。
- **V0.5.2（V4.10.57 fcbffd1 受理终态，Oracle 裁决——ITokenVerifier 无帧消费 500 修复）**：
  - **缺陷**：`ITokenVerifier` 守卫工厂（`AddConstructibleService`——帧内 CurrentAopUser 供给）被**两条无 AOP 帧路径**消费——`JwtAuthenticationMiddleware`（HTTP 管线裸 `GetService`）与 `AuthenticationUserHelperBase.RestoreFromTokenAsync`（`DomainUser.GetService` 直通不设帧）→ 守卫工厂帧外抛守卫 → **带 Bearer 受保护端点 500**（真实生产缺陷；测试 Fake 替换掩盖——skill §4.8 心得 8 同型，测试桩掩盖真实生产故障）。
  - **修复（终态）**：① 中间件改经**游客帧**解析——ContextExtraction 阶段 2（UseWebSession 装配时）恒写游客 DomainUser 到 `HttpContext.Items["DomainUser"]`（`WebAppBuilder.InvokeSessionStepAsync`；`BeginSessionScopeAsync(context.RequestServices)` 传外部 SP 不建子作用域，游客 SP 即请求 SP 生命周期安全）→ `guest.Use<ITokenVerifier>()`（AOP 帧内设 CurrentAopUser=guest，守卫工厂供给——验签 = 匿名请求者证明身份，与 LoginAs 同属 Guest 行为）；**⚠️ AuthCenterWebExtension 须与 UseWebSession 同装配**（无游客 → 降级裸 GetService 抛守卫 = 正确 fail 非静默降级；隔离测试宿主 Fake 替换兼容）。② UserHelper 改 `user.Use<ITokenVerifier>()`（AOP 帧内设 CurrentAopUser=user——登录流 user 即游客，与中间件语义一致）。
  - 消费约束：控制器禁 `[FromServices] ITokenVerifier` 预绑定（帧外抛守卫）；验签归中间件/登录链路（表现层零直取）。
  - 82 用例全绿（WebHook FullChain 游客帧分支 + 中间件测试降级分支 + TokenServiceTests 黑名单链）。
- **V0.5.3（框架组转达 2026-10-05——开发模式临时 RSA 密钥跨实例不一致修复）**：
  - **缺陷**：`TokenService` 开发模式（`SigningKeyPath` 未配置 && `IsProduction=false`）每次 `LoadKeysCore` 都 `RSA.Create()` **新建临时密钥**且无进程内共享——每个 scoped 实例（每请求一个）各自 `Lazy<RsaKeySet>` → 签发实例与验签实例（`LocalJwtTokenVerifier` 经 `User.Use<ITokenService>()` 解析的另一实例）密钥集不同 → **INVALID_SIGNATURE**（EduPlatform 反馈，框架组转达 P0）。既有 `Dev_MissingSigningKey_AutoGeneratesTemporary` 只测**单实例**自带签发+验签——单实例密钥集自洽必通过，漏检跨实例不一致。
  - **修复**：新增 `DevRsaKeyCache`（internal static + 双重校验锁 `GetOrCreate(Func<RsaKeySet>)` + `ResetForTests()` 测试隔离钩子——镜像 `PlatformCredentialKeyStore` 既有模式并补其缺 Reset 缺陷）——`LoadKeysCore` dev 分支改从缓存取（工厂仅首次执行）；**生产分支（PEM 文件）天然跨实例一致，绝不走缓存**（缺 PEM 仍 fail-fast）。`RsaKeySet` private → internal（复用同一类型）；`ResetForTests` 先 Dispose 已缓存密钥再置 null（防托管资源泄漏）。
  - 84 用例全绿（新增 `DevRsaKeyCacheTests`：T1 两独立实例 A 签发/B 验签成功——缺陷消除唯一证明 + T2 Reset 后新实例拒旧 token——隔离有效；setup Reset 防跨类泄漏）。
  - **注（V0.7.0）**：`DevRsaKeyCache` 已被框架 `DevKeyCache<T>`（Utility.Caching）取代（E4 密钥管理抽象，见 V0.7.0）——本条为历史记录。
- **V0.5.4（框架组转达 2026-10-05——Development 模式启动崩溃修复）**：
  - **缺陷**：`AuthCenterExtensionInitializer.InitializeAsync` 经 `BeginSystemScopeAsync(sp)` 进入系统作用域——传参形态（DomainHost M1 所有权契约）**原样绑定传入 provider、不建子 scope**，而 `InitializeAsync(IServiceProvider sp)` 收到的是**根容器**（`ServiceProviderBuiltCallbackAsync` 保持根容器）→ `sysScope.System.Use<ITokenService>()` 从根解析 `AddScoped` 守卫工厂 → **Development（ValidateScopes=true）启动必崩**（`Cannot resolve scoped service ... from root provider`——EduPlatform 实证）。冒烟恒 Production（ValidateScopes 关）掩盖；（同为 V0.3.1 方案 A' 复制链：Federation/Tagging/Permissions/Identity 四处同 defect）。
  - **修复**：`host.BeginSystemScopeAsync()` **不传参**——框架内部 `_ServiceProvider.CreateScope()` 建子 scope 并自拥生命周期（DomainHost.cs L405-409；`SystemActorApiTests` "必须使用独立 IServiceScope 而非根容器" 既有实证）。
  - 回归护栏：`JwtAuthenticationWebHookIntegrationTests` 宿主改走 **Development** 环境（ValidateScopes=true）——启动通过 = 修复回归哨兵（旧形态在此环境启动必崩）。
- **V0.6.0（2026-10-06 归层迭代——Authentication → AuthCenter，无外部消费方零折中）**：
  - **全面归层**：目录/包名（`TKWF.Ext.Authentication` → `TKWF.Ext.AuthCenter`）/命名空间（102 .cs 全量）/MinVerTagPrefix（`AuthCenter/v`）/测试项目（`Extension.AuthCenter.Tests`）/xCodeGen 配置/`[TKWFExtension("AuthCenter")]`/docs 目录；**契约包统一归层** `AuthCenter.Abstractions`（`TKWF.Ext.AuthCenter` 命名空间——README"命名空间保持"旧说明废止）；Federation 消费方同步（ProjectReference/using/IVT——同为内部扩展零外部影响）；`JwtAuthenticationOptions` → `AuthCenterMiddlewareOptions`（中间件行为 POCO，不进 Web Options）。
  - **登录门面升级（Oracle P0-1 表现层零编排补全）**：`ISmsLoginService`/`IWechatLoginService` 返回 `LoginResult(Success, UserId, Token, FailReason)`——门面内编排 认证（Provider）→ 取账号（`IAuthAccountQueryService.GetByUIdAsync` 取 TeacherVerified/AuthLevel）→ 签发（`ITokenService.IssueTokenAsync`）——**端点只调一个门面，不串多门面**；新增依赖经基类 `User.Use<T>()` 懒加载（DI004）。
  - **内建标准对内端点**：`AuthCenterWebExtension<TUserInfo>`（原 JwtAuthenticationWebExtension 更名 + ConfigureEndpoints）内建 6 端点——`POST {prefix}/sms/send-code`（scene 白名单）/ `{prefix}/login/sms` / `{prefix}/login/wechat` / `{prefix}/refresh` / `{prefix}/logout`（已认证 Bearer，jti 经中间件 Items 取）/ `{prefix}/ticket/exchange`——minimal API 手写（Oracle P2-5 非 RESTful）+ **匿名端点游客帧**（`guest.Use<门面>()`，须 UseWebSession 同装配）+ `.AllowAnonymous()` 免认证 + `TokenResponse` DTO（access/refresh/token_type/expires_in）+ FailReason→HTTP 映射（400/429 频控码/503 无 ISmsSender）。
  - **配置分层（AGENTS §8）**：领域 `AuthCenterOptions`（`TKWF:AuthCenter` 不动——EnabledAuthTypes fail-closed/LoginProtection/生命周期）+ 表现层 `AuthCenterEndpointOptions`（`TKWF:AuthCenter:Web`——端点暴露开关，POCO 不镜像领域配置；无 `RoutePrefix` 属性，组路径由 `TKWF:Api` 控制）+ 中间件 `AuthCenterMiddlewareOptions`（RejectInvalidToken）。
  - 测试：102 用例全绿（归层回归 + 门面升级回归 + 端点黑盒冒烟模式 A 共享宿主 + 配置绑定/分层断言）；全 slnx 全绿（Federation 23 同步）。
- **V0.7.0（2026-10-06 E4 密钥管理抽象——响应框架组转达，CPM 4.10.61）**：
  - **删静态密钥类**：`PlatformCredentialKeyStore` / `DevRsaKeyCache` 删除（5 份复制链族系收敛为框架共享抽象——ADR-KeyStore-密钥管理抽象上提主框架）。
  - **keyed DI 首次引入**：`PlatformCredentialService` ctor 注入 `[FromKeyedServices(SymmetricKeyProviderKeys.AuthCenter)] ISymmetricKeyProvider`（`FileSymmetricKeyProvider`——构造即加载：生产缺密钥 fail-fast / 开发两分支；`AddKeyedSingleton` 惰性构造，首次解析门面时触发，启动语义与旧 `Initialize` 等价）；`TokenService` ctor 注入 `DevKeyCache<RsaKeySet>` DI 单例（dev 分支临时 RSA 密钥集非静态缓存——替代 V0.5.3 `DevRsaKeyCache` 进程静态；生产 PEM 分支恒不走缓存语义不变）。
  - **加密边界上移服务层（P1-6 方法面显式规约）**：`PlatformCredentialEntityDataService` 回归纯持久化——`GetSecretByAppAsync`（解密）拆为 `GetByAppIdAsync`（entity 返回不解密）/`CreateEncryptedAsync(cred, plainSecret)` → `CreateAsync(cred)`（已加密）/`UpdateEncryptedAsync` → `UpdateAsync(cred)`（已加密）/删 `GetSecretByAppAsync`；加密移 `PlatformCredentialService` 私有包装（`_keys.Encrypt/Decrypt`）；`WeChatApiClient` 等 DataService 直接消费方改经门面（T1 穷举）。收敛对齐 Federation/MFA 既有服务层加密拓扑（DataService 保持 ADR61 纯 DAC 语义）。
  - **格式统一单段**：AES-GCM 委托框架 `AeadEncryptionUtil` byte[] 重载（`base64(nonce[12]‖cipher‖tag[16])` 规范格式）——三段点分废弃（用户裁定不考虑过渡）；存量三段密文一次性迁移或重注册（三扩展新发大概率无生产存量——闭环确认）。
  - **测试**：`DevRsaKeyCacheTests` 改注入式（去静态 Reset）；`PlatformCredentialServiceTests` keyed provider 注入；**AssemblyInfo 撤销 `DisableTestParallelization`**（静态消失 → 并行安全回归哨兵）；102+ 用例全绿。
- **V0.8.0（2026-10-06 认证 API 补全——EduPlatform 转告 2026-10-06，Oracle 评审 PASS WITH CONDITIONS 修订闭环）**：
  - **内建 3 认证端点**（`AuthCenterWebExtension.ConfigureEndpoints` 扩编，minimal API + Options 开关）：`GET {prefix}/verify`（**已认证内省**——判别器 = 中间件验签产物 `Items[TokenValidationResult]`，零二次验签；无效 Bearer → **401 显式拒绝**（非 RFC 7662 `200{active:false}`，README/指南标注）；返回 `VerifyResponse(valid/userId/authType/auth_level/teacher_verified/exp/jti)`）+ `GET {prefix}/grants?app_id`（已认证——`user.Use<IAuthGrantQueryService>()` → `GrantsResponse(GrantView[]——Scopes 拆分归 Web 层)`）+ `POST {prefix}/sms/verify`（匿名游客帧——scene 白名单 Login/Register/Bind/Reset + `ISmsVerificationService.VerifyCodeAsync` 单次消费 → `200{verified:true}`；频控 429）。
  - **B5 票据绑定缺口闭环（转告 §三.3 + Oracle P0-1/P1-2）**：`OAuthTicketIssueRequest` 增 `string? UserId = null`（签发即绑——authorize 时用户已登录带 UId；末位默认参零破坏既有调用）；新增 `BindTicketAsync(ticket)`（**已认证帧**——userId 取 `User.UserId` 不经请求体，**无 `[AllowAnonymousFlag]`**；防票据泄漏后绑任意 userId 账号接管）+ DataService `BindUserAsync` **CAS 条件更新**（`WHERE Id=? AND UserId IS NULL` → false 抛 `TICKET_ALREADY_BOUND`）；`ExchangeAsync` 语义不动（保留 `TICKET_NOT_BOUND`——绑定后才可换取）。**测试收敛**：`OAuthTicketServiceTests` 删 5 处手动 `entity.UserId=` 回填改 `IssueAsync(UserId:)` 签发即绑。
  - **`AuthGrantEntity` 应用授权数据底座（Oracle P0-2/P1-1/P1-3/P2-1/P2-4）**：OAuth2 authorization grant 语义（UserId/AppId/Scopes/ValidUntil/Source/Status + **唯一索引 `TKWFIX_AuthGrant_User_App_Source(UserId,AppId,Source)`**）；`IAuthGrantQueryService`（只读）+ `IAuthGrantCommandService`（写入——`RecordLoginGrantAsync` upsert 幂等，唯一冲突 catch→重查转 update）双门面 `AddConstructibleService` 注册；**写入点**：`ExchangeAsync` 成功（签发 JWT 对后）经 `User.Use<IAuthGrantCommandService>()` 落登录授权（**best-effort**——写入失败不阻断 JWT 签发，grant 仅服务 `/grants` 查询，可接受降级标注）；`Source="redeem"` 预留 B-口令兑换产品线。**⚠️ `ValidUntil` 语义**：应用授权有效期（null=持续至吊销，跨会话），**非会话有效期**（2h access/30d refresh 与 grant 正交）。
  - **配置分层（AGENTS §8）**：`AuthCenterEndpointOptions`（`TKWF:AuthCenter:Web`）增 `TokenVerifyEndpointEnabled`/`GrantsEndpointEnabled`/`SmsVerifyEndpointEnabled`（默认 true，纯暴露面；领域侧零新增——verify 验签模式历史注记：v0.20.0 Phase 3 已删除 `AuthCenterOptions.VerifyMode`，远程验签走框架 `OAuthResourceServer` + JWKS/Discovery/PEM；grant 无开关、sms 频控由 `LoginProtection` 承载）；`SmsScenes.Bind` 复用（转告"缺绑定场景"偏差——已天然满足）。
  - 测试：**124 用例全绿**（103→124：+3 端点冒烟×6 + grants 查询 Fake + sms/verify 2 + verify 2 + 配置断言 2 + `AuthGrantCommandServiceTests` 4（创建/幂等/并发唯一/多 app）+ `OAuthTicketServiceTests` BindTicketAsync 全矩阵 6（成功/无帧/消费/过期/已绑/CAS 并发））；9 实体 DataService 红线断言同步。
- **用户中心（档案面）**：**独立立项 `TKWF.Ext.UserCenter`**（用户裁定 2026-09-30）——公共 Profile API/兑换历史/我的应用/页面另行立项。**⚠️ V0.9.0 退役启动（ADR C.14）**：`IUserProfileSource` 标 `[Obsolete]`（保留实现——改读 UserProfile 表），V1.0.0 移除；`IRedemptionHistorySource`/`IUserAppsSource` FREEZE；`IUserCenterQueryService`/`PhoneMasker` KEEP。认证中心 v0.2.0 实现的 `AuthAccountUserProfileSource`（终态落地）继续经 TryAddScoped 注册。**✅ 2026-10-08 退役落地**：UserCenter 基础功能并入本扩展（UserProfile 档案表 + `GetProfileByUIdAsync` 门面），`AuthAccountUserProfileSource` **已删除**、本扩展**不再引用** `UserCenter.Abstractions`（本条历史记录）。
- **V0.9.0（2026-10-07 身份域重构与密码能力——ADR-AuthCenter-身份域数据模型与密码能力边界 落地，Oracle(oracle4) PASS WITH CONDITIONS）**：
  - **A.1 凭据/档案表级分离**：`AuthAccount` 瘦身——删 Nickname/Avatar/TeacherVerified（迁新 `UserProfileEntity`）/WechatMpOpenId/WechatWebOpenId/UnionId（联邦归一化）；仅留凭据白名单（UId/Phone/PasswordHash/FederationAnchorOpenId/AuthLevel/TokenVersion/IsEnabled/CreateTime/UpdateTime）；表名 `TKWF_AuthAccount`（ADR100 表前缀批次）→ 11 实体（+UserProfile/PasswordResetCode）。
  - **A.3/A.4**：`AuthLevel` 泛化（`Phone=1`/`Federated=2`，删 `Teacher=3`——`Wechat` 改名 `Federated`）；`teacher_verified` claim 移除（TokenIssueRequest/TokenValidationResult/VerifyResponse 删字段，4 构造点同步）。
  - **A.8 联邦归一化**：`WeChatAuthenticationProvider` 查号/建号改走 `ISsoChannelMapService`（channelId=wechat_mp/wechat_web + openId → PlatformAccountMap）；`LinkAsync` 硬化（UX 双索引冲突 catch 重查——P1-3）；`IsWechatBound` 推导改查通道行。
  - **B.9-B.11 密码三件套（ADR-密码策略与口令协议 决策 1 覆盖——SecurePassword）**：`PasswordAuthenticationProvider`（`AuthTypes.Password`，**SecurePassword 协议**——客户端算 `clientHash+盐`（PBKDF2 600000，`DomainOptions.Auth.Pbkdf2Iterations` 单一来源），服务端**解保护存储 + 组装解析 + FixedTimeEquals 比对**，服务端零明文；`ICredentialProtector` AES-GCM）+ `IPasswordLoginService`（镜像 Sms 门面，`ClientHash+Salt` 输入）+ `IAuthAccountService.SetPasswordAsync(uid, clientHash, salt)`/`ChangePasswordAsync(uid, oldClientHash, oldSalt, newClientHash, newSalt)`（`EntityUpdateWhereAsync` CAS + TokenVersion++ + 密码历史追加 + MustChangePassword 清）+ `IPasswordResetService`（SMS `/SmsScenes.Reset` 现成/Email `IEmailSender` 可空降级/扫码 OAuthTicket 前置——**UId-keyed，不实现 IAccountPasswordManager 第二实现，自带投递 B.11**）+ `PasswordResetCodeEntity` 重置码底册 + `PasswordHistoryEntity` 历史防重用。
  - **密码策略面（决策 6）**：`PasswordPolicyOptions`（`TKWF:AuthCenter:PasswordPolicy`——MinLength/MinCategories/HistoryRetentionCount/RotationDays/EnforcePolicy）+ `MustChangePassword`（初始强制改密——认证成功返回信号）+ 策略单入口 fail-closed（复杂度由客户端 SecurePassword 契约承担——服务端校验 32 字节 clientHash 长度 + 历史防重用 + 轮换）+ `PASSWORD_REUSE_REJECTED`。
  - **账号冻结（决策 3/6/7）**：`IsFrozen`/`FreezeEnd` 列 + `FreezeAsync`/`UnfreezeAsync`（`ACCOUNT_FROZEN` 拦截新签发；SecurityLog 直写 `Freeze`/`Unfreeze`）+ 认证路径旁补冻结检查 5 处。
  - **频控（决策 ②/③，IRateLimitCheck v4.10.67 落地）**：密码链路走既有 `AuthLoginAttempt` COUNT 模式（补 `AuthTypes.Password` 分支 + `LoginProtectionOptions.PasswordPerMinutePerSubject/PasswordPerHourPerIp` 充当审计从域）+ **`IRateLimitCheck` 点检查（不 defer）**：`PasswordLoginService`/`PasswordResetService` ctor 注入 `IRateLimitCheck`（Initializer fallback `MemoryRateLimitCheck`），`pwd:login:{identifier}`/`pwd:reset:{identifier}` TryAcquire（5 次/10min）→ `RateLimitedException`（429 `RATE_LIMITED` + 真实 RetryAfterSeconds）；锁定=限流语义贯通。
  - **EnabledAuthTypes fail-closed 生效（P1-1/P2-6）**：登录门面先 `EnabledAuthTypes.Contains(AuthType)` 过滤再选区；默认值修正 `["sms","wechat","password"]`——**破坏性（消费方显式配 ["sms"] 但用 wechat 须加 "wechat"，§七 迁移提示）**。
  - **/verify JSON 键名对齐（P1-2）**：`VerifyResponse.AuthLevel` 加 `[JsonPropertyName("auth_level")]`（README 文档 snake_case 对齐）。
  - 测试：**142 用例全绿**（123 既有适配 + 新增 `PasswordCapabilityTests` 19——Password Provider 正负/SetPassword CAS/ChangePassword 验旧/找回降级/频控分支/账号冻结/密码策略防重用/档案读写）；全 slnx 41 测试项目全量回归 0 失败（Federation 23 同步适配 UserProfile 档案）。
- **V0.9.1（2026-10-07 Email 找回 6 项裁定落地——ADR-密码策略 转告调整 ②）**：
  - **① Email 模板 Options**：`PasswordPolicyOptions.ResetEmailSubjectTemplate`/`ResetEmailBodyTemplate`（自建占位符纯文本，不引 PrintTemplates；`{code}`/`{expiresInMinutes}` 替换，IsHtml=false 起步——HTML 品牌化 v0.2.0 评估）。
  - **②（内容未记录——原始转告未列明，待确认）**
  - **③ TTL 配置化**：`PasswordPolicyOptions.ResetCodeValidityMinutes`（默认 30）替代硬编码 const——SMS/Email 统一。
  - **④ 冻结与找回互斥（fail-closed）**：`InitiateSmsResetAsync`/`InitiateEmailResetAsync`/`CompleteResetWithCodeAsync`/`CompleteResetSmsAsync`/`CompleteResetVerifiedAsync` 入口 `IsFrozenEffective` 检查 → `ACCOUNT_FROZEN`（两步流程：工作人员解冻后自助找回）。
  - **⑤ Email 发起独立频控**：`pwd:reset-email:{uid}`（重发间隔 `ResetEmailResendIntervalSeconds` 默认 60s）+ `pwd:reset-email-hour:{uid}`/`pwd:reset-email-day:{uid}` 小时/日上限（三桶逐个 `TryAcquire`，成功路径各计一次；任一失败**仅对已满（阻断）桶**——`GetRemaining(key, max, window) <= 0`——取 `GetRetryAfter` 的**最大真实剩余秒**抛 `RateLimitedException`：429 `RATE_LIMITED`，`Scope`=触发失败的桶 key；未满桶 `GetRetryAfter` 亦可能非零，不计入；并发竞态下无已满桶时回退失败桶 `GetRetryAfter`）；SMS 保持 `pwd:reset:{identifier}` 统一频控。两者均抛 `RateLimitedException`（旧 `AuthenticationException` 401 `PASSWORD_RESET_RATE_LIMITED` 已断代）。
  - **⑥ Email 投递 best-effort**：`SendAsync` 静默吞失败（Emailing 既有语义）——`EMAIL_RESET_CODE_SENT` 成功 ≠ 已送达；投递状态事后经 Emailing 扩展 `EmailRecord` 表查询（运维侧）。
  - **v0.32.0（BD-014，破坏性断代）**：找回三通道完成方法改服务端明文 `newPassword` 并删除 legacy `clientHash+salt` 重载；`CompleteResetSmsAsync` 删除客户端 `phone`（服务端按解析账号主手机 `GetPrimaryPhoneAsync` 派生验码，缺失 `PHONE_NOT_BOUND`；闭环跨账号接管面）；设密统一委托 `IAccountCredentialService.SetPasswordAsync`（服务端 PBKDF2 + 复杂度 `EnforcePolicy` 强制 + 历史防重用 + TokenVersion++ + 审计）；失败语义：`AuthenticationException`（`ACCOUNT_NOT_FOUND`/`ACCOUNT_FROZEN`/`PHONE_NOT_BOUND`/`RESET_CODE_*`/`PASSWORD_REQUIRED`/`PASSWORD_POLICY_VIOLATION`/`PASSWORD_REUSE_REJECTED`）vs SMS 验证码 `DomainException`（`ErrorCode`=`SMS_CODE_*`）或 `RateLimitedException`；单次消费校验通过即消费（门面无 `[Transactional]`，自动提交不回退）；**明文重置后 legacy clientHash 登录不可匹配**，消费方登录验证须切 WP-C password 因子（终态）或 `IPasswordVerificationService.VerifyAsync`（B-014 过渡门面）；详见 `docs/适配通知/v0.32.0-AuthCenter-服务端明文找回完成契约-适配通知.md`。
  - **v0.32.1（D-011 清零）**：Email 重置码完成校验频控——`CompleteResetWithCodeAsync` 前置 `IRateLimitCheck` 点检查（15min 窗按账号 UId 上限 `PasswordPolicyOptions.ResetEmailVerifyAttemptsPerWindow`，默认 5、`≤0` 按 1 兜底；成功/失败均计额度；超限 `RateLimitedException` `RATE_LIMITED` + 真实 `Retry-After`，`Scope=pwd:reset-email-verify:{uid}`，先于码读取不泄露码状态）；已知限制：仅账号维度桶无 IP 维度（镜像 Reset 族既有形态）；详见 `docs/适配通知/v0.32.1-AuthCenter-Email重置码完成频控-适配通知.md`。
  - 测试：**146 用例全绿**（+4：模板+TTL 配置化/Email 冻结互斥/完成冻结互斥/独立频控窗口）+ 全 slnx 40 项目零失败。
- **三层边界桥接（2026-10-09 T5，已发布——随 v0.9.0+）**：**① 删微信双源**（根因修复）——`WeChatAuthenticationProvider`/`IWeChatApiClient`/`WechatLoginService`/`AuthTypes.Wechat` 删除（协议单源归平台网关库 `TKWF.Federation.WeChat`）；**② 新契约**——AuthCenter.Abstractions 增 `IExternalIdpAuthenticator`（实现归 Federation `ExternalIdpAuthenticator`——**桥接认证 fail-hard，委托平台库通道非双实现**）+ 本扩展 `IExternalIdpLoginService`/`ExternalIdpLoginService`（映射→建号/复用→签 token1 全编排）；**③ 端点泛化**——`POST {prefix}/login/wechat` → `POST {prefix}/login/external/{channelType}`（channelType 为平台库通道类型如 wechat_oauth/qq_oauth，body = 参数字典含 code/channel_id）；**④ token 契约**——`authType` `"wechat"`→`"federated"` + 新增 `channel_type` claim（`TokenValidationResult.ChannelType` 回读，`TokenIssueRequest.ChannelType` 末位可选）；`EnabledAuthTypes` 默认 `["sms","wechat","password"]`→`["sms","password","federated"]`；**⑤ 微信凭证存量**（`TKWF_PlatformCredential WHERE Platform='wechat'`）生产 DBA 清理。适配清单见 §四之三；测试新增 `ExternalIdpLoginServiceTests` 8 + Federation `ExternalIdpAuthenticatorTests` 5、`FederationWebExtensionTests` 6 + 全量回归 0 失败（Phase 1-4 累计 1913 用例）。
- **V0.10.0（2026-10-19 外部 IdP 票据 SPA 兑现——方案 `docs/AuthCenter/v0.10.0-外部IdP票据SPA兑现-开发方案.md` Oracle PASS WITH CONDITIONS，用户裁定全局最优解）**：
  - **① 新端点（P2-1 独立路由）**：`POST {prefix}/login/ticket`（`AuthCenterEndpointOptions.TicketLoginEndpointEnabled` 默认 true）——事件取 OpenId 链路"票 → token1"前端兑换面；**不挂 external 前缀**（`channelType` 是平台通道语义槽，ticket 是兑现方式；未来 accesscode SPA 兑现/其他票据形态归 `login/ticket/*` 路由族）；body = `{ticket, channel_id?}`（channel_id 多通道消歧——票载荷 ChannelId 缺失兜底，提供时须一致否则 `TICKET_INVALID`；单一 snake_case 键 `channel_id`，无 camelCase 别名）→ `TokenResponse`；匿名游客帧 + `.AllowAnonymous()`；错误映射 400 `INVALID_ARGUMENT`/`TICKET_INVALID`/`ACCOUNT_FROZEN` → 429 `RATE_LIMITED`（+ Retry-After 头）→ 503 `TICKET_SERVICE_NOT_CONFIGURED`（`ISealedTicketService` 未装配守卫）。
  - **② 共享编排抽取（P2-2 全局最优）**：新 `IFederatedLoginOrchestrator`/`FederatedLoginOrchestrator`——"identity → 账号回读/建号 → 签发"子编排收敛共享：**P1-1 fallback**（identity.UId **不保证非空**——事件链子类签发先例可签空；UId 非空 → `GetByUIdAsync` 直读复用免二次映射，未命中 → fallthrough；UId 空 → `GetByChannelAsync(ChannelId, ExternalUserId)` 映射复用；无 → 建号 AuthLevel.Federated + LinkAsync UX 冲突 catch 重查幂等）→ 回读守卫（IsEnabled/IsFrozen）→ `IssueTokenAsync`（authType=federated + channel_type=identity.ChannelType，**P2-3 null 不写 claim**）；`ExternalIdpLoginService` 重构为"桥接认证 → 构建 FederatedIdentity（UId 恒空）→ 委托 orchestrator"——**接口签名不变向后兼容**（行为语义等价，编排收敛）。
  - **③ 票据门面**：`IExternalTicketLoginService`/`ExternalTicketLoginService`——`RedeemAsync(ticket, context: null)` 验票（ExpectedClaimant=null 匿名浏览器语义）→ 委托 orchestrator；**P1-3 统一判因**（`RedeemAsync` 失败/过期/已用/篡改/claimant 不符恒 null → `TICKET_INVALID`，无细分错误码——契约不泄露判因）；**P2-4 频控强制**（ctor `IRateLimitCheck` + Initializer fallback `MemoryRateLimitCheck`——key `ext:ticket:{ip}`，强度归 `LoginProtectionOptions.TicketRedeemPerMinutePerIp` 默认 10，fail-closed"始终在"）。
  - **④ 安全边界**：**P1-2 约束**（本端点仅消费 null-claimant 票——事件链 `EventReplyHandlerBase` 把 `ExpectedClaimant` 决定权交子类，带 claimant 票 CAS 恒败 `TICKET_INVALID` 安全正确 fail；README/指南明示，测试覆盖）；P2-5 边缘补偿（票消费→建号失败：`LogError` 记录 ChannelId/ExternalUserId/票前 8 位 + 客户端重取新票——使用指南 §边缘）；防枚举/防重放不变（32B 高熵 + 单次 CAS + 短 TTL）。
  - **⑤ 配置分层（AGENTS §8）**：端点开关 `TicketLoginEndpointEnabled` 归 `TKWF:AuthCenter:Web`（纯暴露面默认 true）；频控阈值 `TicketRedeemPerMinutePerIp` 归 `TKWF:AuthCenter`（领域决策）——Web 层无领域安全开关。
  - 测试：**177 用例全绿**（146 既有适配 + 31 新增——`FederatedLoginOrchestratorTests` 8（UId 直读/映射复用/建号 fallback/UId 空/冻结/禁用/channel_type null/账号缺失）+ `ExternalTicketLoginServiceTests` 9（成功/Redeem null/频控/IP unknown/channel 不一致/兜底/全空/claimant 票/编排异常传播）+ 端点冒烟 5（成功/缺 ticket/INVALID/429/503）+ 配置断言 2）；Federation 79 同步全绿（受影响面定向）。
- **V0.10.1（2026-10-20 契约键名双收——v0.10.0 tag 前自审联动收口，`2be7bb9` 起；V0.22.0 已按「不接受兼容、过渡」政策移除全部双键/别名）**：**HTTP 契约命名统一收口**——文档契约键（snake_case）与既有 camelCase **双收/双发并存**（默认 Web JSON 绑定大小写不敏感但不做下划线归一，纯文档侧无法修复绑定——DTO 别名键承接）：**① 请求双收**（`RefreshRequest` `refresh_token` / `TicketExchangeRequest` `code_verifier`+`app_id`——`[JsonPropertyName]` 别名 + `Effective*` 生效值 camelCase 优先，端点改取生效值；对齐 `ExternalTicketLoginRequest.channel_id` 先例）；**② 响应双发**（`TokenResponse` 补 4 snake_case 别名属性——文档自 V0.6.0 起即约定 `access_token` 等、实现此前仅 camelCase，现双键并存两类消费方零破坏）；**③ 文档同步**（使用指南端点表/契约注 + 本 README）；测试 **181 用例全绿**（178 + 3：`Refresh_SnakeCaseRefreshToken_Binds`/`TicketExchange_SnakeCaseCodeVerifierAppId_Binds`/`TokenResponse_SerializesDocumentedSnakeCaseKeys`）。**④ 范围外登记不改**（另行评估统一策略）：`PasswordLoginRequest` 文档本身用 camelCase（`clientHash`/`salt`）已匹配；`/verify` 示例残留 `teacher_verified` 键（V0.9.0 已删字段，文档陈旧——下一文档迭代清理）。**V0.22.0 收敛终态**：wire 契约唯一 snake_case（`access_token`/`refresh_token`/`token_type`/`expires_in`、`refresh_token`、`code_verifier`/`app_id`/`channel_id`），DTO 属性直读，删除别名属性与 `Effective*` 适配层。
- **V0.11.0 Iteration 1（2026-10-20 认证关系模型与冻结解绑——方案 `docs/AuthCenter/v0.11.0-认证关系模型与冻结解绑-开发方案.md`，oracle4/oracle6 双轮 APPROVE WITH CONDITIONS）**：
  - **① 实体（15 实体）**：新增 `AuthFactor`（凭据/绑定关系权威——FactorType 1=Password/2=Sms/3=Email/4=Federated/5=Totp/6=Passkey，State 0=Active/1=Unverified，Identifier 唯一）、`AuthFactorEvent`（append-only 领域事实源——EventType 1=Bind/2=Unbind/3=Verify/4=Reset，DedupeKey 唯一）、`AuthAccountFreeze`（多原因冻结行集合——Reason/Scope/FreezeEnd/ReleasedAt/ReleasedBy）；**`AuthAccount` 删 7 列**（Phone/PasswordHash/FederationAnchorOpenId/AuthLevel/IsFrozen/FreezeEnd/MustChangePassword）+ 删 `[NotMapped] IsFrozenEffective`；**`PlatformAccountMap` 删 3 列**（ChannelId/ExternalUserId/UnionId——通道绑定归 Federated 因素行，业务映射回归纯业务）。
  - **② 门面**：`IAuthFactorService`（绑/解/验证/重置 + 主手机号/AuthLevel/通道绑定派生 + 联邦/手机号反查；解绑 = 物理删除 + 最后因素守卫 + TokenVersion++ 同 UoW）、`IFreezeService`（多原因冻结/按原因释放/全部释放/活跃查询）、`IFreezeStateProvider`（帧内快照 + 写路径失效）；`IAuthAccountService.FreezeAsync/UnfreezeAsync` **整删除**（不保留委托，冻结归 `IFreezeService`）；`PlatformAccountMapService` 双 `LinkAsync` 重载（business / external）。
  - **③ 契约合并（Abstractions 0.2.0）**：`ISsoChannelMapService` + `ISsoAccountLinkService` + 旧 `IExternalIdentityService` → 单一 `IExternalIdentityService`（`GetByExternalIdAsync`/`LinkAsync`/`UnlinkAsync`/`GetByAccountAsync`，四方法全委托 `IAuthFactorService`）；`SsoAccountDto` 字段收敛、`SsoAccountAnchor` 整文件删除；Federation `[TKWFExtensionDependency]` `MinVersion = "0.2.0-preview.0"`（**预发布下限**——Abstractions csproj `MinVerMinimumMajorMinor 0.2` 使本地版本为 `0.2.0-preview.x`，正式 0.2.0 发布后仍满足）。
  - **④ 审计（T8）**：`AuthFactorEvent` = 领域事实源；SecurityLog = 安全审计副本（`SecurityLogEventTypes.Bind`/`Unbind` 新增，共 11 事件类型；默认 `SecurityLoggingOptions.EventTypes` 空集 = 全开，可按事件类型关闭；副本写入失败降级不阻断业务）；冻结/解冻 SecurityLog 直写 detail 含 reason。
  - **⑤ 建号与登录**：`FederatedProvisioning.AutoProvision`（`TKWF:AuthCenter:FederatedProvisioning`，默认 true）——false 时无映射登录返回 `ACCOUNT_NOT_PROVISIONED`（不建号/不绑定/不签发）；联邦登录冻结判定改经 `IFreezeStateProvider`（与原单槽语义等价）。
  - **⑥ 破坏性迁移**：AuthAccount 删 7 列 + PlatformAccountMap 删 3 列（存量手机号/密码/联邦锚点须迁 `AuthFactor` 行、通道绑定迁 Federated 因素）；`IAuthAccountService` 冻结方法删除（改 `IFreezeService`）；两旧 SSO 契约删除（改 `IExternalIdentityService`）；AuthSurface `UserAppsView` 删 `AuthLevel` 投影（`ac."AuthLevel"` 列已不存在）。
  - 测试：**193 用例全绿**（180 既有适配 + 13 新增——`AuthRelationModelTests` 12（多原因冻结/幂等/空原因拒/账号缺失拒/快照失效/绑定幂等/双因素审计/事件类型门控/解绑删除+TokenVersion++/最后因素守卫/标识超长/验证重置事件）+ `FederatedLoginOrchestratorTests` 1（AutoProvision=false））；slnx 全量构建 0 错误。
- **V0.17.0（2026-12-07 短信接入模块——T-10 项 2，方案 `docs/Sms/v0.1.0-腾讯云与阿里云短信接入模块-开发方案.md`，Oracle R1/R2 PASS WITH CONDITIONS）**：
  - **① 三个纯协议库**：`TKWF.Sms.Abstractions`（`ISmsTransport` / `SmsDispatchRequest` / 回执 / 类型化异常 / `ToE164`）+ `TKWF.Sms.TencentCloud`（TC3-HMAC-SHA256 + SendSms 2021-01-11）+ `TKWF.Sms.Aliyun`（ACS3-HMAC-SHA256 V3 + SendSms 2017-05-25）——零第三方 SDK、零 DI、零配置绑定、零持久化（平台库判据见 ADR）。
  - **② AuthCenter 装配**：`AuthCenterOptions.Sms`（`TKWF:AuthCenter:Sms`——Provider + 凭证/模板单源，P13）；Initializer `TryAddScoped<ISmsSender>` 按 Provider 构造 `AuthCenterSmsSender`（未配置 → null transport：生产 503 / 开发日志 mock）；消费方仍可后注册覆盖。
  - **③ 异常语义**：配置缺失/模板未映射 → `SmsMockForbiddenException` → 503 `SMS_SENDER_NOT_CONFIGURED`；厂商失败/超时/限流 → `UpstreamServiceException` → 502（厂商码/RequestId 原样透出）。
  - **④ 契约加性**：`SmsMessage` 尾位可选 `Code/Scene/ExpiresInMinutes`（`SmsVerificationService` 填充模板变量）；无破坏、无新端点。
  - **⚠️ v0.19.0 Phase 2c 变更**：AuthCenter 已删除自有 `ISmsSender`/`AuthCenterSmsSender`/`AuthCenterOptions.Sms` 与 `TKWF.Sms.*` 自动接线；`TKWF.Sms.Abstractions`/`TencentCloud`/`Aliyun` 三库保留为**纯协议库**（无扩展自动接线——消费方可自行组合实现 `TKWF.Ext.SmsCode.ISmsSender` 时复用）。短信统一委托 SmsCode 唯一引擎。
  - **⑤ 测试**：新 provider 24 用例（官方向量/签名/请求形状/错误矩阵）+ AuthCenter 7 用例；L1 AuthCenter 293 / SmsCode 60 / MFA 76 全绿。
- **DMP-Lite 迁移**：本扩展完成后 DMP 改用本扩展（密钥交接不可行 → 存量 access 失效需公告重登；PlatformAdmin 本地映射；GlobalUserMap → PlatformAccountMap 外键拆除；TokenVersion 初始化对齐——见使用指南 §六 DMP-Lite 迁移指引）。**⚠️ V0.9.0 破坏性迁移**：AuthAccount 表 RENAME + 删 6 列 + UserProfile 拆分 + `teacher_verified` claim 移除 + EnabledAuthTypes fail-closed——消费方按开发方案 §七 迁移指引适配。**⚠️ 2026-10-09 T5 破坏性迁移**：微信登录消费方改 `IExternalIdpLoginService` + 端点 `/login/external/{channelType}` + `authType` 解析更新——见 §四之三 适配清单。**⚠️ V0.11.0 破坏性迁移**：AuthAccount 再删 7 列 + PlatformAccountMap 删 3 列 + `IAuthAccountService` 冻结方法删除 + 两旧 SSO 契约删除——手机号/密码迁 `AuthFactor` 行，冻结改 `IFreezeService`，映射改 `IExternalIdentityService`。

## 九、V0.21.0 契约与安全面收口（2026-12-24）

- **Grants 完整返回**：`AuthGrantEntityDataService.GetGrantsAsync` 去除 `limit:100` 静默截断（`int.MaxValue`）；`GetGrantsByUserAsync`/`GetGrantsAsync` 返回该用户全部 Active 授权；上限策略=唯一索引 `TKWFIX_AuthGrant_User_App_Source(UserId,AppId,Source)` 约束（活跃 AppId 数 × Source 2），无静默截断。
- **外部 IdP 登录 IP 频控**：`ExternalIdpLoginService` 最前（认证之前）`IRateLimitCheck.TryAcquire("ext:login:{ip}", LoginProtection.OAuthPerMinutePerIp, 1min)`；超限 `RateLimitedException` 429 `EXTERNAL_IDP_RATE_LIMITED`；IP 取服务端 `RemoteIpAddress`（`unknown` 兜底）；`OAuthPerMinutePerIp` 由后置 COUNT 观察激活为领域前置点检查。**边界**：仅 AuthCenter 内建 `POST /login/external/{channelType}` 路由域；Federation `/feberation/*` 独立路由域当前无连接层频控实现，不存在双源（见 ADR）。**2026-12-26 横向治理修订注记**：本条为 V0.21.0 已发布快照（当时 429 错误码 `EXTERNAL_IDP_RATE_LIMITED`）；当前未发布代码已将全部频控点断代为统一 `RATE_LIMITED` + 真实 `Retry-After`（`Scope=ext:login:{ip}` 保留），见 `docs/横向治理/ADR-横向治理-频控错误码口径对齐.md` 与 `docs/适配通知/频控错误码口径对齐-适配通知.md`。
- **票据换发 authLevel 派生**：`OAuthTicketService.ExchangeAsync` 改 `IAuthFactorService.GetAuthLevelAsync(uid)`（去硬编码 Phone）；纯手机账号仍 1，含 Active Federated 因素→2；`authType` 票载归因（AC-10）不变；游客帧可调（NoAop 懒加载）。**审计基线变化**：federated 用户票据换发 token `auth_level` 1→2。
- **管理端 API（opt-in）**：Abstractions 新增 `IAdminAccountsEndpoint`（6 端点：`GET /admin/accounts`、`GET/DELETE /admin/accounts/{uid}`、`POST /admin/accounts/{uid}/revoke-tokens`、`GET /admin/accounts/{uid}/factors`、`DELETE /admin/accounts/{uid}/factors/{factorId}`；全 `ExposeGraphQL=false` + `[RequirePermission("AuthCenter.Admin")]`）+ `AdminAccountsEndpointAdapter`（public sealed）+ `AuthCenterEndpointOptions.AdminAccountsEndpointsEnabled` **默认 false**；**⚠️ 编译期契约依赖（ATTR001）**：V0.21.0 起 `AuthCenter.Abstractions` 引 `Permissions.Abstractions`（`[RequirePermission]` 特性契约），消费方 Domain 在 DLL 模式下只要引用 `AuthCenter.Abstractions` 即须显式 `<Reference>` `TKWF.Ext.Permissions.Abstractions.dll`（NuGet/ProjectReference 自动传递）；否则 SG1b 报 `TKWF_SG1b_ATTR001` Error。该依赖为**仅编译期契约依赖**，与是否启用管理端点或 Permissions 扩展无关（不引 Permissions 主包/不启用扩展即可满足；未启用 Permissions 时管理端点仍 fail-closed）；领域门面 `IAuthAccountAdminService` 每方法显式 `IPermissionChecker` 判定（未装配/未授予/异常 → `DomainException FORBIDDEN`，与属性过滤器同码），安全 DTO 不含 SecretHash/Metadata；删除账号级联撤销令牌→删因素→删档案→删账号（审计/黑名单/登录尝试保留）。
- **批量撤销**：`ITokenService.RevokeAllForUserAsync(userId, reason)`——先取活跃 refresh 行（其 jti=access jti）→ 标记全部 refresh 撤销 → 逐条幂等写黑名单（ExpiresAt=now+LongLivedTokenExpirationDays 保守覆盖）→ TokenVersion++；返回新写黑名单条数；幂等二次 0；不存在 uid 0 不抛。
- **黑名单过期清理**：`ITokenBlacklistCleanupService.CleanupExpiredAsync(batchSize=500,maxRounds=100)`（分批物理删 `ExpiresAt<=UtcNow`）；`AuthTokenBlacklistCleanupJob`（`[BackgroundJob]`）经 `IAuthCenterSystemUserProvider` 取 System 帧用户；`AuthCenterOptions.BlacklistCleanup`（`TKWF:AuthCenter:BlacklistCleanup`，Enabled 默认 true、Cron 默认 `"0 3 * * *"`、BatchSize/MaxRounds）；Initializer `InitializeAsync` 调 `TryScheduleBlacklistCleanupAsync`：装配 Quartz/Hangfire → `EnqueueRecurringAsync`；未装配 → Warning 提示手工调用；cron 空白/批次非法 fail-fast。
- **缓存抽象**：`ITokenBlacklistCache`（`ContainsAsync`/`SetAsync`，TTL=min(expiresAt-now,45s)）替换 `TokenService` 直接 IMemoryCache 依赖；默认 `MemoryTokenBlacklistCache`（`TryAddSingleton`，可 `services.Replace` 分布式实现）；Redis 适配器不交付（边界见 ADR/指南）。
- **测试**：Extension.AuthCenter.Tests 346/346 全绿；slnx 0 错误/67 既有警告；能力组单源清单更新（42→45 + ITokenBlacklistCache 基础设施断言）；ADRs `ADR-AuthCenter-管理端API与令牌黑名单治理.md`、`ADR-AuthCenter-外部IdP登录频控归属.md`。

## v0.28.0 新增：标准协议面 v1（2a，资源服务器/机器侧）

> **范围**：OAuth 2.1 / OIDC 标准协议面 **2a 批**——资源服务器/机器侧端点 + 客户端注册表 + KeyRing 统一 + 客户端管理面。**2b 授权码登录流（`/authorize`、`/token`）未实现**（独立迭代；请求 404，Discovery 不声明），本文不宣称 2b 可用。
> **默认关闭（fail-safe opt-in）**：`TKWF:AuthCenter:Web:OAuthProtocolEndpointsEnabled=false`（默认）→ legacy Discovery/JWKS 原行为（响应形状不变，密钥同源统一 KeyRing）；既有消费方零配置变化。

- **端点（2a，宿主根 `/auth/*`，全部默认匿名；master + 各自开关默认 false）**：`/.well-known/openid-configuration`（标准模式完整 2a 元数据，legacy 保持最小子集）、`/jwks`（KeyRing 公钥 JWKS，Active+Passive 生效/未退役）、`/userinfo`（GET/POST，Bearer access token，按 scope 裁剪 claims，CORS 精确白名单全响应）、`/introspect`（POST，client auth，Public 客户端拒绝 → 401 `invalid_client`）、`/revoke`（POST，client auth，RFC 7009 静默）、`/end_session`（GET/POST，`id_token_hint` 验签 + 回跳白名单）。**不映射** `/authorize`、`/token`（2b）。
- **配置（P13）**：领域节 `TKWF:AuthCenter:OAuth`（`OAuthProtocolOptions`：`SigningKeyManifestPath`/`ClockSkewSeconds`/`AuthorizationCodeLifetimeSeconds`/`AccessTokenLifetimeSeconds`/`IdTokenLifetimeSeconds`/`RefreshTokenLifetimeDays`/`RefreshTokenFamilyLifetimeDays`/`ScopesSupported`/`ScopeClaims`/`CorsAllowedOrigins`/`RateLimits`/`SessionIdleTimeoutMinutes`/`Cleanup`/`SeedClients`）；表现层 `TKWF:AuthCenter:Web` 新增 `OAuthProtocolEndpointsEnabled`（master，默认 false）、`UserInfoEndpointEnabled`/`IntrospectEndpointEnabled`/`RevokeEndpointEnabled`/`EndSessionEndpointEnabled`/`ClientsAdminEndpointsEnabled`（均默认 false）。`SigningKeyConfig` 加 `Alg`（默认 `RS256`，仅 `RS256`/`ES256`）。
- **KeyRing 统一（本批根治）**：`AuthCenterSigningKeyRingProvider` 单例持唯一 `SigningKeyRing`（`ISigningKeyRing` 同实例）——`TokenService`（旧面签发/验签）、`ITokenMetadataService.GetMetadataAsync`（旧同步 `GetMetadata()` 已删，legacy Discovery/JWKS）与标准面处理器同源；manifest 模式（`OAuth.SigningKeyManifestPath`）为唯一密钥源；dev 临时密钥由 provider 单例共享；仅公钥条目收紧为 `AC-DIAG-011` Error；`SigningKeyRingException` fail-loud。
- **新表 4 张（13→17，`cost.tables=17`）**：`TKWF_OAuthClient` / `TKWF_OAuthAuthorizationCode` / `TKWF_OAuthRefreshToken` / `TKWF_OAuthSession`（索引 `TKWFIX_OAuthClient_ClientId`、`TKWFIX_OAuthAuthorizationCode_CodeHash`/`_Subject`、`TKWFIX_OAuthRefreshToken_TokenHash`/`_FamilyId`/`_Subject`、`TKWFIX_OAuthSession_SessionId`/`_Subject`/`_ExpiresAt`）；开发/测试 `UseAutoSyncStructure(true)` 自动建表，**生产须手工执行 DDL**（`docs/AuthCenter/DDL-v0.28.0-OAuth协议面2a.sql` PG+SQLite）。
- **会话空闲 TTL + 清理**：`OAuth.SessionIdleTimeoutMinutes`（默认 1440；`<=0` 启动 fail-fast）；`OAuth.Cleanup`（`OAuthSessionCleanupOptions`，默认 Enabled=true/Cron `0 4 * * *`/BatchSize 500/MaxRounds 100）→ `OAuthSessionCleanupJob`（Initializer `TryScheduleSessionCleanupAsync`；未装配 `IRecurringBackgroundJobManager` → Warning，可手工调用 `IOAuthSessionCleanupService`）。
- **客户端管理面 + seed**：`AuthCenter.Clients.Manage` 权限键（`ClientsAdminEndpointsEnabled=false` 默认关 + 领域 `IPermissionChecker` fail-closed 双保险）；`OAuth.SeedClients` 只读补缺（DB 权威单源，仅插入不存在的 `ClientId`，不覆盖既有行；不接受明文 secret——`SecretHash` 仅 `sha256:<64 位 hex>`，Public 必须 `AuthMethods=["none"]` 且无 `SecretHash`）。
- **启动诊断（AC-DIAG-010~013，Error fail-fast；001~006 行为不变）**：`AC-DIAG-010` 标准协议面启用且 `Issuer` 非绝对 https/含 query/fragment/路径不以 `/auth` 结尾；`AC-DIAG-011` KeyRing 构建 fail-loud（静态检查 + `EnsureLoaded()` 映射）；`AC-DIAG-012` manifest 加载失败/Active kid ≠ `CurrentKid`；`AC-DIAG-013` CORS 含 `*`/生产非 https/非法源；同批配置校验（`SessionIdleTimeoutMinutes<=0`、`Cleanup` 启用时 Cron 空白/BatchSize/MaxRounds<1）抛异常 fail-fast（不新增诊断码）。诊断表唯一源：`docs/AuthCenter/部署形态与接入方式-使用指南.md` §四。
- **审计**：`SecurityLog.Abstractions` 新增加性常量 `TokenRevoked`/`SessionTerminated`/`ClientAuthFailed`/`ClientRegistered`/`ClientSecretRotated`/`ClientUpdated`/`ClientDeleted`（分类 `CategoryAuthorization`；消费方须重编；API 基线重生成）。
- **边界**：2a 仅资源服务器/机器侧，**不含 `/authorize`/`/token`/授权码登录/PKCE 授权流程/consent**（2b 独立迭代）；标准面 `sub = UId`（无前缀），旧私有 token `sub = user:{UId}` / `typ="JWT"` 不产生有效标准面结果（硬防线）；`TokenVersion` 不在标准 Access JWT 中（在线失效依赖短 TTL + `sid` 会话删除 + `jti` 黑名单）；`OAuth.AccessTokenLifetimeSeconds` 与旧 `AccessTokenExpirationMinutes` 分属两类 token 不混用；适配通知 `docs/适配通知/v0.28.0-AuthCenter-标准协议面v1（2a）-适配通知.md`。

---

## v0.29.0 合并批次（2b 授权码登录流 + WP-C 标准登录交互 + WP-D SCIM/迁移；功能线未 tag）

- **2b**：`GET /auth/authorize`（`AuthorizeEndpointEnabled`）与 `POST/OPTIONS /auth/token`（`TokenEndpointEnabled`）默认关；`authorization_code`+PKCE S256、`refresh_token` rotation/reuse、`client_credentials`；Discovery 2b 字段 + `authorization_response_iss_parameter_supported`；CORS 仅 `/userinfo`+`/token`（精确 Origin 白名单、无 `Allow-Credentials`）；RFC 9207 `iss`；SSO cookie `__Secure-ac-sess`（`ICredentialProtector.Protect("sso:"+sid)`，`Path=/auth/`）；`Trusted=false` → `unauthorized_client`（同意 UI 属 B-013）；`/end_session` 吊销 sid refresh + 清 cookie；`AC-DIAG-015` 半接线；零新表。
- **WP-C**：2 新表 `TKWF_AuthRequest`/`TKWF_AuthLoginChallenge`（17→19；`docs/AuthCenter/DDL-v0.26.0-登录交互.sql`）；`/auth/login-interaction/{authRequest}` 4 步骤 API（默认关，master 内；OP 内部面不进 Discovery；RFC 9457 ProblemDetails+UPPER_SNAKE errorCode；同源 Origin+绑定 cookie+一次性 CAS+TTL+统一失败）；`IAuthenticationMethod` 四因子（Password/Sms/EmailOtp/Federated）与 `ISecondFactorProofVerifier` fail-closed；D1 服务端口令单写核 `IAccountCredentialService`（`RestorePasswordHashAsync` 预哈希恢复、`AuthFactorSources.Migration=5`、rehash-on-login、`IAccountProvisioningService`/`IAuthAccountService` 委托）；`AC-DIAG-008`（4 条件）。
- **WP-D**：SCIM 2.0 Users 子集 9 路由（`/auth/scim/v2/*`，默认关；静态 Secret Token `{client_id}:{client_secret}` 复用 client `SecretHash`，零第二凭证体系；`AC-DIAG-007/009`）；账号迁移导出/导入 3 路由（`/api/auth/admin/migration/*`，默认关 + `RequireAuthorization`；JSONL+AES-256-GCM+PBKDF2+footer sha256；哈希白名单整包预检零写入；`RestorePasswordHashAsync`；3 权限键 `AuthCenter.Migration.Export/ExportCredentials/Import`；`IBusinessAuditWriter` fail-closed）；UId 类列宽 12 表 14 列→128 + `UserProfile.ScimExternalId`（`docs/AuthCenter/DDL-v0.27.0-账号生命周期与迁移.sql`）；`ClientId` 禁 `:`；新增 `AuditLogging.Abstractions` 契约引用。
- **能力组**：58→72（8 组：+LoginInteraction 6、+Lifecycle 3、Account +2、OAuth +3）；**审计常量**：`SecurityLog.Abstractions` 本批 +11 加性（WP-C 4、2b 3、WP-D 4）；**合并适配通知**：`docs/适配通知/v0.29.0-AuthCenter-标准协议面与账号生命周期-适配通知.md`；**诊断表**：部署指南 §四（007~009/015）。

<!-- EOF -->
