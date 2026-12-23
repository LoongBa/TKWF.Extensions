# ADR-Notifications-敏感视图经门面暴露策略

> **版本**：v1.0
> **状态**：已实施（Notifications v0.8.0 + Identity v0.7.0，2026-12-24）
> **日期**：2026-12-24
> **关联**：`ADR-Approval-敏感视图经门面暴露策略.md`、`ADR-PrintTemplates-敏感视图经门面暴露策略.md`、`ADR-OrganizationUnit-敏感视图经门面暴露策略.md`、`ADR-DataDictionary-敏感视图经门面暴露策略.md`（先例）；框架 F4 OwnerFilter / F11 默认收敛候选（回溯审查）

## 目的与目标

把含私密/归属数据的 VEntity 视图统一为**显式 `ExposeGraphqlQuery = false` + 经门面/仅本人守卫**，不等待框架 OwnerFilter / 默认收敛机制落地；读者 3 句话内明白：敏感视图不能经 GraphQL 直读，只能在门面/仅本人端点内按服务端身份读取。

## 问题

### 问题现象

- `UserNotificationView`（收件箱：UserId/State/ReadTime/Name）与 `UserRoleView`（用户-角色归属）的 `[DomainGenerateCode]` 一直为 `ExposeGraphqlQuery = true`（VEntity 默认值），任何 GraphQL 客户端可绕过仅本人 REST/门面直接查询（水平越权面）。
- 其余 6 个 VEntity（ApprovalTaskView/PrintTemplateVersionView/UserOrganizationUnitView/DictionaryItemView/AuthSurface×2）已按各自 ADR 显式关闭，形成不一致。

### 触发场景

- 消费方装配 HotChocolate 且暴露 `[DomainGenerateCode]` VEntity 的 GraphQL 查询面（VEntity 默认开放 Query）；
- 攻击者已认证（任意低权限用户）直接 GraphQL 查询他人收件箱/角色归属。

### 现有方案的不足

- 依赖"开发记得关"不可靠：默认 `true` 即裸暴露；
- 等待框架 F4（OwnerFilter）/ F11（默认收敛）未排期——安全面不能依赖未来机制；
- 仅在 REST 端点做仅本人校验不封闭 GraphQL 直读旁路。

## 使用场景

| 场景 | 使用方式 |
|---|---|
| 收件箱读取 | `GET /api/notifications/inbox`（`UserNotificationViewQueryService.GetMyInboxAsync`，userId 取 `IDomainUser`，仅本人）或 `INotificationInboxService` 门面 |
| 用户角色读取 | `GET .../identity/user-roles`（`UserRoleViewQueryService.GetMyRolesAsync`，仅本人）或 `IUserManager` 门面 |
| 新 VEntity 敏感面 | 默认即应显式 `ExposeGraphqlQuery = false`，数据经门面/仅本人端点暴露 |

**不适用边界**：非敏感公开视图确需 GraphQL 直读时另行安全评估后显式开启；本 ADR 不改变 VEntity 视图 SQL/列结构；GraphQL 元数据生成在 SG1b/SG2 侧以 `ExposeGraphqlQuery` 单源发射。

---

## 决策

1. `UserNotificationView` 与 `UserRoleView` 显式 **`ExposeGraphqlQuery = false`**（附敏感视图 XML 注释）。
2. 既有门面/REST 路径保持单一数据通道（`INotificationInboxService` + `UserNotificationViewQueryService`；`IUserManager` + `UserRoleViewQueryService`）——均以服务端身份解析 userId，仅本人。
3. 负向测试：反射 `[DomainGenerateCode]` `ExposeGraphqlQuery == false` + `IsView == true`（Notifications/Identity 测试项目）；既有仅本人/他人不泄露/无上下文拒访测试保留。
4. 记入审计表：全仓 8 个 VEntity 全部显式关闭（Approval/PrintTemplates/OU/DataDictionary/AuthSurface×2 既有 + Notifications/Identity 本次）。
5. 转达框架组：`ExposeGraphqlQuery` 默认 `true` 属 fail-open 设计（新 VEntity 忘关即裸暴露），建议默认收敛/增加诊断码（见框架仓转达）。

## 影响面

| 面 | 影响 | 处置 |
|---|---|---|
| GraphQL 暴露面 | 收紧（两个敏感视图不再有 GraphQL 根字段） | breaking（安全修复，内部测试期直接断代）；消费方改 REST/门面 |
| REST/门面 | 零变化 | 既有端点与门面不变 |
| 生成物 | 无结构变化（元数据特性变更） | 消费方重编即可（SG 侧按特性） |
| 数据/迁移 | 无 | 无 DDL |

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-24 | 初版——UserNotificationView/UserRoleView 显式关闭 GraphQL（v0.8.0/v0.7.0），全仓 8 VEntity 审计一致；转达框架默认 fail-open |
