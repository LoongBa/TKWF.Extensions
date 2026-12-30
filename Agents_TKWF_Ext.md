# Agents_TKWF_Ext — TKWF.Extensions 开发规则

> 本仓库的**开发规则**。所有 Agent（AI）与人工开发者在本仓库内执行任何开发、文档、版本操作时，必须遵守本文件。
> 本文件由 OpenCode 自动加载（见项目 `opencode.json` 的 instructions 配置），**仅保留纪律与路由，不记录日志/流水/实证/状态备忘**；依据与沿革见 [`docs/纪律依据与沿革.md`](./docs/纪律依据与沿革.md)，日志路由见文末。
> **本文件归属（2026-12-26 用户裁定，目的：确保两仓纪律一致性）**：本文件 `Agents_TKWF_Ext.md` **归主框架仓 `../_TKWF` 维护**，由主框架侧直接起草/更新并与 `../_TKWF/Agents_TKWF.md` 同批对齐；本仓其他文件与本仓交互仍守转达/申请边界，commit/push/tag 仍在本仓按其版本纪律执行。
> **本仓库执行主体**：【TKWF 扩展模块开发组】（简称**扩展模块组** / **扩展组**）——负责本仓库（TKWF.Ext.* / TKWF.Federation.* 扩展包）的设计、开发、测试、文档与发布；与**主框架组**（../_TKWF，机制/框架内核）、**消费方组**（DMP-Lite / EduPlatform 等）协作。**跨仓边界（硬性）**：**不允许跨仓迭代、发布**；跨组请求以「转达/转告」形式提出并跟踪，不代改他仓、不代发他仓包；确需局部修改他仓文件时**须先申请并获同意**，由他仓侧在其本仓迭代内执行。**唯一跨仓修改例外（2026-12-26 用户裁定）**：`../_TKWF/docs/03_扩展模块/` 内容维护与口径归扩展组，扩展组可**直接在该目录修改、commit、push**（按框架仓提交纪律在其本仓迭代执行，不代打框架 tag、不代发框架包）；不宜公开的内部工作相关文档（总览跟踪 / 开发计划 / 审核报告 / 对标清单规划表 / 变更记录 / 任务看板）保留在该私有目录承载。除此目录外，跨仓边界不变。

> **自检 / 优化（触发词：「自检」「优化」）**：说「自检」或「优化」即执行 `pwsh build/build-ext-healthcheck.ps1`（只读；报告落 `docs/健康自检/`），并按 `docs/扩展模块健康自检与优化机制.md` 闭环（执行时机见其 §5）。

---

## 1. 仓库定位

| 项 | 说明 |
|----|------|
| 本仓库 | TKWF 业务扩展包（`TKWF.Ext.*`）——标签、权限、导航、身份、审计等 |
| 主框架 | `../_TKWF/`（TKW.Framework 领域框架）——经 **PackageReference** 引用其 NuGet 包（2026-09-15 迁移，独立于源码构建） |
| 关系 | 扩展引用主框架**发布的 NuGet 包**（`Directory.Packages.props` CPM 集中版本）；**不进入**主框架 slnx |
| 解决方案 | `TKWF.Extensions.slnx`——本仓库扩展的统一构建入口 |

### 公开/私有边界

> **裁定（2026-09-15）**：每个扩展以**最优设计**为目的（借鉴 ABP 但发挥 TKWF 框架优势）；兼容 ABP 仅针对特殊需求（客户提出/指导客户自行实现），**碰巧兼容只需记录**（见 `docs/扩展模块设计思路与ABP兼容策略.md`）。
> 文档归属：**设计文档 + 使用指南 → 公开**本仓库；**内部规划/开发计划 → 私有**主框架。

| 内容 | 仓库 | 说明 |
|------|------|------|
| 扩展代码 + 测试 + 使用指南 + **设计文档**（设计思路/开发方案/ADR） | **公开** 本仓库 | `_Framework/`、`_Tests/`、`docs/{扩展名}/`、`docs/扩展模块设计思路与ABP兼容策略.md` |
| 内部规划（总览跟踪 / 开发计划 / 审核报告 / 对标清单规划表） | **私有** 主框架 | `_TKWF/docs/03_扩展模块/`（不公开） |
| 扩展机制基座（D17/ADR37-39） | **私有** 主框架 | `_TKWF/docs/` 根与 `_TKWF/docs/02-迭代开发/ADR/` |

> **维护/提交归属裁定（2026-09-16；2026-12-26 用户裁定为唯一跨仓修改例外）**：主框架中扩展模块相关内容（`_TKWF/docs/03_扩展模块/` 全目录 + 主框架文档中扩展模块状态段落）的**内容维护与口径归扩展组**；因本仓开源、上游框架仓暂未开源，不宜公开的内部工作相关文档（总览跟踪 / 开发计划 / 审核报告 / 对标清单规划表 / 变更记录 / 任务看板）保留在该私有目录承载，公开的设计文档 / 使用指南 / ADR / 闭环归档落本仓。**扩展组可直接对 `../_TKWF/docs/03_扩展模块/` 落地、commit、push（跨仓修改唯一例外）**，按框架仓提交纪律在其本仓执行、不代打框架 tag、不代发框架包；除此目录外仍守「不跨仓迭代、不跨仓提交/push、不代发他仓 tag」，涉框架机制/包/诊断码须经转达/申请协调框架组。框架机制基座（D17/ADR37-39 等）仍归主框架维护。

---

## 2. 版本体系

- **独立版本**：每个扩展从 **v0.1.0** 起，MinVer 自动管理；各扩展 **csproj 设 `<MinVerTagPrefix>{扩展名}/v`** 只匹配自己的前缀 tag（如 `Permissions/v0.9.0` → 版本 `0.9.x`），**扩展间版本完全独立、互不影响**；契约包（`*.Abstractions`）独立 tag 独立演进；**公共内容（构建基建/无扩展归属）用无前缀 `v` tag**（既有 `v0.1.0`~`v0.8.2`）。与主框架版本**完全独立**（各打各的 tag）。
- **文档版本**：文档自身的迭代记录，不与产品版本混用。

---

## 3. 迭代开发流程

1. 编写扩展**使用指南**：`docs/{扩展名}/xxx-使用指南.md`（公开，随 NuGet 发布）
2. 编写扩展**设计文档/开发方案**：`docs/{扩展名}/xxx-开发方案.md`（**公开**本仓库，2026-09-15 裁定后新方案落公开仓库；历史方案在私有主框架，渐进迁移）
3. **方案评审（实施前必做）** → 由 **Oracle** 评审开发方案（Momus **仅评审** `.sisyphus/plans/` 目录下的工作计划，不评审 TKWF 开发方案）；**Oracle 须加载 `tkwf-ext-design-principles`（L2 评审协议：阶段确认→三问→冲突序→P1–P13 对表→证据锚点输出）**；**分级口径唯一列举源 = 本步（其余文档只指针，不复述）**：按**变更性质 + 风险面**（取代「单文件」数量轴）设三档——**0 免评审**（明显 bug 且根因由失败测试/oracle 定位、机械可验证修正〔格式/死链/路径/计数/编码；语义措辞口径变更不属此档〕、按已审方案的局部机械修补；须写「免评审 + 依据」）/ **1 一轮**（多文件但不触及护栏）/ **2 两轮（默认）**（架构、P1–P13 原则定义、唯一事实源与权威归属、对外契约/诊断码/生成物/跨模块协议、迭代纪律与流程本身、来源含转达需核实、复杂权衡）；**护栏**：命中对外契约/诊断码/生成物/跨模块协议、安全/并发/数据一致性、权威归属与流程权威、根因未证实任一项 → **禁走 0 档**。**R1 求最优**（不预设原则束缚，允许推翻现状/先例，但输出须含阶段确认与适配影响面）、**R2 合规复审**（强制加载 L2 + 本仓 `docs/扩展模块机制-设计原理与审核经验.md` P1–P13；涉及框架级机制/门控再叠加 `tkwf-design-principles`）；连续 2 次限流失败转分片评审，不得静默跳过（恢复后补审）；结论 `PASS WITH CONDITIONS` 须逐条闭环后修订方案，`FAIL`/`BLOCKER` 须修订后重审
4. 评审通过后按方案实施（代码 + 测试）
5. 涉及架构决策 → 编写 **ADR**：`docs/{扩展名}/ADR/ADR-{扩展名}-{title}.md`（公开本仓库；历史 ADR 在私有主框架，渐进迁移）
6. **代码审核**：开发完成 → 调 **`code-reviewer`** 做迭代级代码审核（逐文件审 + 双向有效性/回归证据核查，见 §8 审核-修复闭环）→ **由 Sisyphus（主 Agent）汇总评审意见、编写/更新审核报告**——Sisyphus 职责：① 从 code-reviewer 报告提炼整改清单（文件+行号+动作+优先级+依赖），② 按 §8 并行分派规则安排修复（无依赖条目可并行 deep1~8），③ 修复完成后**按需二次审核**（code-reviewer 复审；用户点名时主代理亲自审核），④ **亲自编写/更新**审核报告（不得把报告撰写委派给子代理）→ 落 `docs/{扩展名称}/vX.Y.Z-*-审核报告.md`（**公开**，2026-09-15 裁定；历史报告在 `_TKWF/docs/03_扩展模块/{扩展名称}/`）
   - **遗留项登记（债务与边界，2026-12-26 裁定，硬性）**：**先避免 → 后登记 → 快清零**（本迭代能就地修根因则直接修、不登记；「登记入台账」不是「已处置」）。审核报告必含「遗留项与债务/边界登记」小节（模板 `docs/模板/审核报告模板.md` §八），逐条写明内容/原因/责任去向/解决节点/证据锚点；**无遗留也须显式写「本迭代无新增遗留架构债/技术债；新增/变更边界 N 项」**。同步更新本仓唯一权威 [`docs/技术债与边界台账.md`](./docs/技术债与边界台账.md)（新增 D-/B- 条目、清零项移入「已闭环」、顶部「本次更新」与「迭代登记流水」 append-only）；方案/指南/README/健康自检基线只留 ID 与指针，不复制明细。**未登记 = 迭代收尾未完成**。归档机制（一类原则三种处置、可解析索引行禁集体指针）见 `docs/目录结构与版本管理规则.md` §3.4 与台账 §六
   - **适配通知按需编写（2026-12-01 裁定，对齐主框架 §2 步骤 6）**：**需要消费方适配**（触发四轴任一：对外契约/端点签名、SG 生成物（消费方须重编）、配置/接线、数据迁移）→ 写**单文档**落 `docs/适配通知/`，内部按「消费方（项目组）必做 / 扩展模块组自查」分节，不按对象拆分；命名跟**驱动源**——扩展迭代 `v{扩展版本}-{扩展名}-{主题}-适配通知.md`、框架 lockstep `v{框架版本}-适配通知.md`、治理主题 `{主题}-适配通知.md`；通知头含**状态行**（tag / 本地部署 / 在线发布三态，对齐 §5 双轨）。**纯措辞更新或无需适配 → 不写适配文档**，审核报告必含**「适配状态」行**（`无需适配 / 已通知（附文档链接）/ 待适配`，禁止留空）；**有适配时必须发出文字通知**消费方（DMP-Lite / EduPlatform 等）按文档自查适配，**仅落文件未通知 = 收尾未完成**。**通知与回执纪律（2026-12-22 用户裁定）**：只要发出文字通知即视为通知完成；**如无必要，不再索要回执、不设「待回执」门禁**（确需反馈的场景在通知正文写明反馈入口即可，不一刀切；**反馈未必等于回执**——阻塞/疑问/建议属反馈而非回执，二者不混同）；项目方主动发来的文字回执由**用户**决定是否粘贴回来或落档（我方不追、不代建档）；适配状态写「已通知（附文档链接）」（仅确有待办项未完成时才写「待适配」）。**适配通知反馈入口（2026-12-26 用户要求，与主框架《迭代与发布纪律》§三·附同口径）**：适配文档与文字通知统一附「反馈入口（自愿，非回执门禁）」——下游完成适配后若不顺利、需要协调上游仓，或出现新增边界 / 技术债，欢迎简要回复（① 是否顺利及阻塞点 / 报错与版本；② 需协调的仓名与诉求；③ 新增边界 / 技术债一行结论 + 证据锚点，按「先避免 → 后登记 → 快清零」核实）；全部顺利无需专门回复，不设「待回执」门禁；**反馈 ≠ 回执**（阻塞 / 疑问 / 建议 / 新债线索属反馈，不产生「待回执」状态），不覆盖「项目方主动回执由用户决定是否落档」既有纪律。
7. **迭代收尾自检与按需同步**：`pwsh build/build-ext-healthcheck.ps1`（L1，可 `-Scope`）→ 报告落 `docs/健康自检/`；P0/P1 清零（存量债务见基线，逐条对应 `docs/技术债与边界台账.md` 的 D-/B- 登记）且本轮台账已更新（无新增遗留亦须显式声明）后进入推送；**按需同步更新本仓文档与 `docs/模板/` 模板**（本仓不维护 AE-Kit Skills / AE-Kit 模板，消费主框架 Skills，主框架侧变更经转达倡议，不跨仓改文件；「无需同步」亦须显式判断，详见 `docs/目录结构与版本管理规则.md` §四）
8. **直接更新** `../_TKWF/docs/03_扩展模块/任务看板.md`（状态勾选 + 版本列按 tag 事实源；唯一跨仓修改例外，按框架仓提交纪律在其本仓 commit/push）；同批按需更新 `../_TKWF/docs/03_扩展模块/变更记录.md`（不宜公开的内部工作相关文档留该私有目录承载）
9. **推送（push）但不打 tag** → **tag 必须征求同意**（见 §5）。**收尾核对（push 前）**：① 适配状态闭环——有适配 → 已文字通知消费方（仅落文件未通知 = 未完成）；无需适配 → 审核报告已显式注明；② 本迭代关联转达收到框架组回执 → 已核验并更新源转达状态行（见 §3 提交纪律·跨组转达落点）；③ 本仓台账已同步（无新增遗留亦须显式声明）、文档/模板按需同步（或显式写明无需同步）、`../_TKWF/docs/03_扩展模块/任务看板.md` 已直接更新（唯一跨仓修改例外，在其本仓 commit/push）。**周期复核（2026-12-26 用户裁定，对齐主框架《迭代与发布纪律》§三/§二；工作模式一致、各仓目录/版本/台账字段/评审分级保持本仓差异）**：定位为**本仓下一可用迭代的立项入口**，每周定时**仅提示**（纪律侧表述：当前未配置定时触发源，纪律本身不预设时点，待用户指定时点后再配置），经用户确认后才执行**只读**巡检（共用主框架仓唯一脚本 `pwsh -NoProfile -File ../_TKWF/scripts/weekly-ledger-audit.ps1 -RepoRoot .`，按 `-RepoRoot` 自动识别本仓台账结构实读、绝不写文件、fail-loud；扩展仓不复制脚本副本、不套用框架看板/T·U 判据；+ 有新增边界时 `oracle` 只读复审矛盾/错误与可合理收掉项），产出「决策清单」交用户拍板（启动收债/清理迭代、仅登记/订正台账、或无需动作）；任何状态变更均走决策后的显式批次并复用本仓 §3 迭代流程与收尾门槛——§3 步 7–9 收尾核对 + 台账 §1.3「每次迭代后强制登记（收尾门槛）」（台账 §五 append-only 登记、闭环/归档守恒与审核声明）；**清理后若用户有在线发布意图，可合并执行本仓在线发布就绪只读评估并给出建议（可否在线发布 + 推荐 tags + 前置缺口），平时仅本地部署、评估不授权在线发布**；**不自动执行、不自动写台账/看板/归档、不自动关闭或改判边界、不自动打 tag/在线发布**；零偏差静默、不产出提交；提示本身不授权执行。
10. **更新扩展清单（发布新扩展或更新扩展后，硬性；2026-12-23 用户裁定）**：同步 `_Framework/{Ext}/extension.manifest.json`（新增扩展必须建；能力/选型/成本/替代关系变化时更新）+ `docs/适配通知/*.md` front matter（有适配时创建/更新）→ 运行 `pwsh build/gen-versions.ps1` + `pwsh build/gen-catalog.ps1` 重生成并提交 `docs/versions.json` + `catalog/v1/`（git-tracked）；`pwsh build/gen-catalog.ps1 -Check` 须零漂移（CI `catalog-check` + 健康自检 HK-D4 兜底）。**清单未更新 = 发布未收尾**。

> **方案评审 / 代码审核 / 审核报告 工具分工**（对齐主框架 ada41e32）：
> - **方案评审统一用 `oracle`**（实施前必做）。`momus` 只能评审 `/.plan`/`.sisyphus/plans/` 目录下的工作计划，对本仓库开发方案评审**不可用**（实测基础设施错误），不要重试。
> - **代码审核统一用 `code-reviewer`**（迭代级代码审核：逐文件审 + 双向有效性/回归证据核查；修复后按需二次审核）；**纯文档改动（无代码更新）不经 `code-reviewer`**（脚本=代码，新增/含逻辑脚本一律 `code-reviewer`）；**文档评审口径（2026-12-28 用户裁定，与主框架 `Agents_TKWF.md` §2 同口径）**：**所有文档均仅在用户或发起方主动要求评审时**才调 `doc-reviewer`（不默认触发；取消逐文档「免 `doc-reviewer` + 依据锚点 + 验证证据」记录义务）；**方案类文档**（开发方案/设计文档/ADR 等提案）仍按本仓迭代流程纪律评审（`oracle` 分级 R1/R2 等，不依赖 `doc-reviewer`）；非方案类文档不做默认评审；机械门禁（编码/台账/构建测试等）仍必跑；纯文档批次可免独立审核报告，结论记入开发方案/台账沿革/变更记录。
> - **审核报告由 Sisyphus 编写**（汇总 `code-reviewer` / `oracle` / 主动要求的 `doc-reviewer` 意见 + 修复任务分派与复核），不得把审核报告撰写本身委派出去。

> **主框架扩展模块文档更新（2026-09-16 裁定；2026-12-26 用户裁定为唯一跨仓修改例外）**：步骤 8/9 涉及的 `../_TKWF/docs/03_扩展模块/` 文档增改由**扩展组直接在该目录落地、commit、push**（不代打框架 tag、不代发框架包；见 §1 维护/提交归属裁定）；除此目录外仍守转达/申请边界。

> **债务与边界纪律（2026-12-25 用户裁定，2026-12-26 升级 + 强化）**：框架与扩展模块设计开发**不留架构债、技术债**；**尽可能避免技术债，只有无法避免才记录且需要尽快解决**——**先避免 → 后登记 → 快清零**（本迭代就地修根因是默认路径，只有证实本迭代无法消除才登记，默认下一迭代清零；**「登记入台账」不是「已处置」，禁以登记替代修复、禁把可修根因归入 B- 显式边界规避清零**）。确需遗留的必须按「**技术债（D-）** / **显式边界（B-）**」定性，逐条登记于本仓唯一权威 [`docs/技术债与边界台账.md`](./docs/技术债与边界台账.md)（内容、原因、责任/去向、可执行解决节点、证据锚点）；**每次迭代收尾审核报告必含「遗留项与债务/边界登记」小节并同步台账**（无遗留亦须显式声明），未登记 = 迭代收尾未完成。禁止以“后续再议/已有先例/棘轮基线”长期挂账，棘轮基线只是机器判据的显式登记载体、不是免债；任一债连续 2 次迭代未清偿须在当期审核报告升级说明并给出清零计划。判据与登记格式单源见台账 §一。

### 提交纪律

- **不频繁提交**：每个逻辑单元（feature/fix/docs）完成后才提交，一次迭代宜收敛为少量提交（通常 1-4 个），避免逐补丁高频提交。
- **提交语义完整**：同一主题的探索性/失败尝试改动应合并为单条有意义的提交，而非保留中间过程。
- **禁止提交调试噪音**：无关的临时修改、未验证的半成品不入提交。
- **AE-Kit 技能写入交接（2026-11-28 起）**：向框架 AE-Kit（`../_TKWF/docs/AE-Kit/`，`.agents/skills/tkwf` 是指向该源码目录的 Junction）写入后——**落盘即刻**跑 `pwsh ../_TKWF/scripts/verify-skills.ps1`，有 ERROR 先修再交接；**AE-Kit 的提交由框架组执行**（不得"改完等别人提交"）。模板：`docs/模板/跨组交接模板.md`。

> **跨组转达落点（2026-11-29 统一）**：扩展组发起的转达正文统一落框架仓 `../_TKWF/docs/03_扩展模块/转达/转达-{主题}-{请框架组...}.md`；本仓 `docs/转告/` 仅保留索引 `README.md`，不再新增正文。框架组回执落 `../_TKWF/docs/02-迭代开发/V4/v{版本}-{主题}-框架组回执.md`，扩展组核验后更新源转达状态行。

---

## 4. ADR 架构决策记录

**存放位置**（主框架私有）：`_TKWF/docs/03_扩展模块/{扩展名称}/ADR/`

**三问必填**（详见 `docs/AE-Kit/skills/tkwf-design-principles/references/guides/ADR编写指南.md`）：每个 ADR 必须包含三个独立小节，分别回答：
- **目的与目标**——这个决策要达成什么？读者应在 3 句话内明白目标状态。
- **问题**——为了解决什么问题？必须包含问题现象、触发场景、现有方案的不足。
- **使用场景**——用于什么场景？列出具体场景，标注不适用边界。

缺任一小节视为 ADR 不完整，不予批准。

**命名规则**：`ADR-{扩展名称}-{title}.md`（扩展内独立命名，不走主框架 ADR01-39 全局序号），三问必填。

**需要写 ADR 的场景**（不可只记在使用指南里）：
- 外部依赖变更（新增/替换 NuGet 包）
- 扩展间协议变更（接口签名、命名约定）
- 关键设计取舍（如 Tagging 匹配器模型选型）

**不需要写 ADR 的场景**（记在使用指南里即可）：
- 单文件 bug 修复
- 仅影响内部实现的重构
- 测试调整

**生命周期**：ADR 是永久记录，不可删除。即使决策后续被推翻，也应在原 ADR 中标注"已废弃"并引用新 ADR，而非删除原文件。

---

## 5. Tag 纪律

- **任何 `git tag` 操作（创建/推送）必须事先征求用户同意**。tag = 版本发布确认（触发 MinVer 版本号）。
- 日常开发、迭代完成 → 只 `push` 提交，**不自动打 tag**。
- 用户明确同意打 tag 后，使用 `v` 前缀（如 `v0.1.0`），版本号与开发方案目标一致。
- **兼容政策（2026-12-25 用户裁定，取代 2026-12-01 口径）**：**本仓目前阶段不接受兼容、过渡**——不留 `[Obsolete]` 标记/双发双收别名/双键兜底/回退分支/迁移垫片/旧记录兼容分支；破坏性变更直接断代，并同步清理调用方、测试、指南与 API 基线。**对外期（用户明示切换后）**才引入兼容约束：破坏性变更须 major（1.0 起）或受控弃用周期（`[Obsolete]` 带迁移指引与移除版本），并附迁移指南。**对外发布前置门禁**：健康自检 P0/P1=0 + HK-A5=0 + 公开 API 面冻结评审（「一次定型」检查点）。
- **发布入口（v4.10.101 起，与主框架对齐）**：tag 推送**不触发 CI、不发布**；发布走 `workflow_dispatch`（`tags` 逗号分隔，可攒批）或创建 GitHub Release（单 tag，发布该 tag）。**默认只填最后一个 tag**（它包含前面所有变更）；仅当①被锁定版本需先行发布（如某扩展 CPM 锁定中间框架版本、消费方锁定某扩展版本）②补发/回滚时才填多个。全量测试在发布门禁跑一次，publish 循环各 tag 只 build/pack/push（CI publish 已带 `--skip-duplicate` 幂等补版本缺口）。
- **双轨发布节奏（2026-11-05 用户裁定，对齐框架组规则全景）**——tag 照打、本地部署即时，在线部署只随「发布」动作：
  | 动作 | 触发 | 何时做 |
  |------|------|--------|
  | 打 tag（MinVer 版本确认） | 每次迭代完成，用户同意 | **立即**（tag 推送不触发 CI，零消耗） |
  | 本地全量部署 | tag 后硬性 | **立即**（分钟级：`build-ext-deployment.ps1 -Cleanup` → 部署根 refs DLL 即时可见，消费方 DLL 模式零等待） |
  | 在线部署（nuget.org） | 仅「发布」动作（对外期开启 / 里程碑 / 用户裁定） | `workflow_dispatch` 攒批（tags 逗号分隔，`--skip-duplicate` 幂等补版本缺口） |
  | CI 质量门禁（build+test） | master push 自动 | **不因降频放松**（全局面变更 → `__ALL__` 全量；单扩展 → 反向图受影响面） |
  **铁律**：不得因「还没在线发布」而压 tag/压版本——版本号连续性是独立价值，本地部署不依赖在线发布。
- **攒批发布粒度（2026-11-29 用户裁定：框架组已发 nuget、本仓也发，但后续开发仍以本地部署为准——高效优先）**：攒批 `workflow_dispatch` 的 `tags` **只填各包最新有效版本**（该包最新 tag，且内容已被后续版本覆盖的中间 tag 一律跳过——中间 tag 的版本号连续性由 tag 本身保证，不靠在线发布体现）。**例外**：中间版本被 **CPM 锁定**（如某扩展 CPM 显式锁该版）或**消费方锁定**（DMP-Lite 等项目 csproj 固定该版）时，才把该中间 tag 单独加入 `tags` 补发（`--skip-duplicate` 幂等）。判定顺序：① `docs/versions.json` 取各包最新 tag → ② `rg` CPM/消费方 csproj 是否锁中间版 → ③ 仅最新有效版 + 被锁中间版入批。**开发态不变**：在线发布后继续用 `UseLocalFw=true` DLL 模式 + `{版本}-local` Analyzer 包（本地 refs 零等待），在线包只服务 NuGet 模式消费方与发布门禁验证。
- **扩展在线发布依赖框架组先行发布（2026-11-05 确认）**：扩展 CI 发布门禁走 **NuGet 模式**（`UseLocalFw=false`），restore 的是 nuget.org 上的 `TKWF.*` 包——**框架最新包未上架 → 扩展发布 NU1102 失败**（4.10.105 桥接期实证）。因此：
  - **跟随发布**：扩展在线发布只可在框架最新包已上架之后（框架组 dispatch publish job success 即视为已上架，不必等 nuget 索引传播）；
  - **提前申请**：扩展需要在线发布时，**先申请/提醒框架组发布当前框架最新**（转达文档或口头，给出期望的框架 tag 版本），框架组发布后再走扩展 `workflow_dispatch`。权威发布纪律见主框架 `docs/AE-Kit/skills/tkwf-design-principles/references/guides/迭代与发布纪律.md` §二（本仓库无独立副本）。
- **发布后部署纪律（2026-10-09 用户裁定）**：tag push 后 **本地全量部署优先**（DLL 模式先验证，避免阻塞其它项目等 dll）；CI 发布后**不必等待 nuget.org 传播**（publish job success 即闭环——index 传播延迟是 nuget.org 侧特性，不阻塞后续工作）。
- **扩展清单更新纪律（2026-12-23 用户裁定）**：**发布新扩展或更新扩展后，必须更新扩展清单**（`catalog/v1/` 机器可读目录，git-tracked）——打 tag / 新增扩展 / 能力、依赖、适配或选型语义变化后：① 改对应 `_Framework/{Ext}/extension.manifest.json`（新增扩展必须建 manifest；版本号/依赖/基线/扫描字段由生成器派生，**禁止手写**）；② 跑 `pwsh build/gen-versions.ps1` + `pwsh build/gen-catalog.ps1` 重生成并提交；③ `-Check` 零漂移（CI `catalog-check`（-Check + schema）；健康自检 HK-D4 仅完整性）。**只改 README/版本表不更新清单 = 发布未收尾**；清单是消费方 Agent 选型与升级适配的唯一机器可读入口（Skill `tkwf-extensions-catalog` + `build/tkwf-ext.ps1`）。
- **扩展部署收口脚本（2026-10-26 新增，对偶框架 `_TKWF\build\build-deployment.ps1`）**：`build\build-ext-deployment.ps1`——**2026-12-30 部署 refs 隔离（响应框架转达 v4.10.242 / BD-004 口径）**：扩展 DLL 日常由 `_PushToRefs` 构建后自动推送 **`%TKWFDeployPath%\build\extensions\refs\`（扩展专属目录）+ 本仓库源码树 `build\refs\`**，**绝不写入 `%TKWFDeployPath%\build\refs\`（框架单版本 refs 由框架组独占维护）**；本仓库 `build\refs\` 供 `EduPlatform`/`XiaoShuTong` 经 `$(TKWExtRoot)build\refs` 引用及框架 `build-deployment.ps1` 第 1b 步作为扩展源。但**项目已删除/重命名 → refs 孤儿 DLL 永不被覆盖**（框架 -Cleanup 同型问题扩展侧无解），需脚本收口。使用场景：
  - **发布后/定期一致性收口**：`.\build\build-ext-deployment.ps1 -Cleanup`（清空扩展专属 refs 的 DLL/XML → 重建 slnx → 全量推送 → 孤儿清理；不触碰框架 `build\refs`）
  - **单扩展快速重推**：`.\build\build-ext-deployment.ps1 -Ext {扩展名}`（构建指定扩展 → _PushToRefs 推送）
  - **隔离校验（2026-12-30）**：脚本收尾校验扩展 refs 仅含扩展前缀 DLL/XML（防旧 104 混入回归）+ 只读回证框架 `build\refs` 无扩展前缀产物（发现即 ERR）+ 拦截指向非本仓库 `build\refs` 的 junction/链接（防旧链接透写框架 refs）；`refs-manifest.json` 按目录各自计算并只写扩展 refs（部署 `build\extensions\refs` + 本仓库 `build\refs`）
  - **只读巡检**：`.\build\build-ext-deployment.ps1 -SkipBuild -NoCleanOrphans`（孤儿只报不删）
  - **边界铁律**：正常收口只处理 `TKWF.Ext.*`/`TKWF.Federation.*`/`TKWF.Sms.*` 前缀；部署模式 `-Cleanup` 清空扩展专属 refs 目录内全部 DLL/XML（含旧混入残留；独立模式仅清扩展前缀），**绝不写/不删框架 `build\refs`**；孤儿判定 = refs 扩展 DLL vs 全仓库 csproj 合法产出名（排除 `Federation.Template` 占位符）；`-Zip` 仅打包扩展 DLL（框架全量 zip 归框架脚本）

---

## 6. 跨仓库引用规则

- **框架问题协调路径（硬性）**：本仓遇到主框架机制 / 包 / 诊断码 / 生成物问题 → 经转达/申请协调框架组（`../_TKWF/docs/03_扩展模块/转达/`，交接模板 `docs/模板/跨组交接模板.md`），由框架组在其本仓迭代内修复与发布；本仓**不代改框架仓、不以兼容垫片/临时绕过掩盖框架缺陷、不代发框架包**，也不把本仓特点（`{扩展名}/v` 独立 tag、`{版本}-local` Analyzer、`catalog/v1` 清单、双轨发布）套用到框架仓。两仓职责与特点区分见 `docs/纪律依据与沿革.md` §五。
- **主框架引用（2026-09-15 迁移为 PackageReference）**：扩展项目通过 **PackageReference** 引用主框架 NuGet 包（`TKWF.Domain` / `TKWF.Utility` / `TKWF.Core` / `TKWF.Domain.FreeSql` / `TKWF.BackgroundJobs(.Quartz)` / `TKWF.Utility.DataPort(.Providers.MiniExcel)` / `TKWF.CodeGeneration.Abstractions` 等，版本集中管理于 `Directory.Packages.props` CPM）——**独立于主框架源码构建/发布**（消费方亦按 NuGet 模式使用，提前暴露兼容问题；无需检出 `../_TKWF`）。
- **SG1 分析器**：实体扩展经 `<PackageReference Include="TKWF.CodeGeneration" PrivateAssets="all" />` 引入——该包为**纯 Analyzer 包**（`analyzers/dotnet/cs/`，Roslyn 自动加载），**不要**用 `<Analyzer>` 元素 / `OutputItemType="Analyzer"`（Roslyn 增量缓存 bug）/ `build\refs` 预编译 DLL（废弃路径）。
- **扩展间引用**：扩展间依赖走 ProjectReference（编译期确定，打包时自动转版本依赖），不走运行时能力发现。
- **双模式并存**：本地开发/扩展仓库构建 = PackageReference（主框架包）；若需调试主框架源码新 API，可临时切 ProjectReference 或等主框架发新包——**消费方视角与 NuGet 模式一致**。
- **双模式引用开关（DLL 模式 / NuGet 模式）**：`UseLocalFw`（`Directory.Build.props` 集中定义，默认 `true`）——`true` = DLL 模式（本地联调：DLL 引用部署根 `$(TKWFDeployPath)\build\refs`，零跨仓库源码耦合）；`false` = NuGet 发布（PackageReference，CI/发布用，`ci-publish.yml` env `UseLocalFw: 'false'`）。不导入主框架 `TKWF.Domain.targets`（其无条件注入 build/refs Analyzer，与纯 Analyzer NuGet 包冲突）；`TKWF.CodeGeneration` 恒用 NuGet 纯 Analyzer 包，主框架破坏性版本须待新包发布 + CPM 升级后验证。历次 CPM lockstep 实证与适配记录见 `docs/纪律依据与沿革.md` §二。
- **SG Analyzer 本地测试机制（2026-10-01 方案 B 用户裁定；2026-11-06 升级为常态规则）**：SG1 分析器（`TKWF.CodeGeneration`）恒用 NuGet 纯 Analyzer 包（版本锁），**本地部署时 nuget 也用本地**（用户裁定：框架组本机部署 refs 后，无论在线上线与否，`TKWF.CodeGeneration` CPM 一律锁 `{部署版本}-local`——与 DLL 模式 refs 基线一致；在线正式号发布后仍保持本地引用，直到显式要求切正式号才切换）。机制：框架组全量部署脚本（`_PushToRefs` 双写 refs 处）并行执行 `dotnet pack _Domain.SG\CodeGeneration\TKWF.CodeGeneration.csproj -p:Version={当前迭代版本}-local -o $(TKWFDeployPath)\local-feed\`（**双包**：`TKWF.CodeGeneration` + `TKWF.CodeGeneration.Abstractions` 均打 `{版本}-local`——运行时已由 refs DLL 覆盖，Abstractions 锁 -local 与 CodeGeneration 同惯例；`-local` 后缀强制防与 nuget.org 正式版冲突）；扩展侧**本地源不入库不进 CI**——开发者用户级 NuGet.config（%AppData%\NuGet\NuGet.Config）添加 `$(TKWFDeployPath)\local-feed`；CPM 锁 `{版本}-local` 时 NuGet 模式（CI/发布）须先确认在线已发布对应正式号（否则 NU1102）；机制零变更（本地 nupkg 与 nuget.org 发布物完全一致——analyzers/dotnet/cs 布局 + Abstractions 并列 + SuppressDependenciesWhenPacking）。已转告框架组（2026-10-01）。
- **⚠️ 框架版本号判定铁律（2026-11-06 用户裁定）**：判断框架**可用版本**只以 `$(TKWFDeployPath)\local-feed\TKWF.CodeGeneration.*.nupkg` 与主框架 git tag 为准；**不得**以部署根 `build\refs\` DLL 的 `FileVersion` 反推——MinVer 在 tag 之后构建会给出**自动递增显示**（历史实证：tag `v4.10.112` 之后构建的 refs DLL 曾显示 `FileVersion 4.10.113.0`，但当时并非可用版本、local-feed 只有 `4.10.112-local`；2026-11-07 框架 v4.10.113 已真实 tag + local-feed `4.10.113-local` 双包，refs FileVersion 又自增为 4.10.114.0——同一现象复现）。误读后果 = CPM 锁到不存在的版本（restore NU1102）/ 误报框架版本。
- **在线发布前置（2026-11-06 用户裁定）**：**未收到框架最新版本「已在线发布」通知时，扩展侧一律本地模式**（`UseLocalFw=true` DLL 模式 refs + `{部署版本}-local` Analyzer 包），**不得做任何在线发布动作**（CI publish / workflow_dispatch）；在线发布前提 = 框架最新包已上架 nuget.org（实证 `https://api.nuget.org/v3-flatcontainer/tkwf.domain/index.json` 版本 ≥ 目标版本）。

---

## 7. 指南索引

### 本仓库（公开）

| 文件 | 查阅时机 | 更新时机 |
|------|---------|---------|
| `README.md` | 了解仓库定位、快速开始 | 结构变化时同步更新 |
| `docs/目录结构与版本管理规则.md` | 组织目录、版本管理、发布流程 | 规则变更时 |
| `docs/AGENTS.md` | Agent 路由导航（问题→去读哪篇） | 路由关系变化时 |
| `docs/扩展模块健康自检与优化机制.md` | 仓库级巡检/漂移治理/执行时机（**一句话入口见文首**） | 检查项目录/节奏/闭环规则变更时 |
| `docs/数据访问红线与Store治理.md` | Store 处置/新增数据访问形态判别（判据三问 + 四类台账 + HK-A5 豁免） | 判例台账/基线变化时 |
| `docs/{扩展名}/xxx-使用指南.md` | 了解某个扩展怎么用 | 扩展功能变更时 |
| `_Framework/{扩展名}/README.md` | 扩展技术规范（随 NuGet 发布） | API 变更时 |

### 主框架（私有，需要时查阅）

| 文件 | 查阅时机 |
|------|---------|
| `../_TKWF/docs/03_扩展模块/任务看板.md` | 查看扩展路线图、各扩展执行状态 |
| `../_TKWF/docs/03_扩展模块/{扩展名称}/` | 查看扩展开发方案、审核报告 |
| `../_TKWF/docs/03_扩展模块/{扩展名称}/ADR/` | 查看扩展架构决策 |
| `../_TKWF/docs/D17-*.md` | 了解扩展机制基座（三钩子、SG1 发现） |

---

## 8. 核心概念速查

### 扩展初始化器

```csharp
[TKWFExtension]
public class TaggingInitializer : ExtensionInitializer<MyUserInfo>
{
    protected override void ConfigureServices(IServiceCollection services) { ... }
    protected override void ConfigureFilters(IServiceCollection services) { ... }
    protected override async Task InitializeAsync(...) { ... }
}
```

- `[TKWFExtension]` 特性 + 继承 `ExtensionInitializer<TUserInfo>` → SG1 编译期发现（生成能力清单）；**是否启用由消费方两处声明决定**：① 领域初始化器上 `[TKWFEnabledExtension(typeof(XxxExtensionInitializer<>))]` 编译期白名单（能力清单聚合）；② `ConfigureExtensions` 内 `registry.Enable("Name")` 运行期启用（`IsEnabled` 默认 false，**仅 Enable 后三钩子执行**）。只写①不写② = 服务未注册/过滤器不生效（2026-11-28 机制复核修正）
- 三钩子：`ConfigureServices`（DI 注册）、`ConfigureFilters`（过滤器注册）、`InitializeAsync`（异步初始化）

### 项目模板

```
_Framework/{扩展名}/
├── TKWF.Ext.{扩展名}.csproj    # net10.0，PackageReference 引用 TKWF.Domain（CPM 集中版本）
├── README.md                    # 技术规范（随 NuGet）
└── *.cs

_Tests/Extension.{扩展名}.Tests/
├── Extension.{扩展名}.Tests.csproj  # xunit.v3，引用本仓库扩展
└── *.cs
```

### 扩展使用 SG1/xCodeGen（框架原生开发方式）

> **✅ V0.3.0+ 正确路线（v4.10.53 ADR90 领域自治根治，主框架 `tkwf-extension` skill 磨合版定稿——`../_TKWF/docs/AE-Kit/skills/tkwf-extension/SKILL.md` §4.7 六条心得必读）**：扩展模块 = 业务领域开发方式（Entity → SG1 → xCodeGen → DataService → Service 门面继承 `DomainServiceBase` → 消费方 `User.Use<T>()`）。**本仓库 40+ Store/Service/Provider/Manager 类须按此范式分批整改**——代表性实证：Settings V0.3.0（删 `ISettingStore/SettingStore`；`SettingManager : DomainServiceBase` + `AddConstructibleService`）、Permissions V0.9.1（删 `EntityDACPermissionStore`；`PermissionChecker : DomainServiceBase<TUserInfo>`）、Tagging V0.4.4（三 Store 继承基类 + `AddConstructibleService`）。铁律：**IDomainUser 永不注册 DI（经基类 `User`）；领域服务必须继承 `DomainServiceBase`；禁 Store 伪 DataService 层；DataService 禁构造注入（DI004 默认 Error）；`InitializeAsync` 启动加载经 System 作用域**。

> **⛔ 红线：不手写 Store**：**禁止创建任何 `I{Xxx}Store`/`{Xxx}Store`（DataService 薄包装）**——SG1/xCodeGen 生成的 DataService 已提供全部 CRUD 原子方法，领域服务门面直接经 `User.Use<XxxDataService>()` 懒加载组合即可（CRUD 与 DataService 完全重叠 = 伪层）。判据三问、四类处置、HK-A5 口径与完整判例见 `docs/数据访问红线与Store治理.md`；红线强化沿革见 `docs/纪律依据与沿革.md` §四 4.1。
> - **判据三问（2026-12-01 Oracle 裁定，细化 2026-10-05 红线）**：① **契约锚定**——实现 `.Abstractions`/主框架接口 → 契约实现，保留、类名呼应契约；② **伪层**——方法面 1:1 镜像 DataService（或仅 `EntityXxxAsync` 透传）、零映射零语义 → 删除，门面直组 `User.Use<XxxDataService>()`；③ **名字诚实**——无 DB 的内存设施不得叫 Store、实现类不得挂 ORM 前缀（`FreeSql*`）、类名与所实现接口角色一致。
> - **四类处置**：**A** 契约实现（保留，如 `SecurityLogStore`/`NoOpPermissionStore`）；**B** 伪层（删除，如 Identity `UserStore`/`RoleStore`、PrintTemplates `TemplateStore`）；**C** 领域模型适配/业务语义门面（保留 + 去 ORM 前缀，如 `FreeSqlTagHitStore`→`TagHitStore`）；**D** 非持久化内存设施（正名 Cache/Holder，如 `CaptchaChallengeStateStore`→`CaptchaChallengeStateCache`）。**完整判例 + 存量台账 + 迁移顺序：`docs/数据访问红线与Store治理.md`**。
> - **新契约命名**：避免 `Store` 后缀——写端口用 `Sink`/`Writer`，读端口用 `Provider`/`Port`/`Manager`；公开契约接口名不随意改（内部测试期允许破坏，按治理文档 §七 顺序执行）。
> - **HK-A5 口径**：实现 `.Abstractions`/主框架 `I*Store` 契约 → 豁免；主包内**新建** `I*Store` → 仍标记（棘轮防新增）；豁免逐条 justification（基线见 `docs/扩展模块健康自检与优化机制.md`）。

### 扩展开发强制 Skill 路由（2026-10-05 新增，2026-10-18 修正路由组合，违反即失败）

> **扩展仓库也是 TKWF 消费方**（用户裁定 2026-10-05）：扩展用主框架 API 开发（消费框架），产物被装配进消费项目——因此**与消费方项目同款强制 Skill 路由**（路由方向面向扩展开发）。**扩展 = "准消费方"**：扩展模块即消费项目中可重用部分拆分为独立模块——门面/Service 设计与消费方领域开发同款（tkwf-service 适用），实体数据底座同款（tkwf-entity 适用）。任何扩展开发任务必须按表格加载对应 Skill，禁止使用通用 Agent 分类或手动编写绕过。

| 任务 | 必须使用的 Skill | 关键参数 | 禁止行为 |
|------|-----------------|---------|---------|
| 新扩展设计（出开发方案/ADR） | **`tkwf-ext-design-principles` + `tkwf-extension`**（先评审协议、后范式底座） | `{Ext}=扩展名` | 禁无阶段确认/无证据锚点的方案；禁在方案中复制原则定义 |
| 扩展方案评审（Oracle 实施前必做）/设计复审/破坏性变更裁定 | **`tkwf-ext-design-principles`**（唯一评审协议；R2 强制 + 本仓 P1–P13；框架级再叠加 `tkwf-design-principles`） | — | 禁"整体符合"式结论；禁跳过阶段确认；禁 Momus 评 TKWF 方案 |
| Store 治理（伪 Store/红线残留清理） | 判定 **`tkwf-ext-design-principles`**（P4/§8 红线/反例库取证）；修复 **`tkwf-extension`** §4.1 | `{Ext}=扩展名` | 禁只删代码不更新指南/README；禁以"先例"抗辩红线；禁为零容忍改名 gaming |
| 扩展整体开发/重构/整改（门面/Store/Service/Initializer/测试宿主/装配） | **`tkwf-extension`**（扩展范式总纲——门面规则/注册形态/测试宿主/铁律） | `{Ext}=扩展名` | 禁手写 Store/构造注入/裸 ORM（红线）；禁通用 category 绕过 |
| 扩展门面/Service 设计（领域服务门面 + 业务规则 + DataService 组合） | **`tkwf-extension` + `tkwf-service`**（扩展=准消费方：扩展范式 + 领域 Service 设计） | `{Ext}=扩展名` | 禁手动写 Service、禁绕过门面范式（DomainServiceBase + AddConstructibleService） |
| 扩展实体设计（Entity 数据底座） | **`tkwf-extension` + `tkwf-entity`**（扩展范式 + 实体声明式编写） | `{Ext}=扩展名` `{Entity}=实体名` | 禁手写 `IDomainEntity`/`[Key]`/`IsFromPersistentSource`（SG1 自动生成） |
| 扩展测试（生产路径 + 契约测试） | **`tkwf-extension` + `tkwf-test`** | `{Ext}=扩展名` | 禁手写测试宿主绕过生产路径（StubDomainUser 掩盖守卫缺陷先例） |
| 扩展 UI 装配面设计（是否出 UI / 包形态 / 命名 / 页面契约 / 路由权限 / 端点前置 / 贡献者落点） | **`tkwf-extension` + `tkwf-extension-ui`** | `{Ext}=扩展名` | 禁页面进主包；禁 RCL 放贡献者；禁按通道数拆包；禁把 PAGE003·004 当编译门控 |
| 消费方接入扩展 UI（RCL 引用 / 白名单拓扑 / 双宿主 / 版本锁 / 验证） | **`tkwf-use-extension` + `tkwf-use-extension-ui`** | `{Ext}=扩展名` | 禁把页面复制进 Domain；禁 R2 做新页面；禁按 UI 包数量定白名单 |
| 消费方 UI 拆回扩展（回收评审与拆包） | **`tkwf-ui-split-back`** | `{Ext}=扩展名` | 禁六标准未满足即回收；禁回收时改路由或权限键 |
| 接入/启用/使用他扩展（引用→白名单→Web 装配→`User.Use` 门面） | **`tkwf-extension` + `tkwf-use-extension`** | `{Ext}=被消费扩展名` | 禁绕过白名单/门面 AOP 路径 |

> **组合语义**：扩展开发任务**必须**含 `tkwf-extension`（扩展范式总纲——铁律/门面形态/注册/测试宿主约定），按子任务叠加 `tkwf-service`（门面/Service 设计）/`tkwf-entity`（实体）/`tkwf-test`（测试）/`tkwf-use-extension`（消费他扩展）。**设计与评审阶段以 `tkwf-ext-design-principles` 为协议入口**（方案设计/方案评审/设计复审/断代裁定），范式底座仍叠加 `tkwf-extension`。
> **前置检查**：接到扩展开发任务时，第一步先加载并阅读对应 Skill 全文，按其规范执行，不得凭记忆或通用做法替代（对齐消费方 `Agents_Use_TKWF.md §7` 前置检查）。
> **Skill 位置**：主框架 `../_TKWF/docs/AE-Kit/skills/{skill名}/SKILL.md`（本仓库通过软链/路径引用，无需手动加载——OpenCode 按 AGENTS.md 路由自动装载）。

> **实践思路**（V0.2.0 起）：扩展模块**可以**采用框架原生开发方式——引入 SG1 分析器 + xCodeGen 生成 DTO/DataService/Conditions/IDomainEntity 实现，与业务领域项目使用同一套开发模式（tkwf-entity / tkwf-service skill）。这使扩展获得自动建表、REST/GraphQL API 暴露、Dto 自动裁剪等框架能力，减少手写样板代码。
>
> **数据访问红线（2026-09-07 用户裁定）**——扩展数据访问层必须遵循以下三条，违反即架构违规：
> 1. **不允许直接使用 ORM（依赖）**——扩展代码不得注入 `IFreeSql`（或其他 ORM）直接写查询/SQL，除非业务有特殊需要**且**框架不可能满足（两条同时成立，否则不可豁免；历史上 DataPort raw SQL 的 UTC DateTime 语义曾为此类，ADR89 `IEntityDAC<T>.UpdateWhereAsync` 落地后已收编，2026-10-03 起零逃生口）；裸 ORM 无委托解析、autocommit、不参与 UoW，破坏事务一致性。发现能力缺口时**先转达框架组**补条件原子/聚合原语（先例：ADR89），而非直接注入 IFreeSql。
> 2. **不允许直接使用 `IEntityDAC<T>`**——扩展不得在自定义 Store/Service 中直接注入 `IEntityDAC<T>` 手写数据访问；须用 SG1/xCodeGen 生成的 DataService（`DomainDataServiceBase`/`DomainReadOnlyDataServiceBase` 派生，`[GenerateController(FromDataService=true)]` 暴露 API）。极少情况需征求用户同意并记录，且不能作为示范（Permissions `EntityDACPermissionStore` 曾为反例，2026-09-07 已委托 `PermissionGrantEntityDataService` 整改；2026-10-03 A 批（ADR88）构造注入改懒加载后彻底合规）。
> 3. **扩展应发挥组装优势**——TKWF 扩展模块机制的价值在于业务领域可灵活组装基础扩展、甚至用扩展机制拆分业务子领域；扩展自身数据访问必须走框架原生路径（SG1 生成 DataService），否则丢弃框架优势、本末倒置。
>
> **标准数据访问路径**：`DataService（DomainDataServiceBase/DomainReadOnlyDataServiceBase）→ IEntityDAC<T>（ORM 无关契约）→ FreeSqlEntityDAC/EFCoreEntityDAC（实现层，UoW 事务绑定）`。扩展只依赖 DataService，不触碰 IEntityDAC/ORM。
>
> **跨表查询（VEntity，2026-09-07 实施）**：扩展需要跨表 JOIN 时——**多对一**（N 行映射 → 1 行主表，JOIN 后行数不变、主键透传唯一稳定）用 **VEntity**（SQL View 实体）：`[Table(Name="vw_...", DisableSyncStructure=true)]` + `[DomainGenerateCode(IsView=true, ViewSql=<PG>, ViewSqlSQLite=<SQLite>, ExposeGraphqlQuery=true)]` + `partial class`（不手写 `IDomainViewEntity`/`IsFromPersistentSource`）。xCodeGen **跳过 VEntity 的 DataService/Conditions 模板**（Engine.cs L42-46）→ 手写只读 DataService（`DomainReadOnlyDataServiceBase<TEntity,TDto>` 2 参数版 + 注入 `IEntityReadOnlyDAC<T>`，绝不用 `IEntityDAC<T>`）+ Initializer `TryAddScoped` 手动注册（VEntity 不自动注册）；不标 `[GenerateController(FromDataService=true)]`（Store 内部能力经门面暴露，GraphQL 经 `ExposeGraphqlQuery` 自动）。**接口不变策略**：视图行映射回原实体，对外接口签名不变。**生产部署**：SyncViewsAsync 只跑开发环境建视图，**生产需 DBA 手动执行 ViewSql**（写入使用指南）。**一对多主从聚合**（DataDictionary/PrintTemplates 带缓存）**不用 VEntity**（行膨胀 + Id 造假键 + 缓存优势），保持两步查询。先例：Identity `vw_UserRoleView` + Notifications `vw_UserNotificationView`（见主框架 `docs/03_扩展模块/VEntity跨表查询升级-开发方案.md`）。
>
> **历史整改记录**：2026-09-07 数据访问红线整改清单与闭环实证见 `docs/纪律依据与沿革.md` §三；判例台账见 `docs/数据访问红线与Store治理.md`。
>
> **"无必要勿增SG"澄清**（2026-09-06 用户裁定）：扩展实体用 `[DomainGenerateCode]`（SG1 原生方式）**不计入"增 SG"**——消费方标准 TKWF 项目 SG1 已接线，扩展实体被自动扫描生成（IDomainEntity/DTO/DataService），**零额外配置**（先例：PrintTemplates/AuditLogging/DataDictionary 全部如此）。"无必要勿增SG"特指**扩展引入独立生成管线/分析器依赖**（如 Permissions.Validation 的 Analyzer，消费方需额外接线）——此类才需权衡"引入 SG 增加消费方配置复杂度/对接管线成本"。**判据：扩展实体是否需要 DTO/DataService/API 生成（有持久化 + 查询/管理需求的实体默认用 SG1）；纯内存/纯运行时扩展（Tagging/Metrics/Dashboard/DataPort 核心）无需 SG1。**
>
> **与"预编译库"模式的关系**：两种模式并存——简单横切扩展（如 Tagging，纯内存服务）保持预编译库；有持久化 + 管理 API 的扩展（如 Permissions V0.2.0）可升级为 SG1 原生。
>
> **扩展启用（V4.9.85，2026-11-28 机制复核修正）**：扩展 DLL 被消费方引用后，SG1 经 `ReferencedAssemblySymbols` 发现 `[TKWFExtension]` 初始化器（生成能力清单）；但**发现 ≠ 启用**——`IsEnabled` 默认 false，三钩子默认不执行。消费方须**两处声明**：① 在 `DomainHostInitializerBase<T>` 派生类上标注 `[TKWFEnabledExtension(typeof(XxxExtensionInitializer<>))]`（编译期白名单，AllowMultiple）；② 覆写 `ConfigureExtensions(ITkExtensionRegistry, IServiceCollection)` 并 `registry.Enable("{扩展名}")`（运行期启用，三钩子才执行）。**只写①不写② = 能力清单聚合但服务未注册**（实测语义；生产先例 DMP-Lite）；纯扩展宿主（自身零领域类型）另有 SG1a 空壳边界，见机制文档 §7。

**csproj 接线要点**（2026-09-15 迁移为 PackageReference 独立构建——主框架包版本集中 `Directory.Packages.props` CPM）：

```xml
<!-- ① 框架抽象引用（[DomainGenerateCode] 属性所在程序集） -->
<PackageReference Include="TKWF.CodeGeneration.Abstractions" />

<!-- ② SG1 分析器：纯 Analyzer 包（analyzers/dotnet/cs/，Roslyn 自动加载）——
     不用 <Analyzer> 元素（Roslyn 增量缓存 bug）/ 不用 OutputItemType="Analyzer" /
     不用 build\refs 预编译 DLL（废弃路径，2026-09-15 迁移前方式）；
     PrivateAssets="all" 防止作为运行时依赖透传给消费方 -->
<PackageReference Include="TKWF.CodeGeneration" PrivateAssets="all" />

<!-- ③ 主框架运行时引用（按需） -->
<PackageReference Include="TKWF.Domain" />
<PackageReference Include="TKWF.Domain.FreeSql" />
</ItemGroup>

<!-- ④ SG1 生成文件排除物理编译（避免重复 Decorator 冲突） -->
<PropertyGroup>
  <EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>
  <CompilerGeneratedFilesOutputPath>$(BaseIntermediateOutputPath)GeneratedFiles</CompilerGeneratedFilesOutputPath>
</PropertyGroup>
<ItemGroup>
  <None Remove="$(CompilerGeneratedFilesOutputPath)\**" />
</ItemGroup>

<!-- ⑤ xCodeGen（可选，仅 Debug 触发）：定义配置路径走 D1 集中化 -->
<PropertyGroup>
  <_XCG_ConfigPath>$(MSBuildProjectDirectory)\.xCodeGen\{扩展名}.xCodeGen.json</_XCG_ConfigPath>
</PropertyGroup>
```

**实体编写要点**（按 `tkwf-entity` skill）：
- 实体标注 `[DomainGenerateCode(UserType = nameof({扩展名}UserInfo), DefaultPageSize = 50)]`，`partial class`
- **不手写** `IDomainEntity`/`IsFromPersistentSource`（SG1 自动生成）
- 用 FreeSql `[Column]` 特性（`IsPrimary`/`IsIdentity`/`Position`），不用 BCL `[Key]`/`[DatabaseGenerated]`
- 扩展自建 `{扩展名}UserInfo : SimpleUserInfo` 作为通用用户类型（扩展不知道消费方 UserInfo 类型）
- **⛔ 红线：内容/JSON 列必须显式 `[MaxLength(-1)]`**：FreeSql 对无 `[MaxLength]` 的 string 缺省映射 `varchar(255)`，承载文本正文/JSON/长回复的字段超 255 即 Pg 22001 插入失败。**禁止裸 string 承载内容**——内容列一律显式 `[MaxLength(-1)]`，标识列按实际上限定长。**存量库加宽**：`UseAutoSyncStructure` 只建新表/加新列、不 ALTER 已有列 → 改实体后须手动 `ALTER TABLE ... ALTER COLUMN ... TYPE text`。**注释约定**：实体/摘要 XML 注释**不得含字面 `MaxLength(-1)` 或 `StringLength = -1`**（HK-A6 取属性前 8 行窗口做自豁免，字面量会掩盖后续误删属性）；统一用「`[MaxLength]` 长度 -1」表述。事故实证与先例见 `docs/纪律依据与沿革.md` §四 4.2。

**注意**：
- SG1 自诊断门禁（V4.9.15+）编译语义判断，不依赖 `TKWFRole`——扩展无需设 TKWFRole 即可接入
- 主框架发布新版本后，升级 `Directory.Packages.props` 中 `TKWF.*` 版本并重新构建验证（PackageReference 模式）
- 扩展作为 DLL 被消费方引用时，SG1 经 `ReferencedAssemblySymbols` 发现扩展内 `[TKWFExtension]` 初始化器——与业务领域 SG1 生成不冲突，二者并存。发现 ≠ 启用：消费方须 `[TKWFEnabledExtension]` 白名单声明 **+ `ConfigureExtensions` 内 `registry.Enable("Name")`** 后三钩子才执行（V4.9.85 ADR47；2026-11-28 复核确认属性不自动置 IsEnabled）

### xCodeGen 生成物管理（.g.cs 入库政策，2026-09-14 裁定）

**标准管线**（实体型扩展固有）：实体 `[DomainGenerateCode]` → SG1 分析器产生元数据（obj/GeneratedFiles Meta/ProjectMetaContext）→ **xCodeGen CLI 生成 `.g.cs`**（`DataService` 基座含 internal 原子转发 `EntityCreateBatchAsync`/`EntitySelectAsync`/`EntityDeleteBatchAsync`、`Entity`/`Dto`/`Conditions`）→ 手写分部 `.cs` 只编写**业务方法**（public 委托包装，对齐 `AuditLogEntityDataService.cs` + `.g.cs` 分部对）。

**`*.g.cs` 入库（不忽略）**——本仓库是**源码库**（消费方 ProjectReference/源码审查），生成物是提交的组成部分：
- fresh clone / CI 必须无前置步骤可构建；提交必须可复现；PR 可见生成物变更。
- `.gitignore` 已移除全局 `*.g.cs` 规则（2026-09-14）；obj/GeneratedFiles 分析器中间产物仍由 `obj/` 规则忽略。
- **重生成纪律**：实体/模板变更后运行 `pwsh .xCodeGen/run-xcodegen.ps1`（单扩展 `-Ext {扩展名}`），将更新的 `.g.cs` 一并提交。**禁止**只改实体不重新生成/提交生成物（= 源码与生成物漂移，曾致 Permissions 生成物 2 周陈旧）。
- 配置集中：`.xCodeGen\extensions\{扩展名}.xCodeGen.json`（`TargetProject` 指向项目；`OutputDir` 用**相对 OutputRoot 的 `..\Entities`/`..\DataServices`** 风格——2026-09-14 修复 permissions 配置曾用绝对式 `..\..\_Framework\...` 导致生成物落入 `_Framework\_Framework\` 重复目录 + 真实文件 2 周未刷新）。
- 测试项目模拟消费方时同样走此管线（先例：`metrics-tests.xCodeGen.json`——测试宿主内实体 → xCodeGen 生成 → 手写分部业务方法）；宿主元数据上下文用 **SG1 生成的 `ProjectMetaContext`**（消费方真实形态，含 ADR61 DataService 自动注册），不手写空桩。
- 本仓库 MSBuild 未导入 `TKWF.Domain.targets`（`_XCG_Run` 构建期自动生成目标不生效）——xCodeGen 由 `run-xcodegen.ps1` 手动驱动（对齐 DMP-Lite 模式的前提是构建期自动生成，未接入则必须入库，二者择一；本仓库取入库）。

### 扩展模块生成物健康自检清单（2026-09-14 审计固化）

实体型扩展迭代收尾时逐项核对（防止重犯 Permissions/Approval 类漂移缺陷）：

| # | 检查项 | 判定 | 失败后果 |
|---|--------|------|---------|
| 1 | 实体型扩展 ↔ `.xCodeGen/extensions/{扩展名}.xCodeGen.json` **1:1 存在** | 每个含 `[DomainGenerateCode]` 实体的扩展必须有配置 | 无配置 → run-xcodegen.ps1 无法重生成 → 生成物陈旧（Approval 4-5 天陈旧先例） |
| 2 | 配置 `OutputDir` 用**相对 OutputRoot 的相对路径**（`..\Entities`/`..\DataServices`），`TargetProject` 存在 | 相对风格 + TargetProject 可解析 | 绝对式路径相对 OutputRoot 解析翻出目录 → `_Framework\_Framework\` 重复目录 + 真实文件不刷新（Permissions 先例） |
| 3 | 实体变更后已重跑 `run-xcodegen.ps1` 并提交 `.g.cs` | git diff 含本次实体对应的 `.g.cs` 变更 | 源码与生成物漂移；提交无法复现 |
| 4 | 生成物时间戳新鲜（提交前核对 `Get-Item *.g.cs | select LastWriteTime`） | 与实体最后变更同日 | 陈旧生成物静默编译通过但内容过时（Permissions/Approval 先例） |
| 5 | 每个 DataService 为"生成 `.g.cs` 基座 + 手写分部业务方法"分部对 | 手写 `.cs` 不含完整 CRUD/构造器（那些在 `.g.cs`） | 手写基座绕过生成管线，消费方路径不忠实（Metrics 测试早期先例） |
| 6 | 测试宿主 `OnRegisterInfrastructureServices` 返回 **SG1 生成的 `ProjectMetaContext`** | 不手写 `IProjectMetaContext` 空桩（`TestMetaContext` 类反例） | 空桩缺 `GetOrCreateInstance`（xCodeGen 读取失败）；缺 ADR61 自动注册验证 |
| 7 | 生成骨架 `.biz.cs` 编译通过 | `.biz.cs` 含 `using System.Collections.Generic;`（EntityEmpty 模板缺陷 2026-09-14 已修源码+部署副本） | 模板回归致 `List<ValidationResult>` 无法解析（CS0246/CS0759） |

**已知缺陷修复记录**：xCodeGen 生成物缺陷（permissions 配置路径、Approval 缺配置、EntityEmpty/DtoEmpty 模板缺 using）见 `docs/纪律依据与沿革.md` §四 4.3。

### 配置分层原则（领域自治，2026-10-06 用户裁定）

> **背景**：认证中心内建标准对内端点（登录/refresh/logout/票据换令牌等）+ 联邦对外端点（`/feberation/*`）设计时裁定——**端点开关等配置按领域自治原则分层**，避免领域决策泄露与安全隐患。

**分层模型**：
- **领域决策**（Domain 配置节，如 `TKWF:AuthCenter`——Initializer/Options）：能力开关（`EnabledAuthTypes` fail-closed）、安全策略（登录保护频控/令牌生命周期/票据白名单/密钥路径）——领域行为经门面 `User.Use<接口>()` AOP 帧内执行。
- **表现层暴露面**（Web 配置节，如 `TKWF:AuthCenter:Web`——WebExtension Options）：路由前缀 `RoutePrefix`、端点 HTTP 映射开关（**仅暴露面，不改变领域能力**）、中间件锚点/挂载。

**判定准则**：开关改变**领域认证行为/安全策略** → 领域配置（Web 层不得覆盖）；开关只控 **HTTP 暴露面** → 表现层配置（装配时按需调整）。

**安全红线**：
1. Web 钩子仅宿主注册（G18 §3）——业务逻辑经 `User.Use<门面>()` AOP 帧内执行，Web 层不持有领域决策
2. 表现层不可关闭领域安全行为（`EnabledAuthTypes` fail-closed 领域层强制，Web 配置**不存在**对应开关——防"Web 层关掉短信频控/口令校验"类绕过）
3. Web Options 是 POCO——只承载暴露面，不镜像领域配置（防双源）
4. 两类配置解耦可测：领域配置变更影响行为（Domain 层测试锁定）；Web 配置变更只影响路由/暴露面（Web 冒烟锁定）

**配置分层倒查与先例**：现有扩展按 P13 倒查（凡「表现层可开关领域安全行为」处需整改），先例落地见 `docs/纪律依据与沿革.md` §四 4.4；全仓盘点/立项/适配通知见 `docs/配置分层收敛-*.md`。


**纪律固化（2026-11-29 用户裁定）**：**影响业务决策的配置只能由领域层持有，不扩散到表现层；仅明确留给表现层选择/配置的暴露面（路由、端点存在性、挂载）才留表现层——配置文件是载体，不等于决策权**。判据三问：① 是否改变领域能力/安全策略/业务规则 → 领域节；② 是否只改 HTTP 暴露面 → Web 节且须是设计时显式声明可配的三级开关清单（声明式 > 初始化器 > 表现层配置）；③ 两处都有 = 双源，禁止。已升格为设计原则 **P13**（`docs/扩展模块机制-设计原理与审核经验.md` §2）；全仓盘点/立项/适配通知见 `docs/配置分层收敛-*.md`。

### 构建/编译操作纪律

- **dll 被占用（`CS2012`/`file in use by another process`）时，用 `dotnet build-server shutdown` 优雅关闭 MSBuild/VBCSCompiler 编译服务器**，而非强杀进程——编译服务器是常驻进程（MSBuild node + Roslyn compiler server），强杀会留下孤儿进程/状态损坏；shutdown 后重试构建即可。若 shutdown 后仍占用，再检查是否残留 dotnet 测试宿主进程。
- **批量改写既有文件（脚本/正则替换）必须保留原文件换行与 BOM**：先 `ReadAllBytes` 探测 `CRLF vs LF` 与 BOM，再以相同格式写回；禁止固定换行或无 BOM 全量重写，否则产生整文件伪 diff；改完用 `git diff --stat` + `git ls-files --eol` 自查，并跑 `pwsh scripts/check-text-encoding.ps1` 验编码。事故实证见 `docs/纪律依据与沿革.md` §四 4.5。

### 测试纪律（受影响面定向测试——2026-10-11 用户裁定）

**三级分层**：**L0 编译门**（slnx 构建 0 错误——每次变更必做）→ **L1 受影响面定向测试**（按变更类型矩阵，每次变更收尾必做）→ **L2 全量回归**（42 项目 ~1948 用例分批——**发布/tag 前 + 契约包变更 + 主框架 lockstep + 不定期**，非每次）。

**变更类型 → 必测受影响面**（判定依据 = 依赖拓扑反向图）：

| 变更类型 | 必测受影响面 |
|---------|------------|
| 契约包变更（`*.Abstractions`） | 契约实现方 + 编排消费方 + 契约实现库（平台库）——建议 L2 |
| 主框架 CPM/DLL 升级 | 编译门先筛 + 框架转达清单重点面 + **L2** |
| 单扩展内部（无契约/框架） | 该扩展测试 + 直接消费方 |
| 扩展门面/端点/Web 装配钩子 | 该扩展测试 |
| 平台库（`Federation.{平台}`） | 该库 + Federation 主包 |
| 文档/配置 | 编译门即可（Options 默认值影响行为 → 该扩展测试） |

> **判定方法**：csproj ProjectReference 反向图（改了 X → 测 X + 所有引 X 的项目）+ grep `using TKWF.Ext.{Xxx}.Abstractions`（契约消费方）+ 框架组转达清单（如 Iter-6 A1-A5 明确 AuthCenter/Federation）。详细矩阵 + 工具化见 `docs/测试纪律-受影响面定向测试.md`。

---

## 变更记录（路由）

> 本文件为自动加载指令，**仅保留纪律与路由，不记录变更日志/流水/实证**。本仓变更记录见 [`docs/纪律依据与沿革.md`](./docs/纪律依据与沿革.md) §一；完整历史时间线见 [框架仓 `03_扩展模块/变更记录.md`](../_TKWF/docs/03_扩展模块/变更记录.md)；实证依据与路由规则说明见 [`docs/纪律依据与沿革.md`](./docs/纪律依据与沿革.md)。
