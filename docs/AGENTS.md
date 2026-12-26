# AGENTS 路由指南

> 本文档是 Agent 的**路由导航**。遇到以下问题时，去读对应文档。
> **开发规则（必读）**：仓库根 [`Agents_TKWF_Ext.md`](../Agents_TKWF_Ext.md)（OpenCode 经 `opencode.json` instructions 自动注入）——本文件仅做问题→文档的路由，不自持规则。

---

## 项目总览

- 仓库：TKWF.Extensions — TKWF 业务扩展包仓库
- 定位：`TKWF.Ext.*` 扩展（Tagging/Permissions/Navigation 等）独立开发、独立版本，不进入主框架 slnx
- 主框架：`../_TKWF/`（TKW.Framework，经 **PackageReference** 引用主框架**发布的 NuGet 包**（CPM 集中 `Directory.Packages.props`；本地联调为 DLL 模式 `UseLocalFw=true` 引用部署根 `build\refs\`）——2026-09-15 迁移，独立于主框架源码构建）
- 扩展进度：主框架私有 `../_TKWF/docs/03_扩展模块/任务看板.md`（扩展迭代/跟踪不公开；公开仓库存代码/指南/**设计文档**）
- 本仓库文档：`docs/`（设计文档/指南/模板/规则）
- 设计思路与 ABP 兼容策略：`docs/扩展模块设计思路与ABP兼容策略.md`（公开——最优设计为默认，兼容 ABP 为特殊需求）

---

## 路由表

| 遇到问题 | 去读 |
|---------|------|
| 目录怎么组织？版本怎么管理？跨仓库引用？ | `docs/目录结构与版本管理规则.md` |
| 扩展路线图、跟踪执行状态？ | 主框架私有 `../_TKWF/docs/03_扩展模块/任务看板.md` |
| 设计思路 / ABP 兼容策略？ | `docs/扩展模块设计思路与ABP兼容策略.md` |
| 扩展机制基座（TKWFExtension/三钩子/扩展包发现）？ | 主框架 `_TKWF/docs/D17-*.md` + `ADR37-39` |
| 扩展机制设计原理 / 复核清单 / 门控矩阵 / 反例库？ | `docs/扩展模块机制-设计原理与审核经验.md`（P1–P13 唯一权威） |
| 设计/评审扩展（方案评审、设计复审、断代裁定、ADR 论证）？ | **`tkwf-ext-design-principles` skill**（执行协议：阶段确认→三问→冲突序→P1–P13 对表）+ `docs/扩展模块机制-设计原理与审核经验.md`（定义） |
| 数据访问红线 / Store 处置 / 新增数据访问形态判别？ | `docs/数据访问红线与Store治理.md`（判据三问 + 四类台账 + HK-A5 豁免） |
| 配置分层纪律 / 业务决策配置归属（领域 vs Web）？ | `docs/扩展模块机制-设计原理与审核经验.md` §2 **P13**；盘点与判据 `docs/配置分层收敛-评估与清单.md`；整改 `docs/配置分层收敛-立项修复方案.md`；消费方 `docs/适配通知/配置分层收敛-适配通知.md` |
| 扩展通用接入/启用/接线（消费方视角、公共内容单一事实源）？ | `docs/扩展模块通用指南.md` |
| 某个扩展怎么用？ | `_Framework/{扩展名}/README.md`（技术规范）；`docs/{扩展名}/`（使用指南） |
| 消费方接入认证方式（选型/密码/短信/外部 IdP/MFA 组合）？ | `docs/AuthCenter/消费方认证方式接入-使用指南.md`（决策总纲）——细分再指向 `认证中心-使用指南.md`（平台能力）/ `H5应用登录对接-使用指南.md`（四通道+IdentitySession）/ `docs/MFA/`（第二因素）/ `docs/SmsCode/`（短信+CAPTCHA） |
| 有哪些扩展/选哪个扩展/检查新版本/升级适配？ | **机器可读目录 `catalog/v1/`**（`index.json`/`extensions/{id}.json`/`llms.txt`，由 `build/gen-catalog.ps1` 生成）+ 一行命令 `build/tkwf-ext.ps1 list\|search\|show\|check\|plan` + skill `tkwf-extensions-catalog`；设计见 `docs/v0.5.0-扩展目录与适配清单-开发方案.md` |
| 架构决策记录（为什么选 X 不选 Y）？ | `docs/{扩展名}/ADR/`（新，公开）；主框架私有 `../_TKWF/docs/03_扩展模块/{扩展名}/ADR/`（历史） |
| 文档模板？ | `docs/模板/` |
| 讨论中未定稿？ | `docs/草稿/` |
| 扩展测试事务约定（SQLite 物理事务边界 / Noop 限制 / PG 测试容器评估）？ | `docs/测试约定-SQLite物理事务与Noop限制.md` |
| 评审开发方案？ | **Oracle**（须加载 `tkwf-ext-design-principles`：R1 求最优 / R2 合规复审；Momus 仅评审 `.sisyphus/plans/` 目录工作计划，不评审 TKWF 开发方案）；评审分级 0 免评审 / 1 一轮 / 2 两轮 + 风险面护栏的唯一列举源 = `Agents_TKWF_Ext.md` §3 步 3 |
| 跨组转达正文落哪里？ | 框架仓 `../_TKWF/docs/03_扩展模块/转达/`（唯一正文落点）；本仓 `docs/转告/README.md` 仅索引，不再新增正文 |
| 自检 / 优化（文档-代码同步、跨模块一致性、版本表漂移）？ | 说「自检」或「优化」→ `docs/扩展模块健康自检与优化机制.md`（一键：`pwsh build/build-ext-healthcheck.ps1`，报告落 `docs/健康自检/`） |
| 技术债 / 遗留边界怎么登记、跟踪、清零？ | **`docs/技术债与边界台账.md`（本仓唯一权威）**；纪律见 `Agents_TKWF_Ext.md` §3；审核报告按 `docs/模板/审核报告模板.md` §八逐迭代登记 |
| 设计扩展 UI 装配面 / 消费方接扩展 UI / UI 拆回？ | 框架 AE-Kit skills（`.agents/skills/tkwf` Junction 即时生效）：`../_TKWF/docs/AE-Kit/skills/tkwf-extension-ui/SKILL.md`、`../_TKWF/docs/AE-Kit/skills/tkwf-use-extension-ui/SKILL.md`、`../_TKWF/docs/AE-Kit/skills/tkwf-ui-split-back/SKILL.md`；契约单一事实源 = tkwf-extension-ui 技能内的 page-contract.md |

---

## 核心规则（简要）

- **扩展 = 独立单元**：项目 + 测试 + 文档 + 版本各自独立；`TKWF.Extensions.slnx` 统一注册，**不进** `TKW.Framework.slnx`
- **跨仓库引用**：主框架经 **PackageReference**（CPM 集中版本，`Directory.Packages.props`；`UseLocalFw=true` DLL 模式引用部署根 refs；`false` NuGet 发布模式走 nuget.org）；扩展间用 ProjectReference（编译期依赖），跨扩展消费契约走 `.Abstractions`（L2 门控 `TKWF0022`）
- **DLL 模式契约程序集（v4.10.153 ATTR001）**：二进制引用扩展主包时，必须显式 `<Reference>` 方法级特性所在 `*.Abstractions`（如 `TKWF.Ext.Permissions.Abstractions`），否则 SG1b 报 `TKWF_SG1b_ATTR001` Error；不得压制该诊断（会 fail-open）。详见 `docs/扩展模块通用指南.md` §二 第 1 步
- **MinVer 版本**：`V{major}.{minor}.{patch}`；扩展 tag 前缀 `{扩展名}/v`（各扩展独立），公共内容（构建基建）用无前缀 `v`；扩展版本独立于主框架
- **扩展 ADR 命名**：`ADR-{扩展名称}-{title}.md`（不走主框架 ADR01-39 序号），三问必填
- **Commit 纪律**：避免频繁，积累后统一提交（一次迭代 1-4 个）；**不允许跨仓迭代、发布**，局部修改他仓文件须先申请并获同意；**唯一跨仓修改例外**：`../_TKWF/docs/03_扩展模块/` 归扩展组维护，可直接修改/commit/push（按框架仓流程，不代打 tag/不代发框架包）
- **Tag 纪律**：必须有开发方案 + 审核报告且征得同意，才能打 tag
- **扩展清单更新（2026-12-23 裁定）**：发布新扩展或更新扩展后必须更新扩展清单——改 `_Framework/{Ext}/extension.manifest.json` → `pwsh build/gen-versions.ps1` + `pwsh build/gen-catalog.ps1` → 提交 `catalog/v1/`（git-tracked，`-Check` 零漂移）；只改 README/版本表不更新清单 = 发布未收尾；CI `catalog-check` + HK-D4 兜底
- **债务与边界纪律（2026-12-25 裁定，2026-12-26 升级 + 强化）**：框架与扩展模块设计开发**不留架构债、技术债**；**尽可能避免技术债，只有无法避免才记录且需要尽快解决**——**先避免 → 后登记 → 快清零**（本迭代能就地修根因则直接修、不登记；「登记入台账」不是「已处置」，禁归入 B- 规避清零）。确需遗留必须按「债（D-）/显式边界（B-）」定性并**逐条登记于 `docs/技术债与边界台账.md`**（本仓唯一权威，写明内容/原因/责任去向/解决节点/证据锚点，默认下一迭代清零），禁止以“后续再议/已有先例/棘轮基线”长期挂账；**每次迭代收尾审核报告必含「遗留项与债务/边界登记」小节并同步台账**（无遗留亦须显式声明），未登记 = 迭代收尾未完成
- **扩展初始化器**：继承 `ExtensionInitializer<TUserInfo>` + `[TKWFExtension]` 特性 → SG1 编译期发现（生成能力清单）；**启用须消费方两处声明**：① 领域初始化器上 `[TKWFEnabledExtension(typeof(XxxExtensionInitializer<>))]` 编译期白名单；② `ConfigureExtensions` 内 `registry.Enable("Name")` 运行期启用（`IsEnabled` 默认 false，仅 Enable 后三钩子执行；2026-11-28 机制复核修正）；Web 类扩展另需 `UseWebExtensions(e => e.Add<XxxWebExtension>(...))` 装配（v4.10.45 正交，机制公共内容见 `docs/扩展模块通用指南.md`）
