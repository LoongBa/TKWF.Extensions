# ADR-WeChatChannels-FR28通道治理契约与领域归属

> **状态**：已定案并实施（随 `docs/WeChatChannels/v0.3.0-FR28通道治理契约补齐-开发方案.md` 实施；Oracle R1/R2 **PASS WITH CONDITIONS**，C-01~C-07 已闭环；`code-reviewer` 两轮条件闭环；审核报告 `docs/WeChatChannels/v0.3.0-FR28通道治理契约补齐-审核报告.md`；已打 6 个目标 tag（本地）并本地部署（未 push 远端、在线未发布））
> **日期**：2027-01-02｜**口径变更**：本 ADR 决策 5（业务审计归扩展领域）与决策 6（H2 直接退役手写端点不留包装）**取代 20270102 扩展组旧版评估回复（commit `2b440543`）相应口径**；已重传 DMP 主协调，DMP 批次 9j 通道 `PlatformBusinessAudit` 为过渡态、扩展 v0.3.0 交付后切换。
> **关联**：DMP-Lite `docs/_Archive/协同/20270102-转达-扩展组-FR28微信多通道对齐要点.md`；`docs/转达回复-DMP-Lite-FR28微信多通道对齐评估.md`；扩展原则 P1/P2/P3/P5/P7/P9/P11/P13/P14

---

## 目的与目标

为 PC-5/FR-28 微信多通道管理中**新增或需要调整**的部分确立唯一最优方案：通道底座契约只承载**通道领域自身的事实与治理能力**（别名口径、连通性探测、引用影响报告、凭证/身份校验、领域业务审计），消费方的业务编排/用途绑定留给消费方领域。读者 3 句话内明白：哪些进扩展契约、如何分层、为什么否决其他方案。

## 问题

当前 WeChatChannels 契约只覆盖通道 CRUD/查询 + 删除前在用守卫：
1. **别名口径两处措辞冲突**：`ChannelCatalogContracts` 写“仅展示/诊断，不用于寻址”，`Federation` 的 `ChannelConfig.Alias`/`IChannelRegistry.GetByAliasOrIdAsync` 却用于外部入口路由；管理面与外部面边界没有单一表述。
2. **连通性测试缺失**：`IChannelConfigService` 无测试方法；`Federation.WeChat` 有出站客户端但无受控探测原语；消费方直连会绕过权限/凭证安全/缓存语义。
3. **影响范围预检缺失**：`IChannelUsageGuard` 仅在物理删除时返回 `InUse + Reason`，无结构化引用项，也无查询门面；停用/改凭证前无法权威提示；`WeChatOperations` 出站菜单 API 未校验 `IsEnabled`，停用通道仍可对外调用；状态卡只看凭证不看启停。
4. **审计归属错位**：业务审计若由消费方端点层写，走门面直调（CLI/其他消费方）会漏审计；凭证空串语义与身份键可变性存在 fail-open/不一致。
5. **消费方重复声明权限**：扩展契约声明 `WeChatChannels.Query/Manage` 却无自身 `IPermissionDefinitionContributor`，每个消费方各自重复声明（双源漂移风险）。
6. **默认通道语义缺位**：若在通道实体加“默认标记”，单布尔跨用途（event/oauth/mfa）且与多通道 `CHANNEL_REQUIRED` 显式选区冲突。

## 使用场景

| 场景 | 适用决策 |
|---|---|
| 运营/平台在通道管理页查看/设置外部别名、拼对外回调 URL | 决策 1（别名双面口径） |
| 消费方配置某业务用途（登录/MFA/事件）使用的通道 | 决策 2（默认通道归消费方领域绑定） |
| 管理员在通道详情点击“连通性测试” | 决策 3（连通性契约与探测原语分层） |
| 管理员在停用/删除/改凭证前查看受影响引用（含商户引用） | 决策 4（结构化引用报告 + 守卫 SPI + 消费方自实现守卫） |
| 通道保存/删除/改凭证后的业务审计与凭证轮换 | 决策 5（领域审计 + 凭证/身份校验） |
| 权限定义、H2 手写端点收敛 | 决策 6（扩展自声明权限 + 扩展生成端点唯一权威） |
| FR-29 商户侧消费平台下发通道配置 | 不在本 ADR 范围（后续独立 ADR） |

**不适用边界**：不改变通道表平台级共享语义（DB-per-tenant 永久边界）；不新增商户级通道存储；不改变 Federation 多通道 `CHANNEL_REQUIRED` 守卫；不引入兼容/过渡双通道（内部测试期 P11）。

---

## 决策

### 决策 1：别名是“对外路由别名”，不是管理寻址键（单一权威口径）

- 外部联邦入口继续经 `IChannelRegistry.GetByAliasOrIdAsync` 先 alias 后 ChannelId 解析（Federation 已实现）；管理/运营面一律按 `ChannelId`/`Id` 寻址，本目录不按 alias 寻址。
- 修正 `WeChatChannelCatalogContracts` 与指南中“仅展示/诊断，不用于寻址”的冲突措辞为统一口径；Alias 保持全局唯一（DB 唯一索引）+ 创建时一次性设定 + 不可变/不可清空。
- 服务层增加 Alias 冲突预查（含同值更新放行），重复时抛结构化 `DomainException` `ErrorCode=CHANNEL_ALIAS_IN_USE`（DB 唯一索引仍为并发兜底）。
- **否决方案**：管理面也接受 alias 寻址（与 Federation 外部入口职责混淆、URL 暴露内部管理键）；允许修改/清空 alias（破坏外部 URL/微信回调配置稳定性）。

### 决策 2：默认通道是“消费方用途绑定”，不是通道实体字段

- 通道实体/DTO 不新增 `IsDefault`/默认用途字段/API；`IChannelRegistry.GetDefaultAsync`（单通道降级选区）不作为业务默认通道契约；WeChat 源不伪造 `IsDefault`。
- FR-28“默认通道”口径收窄为：消费方在其**领域配置**（如 DMP `PlatformSettings`，Domain 层而非表现层——P13）按业务用途显式保存默认 `ChannelId`，保存/启用前经扩展权威目录（`IWeChatChannelCatalogReader` / `ListChannelsAsync`）校验存在且启用，缺失/停用/能力不符一律 fail-closed 明确报错，不回退首项。
- **否决方案**：① 在通道表加单一 `IsDefault` 布尔——一位控多面（event/oauth/mfa），且与 Federation 多通道 `CHANNEL_REQUIRED` 显式选区冲突（P3/P5）；② 在扩展新增 `purpose→channelId` 映射表——用途是消费方业务语义（mfa 等非通道协议能力），扩展不感知且会形成无类型字符串注册表（P9）。

### 决策 3：连通性测试契约归属管理门面，探测原语归属平台库

- **契约**：`IChannelConfigService` 增加 `TestConnectivityAsync(long id, CancellationToken ct = default)`（同一通道聚合/同一生成控制器，不新开第二门面，不新增权限键，复用 `WeChatChannels.Manage`）；`[ApiExpose(RestRoute = "/wechat-channels/channels/{id}/connectivity-test", RestMethod = "POST", ExposeGraphQL = false)]`。
- **返回**：`WeChatChannelConnectivityResult(bool Success, string? ErrorCode, string? Message, int? UpstreamErrCode, long LatencyMs, DateTime CheckedAtUtc)`；错误码统一放 `WeChatChannelErrorCodes` 常量类（单源 P2/P14）；不返回 token/密钥/URL；Message 脱敏截断。
- **探测原语**：`Federation.WeChat.WeChatApiClient` 增加探测方法（`ProbeCredentialsAsync(appId, ct)`）：经同一 `IWeChatCredentialResolver`（DB 优先降级 Options，与运行时同源）取凭证明文，**不复用/不写入**生产 access_token 缓存（避免假成功与缓存污染），直连 `cgi-bin/token` 验证并丢弃 token，只回结构化结果（成功/错误码/耗时）。
- **超时/频控归领域 Options**（P13）：`TKWF:WeChatChannels` 新增 `ConnectivityTestTimeoutSeconds`（默认 5）与 `ConnectivityTestMinIntervalSeconds`（默认 2，按通道进程内节流，经 `IMemoryCache` 实现）；超时/节流/上游错误均映射稳定错误码；调用方取消透传不包装成上游错误。
- **行为**：允许对停用通道执行测试（诊断目的，不改变启停状态；停用阻断的是业务链路而非显式诊断；指南/适配通知必须保留该例外理由）；`id` 不存在抛 `DomainException` `CHANNEL_NOT_FOUND`；平台库未装配（`User.GetService<WeChatApiClient>()` 为 null）→ 抛 `DomainException` `WECHAT_CLIENT_NOT_CONFIGURED`（fail-closed）。
- **上游副作用披露（C-03 / P2-3 订正）**：`cgi-bin/token` 成功会签发新 access_token 并使微信侧旧 token 失效（约 5 分钟宽限）。**仅 `SendTemplateMessageAsync`（模板消息）遇 40001/42001 自动清缓存重试一次**；菜单发布/拉取/删除、OAuth 等直接使用本地缓存 token 的出站调用在本地缓存过期（提前 5 分钟刷新，最长约 2 小时）前可能持续返回 `40001/42001`，需重试/清缓存/重启进程或等待过期。这是标准 token 探测的已知代价（不引入 `stable_token` 第二套协议）；指南/适配通知/管理页提示必须如实披露该影响（不得写“短暂失效一次”）；`Microsoft.Extensions.Http` 默认 Information 日志会记录含 secret query 的 URL（既有 `GetAccessTokenAsync` 同模式），生产建议置 Warning 或过滤。
- **否决方案**：新开 `IWeChatChannelConnectivityService` 独立门面（新增控制器与权限面、无领域收益）；DMP 直用 `WeChatApiClient`（依赖平台库具体类、绕过权限/凭证安全）；复用 `GetAccessTokenAsync` 缓存路径（缓存假成功/污染生产缓存）。

### 决策 4：影响范围预检 = 结构化守卫 SPI + 管理门面查询；停用/出站 fail-closed

- **守卫 SPI 断代升级**（内部测试期 P11）：`IChannelUsageGuard.CheckAsync(channelId, ct)` 返回 `ChannelUsageReport(IReadOnlyList<ChannelUsageItem> Items)`（`InUse` 为派生属性 `Items.Count > 0`，单一事实源）；`ChannelUsageItem(string Domain, string Category, long Count, string Reason)`；空/空白 channelId 返回空报告；删除 `ChannelUsageCheck`（无兼容壳）。
- **门面查询**：`IChannelConfigService.GetUsageAsync(long id, ct)` 返回 `Task<ChannelUsageReport?>`（不存在 null，与查询语义一致；非 null 时聚合全部注册守卫）；REST `GET /api/wechat-channels/channels/{id}/usage`（`WeChatChannels.Query`、`ExposeGraphQL=false`）。
- **删除门禁同源**：`DeleteChannelAsync` 复用 `GetUsageAsync`/聚合报告，任一 `Items` 非空即抛 `DomainException` `CHANNEL_IN_USE`（消息含各条 `Reason`）——预检与删除判定同函数，消除双源。
- **三域守卫实现升级**（各自返回结构化计数项，量用 DataService 聚合原语）：
  - WeChatOperations：`ReplyRule` / `MenuSnapshot`（`MenuJson` 非空）/ `GatewayRouteRule` / `DownstreamEndpoint`；
  - Federation：`FollowEvent` / `FollowState`；
  - TrustCenter：`AuthorizationCode`（任意行保守拦截）。
- **商户维度影响**：由持有商户数据的一方（DMP 平台域）实现 `IChannelUsageGuard` 报告其商户引用（`Domain="DmpPlatform"` 等自有分类），经同一 `GetUsageAsync` 聚合；扩展不查询/不感知商户表，不承诺跨库；DMP 不得直接 `User.Use<IChannelUsageGuard>()` 当聚合查询（SPI 是数据属主侧实现，消费查询走门面）。
- **停用与出站语义收口**：
  - 事件/OAuth 运行时停用阻断维持现状（事件非验证请求 200 空 + S3 日志、URL 验证 403；OAuth 403 `CHANNEL_DISABLED`；单活跃通道降级/多活跃 `CHANNEL_REQUIRED`）。
  - `WeChatOperations` 出站菜单 API（`MenuService` 发布/删除/拉取当前菜单）在调用微信前检查 `cfg.IsEnabled`，停用抛 `DomainException` `ErrorCode=CHANNEL_DISABLED`（fail-closed，不发起出站）；运营本地配置写路径（规则/素材/菜单草稿/网关配置）维持 E3 边界不硬校验存在/启用（允许预配置，不产生外部副作用）。
  - `WeChatOperationsStatusService` 连接状态口径：`Connected = channel is not null && channel.IsEnabled && channel.HasCredentials`；停用详情 `ConnectedDetail="channel disabled"`（区分无配置/缺凭证/停用）。
- **边界**：`IChannelUsageGuard` best-effort 非原子（检查-删除并发窗口）保持显式边界；菜单版本/日志/幂等键仍不计入（避免永不可删）；守卫聚合异常**直接传播**（不吞不降级不重试，调用方按“检查失败=操作失败”处理），契约注释与指南注明。
- **否决方案**：新建独立 `IChannelImpactService` 与守卫 SPI 双轨（双源）；在扩展内查询各域表/商户表（违反领域自治与 DB-per-tenant 边界）；把守卫当消费查询 API 直接暴露（实现 internal/集合语义、非权限面）。

### 决策 5：业务审计归通道领域（可选依赖），凭证/身份校验 fail-closed

- **领域审计**：`WeChatChannels` 主包引用 `AuditLogging.Abstractions`（普通 ProjectReference，不引主包、不加硬 `[TKWFExtensionDependency]`，可选消费，沿用 WeChatOperations 先例）；在 `ChannelConfigService` 的 Create/Update（含启停/凭证轮换）/Delete 写路径，经 `User.GetOptionalService<IBusinessAuditWriterAvailability>()` 判定后 `User.Use<IBusinessAuditWriter>().SaveStrictAsync(...)`。
  - 写路径与审计放在同一 `ITransactionManager` 事务：审计写前尊重 `User.IsNoAuditActive` 跳过标记（框架 NoAudit 约定，对齐 WeChatOperations 先例）；装配时审计严格失败 → 不 Commit 回滚通道变更并抛出（P7 不静默）；`ChannelConfigChanged` 仅在 `scope.CommitAsync` 成功后发布（审计回滚不失效缓存）；AuditLogging 未装配 → 跳过审计 + Warning 日志，写操作正常（可选能力，显式声明）。
  - 审计条目：`Target("WeChatChannels.Channel", channelId)`；`ActionType` 用 `AuditActionType` 常量（Created/Updated/Deleted）；`Before/After` 仅脱敏投影（DisplayName/Remark/IsEnabled/ChannelType/ChannelForm/Verification/Alias/字段是否变更），**绝不含 AppSecret/Token/EncodingAESKey 明文、密文、access_token**。
  - 消费方端点/包装层不再为通道变更重复写业务审计（除非消费方自有业务事实）；CLI/门面直调自动覆盖。
- **凭证与冲突语义（fail-closed，C-01）**：
  - 新建：非 null 空白字符串一律拒绝（`CHANNEL_CREDENTIAL_INVALID`）；未传/null = 未配置空密文。
  - 更新：`null` = 保持既有密文；非空白字符串 = 加密覆盖（轮换）；非 null 空白字符串 = 拒绝 `CHANNEL_CREDENTIAL_INVALID`（消除“密文非空但解密为空、HasCredentials=true 却出站失败”的不一致）；**不支持清空**（无显式清空需求；清空语义不引入以保持 `null` 单义）。
  - 冲突预查（分条件查 ChannelId/AppId/Alias，同值更新放行）：ChannelId 冲突 → `DomainException CHANNEL_ID_IN_USE`；AppId 冲突 → `DomainException CHANNEL_APPID_IN_USE`；Alias 冲突 → `DomainException CHANNEL_ALIAS_IN_USE`；**取代现行非结构化 `InvalidOperationException`**；错误码统一 `WeChatChannelErrorCodes` 常量。
- **身份键不可变**：更新时若请求 `ChannelId` 与库中不同 → `CHANNEL_ID_IMMUTABLE`；`AppId` 不同 → `CHANNEL_APPID_IMMUTABLE`（实体注释均定义为不变键/解析键；对齐 Alias 不可变守卫）。
- **否决方案**：消费方端点层审计（CLI/其他消费方漏审计、每消费方重复实现）；把清空塞进 `null`（双义）；允许空串覆盖为空密文（fail-open/口径不一致）；允许改 ChannelId/AppId（外部回调/凭证据点漂移）；保留 `InvalidOperationException` 非结构化冲突。

### 决策 6：权限定义归扩展、REST 唯一权威归扩展生成端点（H2 收敛）

- `WeChatChannels` 主包新增 `WeChatChannelsPermissionDefinitionContributor : IPermissionDefinitionContributor`，声明 `WeChatChannels.Query`（查询微信通道配置）/`WeChatChannels.Manage`（管理微信通道配置）——权限键单源在扩展（P2）；消费方（DMP Platform/Merchant）删除各自重复定义，避免重复定义异常。
- REST 唯一权威 = 扩展 `[ApiExpose]` → 消费方 SG2 生成的 `/api/wechat-channels/channels*`（含新增 `/{id}/usage`、`/{id}/connectivity-test`）；DMP 直接退役 `POST /api/admin/wechat-channels`（不留迁移期包装、不双写——P2/P11）；若消费方需要按 ChannelId upsert 等编排，放在消费方领域服务内调用门面，不新增重复 REST。
- 版本差异：tag 0.2.1/0.3.0 与部署 preview 0.2.2-preview/0.3.1-preview 无契约差异；本 ADR 对应新版本线（开发方案分配）。

### 决策 7：FR-29 不在本 ADR 范围

- 商户侧消费平台下发通道配置涉及跨库/跨宿主分发、凭证安全、租户映射与平台/商户边界，另立独立方案 + ADR + Oracle 评审（建议 R2）；不得以跨库直连或商户库复制凭证绕行。

---

## 影响面

| 面 | 影响 |
|---|---|
| 对外契约 | `WeChatChannels.Abstractions` 破坏性变更：`IChannelUsageGuard` 返回类型改 `ChannelUsageReport`、删除 `ChannelUsageCheck`；`IChannelConfigService` 新增 2 方法；新增 `WeChatChannelConnectivityResult`/`ChannelUsageReport`/`ChannelUsageItem`/`WeChatChannelErrorCodes`（含 `CHANNEL_ID_IN_USE`/`CHANNEL_APPID_IN_USE`/`CHANNEL_ALIAS_IN_USE` 等）。`Federation.WeChat` 新增 `WeChatApiClient.ProbeCredentialsAsync`（加性）。需适配通知（头部显式取代 20270102 旧回执第⑤/⑥项口径） |
| 生成物 | 消费方重编后 SG2 生成控制器新增 2 端点（usage/connectivity-test）；无新实体/SG 结构变更；`WeChatChannels` 新增权限贡献者由 SG1 发现 |
| 配置/接线 | `TKWF:WeChatChannels` 新增 `ConnectivityTestTimeoutSeconds`/`ConnectivityTestMinIntervalSeconds`（领域 Options，可选默认值）；消费方删除重复权限定义；`WeChatChannels` 新增可选 `AuditLogging.Abstractions` 引用（主包自动传递引用，不要求消费方启用 AuditLogging） |
| 数据迁移 | 无表结构变更；旧行 `Alias`/凭证/身份不变更；`WeChatChannels` 不新增实体列 |
| 联动包 | `Federation` / `TrustCenter` / `WeChatOperations` 守卫实现签名适配 + 依赖 MinVersion 提升；`WeChatOperations` 出站菜单停用校验 + 状态口径 |

## 变更记录

| 日期 | 变更 |
|---|---|
| 2027-01-02 | 实施收口——code-reviewer 两轮条件闭环（P1 探测脱敏、P2 节流/依赖 MinVersion/上游副作用披露订正/真实 AuditLogging+Recording 事务约定、P3 N-1~N-7）；审核报告与台账落盘；L0/L1/L2/门禁全绿（健康自检 P0/P1=0、P2 HK-E5×6 为 tag 前预期；未打 tag） |
| 2027-01-02 | Oracle R1/R2 PASS WITH CONDITIONS 条件闭环（C-01~C-07）：补 ChannelId/AppId 冲突错误码；审计 `IsNoAuditActive`/事务/Commit 后派发事件/失败注入测试定案；探测上游 token 失效副作用披露；`User.GetService<WeChatApiClient>` 解析定案；口径反转重传标注（取代旧回执）；守卫异常传播与停用诊断例外入契约/指南 |
