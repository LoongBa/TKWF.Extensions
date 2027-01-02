# 转达回复：DMP-Lite PC-5/FR-28 微信多通道对齐评估（按扩展设计原则选取最优方案）

> **状态**：评估完成 + 扩展侧新增/调整项已按本仓设计原则定案最优方案并实施发布（ADR/开发方案已落盘，Oracle R1/R2 结论 **PASS WITH CONDITIONS**，C-01~C-07 已闭环；code-reviewer 两轮最终通过；已打 6 个目标 tag（本地）并本地部署，未 push 远端、在线未发布）
> **日期**：2027-01-02｜**发起**：TKWF 扩展模块组（WeChatChannels / Federation.WeChat）｜**对象**：DMP-Lite 主协调会话 `ses_d39ec2ad7ffeg05E3KMfV6aNDo`（平台组/项目组）
> **口径变更（取代旧回执 `2b440543`）**：本修订版第 5 项（业务审计归扩展领域写路径，DMP 不再重复写通道审计）与第 6 项 H2（DMP 直接退役手写端点、不留迁移期包装）**取代 20270102 旧版回复（DMP 回执 `docs/_Archive/协同/20270102-回传-扩展组-FR28微信多通道对齐评估.md` 所引 `2b440543`）第⑤/⑥项口径**；DMP 批次 9j 的通道 `PlatformBusinessAudit` 条目按过渡态理解，待扩展 v0.3.0 交付后切换。
> **关联**：DMP-Lite `docs/_Archive/协同/20270102-转达-扩展组-FR28微信多通道对齐要点.md`（原转达，DMP 已归档）；DMP 平台侧功能需求分析 §4.6 FR-28/FR-29、BR-22~25；平台管理端功能梳理与推进清单-2027-01-01 P1-7 / G6 / H2；PC-5；本仓基线 `0b29d5f3`（分支 `docs/fr28-eval`）
> **立项文档**：`docs/WeChatChannels/ADR/ADR-WeChatChannels-FR28通道治理契约与领域归属.md`；`docs/WeChatChannels/v0.3.0-FR28通道治理契约补齐-开发方案.md`（Oracle PASS WITH CONDITIONS，C-01~C-07 已闭环）
> **反馈入口（自愿，非回执门禁）**：若发现口径不符、阻塞或需扩展新能力，欢迎回复版本、复现现象与诉求；全部顺利无需专门回复。

---

## 一、评审口径与阶段确认（先定原则，再选方案）

- **阶段确认**：内部测试期（用户未明示切对外期）——按框架手册元原则与本仓 P11：**无兼容包袱、最优解优先**；破坏性契约变更直接断代，不留 `[Obsolete]`/双签名/垫片/回退分支。
- **权威源**：`docs/扩展模块机制-设计原理与审核经验.md`（扩展 P1–P13）；框架 `tkwf-design-principles/references/设计原则手册.md` + `设计原则/扩展模块.md`；`Agents_TKWF_Ext.md`。
- **方案选择原则**（用于新增/需要调整部分）：
  1. **单一权威事实源（P2）**：同一事实只在一处声明——权限键归扩展、错误码常量单源、删除门禁与预检同函数、别名口径统一、默认策略归消费方领域。
  2. **显式决策优于自动行为（P3/P5）**：不做隐式默认通道字段/自动选区；连通性测试显式调用；`null=保持凭证` 单义，空白凭证拒绝而非静默覆盖；不保留“迁移期包装端点”。
  3. **fail-closed + 不静默（P7/P14）**：非空白校验、身份键不可变、停用出站硬失败、审计严格失败回滚、探测错误结构化返回；异常/错误码类型化。
  4. **领域自治 + 正交分层 + 配置决策权分层（P4/P6/P13）**：扩展领域承载通道自身事实（CRUD/校验/探测/引用聚合/审计/权限定义）；业务用途默认绑定归消费方领域配置（非 Web 配置）；超时/节流阈值归领域 Options。
  5. **窄接口 + 断代升级（P9/P11）**：复用 `IChannelConfigService` 加两个窄方法而非新开第二门面；守卫 SPI 结构化直接换签名删旧类型。
- **最优方案取舍结论**：DMP 原设想的“DMP 端点层写审计”“DMP 直连微信做连通性测试”“管理面同时按 Alias 寻址”“在通道表加默认通道标记”“保留手写 upsert 包装端点”均按原则**否决**（原因逐项见下）。

---

## 二、总体结论速览

| # | 事项 | 结论（按最优方案） | 扩展侧动作 |
|---|---|---|---|
| 1 | Alias 语义与别名路由 | **已支持（口径统一）**：外部联邦入口按 alias/ChannelId 双键解析；管理/运营面只按 ChannelId/Id 寻址，Alias 仅对外别名/展示（不可变、一次性）；修正目录契约“不用于寻址”歧义措辞 + 新增 `CHANNEL_ALIAS_IN_USE`/`CHANNEL_ID_IN_USE`/`CHANNEL_APPID_IN_USE` 结构化冲突错误 | 随本迭代调整（文档+错误码） |
| 2 | 默认通道契约 | **口径收窄（消费方领域绑定）**：通道实体/DTO 不加默认字段/API；默认=消费方在其领域配置按业务用途显式绑定 ChannelId 并经扩展目录校验，缺失/停用 fail-closed；否决单布尔 `IsDefault`（一位控多面+与 `CHANNEL_REQUIRED` 冲突） | 不新增扩展能力（ADR 定案） |
| 3 | 连通性测试 SPI | **需扩展新能力（立项 v0.3.0）**：`IChannelConfigService.TestConnectivityAsync(id)`（POST `/api/wechat-channels/channels/{id}/connectivity-test`，`WeChatChannels.Manage`）；`Federation.WeChat.WeChatApiClient.ProbeCredentialsAsync` 直连探测不复用/不污染生产缓存、不泄密；超时/节流归领域 Options；错误码常量单源；**已知上游副作用**：探测签发新 token 会使微信侧旧 token 失效（≈5 分钟宽限；仅模板消息自动清缓存重试一次，菜单/OAuth 等直用缓存 token 调用可能持续 40001 至本地缓存过期，需清缓存/重启/等待），指南/适配通知披露 | **立项开发**（Abstractions 0.4.0 + WeChatChannels 0.3.0 + Federation.WeChat 0.22.0） |
| 4 | 变更生效范围预检 / 停用语义 | **已支持部分 + 需扩展新能力（立项 v0.3.0）**：`IChannelUsageGuard` 断代升级为结构化 `ChannelUsageReport(Items)`；`IChannelConfigService.GetUsageAsync(id)`（GET `/channels/{id}/usage`，Query）；删除门禁与预检同函数；DMP 自实现守卫报告商户引用；停用出站补 `CHANNEL_DISABLED`（WeChatOperations 菜单 API）+ 状态口径修正 | **立项开发**（三域守卫实现联动：Federation 0.23.0 / TrustCenter 0.6.0 / WeChatOperations 0.15.0） |
| 5 | 业务审计与凭证轮换 | **领域审计归扩展（立项 v0.3.0）+ 凭证语义 fail-closed**：扩展可选消费 `AuditLogging.Abstractions`，在 `ChannelConfigService` 写路径事务内 `SaveStrictAsync`（审计失败回滚、未装配跳过+Warning、脱敏无凭证）；DMP 不再重复写通道审计；`null=保持`、非 null 非空白=轮换、空白拒绝 `CHANNEL_CREDENTIAL_INVALID`，不支持清空；ChannelId/AppId 不可变 | **立项开发**（WeChatChannels 0.3.0，联动审计引用） |
| 6 | H2 端点唯一归属 + 版本差异 | **已支持（H2：扩展生成端点唯一权威，DMP 直接退役手写端点，不留包装）**；扩展补自身 `IPermissionDefinitionContributor`（Query/Manage）消除消费方重复声明；部署 `0.2.2/0.3.1` 实为 tag 后 preview 构建，相对指南 0.2.1/0.3.0 无契约差异 | 随本迭代调整（权限贡献者+文档）；H2 为 DMP 适配 |
| 7 | FR-29 商户侧消费平台下发 | **不在本轮范围**：扩展无跨库/跨宿主分发契约；属后续独立方案 + ADR + Oracle（建议 R2），DMP 不得跨库绕行 | 后续独立立项 |

---

## 三、基线与版本事实核实（第 6 项版本差异）

1. **正式发布 tag（事实源 = git tag）**：`WeChatChannels/v0.2.1` / `WeChatChannels.Abstractions/v0.3.0` 均指向 `91e9d596`（2026-12-25）；`docs/versions.json` 同登记；指南头版本与 tag 一致（`docs/WeChatChannels/微信通道底座-使用指南.md:3`）。
2. **DMP 所称“当前部署 refs 0.2.2.0 / 0.3.1.0”**：部署扩展 refs 实读（`%TKWFDeployPath%\build\extensions\refs\`，2027-01-02 15:06）：
   - `TKWF.Ext.WeChatChannels.dll`：FileVersion `0.2.2.0`，**ProductVersion `0.2.2-preview.0.124+0b29d5f3`**；
   - `TKWF.Ext.WeChatChannels.Abstractions.dll`：FileVersion `0.3.1.0`，**ProductVersion `0.3.1-preview.0.124+0b29d5f3`**。
   二者是 tag 之后在基线 `0b29d5f3` 上由 MinVer 自动递增的 **preview 构建**，不是正式发布的 0.2.2 / 0.3.1；当前不存在 `WeChatChannels/v0.2.2` 或 `WeChatChannels.Abstractions/v0.3.1` tag。
3. **相对指南差异**：`git diff WeChatChannels/v0.2.1..HEAD` / `WeChatChannels.Abstractions/v0.3.0..HEAD` 仅 README 版本头、生成物注释/`GeneratorVersion`、指南路径口径（`/feberation/{platformId}/event[/{channelId}]`）等**文档/注释级变更**，无契约/API/权限/端点/运行时行为变化 → **无适配点**。

---

## 四、逐项评估（现状事实 + 最优方案）

### 1. Alias 语义与别名路由

**现状事实与证据**

- 契约字段：`SaveChannelRequest.Alias` / `WeChatChannelConfigDto.Alias`（`_Framework/WeChatChannels.Abstractions/ChannelDtos.cs:20-33`、`WeChatChannelConfigDto.cs:22-35`）；实体 `Alias` 可空唯一索引 `TKWFIX_WeChatChannelConfig_Alias`（`_Framework/WeChatChannels/WeChatChannelConfigEntity.cs:22-26,96-103`）。
- **管理/运营面只按 ChannelId/Id**：`IChannelConfigService` 无按 Alias 查询（`IChannelConfigService.cs:29-65`）；目录契约 `ChannelId` 是唯一寻址值、`Alias` 可空（`ChannelCatalogContracts.cs:41-46`）——但注释“仅展示/诊断，不用于寻址”与 Federation 外部路由语义冲突（需统一）。
- **外部联邦入口支持 alias/ChannelId 双键**：`IChannelRegistry.GetByAliasOrIdAsync` 先 `ChannelConfig.Alias`（非空 Ordinal）再 `ChannelId`（`_Framework/Federation.Abstractions/IChannelRegistry.cs:24-32`；`ChannelConfig.cs:27-34`）；`CompositeChannelRegistry.cs:88-97`、`StaticChannelRegistry.cs:60-92` 均实现；`WeChatChannelRegistrySource.cs:85-101` 投影实体 Alias。
- **实际按 alias 解析的端点**：事件 `POST/GET /feberation/{platformId}/event/{channelId}`（`FederationWebExtension.cs:107-110,603-642` 经 `ResolveChannelAsync` → `GetByAliasOrIdAsync`）；OAuth 回调 `/feberation/{platformId}/oauth/{channelId}/callback`、authorize/start 的 `channel_id` 入参（`FederationWebExtension.cs:114-115,357-377,606-642`；`LoginEntryService.cs:277`）；无通道段 `/oauth/callback` 仅单活跃降级，多活跃省略 → `CHANNEL_REQUIRED`（`FederationWebExtension.cs:371-376,610-625`）。
- **校验/唯一性/变更**：格式 `^[a-z0-9][a-z0-9-]{1,62}[a-z0-9]$`（3–64 位小写字母/数字/连字符，首尾字母数字；Trim+ToLowerInvariant），非法 `CHANNEL_ALIAS_INVALID`（`ChannelConfigService.cs:50,138,141-143`）；唯一性靠 DB 唯一索引，服务层冲突预查只查 `ChannelId`/`AppId`、不查 Alias（`ChannelConfigService.cs:145-155`）；不可变：非空 Alias 改不同值 → `CHANNEL_ALIAS_IMMUTABLE`，更新 `Alias=null` 不写列（`ChannelConfigService.cs:176-178,187-207,228-236`）。
- 注意 DMP 手写端点 `Alias: request.ChannelId`（`DMP-Lite.Platform.Web/Program.cs:442`）会一次性锁定 Alias 且可能触碰 slug 校验，H2 退役。

**结论：已支持（口径统一）+ 随本迭代小调整**

- 别名有两个正交面：**外部路由别名**（Federation `GetByAliasOrIdAsync`，对外回调/授权入口可用 Alias 或 ChannelId）与**管理寻址键**（一律 ChannelId/Id，不按 Alias）。最优方案：统一文档/注释口径（修正 `ChannelCatalogContracts` / 指南 / README 的“仅展示/诊断，不用于寻址”表述为“对外路由别名；管理/ops 不按 alias 寻址”），不新增 Alias 管理寻址或别名路由端点（避免双套寻址源，P2）。
- 补 Alias 冲突预查并映射结构化 `DomainException` `CHANNEL_ALIAS_IN_USE`（P7/P14，避免重复别名落 DB 原始异常）；保持不可变/不可清空（外部 URL 稳定性）。

**DMP 侧可做 / 不可做**

- 可做：页面展示 Alias；创建通道时允许按 slug 规则设置 Alias（一次性）；对外回调 URL 可使用 Alias 或 ChannelId；页面保存 `Alias: null` 按 ChannelId 路由。
- 不可做：不用 Alias 调管理/ops 接口；不期望修改/清空已设 Alias（需新建通道）；不自行实现别名路由或绕过 `IChannelRegistry` 直查表。

---

### 2. 默认通道契约

**现状事实与证据**

- 实体 `WeChatChannelConfigEntity` 无默认列；`SaveChannelRequest`/`WeChatChannelConfigDto` 无默认字段；`IChannelConfigService` 无默认方法（`WeChatChannelConfigEntity.cs`、`ChannelDtos.cs:20-33`、`WeChatChannelConfigDto.cs:22-35`、`IChannelConfigService.cs:29-65`）。
- `ChannelConfig.IsDefault` 存在但微信两源均未赋（`WeChatChannelRegistrySource.cs:85-101`、`_Framework/Federation.WeChat/WeChatChannelSource.cs:55-73`）；`GetDefaultAsync` 选区“首个 `IsDefault && IsEnabled`，否则首个启用；全停用 null”（`CompositeChannelRegistry.cs:105-120`）；但多活跃通道时登录/外部 IdP/子应用桥强制 `CHANNEL_REQUIRED`，默认选区只用于单通道（活跃数 ==1）降级（`SsoLogin.cs:60-78`、`SsoSubAppBridge.cs:81-90`、`ExternalIdpAuthenticator.cs:52-66`、`FederationWebExtension.cs:371-376,610-625`；`StaticChannelRegistry.cs:19-21`）。
- DMP 现状已按消费方显式 ChannelId 使用（`DMP-Lite.Platform.Web/appsettings.json` 的 `DmpMfa:WeChatCode:ChannelId`、`LoginEntry:ChannelBaseUrls` 等）。

**结论：口径收窄（最优方案 = 消费方领域用途绑定，不加扩展字段/API）**

- 默认通道不是通道实体属性，而是**消费方业务用途选择**：由消费方在其领域层配置（如 DMP `PlatformSettings`，非表现层配置）按用途显式保存 `ChannelId`，保存/启用时经扩展权威目录（`IWeChatChannelCatalogReader` / `ListChannelsAsync`）校验存在且启用；缺失/停用/能力不符 fail-closed 明确提示，不静默回退首项。
- **为什么否决扩展字段/API**：① 单 `IsDefault` 布尔“一位控多面”（event/oauth/mfa 共享）且与 Federation 多通道 `CHANNEL_REQUIRED` 显式选区守卫冲突（P3/P5）；② 扩展建 `purpose→channelId` 映射表会把消费方业务语义（mfa 等非通道协议能力）塞进扩展并形成无类型字符串键（P9/P13）；③ `GetDefaultAsync` 只是单通道降级选区，不作业务默认契约。
- 扩展无需新端点配合：校验读取既有目录/列表即可。

**DMP 侧可做 / 不可做**

- 可做：`PlatformSettings` 按场景维护默认 ChannelId 并校验存在/启用；页面展示为消费方配置项；多通道一律显式 ChannelId。
- 不可做：不假定 `GetDefaultAsync` 返回业务默认；不在通道表私加默认列/伪造 `IsDefault`；不要求扩展新增默认通道字段/API。

---

### 3. 连通性测试 SPI

**现状事实与证据**

- `IChannelConfigService` 仅 5 个 CRUD/查询方法，无连通性测试（`IChannelConfigService.cs:29-65`）。
- `Federation.WeChat` 有公开具体类 `WeChatApiClient`（`_Framework/Federation.WeChat/WeChatApiClient.cs:42-114`），经 `AddWeChatFederationChannels()` typed HttpClient 注册（`WeChatFederationServiceCollectionExtensions.cs:43-51`）；`GetAccessTokenAsync` 调 `cgi-bin/token`，带 per-appId 缓存/并发锁/提前 5 分钟刷新，`errcode=40001/42001` 清缓存并抛含原始 JSON 的 `InvalidOperationException`（`WeChatApiClient.cs:75-113,97-103`）。
- 凭证经 `IWeChatCredentialResolver`；`DbWeChatCredentialResolver` AOP 帧内按 AppId 读 DB 解密，未命中降级 Options；非 AOP 帧降级 Options（`_Framework/WeChatChannels/DbWeChatCredentialResolver.cs:52-105`）。
- 无通道级探测契约/端点；无超时/错误码映射/频控/脱敏结果；DMP 直用 `WeChatApiClient` 会依赖平台库具体类与内部缓存语义并绕过门面权限（不采用）。

**结论：需扩展新能力（已立项，最优方案如下）**

- **契约位置**：在 `IChannelConfigService` 新增 `Task<WeChatChannelConnectivityResult> TestConnectivityAsync(long id, CancellationToken ct = default)`（同一通道聚合/同一生成控制器，不新开第二门面、不新增权限键；权限复用 `WeChatChannels.Manage`；`[ApiExpose(RestRoute = "/wechat-channels/channels/{id}/connectivity-test", RestMethod = "POST", ExposeGraphQL = false)]`）——依据 P2（单一控制器/权限面）+ P9（窄接口复用）。
- **返回**：`WeChatChannelConnectivityResult(bool Success, string? ErrorCode, string? Message, int? UpstreamErrCode, long LatencyMs, DateTime CheckedAtUtc)`；错误码统一 `WeChatChannelErrorCodes` 常量（`WECHAT_CREDENTIAL_MISSING`/`WECHAT_CREDENTIAL_INVALID`/`WECHAT_IP_NOT_ALLOWED`/`WECHAT_RATE_LIMITED`/`WECHAT_UPSTREAM_TIMEOUT`/`WECHAT_UPSTREAM_ERROR`/`WECHAT_CLIENT_NOT_CONFIGURED`/`CONNECTIVITY_TEST_RATE_LIMITED` 等）；`Message` 脱敏限长，不返回 token/密钥/含密钥 URL。
- **分层**：探测原语放 `Federation.WeChat.WeChatApiClient.ProbeCredentialsAsync(appId, ct)`（协议与凭证解析归平台库）：经同一 `IWeChatCredentialResolver`（DB 优先，与运行时同源）取凭证明文，直连 `cgi-bin/token` 验证后**丢弃 token**；**不读/不写生产 `_tokenCache`**（避免缓存假成功和污染；不误清生产缓存）；错误映射结构化（含 40013/40001 等、40164、45009/45011、超时、HTTP/JSON 异常；调用方取消原样抛出）。`WeChatChannels.ChannelConfigService` 负责按 `id` 查通道、经 `User.GetService<WeChatApiClient>()` 解析客户端（未装配抛 `WECHAT_CLIENT_NOT_CONFIGURED`）、调原语、映射结果（诊断不走业务链路，允许对停用通道测试；`id` 不存在抛 `DomainException CHANNEL_NOT_FOUND`）。
- **上游副作用（必读）**：`cgi-bin/token` 成功签发新 token 会使微信侧旧 token 失效（约 5 分钟宽限）。仅 `SendTemplateMessageAsync`（模板消息）遇 40001/42001 自动清缓存重试一次；菜单发布/拉取/删除、OAuth 等直接使用本地缓存 token 的出站调用在本地缓存过期（最长约 2 小时）前可能持续返回 `40001/42001`，需重试/清缓存/重启或等待；管理页提示须如实说明；`Microsoft.Extensions.Http` 默认 Information 日志含 secret URL，生产建议置 Warning 或过滤。
- **超时/节流归领域 Options**（P13）：`TKWF:WeChatChannels` 增 `ConnectivityTestTimeoutSeconds`（默认 5，`<=0` 取默认、`>30` 取 30）与 `ConnectivityTestMinIntervalSeconds`（默认 2，按通道 `IMemoryCache` 节流；节流命中返回 `CONNECTIVITY_TEST_RATE_LIMITED` 不发起出站）。
- **否决方案**：独立 `IWeChatChannelConnectivityService` 门面（多控制器/权限面收益为零）；DMP 直调 `WeChatApiClient`（绕权限、依赖具体类、可能复用缓存假成功）；复用 `GetAccessTokenAsync` 缓存路径。

**DMP 侧可做 / 不可做**

- 可做：接入新端点并展示 `Success/ErrorCode/Message/UpstreamErrCode/LatencyMs`；在扩展交付前 UI 预留/置灰并标注“待扩展 v0.3.0”。
- 不可做：不直连微信 API；不解析 `WeChatApiClient`/`IWeChatCredentialResolver` 自建探测；不自存凭证副本；不以“保存成功/目录有凭证”冒充连通性。

---

### 4. 变更生效范围提示 / 停用语义

**现状事实与证据**

- 删除前守卫：`DeleteChannelAsync` 枚举 `IChannelUsageGuard`，任一 `InUse` 抛 `DomainException` `CHANNEL_IN_USE`（`ChannelConfigService.cs:243-267`；`IChannelUsageGuard.cs:14-23`）。
- 守卫覆盖（已注册之和）：`WeChatOperationsChannelUsageGuard`（回复规则/菜单内容 `MenuJson` 非空/网关路由规则/下游端点，`_Framework/WeChatOperations/WeChatOperationsChannelUsageGuard.cs:24-39`）；`FollowChannelUsageGuard`（FollowEvent/FollowState，`_Framework/Federation/FollowChannelUsageGuard.cs:25-35`）；`AuthorizationCodeChannelUsageGuard`（授权码，`_Framework/TrustCenter/AuthorizationCodeChannelUsageGuard.cs:25-33`）；best-effort 非原子（指南 `docs/WeChatChannels/微信通道底座-使用指南.md:60-70`）。
- 无预检公开 API：守卫实现均 internal/集合 SPI，结果仅 `InUse + Reason`，无结构化项/计数/商户维度；`IChannelConfigService` 无预检方法。
- 停用运行时语义：事件端点 `ResolveChannelAsync` 停用 → `CHANNEL_DISABLED`，`HandleEvent` 非 URL 验证按 S3 返回 HTTP 200 空 XML、GET `echostr` 返回 403（`FederationWebExtension.cs:196-239,579-600,606-642`）；OAuth 回调/authorize 停用 → 403 `CHANNEL_DISABLED`，无通道段按活跃数降级（`FederationWebExtension.cs:357-377,580-600,610-635`）；通道实现层 `WeChatOauthChannel.cs:50-55,79-80`、`WeChatEventChannel.cs:86-103`、`SsoChannelFactory.cs:48-66` 停用拒绝；`SsoLogin.cs:38-47` 工厂 null 收敛 `CHANNEL_NOT_FOUND`。
- MFA 扩展不依赖 WeChatChannels（消费方实现 `IMfaWeChatCodeSender`，`_Framework/MFA/IMfaWeChatCodeSender.cs:10-21`、`WechatCodeMfaMethod.cs:207-227`）；DMP `DmpMfa:WeChatCode:ChannelId` 是消费方配置，停用影响取决于消费方 sender。
- **现状缺口**：`WeChatOperations` 的 `MenuService.ResolveConfigAsync` 只校验存在不校验启用（`_Framework/WeChatOperations/MenuService.cs:310-315,386-391`），停用通道仍可发起菜单拉取/发布/删除出站；状态聚合只按 `HasCredentials` 判定连接（`WeChatOperationsStatusService.cs:75-91`），停用但已配凭证仍显示连接。

**结论：已支持部分 + 需扩展新能力（已立项最优方案）**

- **结构化预检（立项）**：守卫 SPI 断代升级为 `Task<ChannelUsageReport> CheckAsync(string channelId, ct)`；`ChannelUsageReport(IReadOnlyList<ChannelUsageItem> Items) { InUse => Items.Count > 0 }`；`ChannelUsageItem(Domain, Category, Count, Reason)`；删除 `ChannelUsageCheck`（P11 无兼容壳）。三域守卫各自报告结构化计数项（WeChatOperations：`ReplyRule`/`MenuSnapshot`/`GatewayRouteRule`/`DownstreamEndpoint`；Federation：`FollowEvent`/`FollowState`；TrustCenter：`AuthorizationCode`）。**守卫聚合异常直接传播**（不吞不降级不重试，调用方按“检查失败=操作失败”处理；契约注释/指南注明）。
- **查询门面**：`IChannelConfigService.GetUsageAsync(long id, ct)` 返回 `ChannelUsageReport?`（`id` 不存在 null；存在聚合全部守卫）——REST `GET /api/wechat-channels/channels/{id}/usage`（`WeChatChannels.Query`、`ExposeGraphQL=false`）；删除门禁与预检共用同一聚合结果（同源 P2），`CHANNEL_IN_USE` 消息含各条 Reason。
- **商户维度影响（最优归属）**：DMP 平台域自行实现 `IChannelUsageGuard`（报告其商户/平台引用，如商户通道绑定/登录入口映射等自有表，`Domain="DmpPlatform"`，含 `Count`/`Reason`）并 `TryAddEnumerableConstructible` 注册；经同一 `GetUsageAsync` 聚合返回。扩展不跨库/不感知商户表；DMP 不直接 `User.Use<IChannelUsageGuard>()` 当聚合查询（SPI 是数据属主实现，消费查询走门面）。
- **停用语义收口（立项调整）**：
  - 事件/OAuth 阻断维持现状（事件 200 空 + S3 日志/URL 验证 403；OAuth 403 `CHANNEL_DISABLED`；单活跃降级/多活跃 `CHANNEL_REQUIRED`）。
  - `WeChatOperations` 出站菜单 API（发布/删除/拉取当前菜单，经 `ResolveConfigAsync`）在调用微信前检查 `!cfg.IsEnabled` → 抛 `DomainException` `ErrorCode=CHANNEL_DISABLED`（fail-closed，不发起出站）；运营本地配置写路径维持 E3 边界（允许预配置，不产生外部副作用）。
  - `WeChatOperationsStatusService`：`Connected = channel is not null && channel.IsEnabled && channel.HasCredentials`；停用详情 `channel disabled`。
  - 不物理删的悬空保证：停用保留行+运行时阻断，引用不悬空可恢复；删除由 `CHANNEL_IN_USE` 守卫拦截（best-effort 并发窗口保持显式边界）。
- **改凭证影响**：`SaveChannelAsync` 非空凭证覆盖并发布 `ChannelConfigChanged`（`ChannelConfigService.cs:167,180-182,238,274-292`），`ChannelConfigChangedHandler` 失效 `IChannelRegistry` 缓存（`ChannelConfigChangedHandler.cs:28-83`）；`DbWeChatCredentialResolver` 每次出站读 DB 解密（`DbWeChatCredentialResolver.cs:75-93`）；改 AppId 将按新增不可变规则拒绝（见第 5 项）。

**DMP 侧可做 / 不可做**

- 可做：停用/删除/改凭证前调用 `GetUsageAsync`/新端点展示分组 Items；实现 `IChannelUsageGuard` 报告商户引用；默认引导“停用”并展示停用对事件/OAuth/MFA（sender 侧）的固定影响说明。
- 不可做：不直接聚合调用 `IChannelUsageGuard`；不复制他域表查询绕开 SPI；不在扩展交付前宣称已有扩展权威预检；不要求扩展返回跨库商户明细（DMP 自己 guard 提供）。

---

### 5. 业务审计与凭证变更

**现状事实与证据**

- 扩展无 `IBusinessAuditWriter`/`BusinessAuditEntry` 引用；`WeChatChannels` csproj 仅依赖 Abstractions / Federation.Abstractions / Federation.WeChat / Permissions.Abstractions + 框架包，无 AuditLogging 依赖；`WeChatOperations` 业务审计仅用于消息业务总开关（`MessageBusinessService.cs:144-151`；`docs/WeChatOperations/ADR/ADR-WeChatOperations-总开关单一权威与业务审计.md:35-37`）。
- 当前 DMP `PlatformBusinessAudit` 经 `IBusinessAuditWriter.SaveStrictAsync` 写（DMP Platform.Domain）；但 DMP CLI `ChannelSeedCommand` 直接 `IChannelConfigService.SaveChannelAsync`（`DMP-Lite.Platform.Cli/Commands/ChannelCommand.cs:47`），**端点层审计会漏 CLI/其他门面直调**。
- 凭证落库/不回显：明文 body 入参，AES-GCM 密文落库，DTO 不回显，仅 `HasCredentials` 布尔（`ChannelConfigService.cs:157-168,180-182,298-312`；`WeChatChannelConfigDto.cs:5-35`）。
- 现行凭证语义：新建空白→空密文（`EncryptOrEmpty`，`ChannelConfigService.cs:294-295,161-163`）；更新 `null`=保持；非 null（**含空串 `""`**）= 加密覆盖（`ChannelConfigService.cs:180-182`）；无清空能力；传 `""` 会产生非空密文（`HasCredentials=true`）但解密为空、出站解析返回 null（`DbWeChatCredentialResolver.cs:89-92`）——口径不一致（fail-open 风险）。
- 身份键：更新允许改 `AppId`（及 `ChannelId`，见更新赋值/冲突检查 `ChannelConfigService.cs:127-155,212-226`），而实体注释定义它们为不变键/解析键，且 Alias 已有不可变守卫——不一致。

**结论：领域审计归扩展（立项调整）+ 凭证/身份 fail-closed（已立项）**

- **业务审计最优归属 = 通道领域写路径**（否决“DMP 端点层写审计”）：
  - `WeChatChannels` 主包可选引用 `AuditLogging.Abstractions`（仅契约包、非硬依赖，沿用 WeChatOperations 先例）；在 `ChannelConfigService` 的 Create/Update（含启停/凭证轮换）/Delete 用 `ITransactionManager` 同一事务写 `SaveStrictAsync`（写前尊重 `User.IsNoAuditActive` 跳过；审计装配时严格失败 → 不 Commit 回滚并抛出；`ChannelConfigChanged` 仅在 `CommitAsync` 成功后发布、回滚不失效缓存；未装配 → 跳过 + Warning，写正常）。CLI/其他消费方/端点全路径统一留痕（P2/P4）。
  - 审计条目：`Target("WeChatChannels.Channel", channelId)`、`ActionType` 用 `AuditActionType.Created/Updated/Deleted`；`Before/After` 仅脱敏投影（DisplayName/Remark/IsEnabled/ChannelType/ChannelForm/Verification/Alias + `credentialRotated` 布尔）；**绝不写任何凭证明文/密文/token/含密钥 URL**。
  - DMP 不再为通道变更重复写 `PlatformBusinessAudit`（避免双写/双源）；DMP 自有业务事实审计保持各自范围。
- **凭证/冲突语义（定案）**：`null` = 保持既有密文；非空非空白字符串 = 加密覆盖（轮换）；**非 null 空白字符串 = 拒绝 `DomainException CHANNEL_CREDENTIAL_INVALID`**（新建/更新一致）；**不支持清空**（无业务需求，保持 `null` 单义，不引入清空标志矩阵）。冲突预查分条件查询：ChannelId 重复 → `CHANNEL_ID_IN_USE`、AppId 重复 → `CHANNEL_APPID_IN_USE`、Alias 重复 → `CHANNEL_ALIAS_IN_USE`（均 `DomainException`，同值更新放行；取代现行非结构化 `InvalidOperationException`）。
- **身份键不可变（定案）**：更新时 `ChannelId` 不同 → `DomainException CHANNEL_ID_IMMUTABLE`；`AppId` 不同 → `DomainException CHANNEL_APPID_IMMUTABLE`（对齐 Alias 不可变，需变更请新建通道）。
- DMP 表单：编辑留空 = 提交 null 保持；填写新值 = 轮换；不提供“清空凭证”按钮。

**DMP 侧可做 / 不可做**

- 可做：编辑表单按“留空=保持、填值=轮换”提交；变更前展示影响提示；不再为通道写入写 `PlatformBusinessAudit`（等扩展 v0.3.0 审计上线后切换；过渡期可临时保留但明确不长期双写）。
- 不可做：不把凭证/密文/token 写入审计/日志/前端；不用空串期望清空；不在 DMP 端点层复制通道审计作为长期方案；不尝试改 ChannelId/AppId（扩展拒绝）。

---

### 6. H2 端点唯一归属与版本差异

**现状事实与证据**

- 扩展权威 REST 面（5 端点，`IChannelConfigService.cs:29-65`；指南 `docs/WeChatChannels/微信通道底座-使用指南.md:72-82`）：

  | 方法 | 路径 | 权限 | 方法 |
  |---|---|---|---|
  | GET | `/api/wechat-channels/channels` | `WeChatChannels.Query` | `ListChannelsAsync` |
  | POST | `/api/wechat-channels/channels` | `WeChatChannels.Manage` | `SaveChannelAsync` |
  | GET | `/api/wechat-channels/channels/{channelId}` | `WeChatChannels.Query` | `GetByChannelIdAsync` |
  | GET | `/api/wechat-channels/channels/by-app/{appId}` | `WeChatChannels.Query` | `GetAsync` |
  | DELETE | `/api/wechat-channels/channels/{id}` | `WeChatChannels.Manage` | `DeleteChannelAsync` |

  （新增：`GET /channels/{id}/usage` Query、`POST /channels/{id}/connectivity-test` Manage，见 §四.3/§四.4。）
- 非 Web 扩展形态（主包不引 AspNetCore），端点由消费方 SG2 按 ADR47 能力清单生成；消费方控制 = 白名单 `[TKWFEnabledExtension(typeof(WeChatChannelsExtensionInitializer<>))]` + `registry.Enable("WeChatChannels")`（指南 `:9-16,97`；`WeChatChannelsExtensionInitializer.cs:40-88`）；无按方法关闭配置开关。
- DMP 平台侧已具备生成前置：白名单 + `registry.Enable("WeChatChannels")`（`DMP-Lite.Platform.Domain/PlatformDomainInitializer.cs:50,128`）；权限定义在 DMP 平台/Merchant 域重复声明（`PlatformPermissionDefinitions.cs:20-21,52-53`；`DMP-Lite.Merchant.Domain/Services/WeChatChannelsPermissionDefinitions.cs`）。
- 手写端点问题（`DMP-Lite.Platform.Web/Program.cs:408-445`）：仅校验登录不走 `WeChatChannels.Manage`（:417-420）；先 list 再 upsert 形成第二写路径（:425-431）；硬编码 `ChannelType: "mp_service"`（:436）违反现行白名单（仅 `wechat_oauth`/`wechat_event`，`ChannelConfigService.cs:55-60,121-124`）；硬编码 `ChannelForm/Verification/Alias=ChannelId`（:440-442，形态误判 + 锁定 Alias）；页面正常路径则是门面 `SaveChannelAsync` + `Alias: null`（`WeChatChannels.razor.cs:164-183`）。
- DMP 手写端点引用仅 `Platform.Web/Program.cs` 与文档；CLI 已走门面（`ChannelCommand.cs:47`）。

**结论：H2 = 扩展生成端点唯一权威（已支持，DMP 直接退役手写端点）**

- **唯一权威**：REST 面 = 扩展 `[ApiExpose]` 生成的 `/api/wechat-channels/channels*`（含新增 usage/connectivity-test）；**DMP 直接删除 `POST /api/admin/wechat-channels`**，不保留“迁移期包装/薄包装”（否决任何双写入口——P2 单一事实源 + P11 无兼容包袱）；若 DMP 需要按 ChannelId 幂等 upsert 等编排，放 DMP 领域服务内调 `ListChannelsAsync`/`GetByChannelIdAsync` + `SaveChannelAsync`（不新增重复 REST）。
- **权限定义归属**：扩展新增 `WeChatChannelsPermissionDefinitionContributor`（Query/Manage 单源，P2）；DMP 删除平台/Merchant 两处重复声明（避免重复定义异常），依赖 Permissions SG1 收集贡献者自动生效。
- **`[ApiExpose]`/消费方生成**：`[ApiExpose]` 在契约接口固定，扩展不提供按方法关闭；消费方不能只生成部分方法；若未来需收窄暴露面属契约/框架机制变更另评审。
- **版本差异适配点**：见 §三——preview 0.2.2/0.3.1 与 tag 0.2.1/0.3.0 无契约/行为差异，无适配点；本迭代新版本另发适配通知。
- **DMP 收敛前置**：删手写端点及文档/调用引用；删两处重复权限定义；核对角色授予 `WeChatChannels.Query/Manage`；确认 SG2 生成端点可达（重编新建控制器）；页面字段口径按 §四.1/§四.2/§四.5；脚本/文档清理。

**DMP 侧可做 / 不可做**

- 可做：删手写端点、删重复权限定义、重编消费端点、页面走门面/生成端点；按新规则设置 Alias/默认配置。
- 不可做：不保留包装/并行写面；不绕过 `WeChatChannels.Manage` 写通道；不用非白名单 `ChannelType`；不要求扩展为保留手写端点改契约。

---

### 7. FR-29 商户侧消费平台下发

**现状事实与证据**

- 通道表 `TKWF_WeChatChannelConfig` 为平台级共享语义（不实现 `IEntityTenant`，跨租户通道目录；指南 `:120-128`；拆分方案 D10 永久边界 `docs/WeChatChannels/v0.1.1-微信通道底座扩展拆分-开发方案.md:85-104`）。
- 无跨库/跨宿主分发契约：`WeChatChannelRegistrySource` 经宿主域用户读当前宿主库（`WeChatChannelRegistrySource.cs:34-37,125-143`）；`DbWeChatCredentialResolver` 读当前宿主（`DbWeChatCredentialResolver.cs:52-72`）；`IChannelSource` 是进程内 DI 集合（`_Framework/Federation.Abstractions/IChannelSource.cs:6-20`）。无“平台下发/商户只读远程源”契约/实现。
- 商户宿主当前双白名单启用 `WeChatChannels` + `WeChatOperations`（`DMP-Lite.Merchant.Domain/DmpDomainInitializer.cs:70-71,110-113`）；平台库/商户库独立（DB-per-tenant 永久边界）；FR-29 要求“商户侧消费平台下发，不在商户库重复维护”，现有契约无法跨库读取平台库通道，无推送/同步契约。

**结论：不在本轮契约范围（后续独立方案/ADR/Oracle R2）**

- FR-29 是跨库/跨宿主配置分发与凭证安全边界问题，另立独立方案；至少需定：平台受控只读/快照推送或商户远程 Provider 契约形态、凭证安全与轮换（商户是否持有/缓存）、缓存失效/离线降级、事件路由与租户/商户映射、平台/商户库边界与审计。在独立方案前不得跨库直连/复制凭证绕行。

**DMP 侧可做 / 不可做**

- 可做：记录 FR-29 后续独立需求；平台侧按本回复完成 FR-28/H2；商户侧维持现状。
- 不可做：不跨库查平台通道表；不在商户库复制/硬编码平台通道凭证；不要求本轮扩展提供跨库读取。

---

## 五、扩展侧立项与交付计划（按最优方案）

已立项目标版本（建议，tag 须用户同意）：`WeChatChannels.Abstractions` **0.4.0**、`WeChatChannels` **0.3.0**、`Federation.WeChat` **0.22.0**、`Federation` **0.23.0**、`TrustCenter` **0.6.0**、`WeChatOperations` **0.15.0**。

| 项 | 内容 | 归属 | 前置门禁 |
|---|---|---|---|
| 连通性测试 | `IChannelConfigService.TestConnectivityAsync` + `WeChatApiClient.ProbeCredentialsAsync` + 超时/节流 Options + 错误码常量 | Abstractions 0.4.0 / WeChatChannels 0.3.0 / Federation.WeChat 0.22.0 | 方案+ADR 已落盘 → Oracle 评审 → 实施/测试 → code-reviewer → 审核报告 → 用户同意 tag → 本地部署 → 适配通知+文字通知 DMP → 清单重生成 `-Check` |
| 结构化影响预检 | `IChannelUsageGuard` → `ChannelUsageReport`（删 `ChannelUsageCheck`）；`IChannelConfigService.GetUsageAsync`；删除门禁同源；三域守卫升级；DMP 自实现 guard | Abstractions 0.4.0 / WeChatChannels 0.3.0 / Federation 0.23.0 / TrustCenter 0.6.0 / WeChatOperations 0.15.0 | 同上 |
| 停用出站/状态收口 | WeChatOperations 菜单出站 `CHANNEL_DISABLED`；状态 Connected 含 IsEnabled | WeChatOperations 0.15.0 | 同上 |
| 领域业务审计 + 凭证/身份校验 | 可选 AuditLogging.Abstractions；事务内严格审计；空白凭证拒绝 `CHANNEL_CREDENTIAL_INVALID`；ChannelId/AppId 不可变；Alias 冲突 `CHANNEL_ALIAS_IN_USE` | WeChatChannels 0.3.0 | 同上 |
| 权限定义与文档 | 扩展自声明 Query/Manage；别名口径统一；指南/README/manifest/catalog/适配通知/审核报告/台账 | WeChatChannels 0.3.0 / Abstractions 0.4.0 | 同上 |
| FR-29 | 独立方案 + ADR（后续） | 另立 | 独立需求/ADR+Oracle R2 |

> 本批（`docs/fr28-eval`）落评估回复（修订版）、ADR 与开发方案（立项）；Oracle R1/R2 结论 **PASS WITH CONDITIONS**，条件 C-01~C-07 已在方案/ADR 闭环；实施在下一步按方案执行，不改动本轮评估基线代码；不打 tag、不在线发布。**口径变更（业务审计归扩展、H2 直接退役不留包装）已随本修订版取代旧版 `2b440543` 回复，需重传 DMP 主协调。**

---

## 六、DMP 侧行动清单（按交付阶段）

**扩展 v0.3.0 交付前（可立即做，不依赖新版本）**

1. H2：退役 `POST /api/admin/wechat-channels`（及文档/脚本引用）；页面/客户端走扩展生成端点与 `IChannelConfigService` 门面；删除硬编码 `ChannelType="mp_service"`/`Alias=ChannelId`/`Verification=null` 写路径。
2. 页面：展示/编辑 Alias（创建时一次性、按 slug 规则）、ChannelForm、Verification、HasCredentials、IsEnabled；默认引导停用；删除捕获 `CHANNEL_IN_USE` 并展示 `Message/Reason`。
3. 默认通道：`PlatformSettings` 按业务用途显式保存 ChannelId + 存在/启用校验（fail-closed），不依赖 `GetDefaultAsync`。
4. 凭证表单：留空=保持（null）、填值=轮换；不提供清空；不把凭证写入日志/审计/前端。
5. 停用影响说明：页面提示停用对事件（200 空/URL 验证 403）、OAuth（403 `CHANNEL_DISABLED`）、MFA（取决于消费方 sender）的影响。
6. 连通性测试：暂置灰标注“待扩展 v0.3.0”，不自行实现/不直连微信。

**扩展 v0.3.0 交付并适配通知发出后（必做）**

7. 升级联动包：Abstractions 0.4.0 + WeChatChannels 0.3.0 + Federation.WeChat 0.22.0 + Federation 0.23.0 + TrustCenter 0.6.0 + WeChatOperations 0.15.0；重编生成控制器（新增 usage/connectivity-test 端点）。
8. 删除平台/Merchant 两处 `WeChatChannels.Query/Manage` 重复权限定义（改由扩展贡献者单源），核对角色授予。
9. 平台域新增 `DmpPlatformChannelUsageGuard : IChannelUsageGuard` 报告商户/平台引用（如商户通道绑定、登录入口映射等，`Domain="DmpPlatform"`，含 Count/Reason），生产路径 `TryAddEnumerableConstructible` 注册；页面停用/删除/改凭证前调用 `GET /api/wechat-channels/channels/{id}/usage` 展示分组影响。
10. 连通性测试按钮接入 `POST /api/wechat-channels/channels/{id}/connectivity-test`，展示结构化结果/错误码；仅 `WeChatChannels.Manage` 可见可用。
11. 审计切换：通道变更审计由扩展领域统一写入（DMP 不再重复写 `PlatformBusinessAudit` 通道条目）；如 DMP 有额外平台业务事实审计保持其自身范围、不重复通道事实。
12. 凭证轮换/身份不可变适配：频道编辑禁止改 ChannelId/AppId；空白凭证提交将被拒 `CHANNEL_CREDENTIAL_INVALID`。
13. 页面停用/凭证变更提示引用预检结果；状态展示按 `Connected` 新口径（停用为未连接）。
14. FR-29：平台侧维持现状；商户侧等待独立方案，不跨库/不复制凭证。

**不可做（本仓边界）**

- 不改扩展源码/契约/版本；不自行添加别名路由/默认通道字段/连通性测试/预检实现；不直连微信/依赖平台库具体类；不调用 `IChannelUsageGuard` 当聚合查询；不以空串清空凭证；不保留手写端点为并行权威写面；不跨库读平台通道表；不在消费方重复声明扩展权限键（新版本后）。

---

## 七、关键证据锚点索引（本仓基线 `0b29d5f3`）

| 主题 | 证据 |
|---|---|
| 通道契约与端点 | `_Framework/WeChatChannels.Abstractions/IChannelConfigService.cs:29-65`；`ChannelDtos.cs:20-33`；`WeChatChannelConfigDto.cs:22-35`；`ChannelCatalogContracts.cs:17-25,41-46` |
| Alias 规则/不可变/唯一索引 | `_Framework/WeChatChannels/ChannelConfigService.cs:50,138,141-155,176-178,187-207,228-236`；`_Framework/WeChatChannels/WeChatChannelConfigEntity.cs:22-26,96-103` |
| 别名路由/默认选区 | `_Framework/Federation.Abstractions/IChannelRegistry.cs:21-46`；`_Framework/Federation.Abstractions/ChannelConfig.cs:27-34,48-52`；`_Framework/Federation/CompositeChannelRegistry.cs:88-97,105-120,144-197`；`_Framework/Federation/StaticChannelRegistry.cs:60-92,114-132`；`_Framework/Federation/FederationWebExtension.cs:107-115,357-377,580-642` |
| 停用运行时语义 | `_Framework/Federation/FederationWebExtension.cs:196-239,606-642`；`_Framework/Federation.WeChat/WeChatOauthChannel.cs:50-55,79-80`；`_Framework/Federation.WeChat/WeChatEventChannel.cs:86-103`；`_Framework/Federation/SsoChannelFactory.cs:48-66,89-93`；`_Framework/Federation/SsoLogin.cs:38-47,60-78` |
| 在用守卫/删除门禁 | `_Framework/WeChatChannels.Abstractions/IChannelUsageGuard.cs:14-23`；`_Framework/WeChatChannels/ChannelConfigService.cs:243-267`；`_Framework/WeChatOperations/WeChatOperationsChannelUsageGuard.cs:24-39`；`_Framework/Federation/FollowChannelUsageGuard.cs:25-35`；`_Framework/TrustCenter/AuthorizationCodeChannelUsageGuard.cs:25-33` |
| 运营写路径边界/状态 | `docs/WeChatOperations/微信公众号运营扩展-使用指南.md:249`；`_Framework/WeChatOperations/MenuService.cs:310-315,386-391`；`_Framework/WeChatOperations/WeChatOperationsStatusService.cs:75-91` |
| 连通性相关 | `_Framework/Federation.WeChat/WeChatApiClient.cs:42-114,120-132,309,319`；`_Framework/Federation.WeChat/WeChatFederationServiceCollectionExtensions.cs:43-51`；`_Framework/WeChatChannels/DbWeChatCredentialResolver.cs:52-105` |
| 凭证/审计/事件失效 | `_Framework/WeChatChannels/ChannelConfigService.cs:157-168,180-182,238,274-312`；`_Framework/Federation/ChannelConfigChangedHandler.cs:28-83`；`_Framework/WeChatOperations/MessageBusinessService.cs:144-151`；`docs/WeChatOperations/ADR/ADR-WeChatOperations-总开关单一权威与业务审计.md:35-37`；`_Framework/WeChatChannels/TKWF.Ext.WeChatChannels.csproj`（无 AuditLogging 依赖） |
| 权限贡献者先例 | `_Framework/AuditLogging/AuditLoggingPermissionDefinitionContributor.cs:10-33`；`_Framework/AuthCenter/AuthCenterPermissionDefinitionContributor.cs:11`；`_Framework/Permissions/PermissionExtensionInitializer.cs:42-60` |
| 版本/指南 | `docs/WeChatChannels/微信通道底座-使用指南.md:3,9-16,60-70,72-97,109,120-128,139`；git tag `WeChatChannels/v0.2.1`、`WeChatChannels.Abstractions/v0.3.0`（均 `91e9d596`）；部署 refs ProductVersion `0.2.2-preview.0.124+0b29d5f3` / `0.3.1-preview.0.124+0b29d5f3` |
| FR-29 边界 | `docs/WeChatChannels/微信通道底座-使用指南.md:120-128`；`docs/WeChatChannels/v0.1.1-微信通道底座扩展拆分-开发方案.md:13-16,85-104`；`_Framework/WeChatChannels/WeChatChannelRegistrySource.cs:34-37,69-143`；`_Framework/WeChatChannels/DbWeChatCredentialResolver.cs:52-72` |
| DMP 现状（只读核查） | `DMP-Lite.Platform.Web/Program.cs:408-445`；`DMP-Lite.Platform.Web/Components/Pages/WeChatChannels.razor.cs:164-183,222-224`；`DMP-Lite.Platform.Domain/PlatformDomainInitializer.cs:50,128`；`DMP-Lite.Platform.Domain/Services/PlatformPermissionDefinitions.cs:20-21,52-53`；`DMP-Lite.Merchant.Domain/DmpDomainInitializer.cs:70-71,110-113`；`DMP-Lite.Platform.Cli/Commands/ChannelCommand.cs:47` |

---

## 变更记录

| 日期 | 变更 |
|---|---|
| 2027-01-02 | 初版——扩展组对 DMP-Lite PC-5/FR-28 7 项逐项评估与回复（仅评估文档） |
| 2027-01-02 | 修订——按框架设计原则与本仓扩展模块最优方案重写新增/调整项结论：明确审计归扩展领域、预检 SPI 断代+结构化报告+消费方自实现守卫、连通性测试复用管理门面+平台库探测原语、默认通道消费方领域绑定、凭证/身份 fail-closed、权限定义归扩展、H2 直接退役手写端点；落 ADR 与 v0.3.0 开发方案立项 |
| 2027-01-02 | Oracle R1/R2 PASS WITH CONDITIONS 条件闭环（C-01~C-07）：补 ChannelId/AppId 冲突错误码；审计 `IsNoAuditActive`/事务/Commit 后发布事件/失败注入测试定案；探测上游 token 失效副作用披露；`User.GetService<WeChatApiClient>` 解析定案；口径反转重传（审计归扩展 + H2 直接退役取代旧版 `2b440543` 回执）；守卫异常传播与停用诊断例外入契约/指南 |
