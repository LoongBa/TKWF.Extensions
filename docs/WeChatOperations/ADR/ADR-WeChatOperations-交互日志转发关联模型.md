# ADR-WeChatOperations-交互日志转发关联模型

> **版本**：v0.1 ｜ **状态**：已实施（WeChatOperations V0.11.0，2026-12-01）
> **关联**：`docs/WeChatOperations/v0.11.0-T40-4项契约缺口补齐-开发方案.md` §3.4/§3.5/§3.6；`转达回复-T40-4项契约缺口-扩展组裁定.md` §二.4/§三；`v0.11.0-T40-4项契约缺口-审核报告.md`

---

## 目的与目标

让运营页单条交互日志能查到本次消息的**外部转发终态**（成功/失败/超时），同时不歪曲网关既有语义、不把异步终态写成过期快照。读者 3 句话内明白：交互日志只存**关联键 + 决策快照**（`MsgId`/`ForwardLogId`/`ForwardAction`），终态以 `ForwardLogId` 指向的 `TKWF_WeChatMessageForwardLog` 行为准；`SyncProxy` 接管与重复重推本来就不写交互日志，须到转发日志视图查。

## 问题

1. **直接加 `Forwarded`/`ForwardResult` 不成立**：`InteractionLogEntity` 原本**没有 MsgId**，与 `MessageForwardLogEntity`（按 ChannelId+MsgId 索引）无可靠关联键；`SyncProxy/PreprocessSync` 成功返回 `Handled=true` 早返回，**根本不写交互日志**；`AsyncCopy` 决策时只到 `Queued`，终态由后台作业异步回写，静态字段会长期过期。
2. **事件类消息无 MsgId**：Subscribe/Click/LOCATION 两侧（交互日志与转发日志）MsgId 均为 null，只能按 `(ChannelId, OpenId, 时间窗)` 关联。
3. **无查询可达性**：原 `ListForwardLogsAsync` 仅 channelId+from+to（500 上限），按 Id 取一行只能扫列表；新索引若无查询参数配对，只是对高写入量日志表的写放大。
4. **值域语义易误读**：`ForwardAction` 有 5 个值（含 `LocalFallback=5`），且 `ForwardAction=1` 同时覆盖"网关未决策 / NoRule / LocalOnly 规则命中"——不做门控会让页面把"网关整体没开"渲染成"命中 LocalOnly"。

## 使用场景

| 场景 | 使用方式 |
|---|---|
| 交互日志详情看转发终态 | 取 `ForwardLogId` → `GET /gateway/forward-logs?forward_log_id=`（按行 Status 判 Queued/Success/Fail/Timeout/NoRule/SkippedDuplicate） |
| 从转发日志反查交互行 | `GET /channels/{cid}/logs/interactions?msg_id=`（配对索引 `TKWFIX_WeChatInteractionLog_Channel_Msg`） |
| 网关关闭 / 未启用 | `ForwardAction=null`、`ForwardLogId=null`（区别于 LocalOnly 规则命中：后者 Action=1、LogId=null） |
| SyncProxy 失败降级 | `ForwardAction=5`（LocalFallback）+ `ForwardLogId` 指向 Fail/Timeout 行 |
| SyncProxy 成功 / 重复重推 | 不写交互日志——只在 `/gateway/forward-logs` 可见；页面须知（本 ADR 不改变该语义） |
| 事件类消息 | MsgId 双侧为 null，只能按 (ChannelId, OpenId, 时间窗) 关联 |
| 导出（FollowAnalysis） | **Out of Scope**——前端本地导出 CSV，后端不新增端点 |

**不适用边界**：本 ADR 不改变回复决策/计数口径；不把异步终态冗余进交互日志；不引入跨聚合写（后台作业不回写交互日志）。

---

## 决策

1. **实体**：`InteractionLogEntity` 追加 3 个 nullable 列（Position 14/15/16，不重编号既有列）——`MsgId`（`string?`，`[MaxLength(100)]`，标识列非内容列）、`ForwardLogId`（`long?`）、`ForwardAction`（`int?`，1=LocalOnly/2=AsyncCopy/3=SyncProxy/4=PreprocessSync/5=LocalFallback，null=无网关决策）；追加 `(ChannelId,MsgId)` 索引。
2. **快照源**：`GatewayRouteResult` 增尾参 `long? ForwardLogId = null`（内部 record 非 wire），所有创建转发日志行的分支回填行 id（重复跳过×2 / NoRule / AsyncCopy / SyncProxy 成功 + 4 条失败路径）；无日志行路径为 null。
3. **写入门控**：handler 的 `RecordInteractionAsync` 仅在 `_forward.MatchedRule != null || _forward.ForwardLogId != null` 时写 `ForwardAction`，否则 null（区分"无网关决策"与"LocalOnly 规则命中"）；`_forward` 为单请求实例状态（与 `_trace` 同款，11 处 `Gateway.RouteAsync` 后赋值）。
4. **查询可达性**：`ListForwardLogsAsync` 增可选 `msgId`/`forwardLogId`；`ListInteractionsAsync` 增可选 `msgId`（索引配对）。
5. **页面告知契约**：转达回复与使用指南明示三条限制（接管/重复不入交互日志；事件 MsgId 双 null；开关模块级全局）；"SyncProxy 接管补写交互行"登记为后续增强候选，需 DMP 确认。
6. **导出**：Out of Scope（用户裁定）——前端本地导出，页面 TODO 关闭。

## 影响面

| 面 | 影响 |
|---|---|
| 实体/DTO | +3 列 +1 索引；xCodeGen Entity/DTO/Conditions/DataService `.g.cs` 已重生成并提交 |
| 契约 | `GatewayRouteResult` 尾参（默认 null，13 处构造零改动）；2 个查询各增可选参数（命名实参兼容、位置实参需重编） |
| 数据库 | 3 个 nullable 列经 `UseAutoSyncStructure` 自动加列；存量 Pg 大表建索引用 `CREATE INDEX CONCURRENTLY`（指南给出 DBA 脚本） |
| 验证 | AsyncCopy/LocalOnly/NoRule/SyncProxy 失败与成功语义锁 + 列形状锁 + 查询过滤器测试；260 + 9 全绿 |

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-01 | 初稿（V0.11.0 T40 实施，含 Oracle 方案评审与 code-reviewer 两轮审核闭环） |
