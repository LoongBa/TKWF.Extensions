# TKWF.Ext.AuthCenter.Abstractions 认证中心契约抽象

**状态**: 契约抽象（ADR48 L2 依赖倒置 / ADR-AuthCenter-归层与命名） | **版本**: **V0.9.0（已发布 tag `AuthCenter.Abstractions/v0.9.0`，2026-12-31——C4 加性契约：新增无 AOP 帧只读账号状态端口 `IAccountStatusReadPort` + `AccountStatus(Exists/IsEnabled/IsFrozen)`（`IsActive` 组合单源）；同批 `AuthCenter/v0.31.0`）**／**前版本**: **V0.8.1（已发布 tag `AuthCenter.Abstractions/v0.8.1`，2026-12-31——合并批次契约（v0.8.0：ILoginInteractionCoordinator/IAuthorizationCodeIssuer/IAuthenticationMethod/ISecondFactorProofVerifier/IAccountCredentialService/IAccountMigrationService + AuthFactorSources 迁入 + AuthCenterPermissionNames +3）＋ v0.8.1 XML 文档补 `PASSWORD_DECRYPT_FAILED` 含 protector 不可用语义）**／**前版本**: **V0.7.0（已发布 tag `AuthCenter.Abstractions/v0.7.0`，2026-12-30；新增 `IPasswordVerificationService`/`IAccountProvisioningService` 契约，纯新增无破坏）**；前版 V0.6.0（已发布 tag `AuthCenter.Abstractions/v0.6.0`，2026-12-25；前版 V0.4.0 功能线 2026-12-22 Phase 3：wire DTO + 12 端点契约切片迁入） | **框架**: .NET 10 | **依赖**: `TKWF.Domain`（`IDomainService`——`User.Use<T>()` 帧内解析准入）+ `TKWF.CodeGeneration.Abstractions`（仅 `[ApiExpose]` 属性契约，非 SG1 分析器）+ `TKWF.Federation.Abstractions`（`FederatedTicketPayload`——D03 1.4 供给层契约）

## 定位

认证中心（AuthCenter）主包的**跨扩展消费契约**（L2 门控：扩展间只引 Abstractions，不引实现主包——`TKWF0022`）。承载外部 IdP 桥接、身份供给与 SSO 账号查询面——`Authentication` → `AuthCenter` 归层（2026-10-06）后契约统一收口本包（原 `Authentication.Abstractions` 演进），Federation 连接层、平台网关与消费方经契约消费，零实体零 SG1 零 Initializer。

**namespace 保持 `TKWF.Ext.AuthCenter`**（跨程序集同 namespace——消费方零 using 迁移，仅 csproj 改引）。

## 内容

| 契约 | 说明 |
|------|------|
| `ISsoAccountQueryService : IDomainService` | SSO 账号查询——`GetByUIdAsync(uid)`（账户自适配层回读，Federation/消费方取账号谱系用） |
| `IExternalIdentityService : IDomainService` | 外部身份映射——`LinkAsync` / `UnlinkAsync` / `GetByExternalIdAsync` / `GetByAccountAsync`（联邦 Id 归一化映射面，`PlatformAccountMap` 通道语义） |
| `IExternalIdpAuthenticator : IDomainService` | 外部 IdP 认证桥接——`AuthenticateAsync(channelType, parameters)` → `ExternalIdpAuthResult(Success, ExternalUserId, FailReason, AuthLevel)`（借道 Federation 平台网关库单源实现） |
| `IExternalIdentityProvisioningService : IDomainService` | 身份供给（D03 1.4）——`ProvisionAsync(FederatedTicketPayload)` → `ProvisionedIdentity(PlatformUid, IsNew)` + `MergeProfileAsync`（事件路径 L2 预置吃免登票据载荷） |
| `IWeakIdentityCleanupService : IDomainService` | 弱身份清理——`QueryWeakIdentitiesAsync` / `PurgeAsync`（SoftDelete/PhysicalDelete）/ `GetWeakStatsAsync`（弱身份治理面，D03 1.4） |
| `IPasswordVerificationService : IDomainService`（v0.25.0 WP-E） | 口令校验门面（**过渡/内部**，B-014）——`VerifyAsync(uid, password)` → `PasswordVerificationResult(Verified, FailureCode)`；**服务端校验明文**、不暴露存储格式、**不含频控/审计**（调用方负责）；失败码常量 `PasswordVerificationFailureCodes`（`ACCOUNT_NOT_FOUND`/`ACCOUNT_DISABLED`/`ACCOUNT_FROZEN`/`PASSWORD_NOT_SET`/`PASSWORD_MISMATCH`/`PASSWORD_DECRYPT_FAILED`/`PASSWORD_FORMAT_INVALID`/`PASSWORD_REQUIRED`）。**退出节点**：标准协议登录（WP-C）落地后登录侧校验归标准登录流，本门面仅留内部/迁移期复用 |
| `IAccountProvisioningService : IDomainService`（v0.25.0 WP-E） | 账号供应门面（**进程内持久门面**，非跨进程端点——跨进程统一走 WP-D SCIM）——`ProvisionAsync(ProvisionAccountRequest(Uid, Phone, InitialPassword, MustChangePassword))` → `ProvisionAccountResult(Created, Uid, PasswordSet, PhoneBound, ConflictReason)`；单 UoW 幂等（冲突不改数据），**不接收预计算客户端哈希**（初始口令由服务端 `PasswordHasher` 哈希并受 `PasswordPolicy` 约束）；冲突码 `AccountProvisioningConflictCodes`（`ACCOUNT_EXISTS`/`PHONE_ALREADY_BOUND`） |
| DTO / record | `ExternalIdentityDto` / `ExternalProfile` / `SsoAccountDto` + wire DTO（`SendSmsCodeRequest`/`SmsLoginRequest`/`SmsVerifyRequest`/`SmsVerifyResponse`/`RefreshRequest`/`VerifyResponse`/`GrantView`/`GrantsResponse`/`ExternalTicketRedeemRequest`/`TicketExchangeRequest`/`TokenIssueRequest`/`TokenValidationResult`/`OAuthTicketIssueRequest` 等） |
| **端点契约切片（v0.20.0 Phase 3）** | 12 个 `[ApiExpose]` REST 切片：`ISmsSendCodeEndpoint`/`ISmsVerifyCodeEndpoint`/`ISmsLoginEndpoint`/`IPasswordLoginEndpoint`/`IExternalIdpLoginEndpoint`/`IExternalTicketLoginEndpoint`/`IExternalTicketRedeemEndpoint`/`ITokenRefreshEndpoint`/`ITokenLogoutEndpoint`/`ITokenVerifyEndpoint`/`IGrantsEndpoint`/`IOAuthTicketExchangeEndpoint`——主包 WebExtension 经 `MapGenerated<TSlice>(主包程序集)` 逐端点映射；主包领域门面保留领域签名 |

| **v0.26.0/v0.29.0 合并批次契约（功能线未 tag，目标 v0.8.0）** | `ILoginInteractionCoordinator`（`BeginAsync`/`TryCompleteAsync`；WP-C 实现）、`IAuthorizationCodeIssuer`（2b 实现）、`IAuthenticationMethod`（四因子 SPI + `AuthCenterAcrValues`）、`ISecondFactorProofVerifier`（fail-closed）、`IAccountCredentialService`（D1 单一服务端写核 + `RestorePasswordHashAsync`）、`AuthFactorSources`（迁入 Abstractions；`Migration=5`）、`IAccountMigrationService`（导出/预览/导入 DTO，WP-D）；`AuthCenterPermissionNames` +3（`Migration.Export`/`ExportCredentials`/`Import`）；`SecurityLog.Abstractions` 本批 +11 常量；消费方须重编，API 基线已重生成 |

## 版本与发布

- MinVerTagPrefix：`AuthCenter.Abstractions/v`（独立 tag 独立演进）
- **V0.7.0（已发布 tag `AuthCenter.Abstractions/v0.7.0`，2026-12-30；v0.25.0 功能线）**：新增 `IPasswordVerificationService`（+`PasswordVerificationResult`/`PasswordVerificationFailureCodes`）与 `IAccountProvisioningService`（+`ProvisionAccountRequest`/`ProvisionAccountResult`/`AccountProvisioningConflictCodes`）——纯新增，无破坏性删改；`SetPasswordAsync` 4 参重载留在主包 `IAuthAccountService`（未进契约包）；API 基线随批次重生成
- **V0.4.0（功能线 2026-12-22，Phase 3 P3-1）**：wire DTO（`EndpointContracts.cs`/`TokenContracts.cs`/`OAuthTicketContracts.cs`）与 12 端点契约切片迁入；新增 `TKWF.CodeGeneration.Abstractions` 属性契约引用（非 SG1 分析器）；与主包 v0.20.0 同提交合并 tag
- **V0.2.0（2026-10-30，D03 阶段 3/4 发布链路）**：新增 `IExternalIdentityProvisioningService`/`IWeakIdentityCleanupService` 双契约 + 新增 `→ Federation.Abstractions` 引用（`ProvisionAsync` 入参 `FederatedTicketPayload`）；依赖图单向（FA 不反向引用，无循环）——minor bump；发布顺序 `Federation.Abstractions/v0.6.0` → `AuthCenter.Abstractions/v0.2.0` → `Federation.WeChat/v0.17.0` → `Federation/v0.17.0` → `AuthCenter/v0.13.0` → `WeChatOperations/v0.7.0`（已执行，CI 6/6 全绿）
- 历史：SSO 立项期（2026-10-05）以 `Authentication.Abstractions` 名拆包（契约 `ISsoAccountQueryService`/`ISsoChannelMapService` + DTO），归层后随 `AuthCenter` 改名；V0.1.x 为 preview 线

<!-- EOF -->