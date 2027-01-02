# 转达回复：DMP-Lite PC-5/FR-28 微信多通道对齐评估

> **状态**：评估完成（本批仅评估与回复文档，不改扩展源码/契约/版本；需扩展实施事项待 DMP 主协调/用户另行排期）
> **日期**：2027-01-02｜**发起**：TKWF 扩展模块组（WeChatChannels / Federation.WeChat）｜**对象**：DMP-Lite 主协调会话 `ses_d39ec2ad7ffeg05E3KMfV6aNDo`（平台组/项目组）
> **关联**：DMP-Lite `docs/02-迭代开发/协同/20270102-转达-扩展组-FR28微信多通道对齐要点.md`；DMP 平台侧功能需求分析 §4.6 FR-28/FR-29、BR-22~25；平台管理端功能梳理与推进清单-2027-01-01 P1-7 / G6 / H2；PC-5；本仓基线 `0b29d5f3`（分支 `docs/fr28-eval`）；指南 `docs/WeChatChannels/微信通道底座-使用指南.md`（V0.2.1 / Abstractions V0.3.0）
> **反馈入口（自愿，非回执门禁）**：若发现口径不符、阻塞或需扩展新能力，欢迎回复版本、复现现象与诉求；全部顺利无需专门回复。

---

## 一、总体结论速览

| # | 事项 | 结论 | 本批是否需扩展实施 |
|---|---|---|---|
| 1 | Alias 语义与别名路由 | **已支持（口径澄清）**：外部联邦入口支持 alias/ChannelId 双键解析；管理/运营面按 ChannelId/Id 寻址；Alias 仅展示/诊断 + 外部别名，非管理寻址键 | 否 |
| 2 | 默认通道契约 | **口径收窄**：扩展无 per-purpose 默认通道字段/API；多通道必须显式 ChannelId；由消费方 `PlatformSettings` 显式指定并校验 | 否（若坚持“管理面默认通道字段/API”则为新能力候选，另排期） |
| 3 | 连通性测试 SPI | **需扩展新能力**：现行契约无通道级连通性测试契约/端点；不得由 DMP 直连微信或依赖平台库具体类 | **是**（待排期） |
| 4 | 变更生效范围预检 / 停用语义 | **部分已支持 + 需扩展新能力**：删除守卫/停用保留/停用运行时语义已明确；结构化影响范围预检无公开 API | **是**（预检能力待排期）；停用语义与删除守卫口径现成 |
| 5 | 业务审计与凭证轮换 | **已支持（口径确认）**：扩展不写业务审计，DMP 写 `PlatformBusinessAudit` 满足边界；凭证 `null=保持既有`、非 null=加密覆盖（轮换）；**不支持清空** | 否（若需要“清空凭证”则为新能力候选，另排期） |
| 6 | H2 端点唯一归属 + 版本差异 | **已支持（H2 建议：扩展生成端点为唯一权威 REST，DMP 退役手写端点）**；当前部署 `0.2.2/0.3.1` 为 tag 后 preview 构建，非正式版本，相对指南 `0.2.1/0.3.0` 无契约/行为适配点 | 否（H2 收敛为 DMP 侧适配） |
| 7 | FR-29 商户侧消费平台下发 | **不在本仓本轮范围**：扩展无跨库/跨宿主通道分发契约；属后续独立方案/ADR，DMP 不得跨库绕行 | 否（另立独立方案） |

---

## 二、基线与版本事实核实（先澄清第 6 项版本差异）

1. **正式发布 tag（事实源 = git tag）**：`WeChatChannels/v0.2.1`（主包）与 `WeChatChannels.Abstractions/v0.3.0`（契约包）均指向 `91e9d596`（2026-12-25）；仓库 `docs/versions.json` 亦登记 `WeChatChannels 0.2.1` / `WeChatChannels.Abstractions 0.3.0`。指南头版本 V0.2.1 / Abstractions V0.3.0 与 tag 一致（`docs/WeChatChannels/微信通道底座-使用指南.md:3`）。
2. **DMP 所称“当前部署 refs 0.2.2.0 / 0.3.1.0”**：实读部署扩展 refs（`%TKWFDeployPath%\build\extensions\refs\`，2027-01-02 15:06 落盘）：
   - `TKWF.Ext.WeChatChannels.dll`：FileVersion `0.2.2.0`，**ProductVersion `0.2.2-preview.0.124+0b29d5f3`**；
   - `TKWF.Ext.WeChatChannels.Abstractions.dll`：FileVersion `0.3.1.0`，**ProductVersion `0.3.1-preview.0.124+0b29d5f3`**。
   二者是 tag 之后在基线 `0b29d5f3` 上由 MinVer 自动递增的 **preview 构建**（构建元数据含 `0b29d5f3`），**不是正式发布的 0.2.2 / 0.3.1 版本**；当前不存在 `WeChatChannels/v0.2.2` 或 `WeChatChannels.Abstractions/v0.3.1` tag。
3. **相对指南的差异**：`git diff WeChatChannels/v0.2.1..HEAD` / `WeChatChannels.Abstractions/v0.3.0..HEAD` 对两包目录仅涉及 README 版本头、生成物 `GeneratorVersion`/hash/注释时间戳、指南路径口径（`/feberation/{platformId}/event[/{channelId}]`）等**文档/生成物注释级变更**，**无任何公开契约、API、权限、端点或运行时行为变更**。因此部署 preview 与指南 0.2.1/0.3.0 在契约上等价，**无适配点**；DMP 侧引用版本号时建议按“tag 0.2.1/0.3.0 + preview 构建元数据”理解，避免误认为存在正式 0.2.2/0.3.1 发布。

---

## 三、逐项评估

### 1. Alias 语义与别名路由

**现状事实与证据**

- 契约字段：`SaveChannelRequest.Alias`（可空）与 `WeChatChannelConfigDto.Alias` 均存在（`_Framework/WeChatChannels.Abstractions/ChannelDtos.cs:20-33`、`_Framework/WeChatChannels.Abstractions/WeChatChannelConfigDto.cs:22-35`）；实体列 `Alias` 有**可空唯一索引** `TKWFIX_WeChatChannelConfig_Alias`（`_Framework/WeChatChannels/WeChatChannelConfigEntity.cs:22-26,96-103`）。
- **管理/运营面（按 ChannelId/Id，不按 Alias）**：`IChannelConfigService` 查询/删除均按 `appId`/`channelId`/`id`，无按 Alias 查询方法（`_Framework/WeChatChannels.Abstractions/IChannelConfigService.cs:29-65`）；内部只读目录契约明确 `ChannelId` 是“唯一寻址值（ops 端点只接受它，不接受 Alias）”，`Alias` 是“对外别名（仅展示/诊断，不用于寻址；可空）”（`_Framework/WeChatChannels.Abstractions/ChannelCatalogContracts.cs:41-46`）。
- **外部联邦入口（支持 alias 或 ChannelId 双键解析）**：`IChannelRegistry.GetByAliasOrIdAsync(key)` 先按 `ChannelConfig.Alias` 精确匹配（非空才比，Ordinal），未中再按 `ChannelId` 匹配；`IChannelRegistry` 注释明确其用途为对外入口路由段/客户端入参，解析一次后归一内部 ChannelId（`_Framework/Federation.Abstractions/IChannelRegistry.cs:24-32`；`_Framework/Federation.Abstractions/ChannelConfig.cs:27-34`）。`CompositeChannelRegistry` 与 `StaticChannelRegistry` 均实现该双键语义（`_Framework/Federation/CompositeChannelRegistry.cs:88-97`、`_Framework/Federation/StaticChannelRegistry.cs:60-92`）；DB 通道源 `WeChatChannelRegistrySource` 把实体 `Alias` 投影进 `ChannelConfig.Alias`（`_Framework/WeChatChannels/WeChatChannelRegistrySource.cs:85-101`）。
- **实际按 alias 解析的端点**：
  - 事件端点 `POST/GET /feberation/{platformId}/event/{channelId}`（路由段变量名为 channelId，实际经 `ResolveChannelAsync` → `GetByAliasOrIdAsync`，接受 alias 或 ChannelId；`_Framework/Federation/FederationWebExtension.cs:107-110,603-642`）；
  - OAuth 回调 `/feberation/{platformId}/oauth/{channelId}/callback` 与授权发起 `/feberation/{platformId}/authorize/start` 的 `channel_id` 入参（`_Framework/Federation/FederationWebExtension.cs:114-115,357-377,606-642`；`_Framework/Federation/LoginEntryService.cs:277` 亦用 `GetByAliasOrIdAsync`）；
  - 无通道段形态 `/feberation/{platformId}/oauth/callback` 为单活跃通道降级，不支持 alias 指定；多活跃通道省略通道段 → `CHANNEL_REQUIRED`（`_Framework/Federation/FederationWebExtension.cs:371-376,610-625`）。
- **校验/唯一性/变更规则**：
  - 格式：代码实际正则为 `^[a-z0-9][a-z0-9-]{1,62}[a-z0-9]$`（3–64 位小写字母/数字/连字符，首尾须字母或数字）；写入前 `Trim + ToLowerInvariant` 归一；非法抛 `DomainException` `ErrorCode=CHANNEL_ALIAS_INVALID`（`_Framework/WeChatChannels/ChannelConfigService.cs:50,138,141-143`）；
  - 唯一性：数据库唯一索引（可空，多个 null 不冲突）；服务层冲突预查只查 `ChannelId`/`AppId`，**不预查 Alias**，重复 Alias 由唯一索引兜底（`_Framework/WeChatChannels/ChannelConfigService.cs:145-155`；`_Framework/WeChatChannels/WeChatChannelConfigEntity.cs:26`）；
  - 不可变：已有非空 Alias 时请求不同值 → `CHANNEL_ALIAS_IMMUTABLE`；更新请求 `Alias=null` 时**不写 Alias 列**（保留既有），并发由 CAS 条件更新兜底（`_Framework/WeChatChannels/ChannelConfigService.cs:176-178,187-207,228-236`）。即：**Alias 仅可在创建时或库中为空时一次性设定，设定后不可修改、不可清空**（请求空串归一为 null → 不写列）。

**结论：已支持（口径澄清）**

- FR-28 若指“对外 URL/路由按别名解析”：**扩展已提供**（Federation 外部入口 `GetByAliasOrIdAsync`），无需扩展新能力；DMP 只需在创建通道时按规则设置 Alias（当前 DMP 页面 `Alias: null` 仅表示未启用别名，不影响按 ChannelId 路由）。
- 管理/运营面口径收窄：`IChannelConfigService`、`GET /api/wechat-ops/channels`、`WeChatOperations` 运营 API 一律按 **ChannelId/Id** 寻址；Alias 仅展示/诊断/外部路由别名，不是管理寻址键。
- 注意 DMP 手写端点 `Alias: request.ChannelId` 会把 Alias 锁成 ChannelId（且可能违反 slug 格式），与页面 `Alias: null` 语义不一致，H2 收敛时一并退役（见第 6 项）。

**DMP 侧可做 / 不可做**

- 可做：页面展示 Alias；创建通道时允许填写 Alias（按 3–64 位小写字母/数字/连字符、首尾字母数字校验）；对外回调 URL 可使用 Alias 或 ChannelId；页面保存 `Alias: null` 时按 ChannelId 路由。
- 不可做：不得用 Alias 调 `IChannelConfigService` 管理方法或 ops 端点；不得期望修改/清空已设定 Alias（需新建通道）；不得在 DMP 自行实现别名路由或绕过 `IChannelRegistry` 直查表。

---

### 2. 默认通道契约

**现状事实与证据**

- 通道配置实体 `WeChatChannelConfigEntity` 无默认通道列（`_Framework/WeChatChannels/WeChatChannelConfigEntity.cs` 全字段）；`SaveChannelRequest` / `WeChatChannelConfigDto` 无默认通道字段（`_Framework/WeChatChannels.Abstractions/ChannelDtos.cs:20-33`、`_Framework/WeChatChannels.Abstractions/WeChatChannelConfigDto.cs:22-35`）；`IChannelConfigService` 无默认通道方法（`_Framework/WeChatChannels.Abstractions/IChannelConfigService.cs:29-65`）。
- `ChannelConfig` 统一模型虽有 `IsDefault`，但 `WeChatChannelRegistrySource` 投影时**未赋 `IsDefault`**（`_Framework/WeChatChannels/WeChatChannelRegistrySource.cs:85-101`），`WeChatChannelSource` 静态投影同样未赋 `IsDefault`（`_Framework/Federation.WeChat/WeChatChannelSource.cs:55-73`）；微信两源下 `IsDefault` 实际恒为默认 false。
- `IChannelRegistry.GetDefaultAsync` 存在，`CompositeChannelRegistry` 选区为“首个 `IsDefault && IsEnabled`，否则首个 `IsEnabled`；全停用 → null”（`_Framework/Federation/CompositeChannelRegistry.cs:105-120`；`_Framework/Federation.Abstractions/IChannelRegistry.cs:37-39`）。但联邦登录/外部 IdP/子应用桥在**多活跃通道**时强制 `CHANNEL_REQUIRED`，默认选区仅用于单通道（活跃数 == 1）降级：`_Framework/Federation/SsoLogin.cs:60-78`、`_Framework/Federation/SsoSubAppBridge.cs:81-90`、`_Framework/Federation/ExternalIdpAuthenticator.cs:52-66`、`_Framework/Federation/FederationWebExtension.cs:371-376,610-625`；`_Framework/Federation/StaticChannelRegistry.cs:19-21` 明确“多公众号场景不承诺业务合理默认（装配层显式决策 channelId）”。
- DMP 现状已按消费方显式 ChannelId 使用：如 `DMP-Lite.Platform.Web/appsettings.json` 的 `DmpMfa:WeChatCode:ChannelId = "yibalian"`、Federation `LoginEntry:ChannelBaseUrls` 等；平台侧多通道 `yibalian`/`prana` 同时存在于静态配置与 DB 权威源（`WeChatChannelRegistrySource` Priority=100 覆盖静态源，`_Framework/WeChatChannels/WeChatChannelRegistrySource.cs:66,69-103`）。

**结论：口径收窄（消费方约定，本轮不需扩展新能力）**

- 扩展**不提供**按用途（event/oauth/mfa 等）的默认通道字段/API；`GetDefaultAsync` 只是单通道降级选区，不是业务默认通道管理能力，不应被消费方当作“默认通道”契约。
- 推荐 FR-28“默认通道”口径收窄为：**由 DMP 平台配置（`PlatformSettings`）按业务场景显式保存默认 `ChannelId`**（登录/OAuth/事件/MFA 等），保存/启用前用目录或列表校验该 `ChannelId` 存在且启用；扩展侧**无需新增端点配合**（DMP 读取 `IChannelConfigService.ListChannelsAsync` 或 `IWeChatChannelCatalogReader` 即可校验）。
- 若 DMP 坚持要求“管理面可设置默认通道字段并由扩展解析优先级”，则属于**需扩展新能力**（需另立方案：实体/DTO/`SaveChannelRequest` 增字段或按用途映射、唯一性约束、与多通道 `CHANNEL_REQUIRED` 守卫的关系、停用默认通道的降级语义），本轮不实施，待 DMP/用户排期。

**DMP 侧可做 / 不可做**

- 可做：在 `PlatformSettings` 维护各场景默认 `ChannelId`；页面“默认通道”展示为消费方配置项并做存在/启用校验；多通道部署一律显式指定 ChannelId。
- 不可做：不得假定扩展 `GetDefaultAsync` 会按业务默认返回；不得自行在通道表加默认列或伪造 `IsDefault`；不得在未排期前要求扩展端点支持默认通道。

---

### 3. 连通性测试 SPI

**现状事实与证据**

- `IChannelConfigService` 仅有 5 个 CRUD/查询方法（`_Framework/WeChatChannels.Abstractions/IChannelConfigService.cs:29-65`），**无连通性测试方法/端点**。
- `Federation.WeChat` 有公开具体类 `WeChatApiClient`（`_Framework/Federation.WeChat/WeChatApiClient.cs:42-114`），经 `AddWeChatFederationChannels()` 以 typed `HttpClient` 注册（`_Framework/Federation.WeChat/WeChatFederationServiceCollectionExtensions.cs:43-51`）；`GetAccessTokenAsync` 调 `cgi-bin/token`，带 per-appId L1 token 缓存、并发锁、提前 5 分钟刷新；`errcode=40001/42001` 清缓存并抛 `InvalidOperationException`（含原始 JSON 错误）（`_Framework/Federation.WeChat/WeChatApiClient.cs:75-113,97-103`）。
- 凭证解析经 `IWeChatCredentialResolver`；`DbWeChatCredentialResolver` 在 AOP 帧内按 AppId 读 DB 解密，未命中降级 `WeChatOptions.Channels`；非 AOP 帧降级 Options（`_Framework/WeChatChannels/DbWeChatCredentialResolver.cs:52-72,75-105`）。
- 无通道级测试契约/端点，也无：强制刷新（现有缓存会让“测试已保存通道”在缓存有效期内假成功）、超时/错误码统一映射、频控、脱敏错误返回；DMP 若直接解析 `WeChatApiClient` 会依赖平台库具体类与内部缓存/异常语义，且绕过 `IChannelConfigService` 契约与权限面，不符合“上游问题不绕行”。

**结论：需扩展新能力（本批不实施，待排期）**

**契约建议（供排期时评审）**

- 在 `WeChatChannels.Abstractions` 新增通道级连通性测试契约（建议新增独立门面 `IWeChatChannelConnectivityService` 或作为 `IChannelConfigService` 新方法；为最小暴露面优先独立门面）：
  - 方法：`Task<ChannelConnectivityTestResult> TestAsync(long id, CancellationToken ct = default)`（按已保存通道主键测试；不接收明文凭证，避免二次传输/泄漏；不返回 access_token）；
  - REST：`POST /api/wechat-channels/channels/{id}/connectivity-test`（`[ApiExpose(RestRoute = "/wechat-channels/channels/{id}/connectivity-test", RestMethod = "POST", ExposeGraphQL = false)]`）；权限建议 `WeChatChannels.Manage`（触发真实出站，需管理权限；若产品要求只读用户可测，再评审 `Query`）；
  - 返回：`ChannelConnectivityTestResult(bool Success, string? ErrorCode, string? Message, int? WeChatErrCode, long? LatencyMs, DateTime TestedAtUtc)`；
  - 错误码词汇（示例，最终以开发方案为准）：`CHANNEL_NOT_FOUND`、`CHANNEL_DISABLED`、`WECHAT_CREDENTIAL_MISSING`、`WECHAT_CREDENTIAL_INVALID`（40001/40013/40125 等）、`WECHAT_IP_NOT_ALLOWED`（40164）、`WECHAT_RATE_LIMITED`（45009/45011）、`WECHAT_UPSTREAM_TIMEOUT`、`WECHAT_UPSTREAM_ERROR`；`Message` 脱敏，不得含 AppSecret/Token/EncodingAESKey/access_token 或含密钥的 URL；
  - 行为要求：必须真实校验当前库中凭证（建议专用探测或强制刷新，不复用生产 L1 缓存结果；且探测失败不污染/误删生产缓存）；超时（如 5–10 秒可配）与频控（per-channel/全局）；并发/限流失败映射为明确错误码。
- 若需在 `Federation.WeChat` 增加强制刷新/探测原语（如 `ProbeCredentialAsync` 或 `GetAccessTokenAsync(..., forceRefresh)`），则需同步评估 `Federation.WeChat` 小版本；预计版本线（排期后定）：`WeChatChannels.Abstractions` 次版本、`WeChatChannels` 次版本、必要时 `Federation.WeChat` 次版本。
- 流程前置：开发方案 + Oracle 评审（`tkwf-ext-design-principles`）→ 实现/测试 → `code-reviewer` → 审核报告 → 用户同意打 tag → 本地部署 → 适配通知（`docs/适配通知/`）并文字通知 DMP → 更新扩展清单（`_Framework/WeChatChannels/extension.manifest.json` + `gen-versions.ps1` + `gen-catalog.ps1 -Check`）。**在扩展交付前，DMP 不得自行实现连通性测试或直连微信。**

**DMP 侧可做 / 不可做**

- 可做：PC-5 页面预留/置灰“连通性测试”入口并标注“待扩展版本”；展示待扩展契约的错误码占位（不实现）。
- 不可做：不得在 DMP 直接调微信 API、不得解析 `WeChatApiClient`/`IWeChatCredentialResolver` 绕过门面、不得自建凭证副本、不得以“保存成功/目录有凭证”冒充连通性测试。

---

### 4. 变更生效范围提示 / 停用语义

**现状事实与证据**

- **删除前守卫（已有，仅物理删除）**：`DeleteChannelAsync` 在删除前枚举已注册 `IChannelUsageGuard`，任一 `InUse` 即抛 `DomainException`，`ErrorCode=CHANNEL_IN_USE`，消息含 `Reason`（`_Framework/WeChatChannels/ChannelConfigService.cs:243-267`；契约 `_Framework/WeChatChannels.Abstractions/IChannelUsageGuard.cs:14-23`）。
- **守卫覆盖范围（已注册实现之和）**：
  - `WeChatOperationsChannelUsageGuard`：回复规则 / 菜单内容（`MenuJson` 非空）/ 网关路由规则 / 下游端点（`_Framework/WeChatOperations/WeChatOperationsChannelUsageGuard.cs:24-39`）；
  - `FollowChannelUsageGuard`：FollowEvent / FollowState 按 ChannelId 引用（`_Framework/Federation/FollowChannelUsageGuard.cs:25-35`）；
  - `AuthorizationCodeChannelUsageGuard`：AuthorizationCode 任意行保守拦截（`_Framework/TrustCenter/AuthorizationCodeChannelUsageGuard.cs:25-33`）。
  - 守卫为 **best-effort**（检查-删除非原子，不替代 DB 约束），覆盖范围 = 已注册实现之和（指南 `docs/WeChatChannels/微信通道底座-使用指南.md:60-70`；`_Framework/WeChatChannels/README.md` §四）。
- **无变更前预检 API**：`IChannelUsageGuard` 是给“引用数据属主扩展”实现的 SPI（实现类 internal，经 `TryAddEnumerableConstructible` 集合注册），不是给消费方聚合查询的公开 API；`IChannelConfigService` 无“预检/影响范围”方法；守卫结果仅 `InUse + Reason`，无结构化受影响项/计数/商户维度（`_Framework/WeChatChannels.Abstractions/IChannelUsageGuard.cs:14-23`；各守卫实现均 internal）。
- **`IsEnabled=false` 运行时语义（已实现，按链路区分）**：
  - 事件入站端点：`ResolveChannelAsync` 对停用通道返回 `CHANNEL_DISABLED`；`HandleEvent` 对非 URL 验证请求按 S3 降级返回 **HTTP 200 空 XML**（避免微信重试风暴、不进入验签/回复链路）；GET `echostr` URL 验证请求返回 `CHANNEL_DISABLED`（403）（`_Framework/Federation/FederationWebExtension.cs:196-239,579-600,606-642`）；
  - OAuth 回调 / authorize/start：显式通道停用 → `CHANNEL_DISABLED`（HTTP 403）；省略通道段时按活跃数降级（>1 → `CHANNEL_REQUIRED` 400；0 且同平台有停用通道 → `CHANNEL_DISABLED` 403）（`_Framework/Federation/FederationWebExtension.cs:357-377,580-600,610-635`）；
  - 通道实现层：`WeChatOauthChannel.AuthenticateAsync/BuildAuthorizeUrlAsync` 与 `WeChatEventChannel.AuthenticateAsync` 对 `!IsEnabled` 返回/拒绝 `CHANNEL_DISABLED`（`_Framework/Federation.WeChat/WeChatOauthChannel.cs:50-55,79-80`、`_Framework/Federation.WeChat/WeChatEventChannel.cs:86-103`）；`SsoChannelFactory.CreateAsync` 对停用返回 null 并日志 `CHANNEL_DISABLED`（`_Framework/Federation/SsoChannelFactory.cs:48-66`）；`SsoLogin.LoginAsync` 对工厂 null 收敛为 `CHANNEL_NOT_FOUND`（`_Framework/Federation/SsoLogin.cs:38-47`）；
  - **MFA**：MFA 扩展不依赖 WeChatChannels（零扩展间依赖），微信口令由消费方实现 `IMfaWeChatCodeSender` 下发（`_Framework/MFA/IMfaWeChatCodeSender.cs:10-21`；`_Framework/MFA/WechatCodeMfaMethod.cs:207-227`）；DMP 侧 `DmpMfa:WeChatCode:ChannelId` 是消费方配置，停用通道对 MFA 的影响取决于消费方 sender 是否校验通道，扩展本身不感知；
  - **WeChatOperations 运营写路径不做通道存在/启用硬校验**（已定案边界 E3）：写路径不抛 `CHANNEL_NOT_FOUND/DISABLED`，由目录 `IsEnabled` 作为陈旧信号（`docs/WeChatOperations/微信公众号运营扩展-使用指南.md:249`）；`MenuService.ResolveConfigAsync` 只校验存在不校验启用（`_Framework/WeChatOperations/MenuService.cs:310-315,386-391`）；状态聚合按 `HasCredentials` 判定连接，不看 `IsEnabled`（`_Framework/WeChatOperations/WeChatOperationsStatusService.cs:75-91`）。
- **不物理删的悬空保证**：指南建议默认“停用（`IsEnabled=false`）”，行保留、引用不悬空，随时可恢复（`docs/WeChatChannels/微信通道底座-使用指南.md:70,139`）；但运营写路径边界意味着直接调运营 API 仍可为停用/缺失通道写配置，DB 无外键约束（best-effort 边界）。
- **改凭证影响**：`SaveChannelAsync` 更新非 null 凭证会覆盖密文并发布 `ChannelConfigChanged` 域事件（`_Framework/WeChatChannels/ChannelConfigService.cs:167,180-182,238,274-292`）；`ChannelConfigChangedHandler` 失效 `IChannelRegistry` 缓存（`_Framework/Federation/ChannelConfigChangedHandler.cs:28-83`），事件验签 Token/EncodingAESKey 会在下一次读取取新值；但 `WeChatApiClient` 的 L1 access_token 缓存按 AppId 保存在客户端内部，**不订阅** `ChannelConfigChanged`（`_Framework/Federation.WeChat/WeChatApiClient.cs:52-54,75-113,309,319`），AppSecret 轮换后旧 token 可能保留至过期/提前刷新或 40001/42001 清缓存路径。

**结论：部分已支持 + 需扩展新能力（预检能力待排期）**

- **已支持**：删除守卫（`CHANNEL_IN_USE` + `Reason`）、停用保留行、停用对事件/OAuth 的阻断语义、`IWeChatChannelCatalogReader` 公开 C# 只读目录（无凭证，可用于展示 `IsEnabled/HasCredentials/Alias`）。
- **需扩展新能力（待排期）**：结构化影响范围预检。建议契约：
  - 在 `WeChatChannels.Abstractions` 新增预检查询（如 `IChannelImpactService` 或 `IChannelConfigService` 新方法）：`Task<ChannelUsageReport> GetUsageAsync(long id, CancellationToken ct = default)` / `CheckChangeImpactAsync(long id, ChannelChangeKind kind, CancellationToken ct = default)`；
  - `ChannelUsageReport { bool InUse, IReadOnlyList<ChannelUsageItem> Items, DateTime CheckedAtUtc }`，`ChannelUsageItem { string Domain, string Reason, int? Count }`；可复用/扩展 `IChannelUsageGuard` SPI（内部测试期允许改契约，需同步三域实现与测试；或新增可选详情接口避免破坏守卫实现）；
  - 权限 `WeChatChannels.Query`（只读预检）或 `Manage`（按产品口径）；REST 建议 `GET /api/wechat-channels/channels/{id}/usage`（`ExposeGraphQL=false`）；停用/改凭证前预检可复用同一报告 + 固定运行时语义说明；
  - 边界说明：扩展侧**无法给出“影响哪些商户”**——`WeChatChannels` 通道表是平台级共享语义、无租户/商户映射（指南 §八 `docs/WeChatChannels/微信通道底座-使用指南.md:120-128`），`WeChatOperations` 运营实体为 DB-per-tenant 永久边界；商户维度影响只能由 DMP 基于自身数据/未来 FR-29 方案计算，扩展预检仅返回已注册守卫域的引用项。
- **DMP 可调用的公开 API（当前）**：
  - `User.Use<IWeChatChannelCatalogReader>().ListCatalogAsync/GetCatalogEntryAsync`（C# 内部只读契约，非 wire、无权限键；`_Framework/WeChatChannels.Abstractions/ChannelCatalogContracts.cs:17-25`；注意它返回 `ChannelId/DisplayName/Alias/IsEnabled/ChannelForm/HasCredentials/Source`，不含凭证）；
  - `IChannelConfigService.ListChannelsAsync`（REST `GET /api/wechat-channels/channels`，需 `WeChatChannels.Query`）；
  - `DeleteChannelAsync` 捕获 `DomainException` `CHANNEL_IN_USE` 展示 `Message/Reason`。
  - **不可**直接 `User.Use<IChannelUsageGuard>()` 当聚合查询用（SPI 面向数据属主实现，集合注册、实现 internal、非消费查询 API）；不可在 DMP 复制守卫表查询或绕开扩展直查他域表。

**DMP 侧可做 / 不可做**

- 可做：默认引导“停用”而非硬删；展示 `IsEnabled/HasCredentials/Alias`；捕获 `CHANNEL_IN_USE` 提示来源；在页面展示停用对事件/OAuth 的固定影响说明（如“停用后事件回调 200 空、OAuth 403、MFA 取决于消费方 sender”）；在预检能力交付前，基于 DMP 自身数据做商户影响提示（并标注非扩展权威预检）。
- 不可做：不得把 `IChannelUsageGuard` 当公开聚合 API 调；不得宣称已有“扩展权威预检”；不得在停用前绕过引用检查做物理删除；不得期望扩展返回商户级影响（除非后续独立方案）。

---

### 5. 业务审计与凭证变更

**现状事实与证据**

- **扩展不写业务审计**：`WeChatChannels` / `WeChatChannels.Abstractions` / `Federation` / `Federation.WeChat` 源码中无 `IBusinessAuditWriter` / `BusinessAuditEntry` 引用；`_Framework/WeChatChannels/TKWF.Ext.WeChatChannels.csproj` 仅依赖 Abstractions / Federation.Abstractions / Federation.WeChat / Permissions.Abstractions / 框架包，无 AuditLogging 依赖。`WeChatOperations` 中业务审计仅用于消息业务总开关（`_Framework/WeChatOperations/MessageBusinessService.cs:144-151`；ADR `docs/WeChatOperations/ADR/ADR-WeChatOperations-总开关单一权威与业务审计.md:35-37`，`SaveStrictAsync` 失败补偿恢复），通道 CRUD 无审计。
- **凭证落库/不回显**：`SaveChannelRequest` 三凭证明文 body 入参，门面 AES-GCM 加密落库；DTO 不回显密文，仅 `HasCredentials` 布尔（`_Framework/WeChatChannels/ChannelConfigService.cs:157-168,180-182,298-312`；`_Framework/WeChatChannels.Abstractions/WeChatChannelConfigDto.cs:5-35`）。
- **轮换/保持/清空语义（精确）**：
  - 新建：`AppSecret/Token/EncodingAESKey` 为空白 → 空密文（`EncryptOrEmpty`，`_Framework/WeChatChannels/ChannelConfigService.cs:294-295,161-163`）；
  - 更新：**null = 保持库中既有密文不变**；**非 null（含空字符串 `""`）= 加密覆盖**（`request.AppSecret is not null ? _keys.Encrypt(request.AppSecret) : db.AppSecretCipher`，`_Framework/WeChatChannels/ChannelConfigService.cs:180-182`）；
  - **不支持清空既有凭证**：没有清空 API/语义；传 `""` 会按非 null 加密覆盖为空值密文（并非删除既有凭证；出站解析解密后为空 → 视作凭证未配置返回 null，`_Framework/WeChatChannels/DbWeChatCredentialResolver.cs:89-92`）。如产品要求“清空凭证”，需另立契约（如显式 `ClearAppSecret/ClearToken/ClearEncodingAesKey` 布尔或独立清空方法），属**新能力候选**，本轮不实施。
  - 轮换生效：`SaveChannelAsync` 落库后发布 `ChannelConfigChanged`（`_Framework/WeChatChannels/ChannelConfigService.cs:167,238,274-292`）→ `ChannelConfigChangedHandler` 失效注册表缓存（事件 Token/EncodingAESKey 立即生效）；`DbWeChatCredentialResolver` 每次出站按 AppId 读 DB 解密（`_Framework/WeChatChannels/DbWeChatCredentialResolver.cs:75-93`）；`WeChatApiClient` access_token L1 缓存不订阅该事件，AppSecret 轮换后旧 token 可能保留至过期/提前刷新或 40001/42001 清缓存（`_Framework/Federation.WeChat/WeChatApiClient.cs:52-54,75-113,309,319`）。
  - 另：更新允许改 `AppId`（唯一索引约束，`_Framework/WeChatChannels/ChannelConfigService.cs:127-155`），AppId 是出站凭证解析键，修改会影响出站解析与微信侧配置一致性；扩展无 AppId 变更守卫，DMP 需在变更前自行提示（属预检/提示范围）。

**结论：已支持（口径确认：扩展不写审计，DMP 侧 `PlatformBusinessAudit` 满足边界）**

- 扩展零 AuditLogging 依赖、不自行写审计事件；DMP 在调用 `IChannelConfigService` 门面成功后写 `PlatformBusinessAudit`（动作/目标/脱敏摘要）**符合现行边界**。
- 审计建议字段：动作（Create/Update/Enable/Disable/Delete/凭证轮换）、目标（Id/ChannelId/AppId）、变更字段布尔摘要（如 `appSecretRotated: true/false`）、操作者/时间/结果；**严禁记录任何凭证明文、密文、Token、EncodingAESKey、access_token 或含密钥的 URL**。
- 原子性边界：扩展门面提交与 DMP 审计写入不在同一事务；若 DMP 要求“审计严格失败即回滚通道写”，需 DMP 侧补偿或 outbox 设计（参考 WeChatOperations 总开关 ADR 的补偿先例），扩展不提供跨域审计事务；若仅要求业务留痕，post-success 写入即可（失败可按 DMP 策略重试/告警）。
- 凭证轮换按上述现行语义执行（null 保持、非 null 覆盖）；**不得以空串表示清空**；如需清空能力，待扩展新契约排期。

**DMP 侧可做 / 不可做**

- 可做：成功后写 `PlatformBusinessAudit`（脱敏）；编辑表单留空表示“保持既有”（提交 null），填写新值表示轮换；变更 AppId/凭证前给出业务提示；停用/删除/改凭证动作写审计。
- 不可做：不得把凭证写入审计/日志/前端回显；不得用空字符串期望清空；不得要求扩展必须内置业务审计（除非另立需求与依赖评审）。

---

### 6. H2 端点唯一归属与版本差异

**现状事实与证据**

- **扩展权威 REST 面（5 端点，契约接口标注 `[ApiExpose]`）**（`_Framework/WeChatChannels.Abstractions/IChannelConfigService.cs:29-65`；指南 `docs/WeChatChannels/微信通道底座-使用指南.md:72-82`）：

  | 方法 | 路径 | 权限 | 对应方法 |
  |---|---|---|---|
  | GET | `/api/wechat-channels/channels` | `WeChatChannels.Query` | `ListChannelsAsync` |
  | POST | `/api/wechat-channels/channels` | `WeChatChannels.Manage` | `SaveChannelAsync`（`SaveChannelRequest` body） |
  | GET | `/api/wechat-channels/channels/{channelId}` | `WeChatChannels.Query` | `GetByChannelIdAsync` |
  | GET | `/api/wechat-channels/channels/by-app/{appId}` | `WeChatChannels.Query` | `GetAsync` |
  | DELETE | `/api/wechat-channels/channels/{id}` | `WeChatChannels.Manage` | `DeleteChannelAsync` |

  `GetByChannelIdAsync` / `GetAsync` / `DeleteChannelAsync` 显式 `ExposeGraphQL=false`；`ListChannelsAsync` / `SaveChannelAsync` 按 `[ApiExpose]` 默认（未显式关 GraphQL）。扩展为**非 Web 扩展形态**（主包不引 AspNetCore），端点由消费方 SG2 按 ADR47 能力清单生成控制器；消费方控制生成/启用的方式是白名单 `[TKWFEnabledExtension(typeof(WeChatChannelsExtensionInitializer<>))]` + `registry.Enable("WeChatChannels")`（指南 `:9-16,97`；`_Framework/WeChatChannels/WeChatChannelsExtensionInitializer.cs:40-88`）；扩展侧无按方法关闭的配置开关。
- **DMP 平台侧现状已具备生成端点前置**：`PlatformDomainInitializer` 白名单 + `registry.Enable("WeChatChannels")`（`DMP-Lite.Platform.Domain/PlatformDomainInitializer.cs:50,128`）；权限定义已声明 `WeChatChannels.Query` / `WeChatChannels.Manage`（`DMP-Lite.Platform.Domain/Services/PlatformPermissionDefinitions.cs:20-21,52-53`）。
- **DMP 手写端点 `POST /api/admin/wechat-channels` 的漂移/问题**（`DMP-Lite.Platform.Web/Program.cs:408-445`）：
  - 仅校验“已登录”（`DMP-Lite.Platform.Web/Program.cs:417-420`），**不走 `WeChatChannels.Manage` 权限**；
  - 按 ChannelId 先 `ListChannelsAsync` 再 upsert（`DMP-Lite.Platform.Web/Program.cs:425-431`），形成第二条写路径；
  - 硬编码 `ChannelType: "mp_service"`（`DMP-Lite.Platform.Web/Program.cs:436`）——现行 `ChannelConfigService` 白名单仅 `wechat_oauth` / `wechat_event`，其他值 fail-fast 抛 `ArgumentException`（`_Framework/WeChatChannels/ChannelConfigService.cs:55-60,121-124`）；
  - 硬编码 `ChannelForm: "mp_service"`、`Verification: null`、`Alias: request.ChannelId`（`DMP-Lite.Platform.Web/Program.cs:440-442`）——固定形态可能误判订阅号等能力（DMP 自己的推进清单亦已标注该风险），且 `Alias=ChannelId` 会一次性锁定 Alias 并可能触发 slug 校验；
  - DMP 页面正常写路径是 `user.Use<IChannelConfigService>().SaveChannelAsync(...)`，且 `Alias: null`、`ChannelType` 取白名单（`DMP-Lite.Platform.Web/Components/Pages/WeChatChannels.razor.cs:164-183`），与手写端点语义不一致。
- **DMP 侧调用点核查**：手写端点引用仅见于 `DMP-Lite.Platform.Web/Program.cs` 与 DMP 文档/历史记录；CLI 的通道命令已直接经 `IChannelConfigService` 门面（`DMP-Lite.Platform.Cli/Commands/ChannelCommand.cs:47`）。

**结论：H2 唯一归属建议（已支持，DMP 适配退役）**

- **扩展生成端点为权威 REST 面，DMP 退役手写 `POST /api/admin/wechat-channels`**。理由：① 扩展端点已覆盖完整 CRUD 且带 `WeChatChannels.Query/Manage` 权限与契约校验；② 手写端点当前存在非法 `ChannelType`、Alias 硬编码、权限缺失、双写漂移等实质问题，不应保留为并列写入口；③ DMP 平台侧已具备生成控制器前置（白名单/Enable/权限定义），无需扩展改代码。
- **是否需要保留 DMP 包装端点**：建议**不保留**。若 DMP 因管理端特殊编排（如按 ChannelId 幂等 upsert、额外业务审计/审批）短期保留包装，必须：仅作为薄包装委托 `IChannelConfigService`、强制 `WeChatChannels.Manage` 权限、停止硬编码 `ChannelType="mp_service"`/`Alias=ChannelId`/`Verification=null`、明确标注“迁移期包装、非权威 REST 面”，并尽快退役；不得与扩展端点形成两套权威协议。
- **H2 收敛前置（DMP 侧）**：① 删除/停用手写端点及文档/调用方引用；② 确认平台权限定义与授权（已具备定义，需核对角色授予）；③ 确认 SG2 生成的 `/api/wechat-channels/channels*` 端点可达（白名单 + Enable 已在）；④ 页面补齐/确认 `ChannelType`/`ChannelForm`/`Verification` 保存口径与 Alias 创建时设置规则（见第 1 项）；⑤ 更新任何依赖 `POST /api/admin/wechat-channels` 的脚本/文档；⑥ 若要按 ChannelId upsert，调用方先 `ListChannelsAsync`/`GetByChannelIdAsync` 取 Id 再 `SaveChannelAsync`，或改由 DMP 薄编排层完成（不新增 REST 重复面）。
- **`[ApiExpose]`/消费方控制生成**：`[ApiExpose]` 已在契约接口固定，扩展不提供按端点开关；消费方不能只生成部分方法。若未来需要收窄暴露面，属契约/生成机制变更（需框架/扩展另行评审），本批不涉及。
- **版本差异适配点**：见 §二——部署 preview `0.2.2/0.3.1` 与正式 tag `0.2.1/0.3.0` 无契约/行为差异，**无适配点**；本批不发布新版本、不写适配通知。

**DMP 侧可做 / 不可做**

- 可做：退役手写端点；页面/客户端改走扩展生成端点或 `IChannelConfigService` 门面；核对权限授予；按第 1 项规则设置 Alias（创建时一次性）；按第 2 项在 `PlatformSettings` 显式配置默认 ChannelId。
- 不可做：不得保留手写端点作为并行权威写面；不得绕过 `WeChatChannels.Manage` 写通道；不得在 DMP 伪造 `ChannelType="mp_service"` 等非白名单值；不得要求扩展为保留手写端点而改契约。

---

### 7. FR-29 商户侧消费平台下发

**现状事实与证据**

- 通道表 `TKWF_WeChatChannelConfig` 为**平台级共享语义**（不实现 `IEntityTenant`，跨租户通道目录；指南 `docs/WeChatChannels/微信通道底座-使用指南.md:120-128`；拆分方案 D10 永久边界 `docs/WeChatChannels/v0.1.1-微信通道底座扩展拆分-开发方案.md:85-104`）。
- 扩展无跨库/跨宿主通道分发契约：`WeChatChannelRegistrySource` 经宿主 `IDomainUser.Use<WeChatChannelConfigEntityDataService>()` 读**当前宿主库**（`_Framework/WeChatChannels/WeChatChannelRegistrySource.cs:34-37,125-143`）；`DbWeChatCredentialResolver` 经 ambient 域用户读当前宿主 `WeChatChannelConfigEntityDataService`（`_Framework/WeChatChannels/DbWeChatCredentialResolver.cs:52-72`）；`IChannelSource` 是进程内 DI 集合（`_Framework/Federation.Abstractions/IChannelSource.cs:6-20`）。没有“平台下发/商户拉取/只读远程通道源”的契约或实现。
- DMP 商户宿主当前双白名单启用 `WeChatChannels` + `WeChatOperations`（`DMP-Lite.Merchant.Domain/DmpDomainInitializer.cs:70-71,110-113`），商户库有自己的通道配置表与运营实体（DB-per-tenant 永久边界）；平台库与商户库各自独立。FR-29 要求“商户侧消费平台下发的通道配置，不在商户库重复维护”，当前扩展契约无法跨库读取平台库通道配置，也没有平台→商户推送/同步契约。

**结论：不在本仓本轮契约范围（后续独立方案/ADR）**

- FR-29 属于跨库/跨宿主的配置分发与安全边界问题（平台库 → 商户库/商户宿主），不在本轮 FR-28 对齐的扩展契约范围；当前扩展无此能力，不能通过现有 `IChannelConfigService`/`IChannelRegistry` 直接实现。
- 若后续启动，需独立开发方案 + ADR + Oracle 评审（跨模块协议/数据边界，建议 R2 两轮），至少需明确：平台下发/商户只读契约形态（平台提供受控只读 API/快照推送，或商户侧远程只读 Provider）、凭证安全与轮换（是否允许商户宿主持有/缓存凭证）、缓存与失效、离线/降级行为、事件路由与租户映射（channelId→租户/商户）、平台库与商户库边界与审计；在此之前不得以共享数据库账号/跨库 JOIN 等方式绕行。
- 本轮 DMP 平台侧可继续仅做平台通道管理（平台库）；商户侧消费面保持现状等待独立方案。

**DMP 侧可做 / 不可做**

- 可做：记录 FR-29 为后续独立需求；平台侧按本回复完成 FR-28/H2 可落地部分；商户侧暂不改造通道读取方式。
- 不可做：不得从商户宿主直连平台库/跨库查询平台通道表；不得在商户库复制/硬编码平台通道凭证；不得要求扩展在本轮内提供跨库通道读取。

---

## 四、扩展侧待排期实施事项（本批均未实施）

| 编号 | 事项 | 归属包/建议版本线（排期后评审定） | 前置门禁 |
|---|---|---|---|
| E-FR28-1 | 通道连通性测试契约 + 端点（第 3 项） | `WeChatChannels.Abstractions` 次版本（如 0.4.0）+ `WeChatChannels` 次版本（如 0.3.0）；必要时 `Federation.WeChat` 次版本（探测原语） | 开发方案 + Oracle 评审 → 实现/测试 → `code-reviewer` → 审核报告 → 用户同意 tag → 本地部署 → 适配通知 + 文字通知 DMP → 清单重生成 `-Check` 零漂移 |
| E-FR28-2 | 结构化通道影响预检契约/API + 守卫 SPI 扩展（第 4 项） | `WeChatChannels.Abstractions` 次版本 + `WeChatChannels` 次版本；联动 `WeChatOperations`/`Federation`/`TrustCenter` 守卫实现（按是否改 SPI 定版本） | 同上；需明确返回项结构与三域守卫覆盖、best-effort 声明；不承诺商户级影响 |
| E-FR28-3（条件） | 凭证显式清空语义（第 5 项） | 仅当产品明确需要“清空既有凭证”时立项；否则不做 | 独立开发方案/契约评审 + 适配通知 |
| E-FR28-4（条件） | 默认通道字段/API（第 2 项） | 仅当 DMP 坚持管理面默认通道且接受与 `CHANNEL_REQUIRED` 守卫的协调设计时立项；推荐先用 `PlatformSettings` 显式 ChannelId | 独立开发方案/契约评审 + 适配通知 |
| FR-29 | 平台→商户通道配置分发/消费 | 后续独立方案（不属本仓本轮） | 独立需求/ADR + Oracle（建议 R2）+ 跨库安全/凭证/租户边界评审 |

> 本批遵守“只做评估与回复文档，不改扩展源码/契约/版本”；以上实施事项需 DMP 主协调/用户确认排期后另开迭代执行。

---

## 五、DMP 侧行动清单（汇总）

**可立即做（不依赖扩展新版本）**

1. H2 收敛：退役 `POST /api/admin/wechat-channels`，改走扩展生成端点/门面；核对 `WeChatChannels.Query/Manage` 权限授予；移除硬编码 `ChannelType="mp_service"`/`Alias=ChannelId` 写路径（第 6 项）。
2. 页面 UX：展示/编辑 `Alias`（仅创建时一次性设置，按 slug 规则）、`ChannelForm`、`Verification`、`HasCredentials`、`IsEnabled`；默认引导停用；捕获并展示 `CHANNEL_IN_USE` 的 `Reason`（第 1/4 项）。
3. 默认通道：在 `PlatformSettings` 按场景显式保存默认 `ChannelId` 并做存在/启用校验；不依赖扩展 `GetDefaultAsync` 作为业务默认（第 2 项）。
4. 业务审计：在通道 CRUD/启停/删除/凭证轮换成功后写 `PlatformBusinessAudit`（脱敏，无凭证）；凭证编辑保持“null=保持既有、非 null=轮换”，禁止用空串表示清空（第 5 项）。
5. 停用影响说明：页面按固定语义提示停用对事件（200 空/URL 验证 403）、OAuth（403 `CHANNEL_DISABLED`）、MFA（取决于消费方 sender）的影响；商户维度影响由 DMP 自身数据计算并标注口径（第 4 项）。
6. 连通性测试：UI 预留/置灰并标注“待扩展 E-FR28-1”，不自行实现、不直连微信（第 3 项）。
7. FR-29：平台侧维持现状；商户侧不跨库，等待独立方案（第 7 项）。

**不可做（本仓边界）**

- 不修改扩展源码/契约/版本；不自行添加别名路由/默认通道字段/连通性测试/预检实现；不直连微信或依赖平台库具体类；不调用 `IChannelUsageGuard` 当聚合查询；不以空串清空凭证；不保留手写端点为并行权威写面；不跨库读平台通道表。

---

## 六、关键证据锚点索引（本仓基线 `0b29d5f3`）

| 主题 | 证据 |
|---|---|
| 通道契约与端点 | `_Framework/WeChatChannels.Abstractions/IChannelConfigService.cs:29-65`；`_Framework/WeChatChannels.Abstractions/ChannelDtos.cs:20-33`；`_Framework/WeChatChannels.Abstractions/WeChatChannelConfigDto.cs:22-35`；`_Framework/WeChatChannels.Abstractions/ChannelCatalogContracts.cs:17-25,41-46` |
| Alias 规则/不可变/唯一索引 | `_Framework/WeChatChannels/ChannelConfigService.cs:50,138,141-155,176-178,187-207,228-236`；`_Framework/WeChatChannels/WeChatChannelConfigEntity.cs:22-26,96-103` |
| 别名路由/默认选区 | `_Framework/Federation.Abstractions/IChannelRegistry.cs:21-46`；`_Framework/Federation.Abstractions/ChannelConfig.cs:27-34,48-52`；`_Framework/Federation/CompositeChannelRegistry.cs:88-97,105-120,144-197`；`_Framework/Federation/StaticChannelRegistry.cs:60-92,114-132`；`_Framework/Federation/FederationWebExtension.cs:107-115,357-377,580-642` |
| 停用运行时语义 | `_Framework/Federation/FederationWebExtension.cs:196-239,606-642`；`_Framework/Federation.WeChat/WeChatOauthChannel.cs:50-55,79-80`；`_Framework/Federation.WeChat/WeChatEventChannel.cs:86-103`；`_Framework/Federation/SsoChannelFactory.cs:48-66,89-93`；`_Framework/Federation/SsoLogin.cs:38-47,60-78` |
| 在用守卫/删除门禁 | `_Framework/WeChatChannels.Abstractions/IChannelUsageGuard.cs:14-23`；`_Framework/WeChatChannels/ChannelConfigService.cs:243-267`；`_Framework/WeChatOperations/WeChatOperationsChannelUsageGuard.cs:24-39`；`_Framework/Federation/FollowChannelUsageGuard.cs:25-35`；`_Framework/TrustCenter/AuthorizationCodeChannelUsageGuard.cs:25-33` |
| 运营写路径边界/状态 | `docs/WeChatOperations/微信公众号运营扩展-使用指南.md:249`；`_Framework/WeChatOperations/MenuService.cs:310-315,386-391`；`_Framework/WeChatOperations/WeChatOperationsStatusService.cs:75-91` |
| 连通性相关 | `_Framework/Federation.WeChat/WeChatApiClient.cs:42-114,120-132,309,319`；`_Framework/Federation.WeChat/WeChatFederationServiceCollectionExtensions.cs:43-51`；`_Framework/WeChatChannels/DbWeChatCredentialResolver.cs:52-105` |
| 凭证/审计/事件失效 | `_Framework/WeChatChannels/ChannelConfigService.cs:157-168,180-182,238,274-312`；`_Framework/Federation/ChannelConfigChangedHandler.cs:28-83`；`_Framework/WeChatOperations/MessageBusinessService.cs:144-151`；`docs/WeChatOperations/ADR/ADR-WeChatOperations-总开关单一权威与业务审计.md:35-37`；`_Framework/WeChatChannels/TKWF.Ext.WeChatChannels.csproj`（无 AuditLogging 依赖） |
| 版本/指南 | `docs/WeChatChannels/微信通道底座-使用指南.md:3,9-16,60-70,72-97,109,120-128,139`；git tag `WeChatChannels/v0.2.1`、`WeChatChannels.Abstractions/v0.3.0`（均 `91e9d596`）；部署 refs ProductVersion `0.2.2-preview.0.124+0b29d5f3` / `0.3.1-preview.0.124+0b29d5f3` |
| FR-29 边界 | `docs/WeChatChannels/微信通道底座-使用指南.md:120-128`；`docs/WeChatChannels/v0.1.1-微信通道底座扩展拆分-开发方案.md:13-16,85-104`；`_Framework/WeChatChannels/WeChatChannelRegistrySource.cs:34-37,69-143`；`_Framework/WeChatChannels/DbWeChatCredentialResolver.cs:52-72` |
| DMP 现状（只读核查） | `DMP-Lite.Platform.Web/Program.cs:408-445`；`DMP-Lite.Platform.Web/Components/Pages/WeChatChannels.razor.cs:164-183,222-224`；`DMP-Lite.Platform.Domain/PlatformDomainInitializer.cs:50,128`；`DMP-Lite.Platform.Domain/Services/PlatformPermissionDefinitions.cs:20-21,52-53`；`DMP-Lite.Merchant.Domain/DmpDomainInitializer.cs:70-71,110-113`；`DMP-Lite.Platform.Cli/Commands/ChannelCommand.cs:47` |

---

## 变更记录

| 日期 | 变更 |
|---|---|
| 2027-01-02 | 初版——扩展组对 DMP-Lite PC-5/FR-28 微信多通道对齐 7 项逐项评估与回复（仅评估文档，不改源码/契约/版本；需扩展事项列 §四待排期） |
