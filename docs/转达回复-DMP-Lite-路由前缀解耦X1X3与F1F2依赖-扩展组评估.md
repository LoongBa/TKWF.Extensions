# 转达回复：DMP-Lite 路由前缀解耦（X1–X3）与框架 F1/F2 依赖评估

> **日期**：2026-12-27｜**发起**：TKWF 扩展模块组｜**对象**：DMP-Lite（文字回复，不设回执门禁；反馈自愿）
> **依据**：DMP-Lite 路由前缀解耦协调申请（X1–X3 + 与框架 F1/F2 的依赖顺序）；本仓代码/文档/测试现状实读（证据锚点见正文）
> **总体结论**：**方向同意**——业务 REST 与协议/对外回调按「两个面」解耦：业务 REST 跟随单一根（`TKWF:Api:RestBasePath`），协议/对外回调面锚定宿主根（模块前缀）。**但 X1 必须等框架 F2、X2 必须等框架 F1，扩展侧在框架前置落地前不做任何代码改动**；X3 随 F1/F2 与 X1/X2 实际交付同步。**X2 扩展侧核查确认：无任何裸根 `/wechat-ops/*` 依赖**（仅两处指南措辞歧义，纳入 X3 修订）。`AuthCenter.BlacklistCleanup` 启动 Warning 已由 DMP 一级配置关闭，**扩展侧无动作**。
> **交付更新（2026-12-27，见 §五）**：框架 **v4.10.211 / ADR174** 已交付 F1（`UseRest()` 去路径化 + `TKWF:Api:RestBasePath` 唯一全局根）与 F2（`IProtocolEndpointBuilder.OnHostRoot()`）；扩展侧 X1/X2/X3 已同批实际落地，详见 `docs/适配通知/v4.10.211-适配通知.md` 与 `docs/横向治理/v4.10.211-REST单根与协议端点宿主根适配-开发方案.md`。

---

## 一、依赖顺序（硬性）

| 项 | 依赖前置 | 当前状态 | 扩展组动作 |
|---|---|---|---|
| **X1** Federation 对外回调挂载 = 宿主根 + 模块前缀（`/feberation/*`），与 `TKWF:Api:RestBasePath` 解耦 | **依赖框架 F2**（协议通道独立根/宿主根锚定能力） | **阻塞**——框架现状无独立通道，扩展侧仅能决定相对模板，不能决定组根 | F2 落地后按新契约立项 X1（开发方案 + Oracle 评审 → 代码/测试/文档） |
| **X2** WeChatOperations 业务 REST 归 `/api/wechat-ops/*`（跟随业务 REST 单根） | **依赖框架 F1**（业务 REST 单根） | **扩展侧零代码改动**；只待 F1 落地 + DMP 移除双根豁免 | F1 落地后验证 39 端点落 `/api/wechat-ops/*`；文档歧义随 X3 修订 |
| **X3** 指南/README/XML 注释/适配通知口径同步：区分「业务 REST 模块根（跟随 `TKWF:Api:RestBasePath`）」与「协议/对外回调面根（宿主根锚定）」 | 依赖 **F1/F2 落地 + X1/X2 实际交付** | 待前置落地后同批 | 更新指南/README/注释 + 适配通知 + 文字通知（不提前宣称已交付） |
| AuthCenter.BlacklistCleanup 启动 Warning | DMP 已在一级配置关闭（`AuthCenterExtensionInitializer.cs:96-97`） | **无扩展动作** | — |

### 1.1 X1 为何必须等 F2（根因定位）

- 框架端点组前缀当前是**单一组、双通道共用**：
  - `../_TKWF/_Domain.Infrastructure/Web/Extensions/DefaultExtensionEndpointRegistry.cs:233-249` `GetOrCreateGroup(Assembly)`：组路径 = `TKWF:Api:RestBasePath` + 模块前缀；`MapGenerated` 与协议通道共用同一组。
  - `../_TKWF/_Domain.Infrastructure/Web/Hosting/WebExtensionBuilder.cs:38-44`：`DeclareEndpoints`（业务 REST）与 `DeclareProtocolEndpoints`（协议端点）都从同一个 `GetOrCreateGroup` 取组。
- 扩展侧经窄接口 `IProtocolEndpointBuilder` 声明路由模板，**看不到也不允许操作原始组根**（`DefaultProtocolEndpointBuilder.cs:1-19`）。因此「业务 REST 走 `/api`、Federation 协议回调走宿主根 `/feberation`」必须在框架侧拆出协议通道根能力（F2），扩展无法以局部配置/绕过实现；也不采用 `RestBasePath=""` 双根豁免（该豁免同时把业务 REST 拉回裸根，正是本次要解耦的问题）。
- 扩展侧现有 Federation 处理逻辑**已经对挂载根变化具备适应性**，F2 落地后主要是契约/测试/文档收口：
  - `mountPrefix` 从当前请求路径推导（`_Framework/Federation/FederationWebExtension.cs:343-348`），请求路径为 `{mount}/authorize/start` → 去尾段即真实挂载前缀。
  - 回调端点 `redirect_uri` 取当前请求完整 URL（`FederationWebExtension.cs:393-419`），`authorize/start` 注入的 `CallbackBaseUrl` 与回调 URL 同源（`FederationWebExtension.cs:376`）。
  - 事件推送 `base_url` 取 scheme/host（`FederationWebExtension.cs:253`），不依赖业务 REST 根。

### 1.2 X1 需一并对齐的 `RoutePrefix` 口径（现状提醒）

> 申请表述「`FederationEndpointOptions.RoutePrefix` remains the link-assembly prefix」与当前代码实际有偏差，请在 F2/X1 方案中一并定案：

- **链接组装实际读取的是 `FederationEventReplyOptions.RoutePrefix`**（`TKWF:Federation:EventReply:RoutePrefix`，默认 `/feberation`）：
  - `_Framework/Federation/LoginEntryService.cs:140,241`
  - `_Framework/Federation/EventReplyHandlerBase.cs:46-47,128-132`
  - `_Framework/Federation/FederationEventReplyOptions.cs:26-27`
- **`FederationEndpointOptions.RoutePrefix`**（`TKWF:Federation:Web:RoutePrefix`，默认 `/feberation`，`FederationEndpointOptions.cs:24`）在当前扩展源码中**没有挂载或链接组装消费点**（仅配置绑定/文档出现）；真正挂载由框架 Module 前缀模型决定。
- 建议（待 F2 契约确认）：链接组装保留**单一事实源**（`FederationEventReplyOptions.RoutePrefix`），`FederationEndpointOptions.RoutePrefix` 在断代窗口按最优设计移除或改名为非挂载语义，避免双源误配；同步修订 `_Framework/Federation/README.md:132`、`ISsoSubAppBridge.cs:49` 等仍按旧公式/双源描述的注释。

### 1.3 X2 为何必须等 F1

- 当前 DMP 为同时保住 `/feberation/*` 与 `/api/wechat-ops/*`，采用双根豁免：`UseRest("/api")` + `TKWF:Api:RestBasePath=""`（`DMP-Lite.Merchant.WebApi/Program.cs:157`、`DMP-Lite.Merchant.WebApi/appsettings.json:211`；`DMP-Lite.Platform.Web/Program.cs:160`、`DMP-Lite.Platform.Web/appsettings.json:25`）。该配置下业务 REST 组根会被空串跳过第一级，WeChatOperations 模块实际落 `/wechat-ops/*`。
- 只有框架 F1 提供业务 REST 单根后，DMP 才能移除 `RestBasePath=""` 豁免而保持/落位 `/api/wechat-ops/*`；扩展侧在 F1 前不新增任何兼容或绕行配置。

---

## 二、X2 扩展侧核查结论（确认无裸根依赖）

**结论**：扩展仓内**无任何代码、测试、文档把 `/wechat-ops/*` 当挂载根消费**；既有测试与文档均以 `/api/wechat-ops/*` 为生效路径。仅有使用指南两处口径措辞易被误读，列入 X3 修订，不构成依赖。

### 2.1 扩展侧证据

| 项 | 位置 | 事实 |
|---|---|---|
| 模块声明 | `_Framework/WeChatOperations/Properties/AssemblyInfo.cs:6` | `[assembly: ExtensionModule("WeChatOperations", "wechat-ops")]`——仅为框架组根拼接的模块前缀，不是裸根挂载 |
| 端点装配 | `_Framework/WeChatOperations/WeChatOperationsWebExtension.cs:13-16,32-43` | 10 个门面 `MapGenerated<T>()`；XML 注释明确组路径 = `TKWF:Api:RestBasePath` 缺省 `/api` + 模块前缀 = `/api/wechat-ops` |
| 测试宿主 | `_Tests/Extension.WeChatOperations.Tests/WeChatOperationsEndpointHost.cs:36,101-102` | `RestBasePath = "/api/wechat-ops"`，测试 URL 统一由 `Url(route)` 拼接；未覆写 `TKWF:Api:RestBasePath` |
| README/指南 | `_Framework/WeChatOperations/README.md:84,130,164`；`docs/WeChatOperations/微信公众号运营扩展-使用指南.md:245,246,261,386,394,475` | 端点、权限、版本记录均描述为 `/api/wechat-ops/*`（39 端点） |
| 全仓检索 | 正则 `(?<!/api)/wechat-ops`（排除 bin/obj/.git） | 仅命中模块前缀声明/注释、`docs/v1.2.0-端点契约化与路径所有权-开发方案.md:55` 的模块前缀示例、`v0.1.1-微信通道底座扩展拆分-开发方案.md:135` 等历史方案，以及下方两处指南歧义；无代码/测试裸根挂载 |

### 2.2 需 X3 修订的歧义措辞（非依赖）

- `docs/WeChatOperations/微信公众号运营扩展-使用指南.md:107`：`REST 契约相对路径 /wechat-ops/*（生效 = 宿主 basePath 默认 /api + 契约路径；生成端点 [ApiExpose(RestRoute)] 单一事实源）`——建议改为「契约 `RestRoute` 已去模块前缀，生效 = **业务 REST 单根**（F1 后固定 `/api`）+ 模块前缀 `wechat-ops` + `RestRoute`」。
- `docs/WeChatOperations/微信公众号运营扩展-使用指南.md:394`：表头「路径（生效示例：basePath `/api` + `/wechat-ops/*`）」——建议直接标生效示例 `/api/wechat-ops/*`，避免相对路径被读成裸根。

### 2.3 DMP-Lite 侧待清理产物（不在扩展仓，随 F1/X2 由 DMP 适配）

> 以下为 DMP 仓内现状，仅作核查回传，非扩展侧依赖；请 DMP 在 F1 落地后同步清理，避免旧产物误导：

- 双根豁免配置/代码：`DMP-Lite.Merchant.WebApi/appsettings.json:211` 与 `DMP-Lite.Platform.Web/appsettings.json:25` 的 `"RestBasePath": ""`；`DMP-Lite.Merchant.WebApi/Program.cs:157` 与 `DMP-Lite.Platform.Web/Program.cs:160` 的 `UseRest("/api")`。
- 过时注释：`DMP-Lite.Merchant.WebApi/Program.cs:122`（「RestBasePath 空串 + ExtensionModule wechat-ops = `/wechat-ops/*`」）。
- 过期生成物：`DMP-Lite.Merchant.WebApi/schema.json` 仍有 17 处 `/wechat-ops/*` 路径（如 `:127,193,225,264,332,408,465,519,586,618,696,730,794,828,847,869,917`），F1 适配后应重生成。
- AdminUI 注释引用：`Pages/Wechat/MenuManage.razor.cs:15`、`Pages/Wechat/MaterialLibrary.razor.cs:37,58` 等注释仍写 `/wechat-ops/...`（仅注释，可随适配顺带对齐）。
- 内部记录：`DMP-Lite/docs/02-迭代开发/变更记录.md:16`、`任务看板.md:105` 记录了双根豁免及最优设计建议，F1 闭环后请更新状态。

---

## 三、X1/X3 落地范围与验收（F1/F2 之后）

### 3.1 X1（待 F2 契约）

- 目标行为：Federation 协议端点挂载在**宿主根 + 模块前缀**（默认 `/feberation/*`），不受 `TKWF:Api:RestBasePath`（缺省 `/api` 或其它值）影响；外部回调 URL 稳定性由扩展侧承诺（微信后台既有服务器 URL、Platform.Web 代理 `/feberation/*`、`EventReply:RoutePrefix=/feberation` 均不变）。
- 代码/测试范围（以 F2 实际 API 为准）：
  - 接入 F2 协议通道组根能力；保留并复核请求路径推导 `mountPrefix`（`FederationWebExtension.cs:343-348,376`）与回调 `redirect_uri` 注入（`:393-419`）。
  - `RoutePrefix` 语义收口（见 §1.2）：`FederationEventReplyOptions.RoutePrefix` 作为链接组装单一事实源；`FederationEndpointOptions.RoutePrefix` 去留随 F2 方案定案。
  - 测试更新：`_Tests/Extension.Federation.Tests/FederationWebExtensionTests.cs:31`（`/api/feberation` 常量及相关用例/注释）、`FederationEndpointHost.cs:103`（`ExcludedPathPrefixes`）、`Extension.Federation.QQ.Tests/QqOauthChannelTests.cs:87-89`、`Extension.Federation.Oidc.Tests/OidcConfiguredChannelTests.cs:219`（注入回调 URL）等改为宿主根模块前缀；`LoginEntryServiceTests.cs` 的 `/feberation/...` 链接断言应保持通过（证明链接前缀未被业务 REST 根污染）。
  - 文档：`docs/Federation/联邦互联-使用指南.md:153-155,827`（删去双根豁免迁移指引，改为新双面模型）、`_Framework/Federation/README.md:39,132,203,219`、相关 XML 注释；`docs/Federation/Federation路由前缀变化-适配决策记录.md` 保留历史并注明新语义。
- 流程：设计级改动 → 先出开发方案 + Oracle 评审（加载 `tkwf-ext-design-principles`）→ 实现 + 测试 → `code-reviewer` 审核 → 审核报告。

### 3.2 X3（随 F1/F2 + X1/X2 同步）

- 文档统一口径：**业务 REST 模块根** = 业务 REST 单根（`TKWF:Api:RestBasePath`，F1 后缺省/固定 `/api`）+ 模块前缀；**协议/对外回调面根** = 宿主根 + 模块前缀（F2/X1）。
- 修订清单：本文 §2.2 两处微信运营指南歧义；`docs/WeChatOperations/微信公众号运营扩展-使用指南.md` 全篇 `/api/wechat-ops/*` 表述统一；`docs/Federation/联邦互联-使用指南.md`、`_Framework/Federation/README.md`、`_Framework/WeChatOperations/README.md`、`docs/WeChatChannels/微信通道底座-使用指南.md:97` 相关路径示例；相关实体/门面 XML 注释中「组路径 = RestBasePath + 模块前缀」泛化表述。
- 适配通知：按实际扩展版本写 `docs/适配通知/v{版本}-Federation-WeChatOperations-业务REST单根与对外回调宿主根解耦-适配通知.md`（含消费方必做/扩展组自查分节、反馈入口）；发出文字通知给 DMP-Lite。扩展清单若触发版本/能力变化，按纪律更新 `_Framework/{Ext}/extension.manifest.json` 并跑 `gen-versions.ps1` + `gen-catalog.ps1 -Check`。未交付前不发布预告式适配通知、不声称已就绪。

---

## 四、当前边界与下一步

- **当前不修改任何代码/配置/测试**，不触碰 `../_TKWF` 框架源；本轮仅落本评估回复文档。
- 前置依赖：框架组交付 **F1（业务 REST 单根）**、**F2（协议通道宿主根锚定）**；扩展组在收到 F1/F2 契约后分别立项 X1/X2，随后 X3 文档与适配通知同批收口。
- `AuthCenter.BlacklistCleanup` 启动 Warning 已由 DMP 一级配置关闭，扩展侧无需改动。
- 反馈入口（自愿，非回执门禁）：若 F1/F2 落地后出现阻塞、契约不符或新增边界/技术债，欢迎回复版本与复现现象；全部顺利无需专门回复。

## 五、交付闭环更新（2026-12-27，F1/F2 = 框架 v4.10.211 / ADR174）

| 项 | 实际交付 | 证据锚点 |
|---|---|---|
| **F1 + F2** | 框架 `UseRest()` 去路径化、`TKWF:Api:RestBasePath` 唯一全局根（缺省 `/api`、显式 `""` 空根）；新增 `IProtocolEndpointBuilder.OnHostRoot()`（新作用域 builder、不突变接收者、宿主根固定不可配置）；清单 v2 | `../_TKWF/docs/02-迭代开发/V4/v4.10.211-适配通知.md`；`../_TKWF/_Domain.Infrastructure/Web/Extensions/IProtocolEndpointBuilder.cs` |
| **X1（已交付）** | Federation 全部 `DeclareProtocolEndpoints` 迁 `OnHostRoot()` → `/feberation/*`；`DefaultPrefix` 恒为 `feberation`；测试常量/排除前缀/QQ·OIDC 注入 URL 同步；微信后台回调 URL 不变 | `_Framework/Federation/FederationWebExtension.cs`、`_Tests/Extension.Federation.Tests/FederationWebExtensionTests.cs`、`FederationEndpointHost.cs`、`QqOauthChannelTests.cs`、`OidcConfiguredChannelTests.cs` |
| **X2（扩展侧零代码，已验证）** | `WeChatOperations` 39 生成端点纯业务 REST，跟随唯一全局根 `/api/wechat-ops/*`；12 个受影响项目定向测试全绿（含 WeChatOperations 275 / 0 失败） | `_Framework/WeChatOperations/WeChatOperationsWebExtension.cs`、`docs/适配通知/v4.10.211-适配通知.md` §三 |
| **X3（已交付）** | §2.2 两处指南歧义及两面口径同步修订；`docs/适配通知/v4.10.211-适配通知.md` 已落地（含消费方必做/自查、反馈入口、状态行） | `docs/WeChatOperations/微信公众号运营扩展-使用指南.md`、`docs/Federation/联邦互联-使用指南.md`、`_Framework/{AuthCenter,Federation}/README.md`、`docs/AuthCenter/*使用指南.md` |
| **X1 §1.2 双旋钮** | `FederationEndpointOptions.RoutePrefix`（无生产消费方）与 `FederationEventReplyOptions.RoutePrefix`（真实链接组装）的收敛仍为独立决策项，本批不改代码、已在现行指南注明挂载单一真源 | `docs/Federation/联邦互联-使用指南.md` 配置分层表、`_Framework/Federation/README.md` 配置注释 |

> 流程合规：设计级改动已按纪律先出开发方案并经 Oracle（L2 / `tkwf-ext-design-principles`）评审后实施，代码审核与审核报告见方案与台账闭环；本批仅提供文字通知，不设回执门禁、不索要回执。DMP 侧待办（改 `opt.UseRest();`、删 `RestBasePath=""`、重生成 `schema.json`、设 `restDiagnosticPrefix: "/api"`）见 `docs/适配通知/v4.10.211-适配通知.md` §二。

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-27 | 初版——X1–X3 评估 + 与 F1/F2 依赖顺序 + X2 扩展侧零裸根依赖核查 + DMP 侧旧产物提示 |
| 2026-12-27 | 交付闭环更新——F1/F2（v4.10.211 / ADR174）落地后 X1/X2/X3 实际交付同步与证据锚点（§五） |
