# ADR-WeChatOperations-总开关单一权威与业务审计

> **版本**：v0.1 ｜ **状态**：已实施（WeChatOperations V0.11.0，2026-12-01）
> **关联**：`docs/WeChatOperations/v0.11.0-T40-4项契约缺口补齐-开发方案.md` §3.1/§11；`转达回复-T40-4项契约缺口-扩展组裁定.md` §二.1/§三.4；`v0.11.0-T40-4项契约缺口-审核报告.md`

---

## 目的与目标

为「消息业务总开关」提供一条**受控写路径**（权限键 + 业务审计）和一个**唯一权威的生效值口径**：AdminUI 展示的 `EffectiveEnabled` 与微信回调实际行为恒一致。读者 3 句话内明白：权威在 FeatureManagement 的 `WeChatOperations.MessageBusiness`（Global 层 DB 值），管理门面只是带权限/审计的投影；读侧通过定义级声明锁定 Global-only，写侧失败即中止并恢复。

## 问题

1. **无受控写面**：V0.11.0 之前 `IWeChatOperationsStatusService` 只有只读四卡；Options `MessageBusinessEnabled` 只是启动期默认（`false` 为硬关），运行时切换只能走 FeatureManagement 通用管理 API（无权限键、无业务审计）。
2. **读口径分叉风险**：管理门面直读 FeatureManagement Global 行（`GetFeatureValuesAsync(Global, null)`），而 handler 用 `GetValueAsync(name, User)` 走 User→Role→Tenant→Global→default 分层解析——若存在非 Global 层同名行，页面显示与实际回复不一致。
3. **两个错误修法**：① `GetValueAsync(name, user: null)` 是 **no-op**——`FeatureManager` 内部 `user ?? User` 回落 Manager 自身帧用户（与 handler 同帧同一人），分层照旧；② handler 改走 `GetFeatureValuesAsync(Global)` 是 Store 直读、旁路版本号缓存，消息热路径逐条打库（性能回退）。
4. **审计机制误用**：框架 `AuditLogFilterAttribute<TUserInfo>` 是宿主全局过滤器（调用级审计），扩展非泛型门面无法也不能另行标注；手工写 `IAuditLogStore` 会与其重复且伪造 ServiceName。

## 使用场景

| 场景 | 使用方式 |
|---|---|
| AdminUI 读写开关 | `GET/POST /api/wechat-ops/message-business`（Query/Manage；body `SetMessageBusinessEnabledRequest`；返回 `MessageBusinessStateDto` 含 `OptionsOverride`） |
| 微信事件回调（匿名游客帧） | handler 的 `IsMessageBusinessEnabledAsync` 读同一 feature；`AllowedProviders=["Global"]` 对所有帧生效 |
| 已认证帧（测试/管理端直调） | 读侧同样 Global-only；非 Global 层同名行即使存在也不生效（**FeatureManagement v0.5.0 起写侧亦 fail-closed 拒绝非 Global 层：`FEATURE_PROVIDER_NOT_ALLOWED`**；存量死值行可经 `DeleteValueAsync` 或巡检 SQL 清理） |
| 未启用 AuditLogging 的宿主 | `IBusinessAuditWriter` 未注册 → WARN 跳过，不影响开关生效（按需启用 AuditLogging） |
| 存量库升级 | 巡检 `SELECT * FROM "TKWF_FeatureValue" WHERE "Name"='WeChatOperations.MessageBusiness' AND "ProviderName" <> 'Global';`，存量行对匿名回调本就从未生效，可清理 |

**不适用边界**：本 ADR 不改变 FeatureManagement 的分层模型（对其他 feature 仍有效）；不强制消费方启用 AuditLogging；不做在线发布（tag 只确认版本）。

---

## 决策

1. **新受控门面**：`IMessageBusinessService`（`MessageBusinessService : DomainServiceBase` + `[DiContractIgnore]` + `[GenerateController]` + `AddConstructibleService`）；feature 名硬编码常量 `WeChatOperationsFeatureNames.MessageBusiness`，签名不接受 name 参数（防退化为通用 Feature 写面）。
2. **写路径**：`SetValueAsync(name, "true"/"false", FeatureProviders.Global, null, ct)`；写后读回 + 业务审计；**审计严格失败 → 补偿恢复旧值 + 抛错**（`SaveStrictAsync`，对齐 P7"不静默降级"）；补偿用 `CancellationToken.None`（防止请求取消导致补偿失效）。
3. **审计**：`IBusinessAuditWriter.SaveStrictAsync(BusinessAuditEntry)`（Actor/Target/Before/After/ActionType=Configured）；不手工写 `IAuditLogStore`（避免与宿主全局调用级审计重复）。
4. **单一权威**：在 `WeChatOperationsFeatureDefinitionContributor` 的 `FeatureDefinition` 声明 `AllowedProviders = [FeatureProviders.Global]`——由 FeatureManagement 读侧过滤 `ResolveViaProvidersAsync` 强制跳过 User/Role/Tenant（及自定义 Provider），对所有帧生效且保留版本号缓存；handler/门面代码不改。
5. **文档约束**：指南/回执写明"非 Global 行读侧无效"与定义存在前提（定义缺失时读侧回退分层，但生产匿名回调帧仍 Global-only）；**FeatureManagement v0.5.0 起写侧 fail-closed 拒绝非 Global 层（`FEATURE_PROVIDER_NOT_ALLOWED`）**，`DeleteValueAsync` 保留清理通道；`Definition_DeclaresGlobalOnlyAllowedProviders` 测试锁定定义形状，防 SG1 聚合漂移。

## 影响面

| 面 | 影响 |
|---|---|
| 端点 | +2（`GET/POST /message-business`）；扩展总端点 35→38 |
| 依赖 | +`TKWF.Ext.AuditLogging.Abstractions`（L2 契约包，optional 消费，不加硬 `[TKWFExtensionDependency]`） |
| 行为 | 写侧非 Global 层覆盖不再影响读（此前生产匿名回调帧本就无效）；审计失败写端点失败并恢复 |
| 验证 | WeChatOperations 260 + Consumer 9 全绿；slnx 0 错误；端点 HTTP 冒烟 200 |

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-01 | 初稿（V0.11.0 T40 实施 + Oracle 裁定 A 的 AllowedProviders 实现 + 复审闭环） |
