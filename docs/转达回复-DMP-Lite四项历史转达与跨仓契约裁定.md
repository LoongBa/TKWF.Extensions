# 转达回复：DMP-Lite 四项历史转达 / 跨仓契约裁定

> **日期**：2026-12-25｜**发起**：TKWF 扩展模块组｜**对象**：DMP-Lite（文字回复，不设独立回执门禁）
> **依据**：DMP-Lite `docs/02-迭代开发/ADR/ADR16-跨门面改密双写事务例外与退出条件.md`、`V0.x/v0.10.11-AuthCenter批量factor查询缺口-转扩展组.md`、`V0.x/v0.10.10-微信管理UI契约缺口-转扩展组.md`、`V0.x/v0.10.11-认证扩展能力缺口-转扩展组.md`；本仓代码/版本 tag 事实源
> **总体结论**：4 项均为历史遗留、非当前版本阻断；E1 确认排期（下一新会话立项迭代实现）、E3 确认方案 A、E7 已补 tag、E8 继续 P2 排期、E9 按用户裁定改为**断代式整批移除（禁 `[Obsolete]` / 无兼容过渡）**，其余逐项裁定关闭或维持现状。E4/E9 文档口径本轮已对齐。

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
| **E1**（ops 通道目录端点 + status 权限渗漏） | **确认属实，排期已确认**（用户 2026-12-25：下一新会话立项迭代实现，WeChatOperations + WeChatChannels 协同，P1；UI 拆回之前完成） | `_Framework/WeChatOperations/WeChatOperationsStatusService.cs:56,79` 仍经 `User.Use<IChannelConfigService>()` 传递性要求 `WeChatChannels.Query`，ops 域无目录端点。方向：WeChatChannels.Abstractions 增非暴露内部只读契约（无 `[RequirePermission]` + `[GenerateIgnore]`），WeChatOperations 增 `GET /api/wechat-ops/channels` 瘦 DTO 目录门面（`Source` 徽标区分 DB/静态），status 改走内部读；需独立方案 + Oracle 评审 |
| **E2**（实体→DTO + `WeChatOperations.Abstractions` 拆包） | **不采纳当前排期，正式关闭本单**（并入未来 UI RCL 拆回时统一立项） | v4.10.92 ADR117/118 已恢复 SG3 客户端 DTO/代理生成，DMP 现行 UI 走 R2 无 RCL 路径，无第二消费方需要纯契约包；v0.12.0 契约面收缩已解决非 wire 方法污染；REST wire JSON 不泄漏 ORM 实现。若将来启动「UI 拆回扩展仓」六标准，届时按实体→DTO + Abstractions 拆包与主包 lockstep 发布 |
| **E3**（ops 写路径通道校验） | **用户确认方案 A（维持现状，ops 写路径不加通道硬校验）**，登记为已知边界；由 E1 目录端点权威 `IsEnabled` 加固 | 通道存在/启用治理权归 WeChatChannels；方案 B 会引入跨扩展写态校验 + `CHANNEL_NOT_FOUND/DISABLED` 破坏性语义（P5/P7）。E1 目录端点提供权威 `IsEnabled` 列表后，UI 陈旧信号判断进一步加固，无需 ops 写路径硬校验 |
| **E4**（`DeleteChannelAsync` XML 文档漂移） | **确认属实，本轮已修** | `_Framework/WeChatChannels.Abstractions/IChannelConfigService.cs` 与 `_Framework/WeChatChannels/README.md` 已改为「服务端 `IChannelUsageGuard` 门禁，`CHANNEL_IN_USE`，`Reason` 面向终端用户，日志类/菜单版本放行；消费方无需 UI 侧计数预检」 |
| **E5/E6**（DMP 文档纠偏 / 治理面栈命名） | DMP 已自行处理，扩展侧无动作 | — |
| **E7**（`WeChatChannels.Abstractions` 三端点 + 守卫发布锁） | **✅ 已按用户同意补打 tag 并本地部署**（2026-12-25） | `WeChatChannels/v0.1.2` + `WeChatChannels.Abstractions/v0.1.2`（3 REST 端点 + `IChannelUsageGuard` + `WeChatOperationsChannelUsageGuard`）已推送；`build-ext-deployment.ps1 -Cleanup` 刷新 refs（66 扩展 DLL + `extensions/refs` 101 + `refs-manifest.json` 显示 `WeChatChannels 0.1.2`）；`versions.json` + `catalog/v1` 重生成（`-Check` 零漂移）；适配通知 `docs/适配通知/v0.1.2-WeChatChannels-治理面端点与在用守卫-适配通知.md`；测试 `Extension.WeChatChannels.Tests` **27** + `Extension.WeChatOperations.Tests` **268** 全绿；DMP 可锁定 `0.1.2` |
| **E8**（守卫覆盖 Federation/TrustCenter） | **用户确认继续 P2 后续排期** | `IChannelUsageGuard` 已是多实现 SPI，待 Federation（FollowEvent/FollowState 等）与 TrustCenter（AuthorizationCode）各自实现；当前文档 best-effort 口径不变，非本批阻断 |
| **E9**（`ISsoChannelRegistryService` 清理） | **用户裁定：断代式升级，不支持兼容性过渡、不允许 `[Obsolete]`** | `ISsoChannelRegistryService` / `DbChannelRegistry` / `SsoChannelRegistryEntity` 系在 Federation 破坏性迭代中**整批移除**（而非弃用保留）；微信通道 DB 权威归 `WeChatChannels`（Priority=100）；DMP `ChannelSeedCommand` seed 迁 WeChatChannels（P7）须与扩展移除同批切换；本轮已将代码/README 口径从「弃用/历史兼容」改为「断代移除」 |

## 四、CO-EXT-AUTH1011 — v0.10.11 认证扩展能力缺口 E1/E2

**裁定：E1/E2 均正式关闭，不纳入 AuthCenter 排期；DMP 保留现状、不再等待双源迁回。**

- **E1（`IAccountProvisioningService` / `ProvisionAccountRequest`）**：DMP 认证迁移已基于现有 `IAuthAccountService` / `IAuthFactorService` 契约完成，本地 provisioning 适配器是当前唯一消费方且已稳定；再引入一步式 provisioning 契约属单消费方预建抽象（P2/YAGNI）。未来若出现多消费方共同诉求，另立方案 + Oracle 评审落 `AuthCenter.Abstractions`。
- **E2（服务端一次性初始密码安全协议）**：**不采纳服务端接收明文初始密码**——SecurePassword 协议（`ADR-密码策略与口令协议`）的核心约束是客户端 PBKDF2 600000 派生、服务端零明文/零降级；服务端明文入口会成为等效口令通道并扩大审计/日志暴露面。推荐替代：平台侧生成一次性随机口令，由发起端按 SecurePassword 协议计算 `clientHash+salt` 后经 `IAuthAccountService.SetPasswordAsync` 落库，明文仅在一次性展示中存在、不进服务端日志/持久化。
- **E3–E5**：DMP 已确认随后续认证/档案迭代消化，扩展侧无新增动作。

---

## 五、E1/E8/E9 新会话交接（用户裁定 2026-12-25）

- **交接范围**：E1（ops 通道目录端点 `GET /api/wechat-ops/channels` + status 去掉对 `WeChatChannels.Query` 的传递依赖）、E3（方案 A 维持，仅由 E1 目录端点权威 `IsEnabled` 加固，不新增写校验）、E8（Federation/TrustCenter 各自实现 `IChannelUsageGuard`，P2）、E9（`ISsoChannelRegistryService` / `DbChannelRegistry` / `SsoChannelRegistryEntity` 系断代式整批移除，禁 `[Obsolete]`、无兼容过渡；DMP `ChannelSeedCommand` 同步迁 WeChatChannels）。
- **拆分/合并与批次由新会话决定**：可合成一个 UI 契约治理批次（E1+E3 强相关），E9 建议独立破坏性批次（Federation 契约包/主包 + 测试宿主 + DMP 同步）。
- **约束**：E1 改动触及 `WeChatChannels.Abstractions` + `WeChatOperations` 契约面，须独立开发方案 + Oracle 评审；E9 移除会破坏 `Federation` 主包/`Federation.Tests` 测试宿主与消费方 seed，须明确适配通知与批次版本；任何 tag 须先征得用户同意。

## 六、用户裁定闭环（2026-12-25）

- ✅ **E7 补 tag**：用户已同意创建并推送 `WeChatChannels/v0.1.2` + `WeChatChannels.Abstractions/v0.1.2`，随后本地全量部署 + 清单重生成。
- ✅ **E1 / E3**：E1 排期确认（下一新会话立项迭代实现）；E3 确认方案 A（ops 写路径不加通道硬校验，由 E1 目录端点权威 `IsEnabled` 加固）。
- ✅ **E8**：继续 P2 后续排期（Federation/TrustCenter 实现 `IChannelUsageGuard`）。
- ✅ **E9**：框架与扩展模块均不支持兼容性过渡、**不允许 `[Obsolete]`**——断代式整批移除，与 DMP P7 seed 迁移同批切换。

## 七、实施闭环（2026-12-25 新会话，E1/E8/E9 已交付）

- **批 A（E1 + E3 口径）**：`WeChatChannels.Abstractions` **0.2.0**（`IWeChatChannelCatalogReader` 非 wire 内部只读契约：DB 权威行 + `IChannelRegistry` 并集，`Source=Db/Static`，零凭证）+ `WeChatChannels` **0.2.0**（`WeChatChannelCatalogReader`）+ `WeChatOperations` **0.13.0**（`IWeChatChannelCatalogService` → `GET /api/wechat-ops/channels`，仅 `WeChatOperations.Query`，`ExposeGraphQL=false`；`WeChatOperationsStatusService` 改走内部读契约，去掉 `WeChatChannels.Query` 传递依赖；端点 38→39）。E3 维持方案 A（ops 写路径不加通道硬校验，UI 以目录权威 `IsEnabled` 加固），已文档留档。
- **批 B（E8 + E9）**：`Federation` **0.20.0**（E9 断代整批移除 `ISsoChannelRegistryService`/`SsoChannelRegistryService`/`SsoChannelRegistryEntity` 含生成物/`DbChannelRegistry`，**禁 `[Obsolete]` / 无兼容过渡 / 无自动迁移**；E8 `FollowChannelUsageGuard`）+ `TrustCenter` **0.5.0**（E8 `AuthorizationCodeChannelUsageGuard`）；两守卫均 `TryAddEnumerableConstructible` 注册；覆盖文案收敛为「运营配置 + 关注域 + 授权码」。
- **验证**：方案 Oracle R1/R2 PASS WITH CONDITIONS（C1–C6 闭环）+ code-reviewer PASS WITH CONDITIONS（C1–C5 闭环）；测试 WeChatChannels **33** / WeChatOperations **275** / Consumer **12** / Federation **192** / TrustCenter **43** 全绿；健康自检 P0/P1/P2=0；`gen-api-surface -Check` / `gen-catalog -Check` 零漂移；tag（用户已同意合并申请）：`WeChatChannels.Abstractions/v0.2.0`、`WeChatChannels/v0.2.0`、`WeChatOperations/v0.13.0`、`Federation/v0.20.0`、`TrustCenter/v0.5.0`；本地 refs 已刷新；在线 NuGet 未发布（内部测试期）。
- **适配通知**：`docs/适配通知/v0.13.0-WeChatOperations-WeChatChannels-通道目录端点E1-适配通知.md`、`docs/适配通知/v0.20.0-Federation-E9注册表断代移除与E8守卫覆盖-适配通知.md`（含 DMP `ChannelSeedCommand` 迁 WeChatChannels / 旧表停写备份可选 drop）。
- **审核报告**：`docs/WeChatOperations/v0.13.0-E1通道目录端点-审核报告.md`、`docs/Federation/v0.20.0-E8E9-审核报告.md`；面向 DMP 交付回复 `docs/转达回复-DMP-Lite-CO-EXT-UI1010-E1E8E9-交付与关闭-扩展组.md`。

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-25 | E1/E8/E9 实施闭环（批 A/批 B 交付 + tag/本地部署 + 适配通知 + 审核报告）；E3 方案 A 留档 |
| 2026-12-25 | 初版——四项历史转达逐项裁定；E4/E9 文档漂移当场修复 |
| 2026-12-25 | 用户裁定落地：E7 补 tag + 本地部署；E1 排期 / E3 方案 A / E8 继续排期 / E9 断代移除（禁 `[Obsolete]`） |
