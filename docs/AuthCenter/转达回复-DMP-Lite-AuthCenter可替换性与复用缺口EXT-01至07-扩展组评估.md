# 转达回复：DMP-Lite AuthCenter 接入可替换性审查（EXT-01~07）扩展组评估

> **日期**：2026-12-30｜**发起**：TKWF 扩展模块组｜**对象**：DMP-Lite（同步参考 EduPlatform 接入现状；文字回复，不设回执门禁，反馈自愿）
> **依据**：DMP-Lite AuthCenter 接入可替换性审查（EXT-01~07 及证据锚点）、EduPlatform 接入现状；本仓代码/指南/ADR/边界台账实读（证据锚点见正文）
> **总体结论**：**不改动已冻结的形态 A/B/C 边界与「不做完整 OIDC AS / 不做迁移 ETL」等既有边界**。7 项按四类分流：**纳入扩展组规划**——EXT-02（密码校验门面，P1）、EXT-03（账号供应领域门面，P1）、EXT-05/06（部署诊断与配置模板，P2）、EXT-07（指南反模式/选型/自评表，P2）；**另立方案且需用户先裁定边界措辞**——EXT-01（后端 HTTP 客户端，P1，与台账 B-002「不新增 AuthCenter.Client 包」直接冲突，给出 A/B 两案）；**维持 2026-12-25 裁定、不由扩展组排期**——EXT-04（跨门面原子写不做；根因走消费方「单一写者」演进，并指出 ADR16 退出条件与本裁定不一致需消费方改写）。
> **本评估为只读结论**：未改代码/台账/任务看板、未打 tag、未发布；各采纳项进入实施前按 `Agents_TKWF_Ext.md` §3 走「独立开发方案 + Oracle 评审（分级 2）+ 适配通知」。
> **⚠️ 后续更新（2026-12-30 同日）**：用户要求「不受现有代码/既有边界约束，按框架+扩展模块最优、面向未来场景重新设计」，已产出 future-first 目标架构与立项依据：`docs/AuthCenter/AuthCenter可替换性与标准协议支持-需求分析与设计结论-2026-12-30.md`——本文档的 EXT-01（新增极简客户端包，B-002 可变更）、EXT-03（升级为领域供应契约 + SCIM 2.0）、EXT-05（升级为迁移导出/模板/runbook）、EXT-06（`/userinfo`、`/introspect` 等标准协议面纳入目标 OIDC/OAuth2 Profile，不再 Out of Scope）以新文档为准；EXT-02/04/07 仍有效并被纳入新设计工作包。

---

## 一、裁定总览

| 编号 | 缺口 | 裁定 | 去向 / 载体 | 优先级 | 前置与说明 |
|---|---|---|---|---|---|
| **EXT-01** | 标准后端 HTTP 客户端（兑票/刷新/验签/账号） | **另立方案（需用户先裁定边界）**：推荐做极简无状态 HTTP 客户端包，但须修订 B-002 / ADR §4.5「不新增 AuthCenter.Client 包」措辞；不改边界则退化为「契约归属明确 + 官方配方 + 一致性清单」 | 新方案；`AuthCenter.Abstractions` 契约所有权维持扩展组 | P1 | 不改形态 A/B/C 行为，仅包/边界措辞裁定 |
| **EXT-02** | 不暴露存储格式的密码校验门面 | **纳入扩展组规划**（AuthCenter 下一迭代） | AuthCenter 主包 + Abstractions 契约增补（新门面） | P1 | 必须沿用 SecurePassword（clientHash），**不提供明文校验降级** |
| **EXT-03** | provisioning / 账号管理契约 | **纳入扩展组规划（独立方案）**：只做领域侧一步式供应用例，**不做跨进程 provisioning HTTP 端点** | AuthCenter 主包 + Abstractions | P1 | 与 `IExternalIdentityProvisioningService` 命名/语义区分 |
| **EXT-04** | 跨门面原子写 / 扩展内原子改密门面 | **维持 2026-12-25 裁定，不提供契约、不进扩展排期**；退出路径 = 消费方「单一写者」演进（DMP 独立方案） | DMP 仓 ADR16 修订（退出条件改写）+ 必要时框架复测 | P1（消费方侧） | 跨门面 UoW 属框架能力，不属 AuthCenter 契约 |
| **EXT-05** | 部署配置模板 / 检查工具 + 迁移脚本 | **拆分**：配置模板与启动诊断 **纳入**（与 EXT-06 同批）；**通用迁移 ETL 工具不做**（边界内），补「迁移导出指引 + 只读清单」文档 | 指南 + 模板 + 启动诊断（代码）；迁移指引文档 | P2 | 整替换迁移归消费方/替换项目独立方案 |
| **EXT-06** | 启动期校验/诊断 + 协议面扩展 | **启动诊断纳入（与 EXT-05 同批）**；`/userinfo`、`/introspection` **Out of Scope**（维持 ADR §4.5 / B-002） | AuthCenter 领域层校验 + 指南一句边界声明 | P2 | 校验归领域层（P13），不改 Web 暴露面语义 |
| **EXT-07** | 指南反模式章节 + 多租户/集中式选型 + 接入自评表 | **纳入扩展组规划（纯文档）** | `docs/AuthCenter/部署形态与接入方式-使用指南.md` | P2 | 仅文档，零代码/零版本 |

---

## 二、逐项评估

### EXT-01 · 标准后端 HTTP 客户端（P1）——另立方案（边界措辞需用户裁定）

**现状实读（缺口成立）**

- 指南明示「不新增 SDK 包…若后端需要代登录，由消费方自建 HTTP 适配（按需另立项）」：`docs/AuthCenter/部署形态与接入方式-使用指南.md:154`；ADR 同口径：`docs/AuthCenter/ADR/ADR-AuthCenter-部署形态与可替换性边界.md:52`；边界台账把「不新增 `AuthCenter.Client` SDK 包」登记为显式边界 **B-002**（`docs/技术债与边界台账.md:118`）。
- DTO 与协议切片契约**已在** `AuthCenter.Abstractions`（`_Framework/AuthCenter.Abstractions/README.md`：wire DTO + 12 个 `[ApiExpose]` 端点切片）；缺的是**传输层契约**（URL 组装、RFC 9457 `errorCode` 解析、超时/网络故障归并、`ProblemDetails` 错误映射）。
- 两个消费方已各自手写出现漂移风险：
  - DMP：`DMP-Lite.Merchant.WebApi/AuthCenterTicketClient.cs:21`（`IAuthCenterTicketClient` 业务兑票，`POST {endpoint}/login/ticket/redeem`；`DMP-Lite.Merchant.Domain/Services/TicketLoginService.cs:457-491` 内联契约）；
  - EduPlatform：`EduPlatform.Domain/Services/EduAuthProxy/DmpTicketRedeemClient.cs:28`（自建 `HttpClient`/超时/错误信封映射，且要兼容旧嵌套信封；端点常量硬编码 `/api/auth/login/ticket/redeem`）。
- 该缺口是「复用与治理」问题，不触碰形态 A/B/C 行为边界。

**载体评估**

| 候选载体 | 结论 |
|---|---|
| 放 `TKWF.Ext.AuthCenter` 主包 | **不可行**——形态 B 明确「只引框架、不引用/不启用 AuthCenter 扩展」（指南 §2.3、ADR §三），主包带 13 实体与领域依赖 |
| 放 `TKWF.Ext.AuthCenter.Abstractions` | **不可行**——契约包只承载契约/DTO（现依赖 `TKWF.Domain`），加入 `HttpClient` 实现与 `Microsoft.Extensions.Http` 破坏契约包定位 |
| 新建极简包（如 `TKWF.Ext.AuthCenter.Client`） | **唯一干净载体**，但直接冲突 B-002「不新增 `AuthCenter.Client` 包（也不新增任何 NuGet 包/版本线）」（ADR §4.5，`ADR-...边界.md:76`） |
| 不建包，仅「官方配方 + 一致性清单」 | 不冲突任何边界，但漂移风险仍在（两份手写实现各自演进） |

**裁定与两案（供用户拍板）**

- **方案 A（推荐，需裁定边界）**：另立开发方案，新增**极简无状态 HTTP 客户端包**（只依赖 `AuthCenter.Abstractions` + BCL/`Microsoft.Extensions.Http`，零实体零 SG1 零 Initializer，不启用扩展、不建 13 表，形态 B 可用）：
  - 范围只覆盖服务端到服务端最小面：业务兑票（redeem）、refresh、verify（可选 login/logout/grants）；不做完整 OIDC SDK、不做缓存/自动重试/自动登录编排；
  - 路由与错误码必须**单一事实源**：路径常量/错误码取自 Abstractions（P2，禁止客户端硬编码路径字符串）；错误信封统一 RFC 9457 `errorCode` → 类型化异常；
  - 同步修订 ADR §4.5 与台账 **B-002** 措辞（如「不新增完整 OIDC SDK/不抽象账号模型；允许极简无状态 HTTP 客户端包」）。
- **方案 B（不改边界）**：不建包；由扩展组在指南中固化「HTTP 适配官方配方 + 契约一致性清单（错误码表/超时/重定向不发 POST 等）」，并明确**契约（DTO/端点/错误码）归 `AuthCenter.Abstractions`（扩展组维护），传输实现归消费方各自维护**。缺点是漂移风险只减轻不消除。

> 推荐 A；若用户希望严守现行 B-002，则落 B，并把「消费方共享客户端实现」明确为不在扩展组范围。

---

### EXT-02 · 不暴露存储格式的密码校验门面（P1）——纳入扩展组规划

**现状实读（缺口成立）**

- AuthCenter **无「仅校验」门面**：`IAuthAccountService` 只有 `SetPasswordAsync` / `ChangePasswordAsync`（`_Framework/AuthCenter/IAuthAccountService.cs:44,49`），后者内置验旧但只服务于改密；`IPasswordLoginService.LoginAsync` 校验成功后必然签发令牌（`PasswordLoginService.cs:100` 起）；`IAuthenticationProvider.AuthenticateAsync` 是登录 Provider 契约（`IAuthenticationProvider.cs`），非校验门面。
- 消费方被迫解析扩展内部存储：DMP `DMPUserHelper.VerifyPasswordAsync` 经 `IAuthFactorService.ListByUIdAsync` 读 `AuthFactorEntityDto.SecretHash` → `ICredentialProtector.Unprotect` → 解析 `{iterations}.{b64salt}.{b64stored}` → 自算 PBKDF2 + `FixedTimeEquals`（`DMP-Lite.Merchant.Domain/DMPUserHelper.cs:237-312`）；同一校验逻辑在扩展内 `PasswordAuthenticationProvider.AuthenticateAsync` 已存在（`_Framework/AuthCenter/PasswordAuthenticationProvider.cs:57-110`，`Unprotect` → 解析 → `FixedTimeEquals`）。
- 后果：存储格式 / 加密保护器 / 组装格式任一变更，消费方静默 fail-closed（全部校验失败）；且双份实现易漂移（P2 单一事实源被破坏、P7 封装性缺失）。

**设计方向（方案阶段细化）**

1. 新增 `IPasswordVerificationService : IDomainService`（名称/落点方案定）或 `IAuthFactorService` 校验方法：入参 **SecurePassword 形态**（`uid/identifier + clientHash + salt`，与登录/改密同协议），返回结构化结果（成功 / 未设密 / 不匹配 / 账号禁用或冻结 / 格式异常 / 解密失败——与 `PasswordAuthenticationProvider` 失败码一致）。
2. **不提供明文校验入口**：维持 ADR-AuthCenter-密码策略与口令协议 决策 1（服务端零明文、零降级）。注意 DMP 现行调用点传的是**明文**（`DMPUserHelper.cs:58,261`、`UserService.cs:77`），消费方迁移到本门面时须把该调用边界切到 SecurePassword 客户端计算（属消费方适配，列入适配通知）。
3. **单一校验核**：把 `PasswordAuthenticationProvider` 的解保护/格式解析/`FixedTimeEquals` 抽为内部共享原语，Provider、新门面、`ChangePasswordAsync` 验旧共用（P2）。
4. 方案需明确：是否做账号状态检查（禁用/冻结）与是否复用登录限流桶（避免与 `PasswordLoginService` 限流双源；建议校验门面不隐式占登录桶，由调用方按场景决定并显式文档化）。
5. 输出：AuthCenter + AuthCenter.Abstractions 新版本 + 适配通知（DMP 删 `SecretHash` 解密逻辑、改调门面）。

---

### EXT-03 · provisioning / 账号管理契约（P1）——纳入规划，范围只做领域门面

**现状实读**

- 历史裁定：2026-12-25 关闭 CO-EXT-AUTH1011 E1（`IAccountProvisioningService`/`ProvisionAccountRequest`），理由为单消费方预建抽象（P2/YAGNI），并留出「未来若出现多消费方共同诉求，另立方案 + Oracle 评审落 Abstractions」（`docs/转达回复-DMP-Lite四项历史转达与跨仓契约裁定.md:38-44`）。
- 复评依据：DMP 仍自建 `/internal/accounts/provision`（`DMP-Lite.Merchant.WebApi/Program.cs:209-243`），其 `AccountProvisioningService.ProvisionAsync` 在消费方里复制了声明的 AuthCenter 内部编排：`CreateAsync` → 生成 salt/clientHash → `SetPasswordAsync` → 回读 Password factor 并 `ResetAsync(..., passwordFactor.SecretHash, mustChange:true)`（**为设 MustChange 必须读 SecretHash**）→ `BindAsync(Sms)`（`DMP-Lite.Merchant.Domain/Services/AccountProvisioningService.cs:56-103`）。这是「扩展内部编排 + 字段格式」在消费方复制的实证，属真实复用障碍。
- 同时需纠正边界：EduPlatform 当前代码中未检索到 provisioning 调用（其认证走 DMP 中转），**第二消费方**尚不明确。

**设计方向与边界**

- **做（领域侧一步式供应用例）**：AuthCenter 领域门面（名称建议 `IAccountProvisioningService`，须与既有外部身份供给 `IExternalIdentityProvisioningService`（`AuthCenter.Abstractions/Contracts/IExternalIdentityProvisioningService.cs`）命名/语义显式区分）：
  - 入参：`uid`、初始凭据（SecurePassword `clientHash+salt`，**不接明文**，沿用 E2 裁定）、`mustChangePassword`、可选因素绑定（手机号/邮箱等）、幂等/冲突策略；
  - 行为：账号创建（存在 → 明确冲突结果，不静默覆盖）+ 设密 + 因素绑定 + `MustChangePassword` 走正规语义（不再需要消费方读 `SecretHash`）在同一 UoW 内完成；返回 `{created, uid, conflict}`。
- **不做（跨进程端点）**：`/internal/accounts/provision` 这类服务间 HTTP 端点归消费方——租户解析、租户帧装填、服务间鉴权、路径布局均为消费方 Host/领域拓扑职责（P4/P6/P13；DMP 的每租户库 `DMP_Lite_Merchant_{mid}` 见 `DmpDomainInitializer.cs:172-183`）；AuthCenter 不感知租户拓扑。DMP 保留自己的端点，内部改调新门面。
- 方案评审时确认是否存在第二消费方诉求；无论是否第二方，DMP 的复制编排已构成动机，建议纳入规划（独立方案 + Oracle）。

---

### EXT-04 · 跨门面原子写 / 扩展内原子改密门面（P1）——维持不提供契约

**现状实读**

- 2026-12-25 已裁定：**不提供跨门面原子双写契约**（P5 依赖倒置 / P8 归属：AuthCenter 不应知道消费方 `PlatformAdmin` 表；把该表下沉进认证扩展破坏归属）；给出现有能力：`SetPasswordAsync`/`ChangePasswordAsync` 已在同一 UoW 内完成凭据 CAS 写 + `TokenVersion++` + 密码历史 + `MustChangePassword` 清除（`docs/转达回复-DMP-Lite四项历史转达与跨仓契约裁定.md:9-16`；`_Framework/AuthCenter/IAuthAccountService.cs:44-49`）。
- DMP 现状仍是 `TransactionScope` 有界例外：`DMP-Lite.Platform.Domain/Services/platform/PlatformAdminCredentialService.cs:49-58,86-128`；ADR16 附带 `Enlist=true` 启动护栏（`DMP-Lite/docs/02-迭代开发/ADR/ADR16-跨门面改密双写事务例外与退出条件.md`）。
- **新发现（需 DMP 侧订正）**：ADR16 决策 5 的退出条件写的是「AuthCenter 扩展组交付跨门面原子双写契约（…或扩展内提供原子改密门面）后…」——与 2026-12-25 扩展组裁定**互相矛盾**；若维持本裁定，该退出条件永远不会被触发。建议 DMP 将 ADR16 退出条件改写为「完成单一写者迁移（AuthCenter 为凭据唯一源）后退出」。

**评估三选项**

| 选项 | 结论 | 依据 |
|---|---|---|
| 跨门面原子写契约（消费方写 + 扩展写同一事务） | **不做**——根因是框架 UoW 跨门面事务边界（ADR26 范畴），不是 AuthCenter 能定义的领域契约 | 2026-12-25 裁定；扩展门面无权代管消费方连接/事务 |
| 扩展内原子改密门面（AuthCenter 包办平台管理员改密） | **不做**——需反向依赖消费方 `PlatformAdmin` 表或把业务表下沉进认证扩展 | P5 / P8；既有裁定 |
| **单一写者（推荐路径）** | **唯一根因解**——AuthCenter 凭据为唯一源（`AuthAccount` + Password factor 已存在），`PlatformAdmin` 凭据列退化为投影/移除；改密直接走 `IAuthAccountService.ChangePasswordAsync`（单 UoW 天然原子），双写与 ADR16 例外自然消除 | 2026-12-25 裁定推荐方向；DMP 独立方案 + Oracle |

**扩展侧动作**：不新增契约、不排期；若 DMP 在单写者方案中发现 `ChangePasswordAsync` 缺少特定错误码/审计事件等能力，再按增量契约提出（届时评估，不预建）。另：DMP 可在当前框架版本复测 `ITransactionManager.BeginAsync(Serializable)` 双向回滚判据（框架 4.10.188/190 已修 per-call repo/UoW 绑定）；若仍失败属框架问题 → 转达框架组，不由 AuthCenter 代偿。

---

### EXT-05 · 部署配置模板 / 检查工具 + 迁移脚本（P2）——拆分处置

**现状实读**

- 多实例要求（共享 DB、共享签名密钥、`Issuer`/`Audience` 一致、`SqlCountRateLimitCheck`、反代 `ForwardedHeaders`）全部是人工清单：`docs/AuthCenter/部署形态与接入方式-使用指南.md:70-80`；
- 13 表迁移只有检查清单：同文档 `:182-199` / §3.3，无导出/映射/归档工具；
- 边界 B-002 / ADR §4.5 已冻结：不抽象整套账号模型、不做完整替代通道。

**评估**

- **配置模板（做）**：在指南/`docs/模板` 提供集中式/多实例最小配置样例（`TKWF:AuthCenter` 节：`Issuer`/`Audience`/`SigningKeyPath`/`SigningKeys`/`CurrentKid`/`IsProduction` + `IRateLimitCheck` SQL 版注册片段 + 反代要点），与启动诊断配套（见 EXT-06）。零代码或仅文档。
- **检查工具（并入 EXT-06 启动诊断，不另做独立脚本）**：启动期显式诊断比事后脚本更早、单源（P2）。
- **迁移工具（不做通用 ETL）**：目标提供方 schema 未知（整替换对接任意认证系统），通用导出/映射工具属推测性抽象（P2/YAGNI）；且口令是客户端 PBKDF2 产物 + `ICredentialProtector` 密文（格式 `{iterations}.{b64salt}.{b64hash}`，见 `_Framework/AuthCenter/PasswordAuthenticationProvider.cs:17-20`），跨体系不可直接复用，迁移实务上是「账号/因素清单导出 + 强制重置口令」。建议本轮仅做**文档化迁移指引**：13 表逐表导出目的/只读查询清单/迁移后归档或清理步骤（扩写 §3.3），并明确「具体 ETL 脚本/双跑工具归替换项目独立方案」。若将来有实际迁移项目，再按目标提供方另立需求。

---

### EXT-06 · 启动期校验/诊断 + 协议面扩展（P2）——诊断纳入，协议面 Out of Scope

**现状实读（缺口成立）**

- 启动期 fail-fast 仅覆盖生产缺 `Issuer` / 缺密钥：`AuthCenterExtensionInitializer.InitializeAsync` → `EnsureKeysLoaded()`（`_Framework/AuthCenter/AuthCenterExtensionInitializer.cs:72-79`）；`TokenService` 仅在 `IsProduction` 抛 `Issuer` 未配置/缺密钥（`_Framework/AuthCenter/TokenService.cs:478-490`）。
- `Issuer` 语义两用（自验可用实例 id；对外 Discovery 必须是基址 URL，`AuthCenterOptions.cs:69-81`、指南 `:98-102`），但**无非 URL 告警**：EduPlatform `IsProduction=true` + `Issuer:"eduplatform"`（`EduPlatform/src/EduPlatform.Web/appsettings.json:34-53`）、DMP Platform `Issuer:"dmp-authcenter"`（`DMP-Lite/DMP-Lite.Platform.Web/appsettings.json:30`）均正常启动；EduPlatform 未配 `Audience` 也无提示（跨服务资源服务器将 `missing_aud` 401）。
- Discovery 仅发布 `issuer`/`jwks_uri`（指南 `:91-96`）；无 `/userinfo`、`/introspection` 是 ADR §4.5 / B-002 的显式边界。

**裁定**

1. **启动诊断（纳入，与 EXT-05 同批）**：在领域层启动路径（Initializer/Options 校验，P13）增加显式自检并输出可操作信息：
   - `IsProduction=true` 且 `Issuer` 非绝对 `http(s)` URL → **Warning**（说明：对外 Discovery/资源服务器接入将不可发现，自验场景不受影响；避免误伤自验部署）；
   - `Audience` 为空且 `IsProduction=true` → **Warning**（跨服务资源服务器会 `missing_aud`）；
   - `SigningKeys` 非空时 `CurrentKid` 不在其中 / `Kid` 重复 → **Error fail-fail**；
   - 生产且解析到的 `IRateLimitCheck` 仍是默认 `MemoryRateLimitCheck`（fallback）→ **Warning**（多实例须 `SqlCountRateLimitCheck`）；
   - 密钥加载失败/缺失保持既有 fail-fast。
   - 不改 Web 暴露面配置语义、不改领域能力（P13）。
2. **协议面扩展（Out of Scope）**：`/userinfo`、`/introspection` 不扩展——维持 ADR §4.5 / B-002（不做完整 OIDC Authorization Server；`VerifyMode` 已断代删除，远程验签只走框架 `OAuthResourceServerWebExtension` + JWKS/Discovery 本地验签；claims 已随 JWT 提供，身份映射经 `IDomainUserRestorer`）。第三方客户端确需 userinfo 时属形态 C 整体替换或另立项；指南 §2.2/边界声明补一句明确 Out of Scope。

---

### EXT-07 · 指南反模式章节 + 多租户/集中式选型 + 接入自评表（P2）——纯文档纳入

**现状实读**

- EduPlatform 全部端点开关 false 仍挂 `AuthCenterWebExtension`（`EduPlatform/src/EduPlatform.Web/appsettings.json:34-53`、`EduPlatform/src/EduPlatform.Web/EduPlatformWebApp.cs:67-86`）；其初始化器注释说明启用 AuthCenter 是为了 AuthSurface 授权数据底座、认证走 DMP 中转（`EduPlatform/src/EduPlatform.Domain/EduPlatformDomainInitializer.cs:27-40`）——属于「扩展能力已启用但认证面自建/仅部分使用」的认知容易混淆场景。
- DMP Merchant 每租户库各一套 13 表（租户连接串按 `Database = DMP_Lite_Merchant_{mid}` 解析，`DMP-Lite.Merchant.Domain/DmpDomainInitializer.cs:172-183`）；指南只有集中式/多实例部署要点（`:70-80`），没有「每租户一套 vs 集中式」选型对照。

**裁定（纳入 P2 文档批次，零代码）**

1. **反模式章节**（以「场景 → 现象 → 正确形态/装配」表述，不点名批评）：
   - 启用扩展并挂 `AuthCenterWebExtension` 却关闭全部端点（只为授权/AuthGrant 数据底座时不应挂 WebExtension；为验签/身份恢复则走形态 B 框架 `OAuthResourceServerWebExtension` + `IDomainUserRestorer`；确需自建认证面时按形态 C 声明）；
   - `Issuer` 用实例 id 又对外发布 Discovery；`Audience` 缺失仍让其他服务接入；
   - 多实例 + 默认进程内频控；
   - 消费方自读 `SecretHash` 解密校验（指向 EXT-02 新门面）；
   - 用 Web 层配置关闭领域安全行为（交叉引用 P13 配置分层）；
   - 启用扩展只为「预留」但未声明启用白名单/运行时 Enable（交叉引用通用指南）。
2. **多租户 vs 集中式选型指引**（新增小节）：维度对照（数据隔离、密钥/Issuer/Audience 生命周期、跨租户统一登录/SSO、运维与迁移成本、多实例频控与反向代理、租户上下文装填归属）；判据：需跨租户统一身份/集中审计/单点登录 → 集中式；租户强隔离/独立运营库 → 每租户一套（明示各自密钥与 Issuer 独立、迁移逐租户执行）。
3. **接入自评表**（新增清单）：形态选择与装配一致性、端点开关与所需能力匹配、Issuer/Audience/密钥/频控/反代、版本锁（主包+Abstractions）、迁移方式与数据去向、验证步骤（Discovery/JWKS/401/403/端到端）。
4. 对 EduPlatform 现状给一条**建议**（不改对方仓）：按自评表确认「仅数据底座 → 去掉多余 WebExtension 装配」或「验签 → 迁形态 B」，由 EduPlatform 自行评估采纳。

---

## 三、建议排期（供用户拍板）

| 批次 | 事项 | 方式 | 预估 |
|---|---|---|---|
| **批 1（P1 代码/契约）** | EXT-02 密码校验门面；EXT-03 账号供应领域门面 | AuthCenter 各出独立开发方案 → Oracle R2 → 实现 + 测试 → 适配通知（DMP 侧迁 `SecretHash` 自解密与 `MustChange` hack） | 两小迭代，可合或分 |
| **批 1 前置裁定** | EXT-01 边界措辞（方案 A 新建极简客户端包 / 方案 B 不改边界走配方） | 用户裁定 → 另立方案 → Oracle | 需用户先拍板 |
| **批 2（P2 诊断 + 文档）** | EXT-06 启动诊断 + EXT-05 配置模板/迁移导出指引；EXT-07 指南三节（反模式/选型/自评表） | 一个文档+小代码批次（诊断改动需 `code-reviewer`；纯文档免独立审核报告，结论记入方案/台账/变更记录） | 一小迭代 |
| **非扩展排期** | EXT-04：DMP 单写者演进 + ADR16 退出条件改写；必要时框架 `ITransactionManager` 复测/转达 | DMP 主导，扩展组方案评审参与 | 消费方独立方案 |
| **明确不做** | 通用迁移 ETL 工具；`/userinfo`、`/introspection`；跨门面原子写契约；`AuthCenter.Client` 完整 SDK/账号模型抽象 | 维持 B-002 / ADR §4.5 边界 | — |

> **边界守恒声明**：本评估不修改形态 A/B/C 的行为边界；唯一可能触及的冻结措辞是 B-002 / ADR §4.5 的「不新增 `AuthCenter.Client` 包」，该点单列为用户裁定项（EXT-01 方案 A/B），未拍板前扩展组不动作。任何采纳项落地时将按 §3 流程登记台账（新增/变更边界逐条写明）与任务看板。

---

## 依据与文件锚点

- 本仓：`docs/AuthCenter/部署形态与接入方式-使用指南.md:70-80,91-102,150-158,182-199`；`docs/AuthCenter/ADR/ADR-AuthCenter-部署形态与可替换性边界.md:9-16,33-41,45-53,68-83`；`docs/技术债与边界台账.md:118`（B-002）；`docs/转达回复-DMP-Lite四项历史转达与跨仓契约裁定.md:9-16,38-44`；`_Framework/AuthCenter/IAuthAccountService.cs:44-49`；`_Framework/AuthCenter/PasswordAuthenticationProvider.cs:57-110`；`_Framework/AuthCenter/PasswordLoginService.cs:100`；`_Framework/AuthCenter/AuthCenterExtensionInitializer.cs:72-79`；`_Framework/AuthCenter/TokenService.cs:478-490`；`_Framework/AuthCenter/AuthCenterOptions.cs:69-81`；`_Framework/AuthCenter.Abstractions/README.md`；`_Framework/AuthCenter.Abstractions/Contracts/IExternalIdentityProvisioningService.cs`。
- 消费方：`DMP-Lite/DMP-Lite.Merchant.WebApi/AuthCenterTicketClient.cs:21`；`DMP-Lite/DMP-Lite.Merchant.Domain/Services/TicketLoginService.cs:457-491`；`DMP-Lite/DMP-Lite.Merchant.Domain/DMPUserHelper.cs:58,237-312`；`DMP-Lite/DMP-Lite.Merchant.Domain/Services/AccountProvisioningService.cs:56-103`；`DMP-Lite/DMP-Lite.Merchant.WebApi/Program.cs:209-243`；`DMP-Lite/DMP-Lite.Merchant.Domain/DmpDomainInitializer.cs:172-183`；`DMP-Lite/DMP-Lite.Platform.Domain/Services/platform/PlatformAdminCredentialService.cs:49-58,86-128`；`DMP-Lite/docs/02-迭代开发/ADR/ADR16-跨门面改密双写事务例外与退出条件.md`（决策 5 退出条件）；`DMP-Lite/DMP-Lite.Platform.Web/appsettings.json:30-33`；`EduPlatform/src/EduPlatform.Web/appsettings.json:34-53`；`EduPlatform/src/EduPlatform.Web/EduPlatformWebApp.cs:67-86`；`EduPlatform/src/EduPlatform.Domain/EduPlatformDomainInitializer.cs:27-40`；`EduPlatform/src/EduPlatform.Domain/Services/EduAuthProxy/DmpTicketRedeemClient.cs:28`。

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-30 | 初版——DMP-Lite AuthCenter 可替换性审查 EXT-01~07 逐项评估与分流裁定（只读评估，未改代码/台账，未打 tag） |
