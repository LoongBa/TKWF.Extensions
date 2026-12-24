# 转达回复：DMP-Lite 四项历史转达 / 跨仓契约裁定

> **日期**：2026-12-25｜**发起**：TKWF 扩展模块组｜**对象**：DMP-Lite（文字回复，不设独立回执门禁）
> **依据**：DMP-Lite `docs/02-迭代开发/ADR/ADR16-跨门面改密双写事务例外与退出条件.md`、`V0.x/v0.10.11-AuthCenter批量factor查询缺口-转扩展组.md`、`V0.x/v0.10.10-微信管理UI契约缺口-转扩展组.md`、`V0.x/v0.10.11-认证扩展能力缺口-转扩展组.md`；本仓代码/版本 tag 事实源
> **总体结论**：4 项均为历史遗留、非当前版本阻断；1 项纳入排期（E1）、1 项需用户同意补 tag（E7）、其余逐项裁定关闭或维持现状并登记已知边界。E4/E9 文档漂移本轮已修。

---

## 一、CO-EXT-ADR16 — AuthCenter 跨门面原子双写契约（ADR16 退出条件）

**裁定：不提供跨门面原子双写契约；维持 ADR16 有界例外；给出「单一写者」替代边界与 UoW 复测建议。**

- **不提供理由（P5 依赖倒置 / P8 归属）**：AuthCenter 不应知道消费方 `PlatformAdmin` 表；提供「扩展内原子改密门面」需反向依赖消费方表或把平台管理员业务表下沉进认证扩展，均破坏领域归属。跨门面双写契约只会把有界例外固化为长期跨仓耦合。
- **推荐替代边界（单一写者，现有能力已就绪）**：`IAuthAccountService.SetPasswordAsync(uid, newClientHash, salt)` / `ChangePasswordAsync(...)`（`_Framework/AuthCenter/IAuthAccountService.cs:44,49`，v0.9.0 起）已在同一 UoW 内完成凭据 CAS 写 + `TokenVersion++` + 密码历史追加 + `MustChangePassword` 清除。平台管理员改密若由 AuthCenter 单点写凭据与 TokenVersion，`PlatformAdmin` 凭据列退化为映射/投影，则从根上**消除双写**，ADR16 例外自然退出；该方向属跨仓架构演进，需独立方案 + Oracle 评审，不列近期排期。
- **立即可复测项**：ADR16 的反例实证写于框架 v4.10.188/190 之前；框架 v4.10.188 `4e69f31b`（`FreeSqlEntityDAC` per-call repo 绑定当前 UoW）+ v4.10.190 `StaticDomainInterceptor` 同 scope 修复（C1/C2）后，建议 DMP 在 4.10.194 上复测 `ITransactionManager.BeginAsync(Serializable)` 两例回滚判据；若转绿即可按 ADR26 退役护栏而无需任何扩展新契约。
- **现状确认**：上述两条均未落地前，ADR16 有界例外与 `PlatformCredentialTransactionGuard` 维持现状，扩展侧不要求 DMP 改动。

## 二、CO-EXT-FACTOR — AuthCenter 批量 factor 查询缺口

**裁定：正式关闭本单，不纳入 AuthCenter 排期；DMP 维持逐账号分页判定即可。**

- **理由**：审计为低频运维巡检，当前逐账号 `IAuthFactorService.ListByUIdAsync` 与认证判定同源、无正确性缺陷；`ListByUIdsAsync`（方案 A）/ `GetUsablePasswordFactorUIdsAsync`（方案 B）在当前仅单一消费方场景下会固化「可用口令 factor」谓词到公开契约或扩大内部批量查询面，违反 P2 单一事实源与 YAGNI。
- **无需新契约的替代**：若未来大租户实测成为瓶颈，DMP 作为消费方可直接经 SG1 生成的 `AuthFactorEntityDataService.EntitySelectAsync` + Conditions（`FactorType == Password && SecretHash != ""`）一次查询完成覆盖判定，无需扩展新增门面方法；如确需扩展契约，另立方案 + Oracle 评审。

## 三、CO-EXT-UI1010 — v0.10.10 微信管理 UI 契约缺口 E1–E9

| # | 裁定 | 依据 / 后续 |
|---|---|---|
| **E1**（ops 通道目录端点 + status 权限渗漏） | **确认属实，纳入排期**（WeChatOperations 下一功能线 v0.13.0 + WeChatChannels 协同，P1；UI 拆回之前完成） | `_Framework/WeChatOperations/WeChatOperationsStatusService.cs:56,79` 仍经 `User.Use<IChannelConfigService>()` 传递性要求 `WeChatChannels.Query`，ops 域无目录端点。方向：WeChatChannels.Abstractions 增非暴露内部只读契约（无 `[RequirePermission]` + `[GenerateIgnore]`），WeChatOperations 增 `GET /api/wechat-ops/channels` 瘦 DTO 目录门面（`Source` 徽标区分 DB/静态），status 改走内部读；需独立方案 + Oracle 评审 |
| **E2**（实体→DTO + `WeChatOperations.Abstractions` 拆包） | **不采纳当前排期，正式关闭本单**（并入未来 UI RCL 拆回时统一立项） | v4.10.92 ADR117/118 已恢复 SG3 客户端 DTO/代理生成，DMP 现行 UI 走 R2 无 RCL 路径，无第二消费方需要纯契约包；v0.12.0 契约面收缩已解决非 wire 方法污染；REST wire JSON 不泄漏 ORM 实现。若将来启动「UI 拆回扩展仓」六标准，届时按实体→DTO + Abstractions 拆包与主包 lockstep 发布 |
| **E3**（ops 写路径通道校验） | **裁定方案 A（维持现状）**，登记为已知边界 | 通道存在/启用治理权归 WeChatChannels；方案 B 会引入跨扩展写态校验 + `CHANNEL_NOT_FOUND/DISABLED` 破坏性语义（P5/P7）。E1 目录端点提供权威 `IsEnabled` 列表后，UI 陈旧信号判断进一步加固，无需 ops 写路径硬校验 |
| **E4**（`DeleteChannelAsync` XML 文档漂移） | **确认属实，本轮已修** | `_Framework/WeChatChannels.Abstractions/IChannelConfigService.cs` 与 `_Framework/WeChatChannels/README.md` 已改为「服务端 `IChannelUsageGuard` 门禁，`CHANNEL_IN_USE`，`Reason` 面向终端用户，日志类/菜单版本放行；消费方无需 UI 侧计数预检」 |
| **E5/E6**（DMP 文档纠偏 / 治理面栈命名） | DMP 已自行处理，扩展侧无动作 | — |
| **E7**（`WeChatChannels.Abstractions` 三端点 + 守卫发布锁） | **代码已实现，但尚未打 tag 发布；需用户同意补 tag** | 5 REST 端点 + `IChannelUsageGuard` + `WeChatOperationsChannelUsageGuard` 已在主线实现（`WeChatChannels/README.md:83` 标「待发布 2026-11-27」），但最新 tag 仍为 `WeChatChannels/v0.1.1` + `WeChatChannels.Abstractions/v0.1.1`（2026-11-05）；本地 refs DLL 显示 `0.1.2.0`（tag 后 MinVer 自增）。按 §5 需用户同意后打 `WeChatChannels/v0.1.2` + `WeChatChannels.Abstractions/v0.1.2` 并刷新清单；打 tag 前 DMP 不应按已发布版本锁定 |
| **E8**（守卫覆盖 Federation/TrustCenter） | **确认为已知限制，P2 后续排期** | `IChannelUsageGuard` 已是多实现 SPI，需 Federation（FollowEvent/FollowState/SsoChannelRegistry）与 TrustCenter（AuthorizationCode）各自实现；当前文档已显式标注 best-effort，非本批阻断 |
| **E9**（`ISsoChannelRegistryService` 弃用清理） | **确认已停用新装配；弃用注记本轮已补，契约 `[Obsolete]` 属性排后续文档/契约批** | `_Framework/Federation/FederationExtensionInitializer.cs:79-84` throw-factory 守卫停用 `DbChannelRegistry`，微信通道 DB 权威归 `WeChatChannels`（Priority=100）；本轮已在 `SsoChannelRegistryService.cs` XML 与 `_Framework/Federation/README.md` 补弃用说明；DMP seed 迁 WeChatChannels（P7）由 DMP 自行推进 |

## 四、CO-EXT-AUTH1011 — v0.10.11 认证扩展能力缺口 E1/E2

**裁定：E1/E2 均正式关闭，不纳入 AuthCenter 排期；DMP 保留现状、不再等待双源迁回。**

- **E1（`IAccountProvisioningService` / `ProvisionAccountRequest`）**：DMP 认证迁移已基于现有 `IAuthAccountService` / `IAuthFactorService` 契约完成，本地 provisioning 适配器是当前唯一消费方且已稳定；再引入一步式 provisioning 契约属单消费方预建抽象（P2/YAGNI）。未来若出现多消费方共同诉求，另立方案 + Oracle 评审落 `AuthCenter.Abstractions`。
- **E2（服务端一次性初始密码安全协议）**：**不采纳服务端接收明文初始密码**——SecurePassword 协议（`ADR-密码策略与口令协议`）的核心约束是客户端 PBKDF2 600000 派生、服务端零明文/零降级；服务端明文入口会成为等效口令通道并扩大审计/日志暴露面。推荐替代：平台侧生成一次性随机口令，由发起端按 SecurePassword 协议计算 `clientHash+salt` 后经 `IAuthAccountService.SetPasswordAsync` 落库，明文仅在一次性展示中存在、不进服务端日志/持久化。
- **E3–E5**：DMP 已确认随后续认证/档案迭代消化，扩展侧无新增动作。

---

## 五、需要用户确认（非 DMP 侧阻断）

- **E7 补 tag**：是否同意创建并推送 `WeChatChannels/v0.1.2` + `WeChatChannels.Abstractions/v0.1.2`（同一提交），随后 `build-ext-deployment.ps1 -Cleanup` 与清单重生成。按 §5，任何 tag 操作须事先征得同意。

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-25 | 初版——四项历史转达逐项裁定；E4/E9 文档漂移当场修复 |
