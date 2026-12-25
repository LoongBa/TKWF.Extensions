# Agents_TKWF_Ext — TKWF.Extensions 开发规则

> 本仓库的**开发规则**。所有 Agent（AI）与人工开发者在本仓库内执行任何开发、文档、版本操作时，必须遵守本文件。
> 本文件由 OpenCode 自动加载（见项目 `opencode.json` 的 instructions 配置）。
> **本仓库执行主体**：【TKWF 扩展模块开发组】（简称**扩展模块组** / **扩展组**）——负责本仓库（TKWF.Ext.* / TKWF.Federation.* 扩展包）的设计、开发、测试、文档与发布；与**主框架组**（../_TKWF，机制/框架内核）、**消费方组**（DMP-Lite / EduPlatform 等）协作。跨组请求以「转告」形式提出并跟踪，不代改他仓。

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

> **维护/提交归属裁定（2026-09-16）**：**主框架中扩展模块相关内容**（`_TKWF/docs/03_扩展模块/` 全目录 + 主框架文档中扩展模块状态段落）**由本仓库负责维护与提交**——因本仓库是 public（扩展模块内容对外可见、随扩展演进），主框架仅作物理承载。即：扩展模块相关文档的增改由本仓库侧执行并直接提交到主框架 git（含 push，不打 tag），不依赖框架组代劳；框架机制基座（D17/ADR37-39 等）仍归主框架维护。

---

## 2. 版本体系

- **独立版本**：每个扩展从 **v0.1.0** 起，MinVer 自动管理；各扩展 **csproj 设 `<MinVerTagPrefix>{扩展名}/v`** 只匹配自己的前缀 tag（如 `Permissions/v0.9.0` → 版本 `0.9.x`），**扩展间版本完全独立、互不影响**；契约包（`*.Abstractions`）独立 tag 独立演进；**公共内容（构建基建/无扩展归属）用无前缀 `v` tag**（既有 `v0.1.0`~`v0.8.2`）。与主框架版本**完全独立**（各打各的 tag）。
- **文档版本**：文档自身的迭代记录，不与产品版本混用。

---

## 3. 迭代开发流程

1. 编写扩展**使用指南**：`docs/{扩展名}/xxx-使用指南.md`（公开，随 NuGet 发布）
2. 编写扩展**设计文档/开发方案**：`docs/{扩展名}/xxx-开发方案.md`（**公开**本仓库，2026-09-15 裁定后新方案落公开仓库；历史方案在私有主框架，渐进迁移）
3. **方案评审（实施前必做）** → 由 **Oracle** 评审开发方案（Momus **仅评审** `.sisyphus/plans/` 目录下的工作计划，不评审 TKWF 开发方案）；**Oracle 须加载 `tkwf-ext-design-principles`（L2 评审协议：阶段确认→三问→冲突序→P1–P13 对表→证据锚点输出）**；默认两轮——**R1 求最优**（不预设原则束缚，允许推翻现状/先例，但输出须含阶段确认与适配影响面）、**R2 合规复审**（强制加载 L2 + 本仓 `docs/扩展模块机制-设计原理与审核经验.md` P1–P13；涉及框架级机制/门控再叠加 `tkwf-design-principles`）；简单变更（单文件 / 无对外契约 / 无诊断码 / 不涉跨模块协议 / **不触及原则定义** 五项全满足）可一轮，审核报告须记录判定依据；连续 2 次限流失败转分片评审，不得静默跳过。结论 `PASS WITH CONDITIONS` 须逐条闭环后修订方案，`FAIL`/`BLOCKER` 须修订后重审
4. 评审通过后按方案实施（代码 + 测试）
5. 涉及架构决策 → 编写 **ADR**：`docs/{扩展名}/ADR/ADR-{扩展名}-{title}.md`（公开本仓库；历史 ADR 在私有主框架，渐进迁移）
6. **代码审核**：开发完成 → 调 **`code-reviewer`** 做迭代级代码审核（逐文件审 + 双向有效性/回归证据核查，见 §8 审核-修复闭环）→ **由 Sisyphus（主 Agent）汇总评审意见、编写/更新审核报告**——Sisyphus 职责：① 从 code-reviewer 报告提炼整改清单（文件+行号+动作+优先级+依赖），② 按 §8 并行分派规则安排修复（无依赖条目可并行 deep1~8），③ 修复完成后**按需二次审核**（code-reviewer 复审；用户点名时主代理亲自审核），④ **亲自编写/更新**审核报告（不得把报告撰写委派给子代理）→ 落 `docs/{扩展名称}/vX.Y.Z-*-审核报告.md`（**公开**，2026-09-15 裁定；历史报告在 `_TKWF/docs/03_扩展模块/{扩展名称}/`）
   - **适配通知按需编写（2026-12-01 裁定，对齐主框架 §2 步骤 6）**：**需要消费方适配**（触发四轴任一：对外契约/端点签名、SG 生成物（消费方须重编）、配置/接线、数据迁移）→ 写**单文档**落 `docs/适配通知/`，内部按「消费方（项目组）必做 / 扩展模块组自查」分节，不按对象拆分；命名跟**驱动源**——扩展迭代 `v{扩展版本}-{扩展名}-{主题}-适配通知.md`、框架 lockstep `v{框架版本}-适配通知.md`、治理主题 `{主题}-适配通知.md`；通知头含**状态行**（tag / 本地部署 / 在线发布三态，对齐 §5 双轨）。**纯措辞更新或无需适配 → 不写适配文档**，审核报告必含**「适配状态」行**（`无需适配 / 已通知（附文档链接）/ 待适配`，禁止留空）；**有适配时必须发出文字通知**消费方（DMP-Lite / EduPlatform 等）按文档自查适配，**仅落文件未通知 = 收尾未完成**。**通知与回执纪律（2026-12-22 用户裁定）**：只要发出文字通知即视为通知完成；**如无必要，不再索要回执、不设「待回执」门禁**（确需反馈的场景在通知正文写明反馈入口即可，不一刀切；**反馈未必等于回执**——阻塞/疑问/建议属反馈而非回执，二者不混同）；项目方主动发来的文字回执由**用户**决定是否粘贴回来或落档（我方不追、不代建档）；适配状态写「已通知（附文档链接）」（仅确有待办项未完成时才写「待适配」）。
7. **迭代收尾自检**：`pwsh build/build-ext-healthcheck.ps1`（L1，可 `-Scope`）→ 报告落 `docs/健康自检/`；P0/P1 清零（存量债务见基线）后进入推送
8. 更新**主框架** `_TKWF/docs/03_扩展模块/任务看板.md`（状态勾选）
9. **推送（push）但不打 tag** → **tag 必须征求同意**（见 §5）。**收尾核对（push 前）**：① 适配状态闭环——有适配 → 已文字通知消费方（仅落文件未通知 = 未完成）；无需适配 → 审核报告已显式注明；② 本迭代关联转达收到框架组回执 → 已核验并更新源转达状态行（见 §3 提交纪律·跨组转达落点）。
10. **更新扩展清单（发布新扩展或更新扩展后，硬性；2026-12-23 用户裁定）**：同步 `_Framework/{Ext}/extension.manifest.json`（新增扩展必须建；能力/选型/成本/替代关系变化时更新）+ `docs/适配通知/*.md` front matter（有适配时创建/更新）→ 运行 `pwsh build/gen-versions.ps1` + `pwsh build/gen-catalog.ps1` 重生成并提交 `docs/versions.json` + `catalog/v1/`（git-tracked）；`pwsh build/gen-catalog.ps1 -Check` 须零漂移（CI `catalog-check` + 健康自检 HK-D4 兜底）。**清单未更新 = 发布未收尾**。

> **方案评审 / 代码审核 / 审核报告 工具分工**（对齐主框架 ada41e32）：
> - **方案评审统一用 `oracle`**（实施前必做）。`momus` 只能评审 `/.plan`/`.sisyphus/plans/` 目录下的工作计划，对本仓库开发方案评审**不可用**（实测基础设施错误），不要重试。
> - **代码审核统一用 `code-reviewer`**（迭代级代码审核：逐文件审 + 双向有效性/回归证据核查；修复后按需二次审核）。
> - **审核报告由 Sisyphus 编写**（汇总 `code-reviewer` 意见 + 修复任务分派与复核），不得把审核报告撰写本身委派出去。

> **主框架扩展模块文档提交（2026-09-16 裁定）**：步骤 6/7 产生的**主框架 `_TKWF/docs/03_扩展模块/` 文档增改由本仓库侧直接提交到主框架 git（含 push，不打 tag）**——不依赖框架组代劳（见 §1 维护/提交归属裁定）。

> **债务纪律（2026-12-25 用户裁定）**：框架与扩展模块设计开发**不留架构债、技术债**；确需遗留的，必须在方案/审核报告/健康自检基线中**明确登记**（内容、原因、责任/去向、解决节点），并**尽快解决**；禁止以“后续再议/已有先例”为由长期挂账，棘轮基线只是显式登记载体、不是免债。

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
- **扩展部署收口脚本（2026-10-26 新增，对偶框架 `_TKWF\build\build-deployment.ps1`）**：`build\build-ext-deployment.ps1`——扩展 DLL 日常由 `_PushToRefs` 构建后自动推送 `%TKWFDeployPath%\build\refs\`（与框架 DLL 混驻）；**但消费方（DMP 等）csproj 对扩展实际引用 `%TKWFDeployPath%\build\extensions\refs\`——脚本收尾已补 `build\refs` → `build\extensions\refs` 同步（对齐框架 `build-deployment.ps1` 第 1b 步）；历史遗留/未同步时手动同步或跑框架脚本**），但**项目已删除/重命名 → refs 孤儿 DLL 永不被覆盖**（框架 -Cleanup 同型问题扩展侧无解），需脚本收口。使用场景：
  - **发布后/定期一致性收口**：`.\build\build-ext-deployment.ps1 -Cleanup`（清空 refs 扩展 DLL → 重建 slnx → 全量推送 → 孤儿清理）
  - **单扩展快速重推**：`.\build\build-ext-deployment.ps1 -Ext {扩展名}`（构建指定扩展 → _PushToRefs 推送）
  - **消费方引用源同步（2026-11-27 实证）**：脚本收尾自动把 `build\refs` 扩展 DLL/`*.xml` 同步到 `%TKWFDeployPath%\build\extensions\refs\`（DMP 等 csproj 实际引用此路径；被占用时 WARN 提示重跑）
  - **只读巡检**：`.\build\build-ext-deployment.ps1 -SkipBuild -NoCleanOrphans`（孤儿只报不删）
  - **边界铁律**：只碰 `TKWF.Ext.*`/`TKWF.Federation.*` 前缀，**绝不碰框架 DLL**；孤儿判定 = refs 扩展 DLL vs 全仓库 csproj 合法产出名（排除 `Federation.Template` 占位符）；`-Zip` 仅打包扩展 DLL（框架全量 zip 归框架脚本）

---

## 6. 跨仓库引用规则

- **主框架引用（2026-09-15 迁移为 PackageReference）**：扩展项目通过 **PackageReference** 引用主框架 NuGet 包（`TKWF.Domain` / `TKWF.Utility` / `TKWF.Core` / `TKWF.Domain.FreeSql` / `TKWF.BackgroundJobs(.Quartz)` / `TKWF.Utility.DataPort(.Providers.MiniExcel)` / `TKWF.CodeGeneration.Abstractions` 等，版本集中管理于 `Directory.Packages.props` CPM）——**独立于主框架源码构建/发布**（消费方亦按 NuGet 模式使用，提前暴露兼容问题；无需检出 `../_TKWF`）。
- **SG1 分析器**：实体扩展经 `<PackageReference Include="TKWF.CodeGeneration" PrivateAssets="all" />` 引入——该包为**纯 Analyzer 包**（`analyzers/dotnet/cs/`，Roslyn 自动加载），**不要**用 `<Analyzer>` 元素 / `OutputItemType="Analyzer"`（Roslyn 增量缓存 bug）/ `build\refs` 预编译 DLL（废弃路径）。
- **扩展间引用**：扩展间依赖走 ProjectReference（编译期确定，打包时自动转版本依赖），不走运行时能力发现。
- **双模式并存**：本地开发/扩展仓库构建 = PackageReference（主框架包）；若需调试主框架源码新 API，可临时切 ProjectReference 或等主框架发新包——**消费方视角与 NuGet 模式一致**。
- **双模式引用开关（2026-09-16 方案 B 定案 DLL 模式，用户裁定）**：`UseLocalFw`（`Directory.Build.props` 集中定义，默认 `true`）——`true` = **DLL 模式**（本地联调：DLL 引用部署根 `$(TKWFDeployPath)\build\refs\`（对齐消费方 DMP-Lite，**零跨仓库源码耦合**）；`false` = **NuGet 发布**（PackageReference，CI/发布用，`ci-publish.yml` env `UseLocalFw: 'false'` 验证真实消费方视角）。实现：**不导入主框架 `TKWF.Domain.targets`**（其会无条件注入 build/refs 的 Analyzer，与扩展纯 Analyzer NuGet 包冲突——Roslyn 增量缓存 bug）；Directory.Build.props 自建集中 DLL 引用块（Core/Utility/Abstractions/Domain + 运行时传递依赖）+ 各扩展 csproj 按需 `Reference`（CodeGeneration.Abstractions/Domain.FreeSql/特殊包）。扩展 csproj 引用块按 `Condition="'$(UseLocalFw)' == 'true'"` 条件化；命令行 `-p:UseLocalFw=false` 覆盖。**CI Analytics 门控**：4.10.27（含 Utility.Analytics）发布前 `ANALYTICS_ENABLED=false` 排除 Analytics（nuget 模式 restore 失败），CI 用显式项目列表（slnx 不支持按属性排除项目）。**DLL 模式维护**：主框架源码构建后 `F:\TKWF_FRAMEWORK_PATH\build\refs\`（TKWFDeployPath）自动同步（源码树 refs 与部署根经 `_PushToRefs` 双写）——升级主框架包需重同步部署根。**Analytics 本地走 DLL 即可**（部署根 Utility 4.10.28 含 Utility.Analytics）。**⚠️ V4.10.32（A+ 阶段 4）SG Analyzer 版本锁**：SG1 分析器（`TKWF.CodeGeneration`）**恒用 NuGet 纯 Analyzer 包**（DLL 模式**不**从部署根 refs 挂 `<Analyzer>`——refs DLL 缺 Roslyn 依赖，且 AGENTS §6 裁定废弃该路径）。**破坏性后果**：主框架破坏性版本（如 v4.10.32 删旧桥/Data 类）发布后，扩展 DLL 模式（运行时用部署根 4.10.32 DLL + Analyzer 用 NuGet 旧包）会**编译失败**（旧 SG 生成物引用已删类型 / 新 Initializer 调 `CreateContributorInstances` 在旧 Abstractions 缺失）——**必须等主框架新包发布 + CPM 升级（`Directory.Packages.props`）后验证**。扩展侧 A+ 阶段 4 代码（3 Initializer 编译期化 + 39 .g.cs 死 using + xCodeGen 模板）已验证就绪，待 4.10.32 CPM 升级后全量验证。—— **✅ 状态闭环（2026-09-22）**：4.10.32 CPM 升级已全量验证（8ac0ff9，slnx 构建 0 错误 + 全量测试全绿）；**v4.10.33（i18n 国际化 Phase 1，零破坏性影响实证）CPM 升级亦已全量复验**——12 包 4.10.32→4.10.33（Directory.Packages.props），slnx 构建 0 错误 + 29 测试项目全绿（1385 用例），扩展侧零代码改动（新增 `TKWF.Framework.Localization` 主框架内部设施，扩展无需引用）；**v4.10.34（i18n Phase 2——构建时发射器 + JsonFileLocalizationContributor + 漂移守卫，零强制迁移实证）CPM 升级复验**——11 包 4.10.33→4.10.34，slnx 构建 0 错误 + 29 测试项目全绿（1394 用例），扩展侧零代码改动（注：CPM TKWF.* 实为 11 包非 12，此前注记笔误）；**v4.10.37（ADR82 Core 解耦 Localization 编译期强依赖——EnumDisplayName 键化契约 + G11–G14 收尾，零强制迁移零代码调整）CPM 升级闭环**——11 包 4.10.34→4.10.37（Directory.Packages.props），slnx 构建 0 错误 + 29 测试项目全绿（1394 用例），扩展侧零代码改动（框架组逐项核查实证：扩展仅 3 处消费 IFrameworkLocalizer 接口契约未变、无 FrameworkResources/[Display(ResourceType)] 使用、G11–G14 零直接消费；NuGet 依赖拓扑 Localization 承载 Core→Domain/Utility 对引 TKWF.Domain 的扩展传递语义无变化；详见主框架 `docs/03_扩展模块/v4.10.37-扩展模块组通知与自查说明.md`）。⚠️ 已知测试竞态备忘：`FileManagerTests.ConcurrentUpload_SameFolderSameName_SameContent_IdempotentNoException` 单独 filter 跑稳定失败（双并发预查 null 撞 UX 约束转业务异常）、全量并行跑通过——V0.2.0 既有竞态（依赖"后完成者读到先行者已提交"时序），非 v4.10.37 回归（v4.10.37 无数据访问/事务行为变更），留待 FileManagement v0.3.0 加固。—— **✅ 已闭环（2026-10-01）**：FileManagement v0.3.0 竞态加固——主表 `UX_ManagedFile_Folder_Name` 约束败者重查按内容决策（同 SHA256 → 幂等返回既有 / 不同内容 → 复用已写 Blob 追加新版本），消除"该目录下已存在同名文件"误报；并发测试稳定通过（同内容 + 新增强制双成功用例，文件模式 SQLite 规避 `:memory:` 单连接池争用）；版本号并发冲突语义不变。**v4.10.39（分组聚合 API——FreeSqlQueryableExtensions GroupByAsync/GroupCountAsync×2/GroupSumAsync，Oracle 评审 PASS + 13/13 SQL 下推断言测试）CPM 升级与扩展侧适配闭环（2026-10-01）**——11 包 4.10.37→4.10.39（Directory.Packages.props；⚠️ `TKWF.CodeGeneration` 恒 NuGet 纯 Analyzer 包，框架 4.10.39 未打 tag 未发布 NuGet（nuget.org 最新 4.10.38）→ **暂锁 4.10.38 桥接**（4.10.39 仅运行时 FreeSql 改动不动 CodeGeneration.Abstractions，兼容；框架发布后同步提升））；**✅ 发布闭环（2026-10-01）**：框架 tag v4.10.39 触发 CI 全链路发布（32 个 TKWF.* 包 + TKWF.XCodeGen tool 推 nuget.org，含 TKWF.CodeGeneration 4.10.39 纯 Analyzer 包）——CPM **全量 lockstep 4.10.39**（Directory.Packages.props 解除 4.10.38 桥接），slnx 构建 + 全量测试复验；**扩展侧试点替换完成**（对齐框架审核报告 §六）：AuditLogging V0.4.2 `CountByServiceAsync`/`CountByUserAsync`、SecurityLog V0.3.1 `GetTopFailedByUserAsync`/`GetTopFailedByIpAsync` → `GroupCountAsync(key, topN)` SQL 下推（GROUP BY+COUNT+ORDER BY COUNT DESC+LIMIT，替代 `Take(100_000)`+内存 GroupBy；空白键过滤 `!string.IsNullOrWhiteSpace` 下推 SQL）；Tagging V0.4.3 `GetFrequencyAsync`（复合键 TopN）+ `GetDimensionDistributionAsync`（`GroupByAsync` 原语 count 降序）SQL 下推，**`GetTrendAsync` 保留内存分桶**（V0.4.3 决策：Week 周一零时无 SQL 可翻译表达式 + 键序与 TimeBucket 序语义不一致，命中窗口通常数千行）；**测试项目双模式条件化根因修复**（26 个测试 csproj：TKWF.* 包条件化 + Domain.FreeSql/CodeGeneration.Abstractions DLL 引用 + 补 FreeSql.DbContext/FreeSql.Extensions.Linq——DLL 模式下 Domain.FreeSql DLL 引用不传递其 NuGet 依赖，此前依赖测试项目无条件的 Domain.FreeSql nuget restore 传递，4.10.39 未发布即暴露）；slnx 构建 0 错误 + **31 测试项目 1499 用例全绿**（新增 3 用例：三扩展 SQL 下推断言）；使用指南补依赖条件说明（FreeSql 管线前置 + ORM 边界 ADR15 + 趋势保留内存决策 + HitTime UTC 写入约定）。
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

> **⛔ 红线：不手写 Store（2026-10-05 显式强化——AuthCenter 归层阶段 1 曾犯，已回退）**：**禁止创建任何 `I{Xxx}Store`/`{Xxx}Store`（DataService 薄包装）**——SG1/xCodeGen 生成的 DataService 已提供全部 CRUD 原子方法（`EntityGetAsync`/`EntitySelectAsync`/`EntityCreateAsync`/`EntityUpdateAsync`/`EntityUpdateWhereAsync`/`EntityCreateBatchAsync`/`EntityDeleteBatchAsync` 等），**领域服务门面直接经 `User.Use<XxxDataService>()` 懒加载组合即可，不需要也不允许再包一层 Store**（CRUD 与 DataService 完全重叠 = 伪层；settings `ISettingStore`/Permissions `EntityDACPermissionStore` 曾为反例）。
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
> **数据访问红线整改清单**（2026-09-07 盘点 → **已全部完成，2026-09-07 当日闭环**，2026-09-10 复核确认）：
> - ✅ 规则 1 违规（裸 IFreeSql）10 扩展：Settings/Emailing/BlobStoring/Account/DataDictionary/PrintTemplates/Identity/AuditLogging/DataPort/Notifications——全部委托 DataService（374 测试全绿）
> - ✅ 规则 2 违规（直接 IEntityDAC）：Permissions `EntityDACPermissionStore` → 委托 `PermissionGrantEntityDataService`（47/47 全绿）
> - ✅ 移除 10 个 Initializer 手动 DataService 注册（SG 自动注册覆盖生产）；测试 Host 补模拟注册
> - 见主框架 `docs/03_扩展模块/ADR-扩展数据访问红线.md`（整改清单 + 决策完整记录）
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
- **⛔ 红线：内容/JSON 列必须显式 `[MaxLength(-1)]`（2026-11-14 事故固化——DMP 微信菜单 Pg 22001）**：FreeSql 对无 `[MaxLength]` 的 string 缺省映射 `varchar(255)`（SQLite/Pg=255，SqlServer=NVARCHAR(255)），承载文本正文/JSON/长回复的字段一旦超 255 即 Pg 22001 插入失败。**禁止裸 string 承载内容**——内容列（文本/JSON/完整对象序列化）一律显式 `[MaxLength(-1)]`（无界字符串约定：Pg/SQLite=text、SqlServer=nvarchar(max)，先例 FeatureValueEntity/PlatformCredentialEntity）；标识列（Id/Code/Key/Name 等）按实际上限定长（100/200/500）。事故实证：`MenuSnapshotEntity.MenuJson`/`MenuVersionEntity.BeforeJson|AfterJson`/`MaterialEntity.Content`/`InteractionLogEntity.Content|ReplyContent|MatchTraceJson` 7 列漏标 → 生产 22001（2026-11-14 DMP 微信菜单拉取首发命中）。**存量库加宽**：`UseAutoSyncStructure` 只建新表/加新列、不 ALTER 已有列 → 改实体后须手动 `ALTER TABLE ... ALTER COLUMN ... TYPE text`（对齐 FeatureValueEntity v0.3.0 注释先例）。**注释约定（2026-12-25 实证）**：实体/摘要 XML 注释**不得含字面 `MaxLength(-1)` 或 `StringLength = -1`**——HK-A6 取属性前 8 行窗口做自豁免，注释写该字面量会掩盖后续误删属性（变异实弹假绿）；统一用「`[MaxLength]` 长度 -1」表述。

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

**已知缺陷修复记录**（2026-09-14）：permissions.xCodeGen.json 绝对式路径 bug；Approval 缺配置（4-5 天陈旧 + 缺 Conditions）；EntityEmpty.cshtml 模板缺 `using System.Collections.Generic`（源码 `_TKWF/_xCodeGen/xCodeGen.Cli/Templates/` + 部署 `%TKWFDeployPath%/xCodeGen/Templates/` 双修）。
> **DtoEmpty 模板缺陷（2026-10-01 MFA 引导发现）**：DTO 骨架 `.g.cs` 生成侧同样缺 `using System.Collections.Generic;`（`List<ValidationResult>` 解析失败 CS0246）——MFA 3 个 DTO `.cs` 骨架已手工补 using；模板源（`DtoEmpty.cshtml`）待框架组随 xCodeGen 迭代修复（记录待报，勿重复手工补丁）。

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

**倒查待办（2026-10-06 登记）**：现有扩展设计择机按此原则倒查（如 FeatureManagement Provider 链分层、RateLimiting 分区、Notifications 偏好路由、Settings 分层读写等）——凡"表现层可开关领域安全行为"处需整改。

**先例落地**：AuthCenter 对内端点（`AuthCenterWebOptions` `TKWF:AuthCenter:Web`）+ Federation 对外端点（`FederationWebOptions` `TKWF:Federation:Web`）均按此分层设计（2026-10-06 迭代）；领域侧 `AuthCenterOptions`（`TKWF:AuthCenter`）/`FederationOptions`（`TKWF:Federation`）承载能力/安全决策。

**纪律固化（2026-11-29 用户裁定）**：**影响业务决策的配置只能由领域层持有，不扩散到表现层；仅明确留给表现层选择/配置的暴露面（路由、端点存在性、挂载）才留表现层——配置文件是载体，不等于决策权**。判据三问：① 是否改变领域能力/安全策略/业务规则 → 领域节；② 是否只改 HTTP 暴露面 → Web 节且须是设计时显式声明可配的三级开关清单（声明式 > 初始化器 > 表现层配置）；③ 两处都有 = 双源，禁止。已升格为设计原则 **P13**（`docs/扩展模块机制-设计原理与审核经验.md` §2）；全仓盘点/立项/适配通知见 `docs/配置分层收敛-*.md`。

### 构建/编译操作纪律

- **dll 被占用（`CS2012`/`file in use by another process`）时，用 `dotnet build-server shutdown` 优雅关闭 MSBuild/VBCSCompiler 编译服务器**，而非强杀进程——编译服务器是常驻进程（MSBuild node + Roslyn compiler server），强杀会留下孤儿进程/状态损坏；shutdown 后重试构建即可。若 shutdown 后仍占用，再检查是否残留 dotnet 测试宿主进程。
- **批量改写既有文件（脚本/正则替换）必须保留原文件换行与 BOM**：先 `ReadAllBytes` 探测 `CRLF vs LF` 与 BOM，再以相同格式写回；禁止固定用 `` `r`n `` 拼接或无 BOM 全量重写——否则产生整文件伪 diff（2026-11-05 实证：42 个 csproj 被写成 CRLF 而仓库为 LF → 1163 行伪 diff，需二次修复）；改完用 `git diff --stat` + `git ls-files --eol` 自查。全局同款规则见 `~/.config/opencode/opencode.jsonc` instructions。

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

## 变更记录

> 完整历史时间线（2026-08-30 起，各扩展模块 + 全局机制变更）见 [框架仓 03_扩展模块/变更记录.md](../_TKWF/docs/03_扩展模块/变更记录.md)——2026-10-05 移出（AGENTS.md 被 OpenCode 自动加载，超长记录占上下文 ~50%，用户裁定合并一条时间线）。此处仅保留最近 3 条。

| 日期 | 版本 | 变更内容 |
|------|------|---------|
| 2026-12-25 | — | **✅ 债务纪律固化（用户裁定）**：框架与扩展模块设计开发**不留架构债、技术债**；确需遗留必须在方案/审核报告/健康自检基线中**明确登记**（内容、原因、责任/去向、解决节点）并**尽快解决**，禁止以“后续再议/已有先例”长期挂账（棘轮基线不是免债）——落 `Agents_TKWF_Ext.md` §3、`docs/AGENTS.md` 核心规则、`docs/扩展模块机制-设计原理与审核经验.md` §2 横向纪律、`docs/扩展模块健康自检与优化机制.md` §4 |
| 2026-12-23 | — | **✅ 扩展清单纪律固化（用户裁定）**：**发布新扩展或更新扩展后必须更新扩展清单**——落 `Agents_TKWF_Ext.md` §3 步骤 10 + §5 清单更新纪律、`docs/目录结构与版本管理规则.md` §3.3 发布检查清单 4b、`docs/AGENTS.md` 核心规则、`README.md` 机器可读目录节；`docs/扩展模块健康自检与优化机制.md` 补 HK-D4 行；`build/healthcheck-doc-invariants.json` 增不变量（Agents 必含「更新扩展清单」+`gen-catalog.ps1`） |
| 2026-11-07 | — | **✅ Permissions V0.9.9 — 暴露面收敛补全（DMP-Lite 裁定）**：`GetGrantedNamesByProviderAsync`（`HashSet<string>` 返回，与 V0.9.7 Key 版同型 GraphQL 不可映射）经 `ExcludeMethods` 一并排除——ExtI 6→**5 方法**、消费方控制器 3 生成物双方法 0 命中（清缓存重建实证）；`PermissionChecker` 直调零影响；Permissions 51 + Consumer 5 全绿 + slnx 0 错误；tag `Permissions/v0.9.9` + refs 刷新（0.9.9.0） |
| 2026-11-06 | — | **✅ CPM lockstep 4.10.112 → 4.10.113（三版合并 v4.10.111+v4.10.112+v4.10.113；CodeGeneration 锁 `4.10.113-local`）——ADR129 SG1b fallback 过滤链单源修复（本仓转达缺陷已根治）+ Permissions 回退纯 ExcludeMethods**：**① 框架内容**——v4.10.111 = CTRB001/PAGE001 判据修正退役；v4.10.112 = ADR128 字段消歧三码（WARN012/013/ERR005）；**v4.10.113 = ADR129** = 本仓 2026-11-06 转达的 fallback 缺陷修复（`ExcludeMethods`/`IncludeMethods`/`[GenerateControllerMethod]` 在非泛型扩展 DataService 生效——此前仅 `[GenerateIgnore]` 有效）+ TKWCTRL007 诊断补齐 + Service 目标 `[GenerateIgnore]` 修复；**② lockstep**——11 正式号 4.10.112→4.10.113 + `TKWF.CodeGeneration`/`TKWF.CodeGeneration.Abstractions` 双锁 4.10.112-local→**4.10.113-local**（local-feed 双包刷新，`project.assets.json` 实证）；⚠️ nuget.org 在线最新仍 4.10.105（非对外期攒批）——NuGet 模式/CI restore 待在线发布；**③ Permissions 回退**——`GetGrantedNamesByProviderKeyAsync` 移除 `[GenerateIgnore]` 回退为**纯 ExcludeMethods**（ADR129 生效实证：ExtI 6 方法、消费方控制器 3 生成物 0 命中）；**④ 诊断核对**——TKWCTRL007/WARN012/WARN013/ERR005/CTRB001/PAGE001/GEN007/WARN007 **全 0**（slnx 0 错误 0 警告）；本仓无其他 Service 目标 `[GenerateIgnore]`（唯一处即 Permissions，已移除，无误标）；**⑤ 验证**——Permissions 51 + Consumer 5 + **L2 全量 45 项目 2569 用例全绿（0 失败 0 跳过）** |
| 2026-11-06 | — | **✅ Permissions V0.9.7 — GEN007/WARN007 同源暴露面修复（DMP-Lite 转达方案 A）**：`GetGrantedNamesByProviderKeyAsync`（返回 `Dictionary<string, HashSet<string>>`，GraphQL 不可映射）被 SG2a 暴露面扫描 → GEN007；绕行不引 Permissions 则 WARN007。**根因双层**：(a) 内部归因查询本不应暴露管理 API；(b) 扩展 DataService（非泛型、无具体 TUser）走 SG1b「TUser 推断失败 fallback 路径」——该路径**只认 `[GenerateIgnore]`、忽略 `ExcludeMethods`**（主框架缺陷已转达）；实测纯 ExcludeMethods 无效。**修复**：`[GenerateIgnore]`（优先级最高）+ ExcludeMethods 双保险 → ExtI 7→6 方法、消费方控制器 0 命中；Store 直调零影响。验证 Permissions 51 + Consumer 5 全绿 + slnx 0 错误；tag `Permissions/v0.9.7` + refs 刷新 |

