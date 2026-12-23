# ADR-Notifications-本地化读取模型（key+args 存储 + 读者 culture 解析 + 快照兜底）

> **版本**：v1.0
> **状态**：已实施（Notifications v0.8.0，2026-12-24）
> **日期**：2026-12-24
> **关联**：`docs/Notifications/v0.5.0-通知本地化-开发方案.md` §五 D5（原远期候选）；ADR31 框架 i18n（`IFrameworkLocalizer`）；框架仓转达

## 目的与目标

定案 D5 收件人 culture 差异化显示名模型：`NotificationEntity` 存 **`DisplayNameKey` + `DisplayNameArgsJson`**（另有发布快照 `DisplayName` 兜底），查询投影**按读者当前 culture** 经 `IFrameworkLocalizer` 解析；避免发布后（尤其后台 job 默认 culture 发布）收件人永远读不到己方语言，且不破坏未启用本地化/存量行的快照语义。

## 问题

### 问题现象

- v0.5.0 发布时解析快照：`NotificationEntity.DisplayName` 存发布上下文 culture 文本；后台 job（非 HTTP）发布默认 culture（通常英文）快照，多语言收件人读取只得英文，无法差异化；`NotificationEntity` 无 key/args 存储，事后改表改 DTO 成本高。
- `NotificationDefinition` 无参数化显示名（`{0}`/`{1}`）能力，业务模板（订单号等）只能预拼字符串。

### 触发场景

- 多语言租户、后台 job 批量发布、跨文化收发通知；
- `DisplayNameKey` 带 `{0}` 参数的动态显示名。

### 现有方案的不足

- 维持发布快照：收件人 culture 差异无解（D5 原远期记录）；
- 改存 key 但读侧不解析：key 原文展示/落库词法；
- 依赖客户端自行映射：多端重复实现、与 IFrameworkLocalizer 资源约定脱节。

## 使用场景

| 场景 | 使用方式 |
|---|---|
| 定义带参数/本地化显示名 | `new NotificationDefinition(name, displayName, key).WithDisplayNameArgs(args...)`（key 约定 `Notifications/Definition_{Name}`） |
| 收件箱读取 | `GET /notifications/inbox`（按读者当前 culture 解析，`IFrameworkLocalizer` 未注册/未命中回退快照） |
| 后台 job 发布 | 发布快照=默认 culture；快照兜底；读者读取时按自身 culture 解析 |
| 未启用本地化/存量行 | `DisplayNameKey/DisplayNameArgsJson` 为 NULL → 原样返回 `DisplayName` 快照（零行为变化） |

**不适用边界**：不改通知正文/`DataJson` 本地化（业务自决）；不接管客户端 UI 渲染；不含每收件人自定义翻译（仅 culture 维度）；不提供按 key 的全文搜索。

---

## 决策

1. **存储**：`NotificationEntity` 新列 `DisplayNameKey`（`[MaxLength(256)]` nullable）+ `DisplayNameArgsJson`（JSON 字符串数组，`[MaxLength(-1)]` nullable）；`DisplayName` 快照列加宽 `[MaxLength(-1)]`（内容列红线，带参数解析结果可超 256 防 Pg 22001）。生产 DDL 见使用指南 §七（加列 + ALTER COLUMN + 重建 `TKWFV_UserNotificationView`，存量 NULL 零回填）。
2. **发布**：`NotificationPublisher` 落 key/args + 解析快照 `DisplayName`（发布上下文 culture；未注册/未命中/空串/格式异常→回退 `definition.DisplayName` 原文）。
3. **读取**：`UserNotificationViewQueryService` 经 `User.GetOptionalService<IFrameworkLocalizer>()`（域帧内可选）按读者当前 culture 解析 key（有 args 用 `localizer[key, args]`），覆盖 DTO `DisplayName`；DTO 字段全保留（含 key/args，非敏感）；门面不返回视图显示名（解析只在查询投影）。
4. **单源解析器** `NotificationDisplayNameResolver`（发布 `ResolveForPublish` / 读 `ResolveForRead` 共用 `ResolveCore`）：统一未命中/空白/`resolved == key`/args JSON 损坏/`FormatException` 回退快照；`WithDisplayNameArgs` 校验 key 非空、args 非空且无 null。
5. **后台 job 约定**：非 HTTP 上下文 `CultureInfo.CurrentUICulture` 为默认文化 → 快照落默认语言；测试覆盖默认 culture 发布 + 读者 zh-CN 解析。
6. **资源约定**：key `Notifications/Definition_{Name}`；参数模板 `{0}`/`{1}`（`string.Format`）；severity `Notifications/Severity_{Value}` 既有约定不变。

## 影响面

| 面 | 影响 | 处置 |
|---|---|---|
| Abstractions/DTO | `UserNotificationViewDto`/`NotificationEntityDto` 增字段（生成物重生成入库） | 消费方重编 |
| 表/视图 | `TKWF_Notification` +2 列 + DisplayName 加宽；视图投影新列 | 生产 DBA 执行 DDL/重建视图（指南 §七）；开发自动 |
| API 行为 | 读取 DTO DisplayName 按读者 culture 解析（未启用本地化零变化） | 适配通知（已列） |
| 测试 | Notifications 84 + SignalR 14 + Identity 71 全绿 | — |

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-24 | 初版——D5 定案实施（v0.8.0）；Oracle PASS WITH CONDITIONS C1–C7 闭环（FormatException/列加宽/共享解析器/损坏 args 测试/注释/转达） |
