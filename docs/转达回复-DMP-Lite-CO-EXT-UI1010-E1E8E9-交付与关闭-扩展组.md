# 转达回复：DMP-Lite CO-EXT-UI1010 剩余项（E1/E8/E9）交付与关闭

> **日期**：2026-12-25｜**发起**：TKWF 扩展模块组｜**对象**：DMP-Lite（文字回复）
> **依据**：`docs/转达回复-DMP-Lite四项历史转达与跨仓契约裁定.md` §三 E1–E9、§五/§六；DMP-Lite `docs/02-迭代开发/V0.x/v0.10.10-微信管理UI契约缺口-转扩展组.md` §二/§四/§九/§十；新会话 Oracle 评审 PASS WITH CONDITIONS + code-reviewer 审核闭环

## 一、逐项交付状态

| # | 状态 | 交付与版本 |
|---|---|---|
| **E1** | **✅ 已交付** | `WeChatChannels.Abstractions` **0.2.0** 新增非 wire 内部只读契约 `IWeChatChannelCatalogReader`（无权限特性/无 ApiExpose；DB 权威行 + `IChannelRegistry` 运行时并集，`Source=Db/Static`，零凭证）；`WeChatChannels` **0.2.0** 实现 `WeChatChannelCatalogReader`；`WeChatOperations` **0.13.0** 新增 `IWeChatChannelCatalogService` → `GET /api/wechat-ops/channels`（仅 `WeChatOperations.Query`，`ExposeGraphQL=false`，字段 ChannelId/DisplayName/Alias/IsEnabled/ChannelForm/HasCredentials/Source）；`WeChatOperationsStatusService` 改走内部读契约，**去掉 `WeChatChannels.Query` 传递依赖**（静态通道连接亦可判定）；端点总数 38→39 |
| **E3** | **✅ 已定案留档（不写代码）** | 维持方案 A：ops 写路径不加通道存在/启用硬校验；E1 目录端点 `IsEnabled` 为权威陈旧信号（已写入指南/README 已知边界） |
| **E8** | **✅ 已交付（并入 E9 批）** | Federation 新增 `FollowChannelUsageGuard`（FollowEvent/FollowState 按 ChannelId 引用即 `CHANNEL_IN_USE`）；TrustCenter 新增 `AuthorizationCodeChannelUsageGuard`（AuthorizationCode 任意行保守拦截，过期清理后放行）；均 `TryAddEnumerableConstructible` 注册（零配置）；best-effort 口径收敛为「已注册实现之和（运营配置+关注域+授权码）」 |
| **E9** | **✅ 已交付（破坏性断代）** | `ISsoChannelRegistryService`/`SsoChannelRegistryService`/`SsoChannelRegistryEntity`（含全部 `.g.cs`/DTO/Conditions/DataService）/`DbChannelRegistry` 整批移除（**禁 `[Obsolete]`、无兼容过渡、无自动迁移**）；微信通道 DB 权威唯一归 `WeChatChannels`；**DMP `ChannelSeedCommand` 须同批迁 WeChatChannels**；旧表 `TKWF_SsoChannelRegistry` 停写（备份/可选 drop） |

## 二、批次与版本（用户已同意合并申请 tag）

- 批 A（功能线）：`WeChatChannels.Abstractions/v0.2.0` + `WeChatChannels/v0.2.0` + `WeChatOperations/v0.13.0`。
- 批 B（破坏性）：`Federation/v0.20.0` + `TrustCenter/v0.5.0`（依赖 `WeChatChannels.Abstractions ≥ 0.1.2`，本轮 0.2.0）。
- 适配通知（含消费方必做/验证清单/转发文字）：`docs/适配通知/v0.13.0-WeChatOperations-WeChatChannels-通道目录端点E1-适配通知.md`、`docs/适配通知/v0.20.0-Federation-E9注册表断代移除与E8守卫覆盖-适配通知.md`。
- 在线 NuGet 未发布（内部测试期）；本地 refs 已刷新。

## 三、DMP-Lite 待办清单（P7）

1. 成对锁定并重编：`WeChatChannels.Abstractions` 0.2.0 + `WeChatChannels` 0.2.0 + `WeChatOperations` 0.13.0 + `Federation` 0.20.0 + `TrustCenter` 0.5.0；删除旧注册表类型引用。
2. `ChannelSeedCommand` 迁 `WeChatChannels`（不再写 `TKWF_SsoChannelRegistry`）；旧表备份/停写/迁移后可选 drop。
3. 运营面 `ChannelSelector`/状态页：改调 `GET /api/wechat-ops/channels`（仅 `WeChatOperations.Query`），按 `Source` 徽标展示 DB/静态、按 `IsEnabled` 过滤陈旧信号；`GET /channels/{cid}/status` 无需 `WeChatChannels.Query`。
4. 治理删除通道 UI：展示 `CHANNEL_IN_USE` 的 Reason（现覆盖运营配置 + 关注域 + 授权码），引导清引用或改停用。

## 四、证据

- 方案/Oracle/code-reviewer/审核报告：`docs/WeChatChannels/v0.2.0-E1通道目录内部读契约与运营目录端点-开发方案.md`、`docs/WeChatOperations/v0.13.0-E1通道目录端点-审核报告.md`；`docs/Federation/v0.20.0-E8E9-守卫补齐与注册表断代移除-开发方案.md`、`docs/Federation/v0.20.0-E8E9-审核报告.md`。
- 测试：WeChatChannels **33**、WeChatOperations **275**、Consumer **12**、Federation **192**、TrustCenter **43** 全绿；健康自检 P0/P1/P2=0；`gen-versions`/`gen-catalog -Check` 零漂移。
- 框架仓任务看板：`../_TKWF/docs/03_扩展模块/任务看板.md` 顶部登记本轮交付闭环。

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-25 | 初版——E1/E8/E9 交付与关闭 + E3 定案留档 + 版本/迁移指引 |
