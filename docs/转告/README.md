# 转告索引（跨组转达正文已统一迁至框架仓）

> **2026-11-29 统一裁定**：扩展组发起的跨组转达正文统一落框架仓 `../_TKWF/docs/03_扩展模块/转达/`（权威纪律见该目录 `_转达-回复-通知纪律与模板.md`）。
> 本目录**不再新增正文**；仅保留本索引，供历史链接与检索跳转。

## 迁移映射（旧路径 → 框架仓规范路径）

| 旧路径（本仓，已删） | 新路径（框架仓） |
|---|---|
| `docs/转告/2026-11-20-B1B2三方处置转告.md` | `_TKWF/docs/03_扩展模块/转达/转达-B1B2三方处置记录-请框架组核实.md` |

## 转达索引（扩展仓发起 → 框架仓 `docs/03_扩展模块/转达/`；闭环后按纪律归档）

| 日期 | 转达 | 状态 | 关联方案 |
|------|------|------|----------|
| 2026-12-24 | `转达-公开BuildImportDefinition-请框架组实施.md` | ✅ 已闭环归档（框架 v4.10.189 `175979a8`：`BuildImportDefinition` 改为 `public`；扩展侧 lockstep 后删反射直调） | `docs/DataPort/v0.2.0-DataPort-数据形状定案与反射收口-开发方案.md` §2.1 |
| 2026-12-24 | `转达-DataPort核心运行库流式续传与导出能力评估-请框架组评估.md` | ✅ 已闭环归档（框架 v4.10.189：四项维持边界、本轮不实施；未来窗口建议不早于 v4.10.190，需用户排期） | `docs/DataPort/v0.2.0-DataPort-数据形状定案与反射收口-开发方案.md` §2.3/§2.4 |
| 2026-12-24 | `转达-ExposeGraphqlQuery默认fail-open敏感视图-请框架组评估.md` | ✅ 已闭环归档（框架 v4.10.189/ADR166：查询暴露默认 fail-closed，8 个扩展 VEntity 已显式 false 零改动） | `docs/Notifications/v0.7.0-私密面与本地化存储模型定案-开发方案.md` §Oracle C7（Notifications v0.8.0 / Identity v0.7.0） |
| 2026-12-24 | `转达-Metrics-Funnel时间缺失与AnalyticsSpecValidator未知status-请框架组实施.md` | ✅ 已闭环归档（框架 v4.10.191：Funnel 时间缺失显式抛 `MetricDefinitionException` + `ValidateSpecStatus` status 白名单仅 `active|deprecated` 与 `manifest.specKey` Ordinal 一致性；扩展侧已 CPM lockstep + 翻转测试锚点 + 补 Funnel 断言） | `docs/Metrics/v0.3.0-Metrics-边界定案与正确性收口-开发方案.md` §3.2/§3.3 |

## 规则

- 新增转达：直接在框架仓 `docs/03_扩展模块/转达/` 按 `转达-{主题}-{请框架组...}.md` 命名创建。
- 框架组回执：落 `_TKWF/docs/02-迭代开发/V4/v{版本}-{主题}-框架组回执.md`；扩展组核验后在源转达状态行更新。
- 闭环：按框架纪律「结论入正式文档 → `历史归档/README.md` 登记 → `git rm` 正文」，本索引同步删除对应行。
