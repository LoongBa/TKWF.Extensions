# TKWF.Ext.WeChatChannels.Abstractions 微信通道底座契约包技术规范

**状态**: 契约抽象包（零实体、零 SG1、零 Initializer——对齐 Federation.Abstractions 先例） | **版本**: V0.4.0（已发布 tag `WeChatChannels.Abstractions/v0.4.0`，2027-01-02；**V0.4.0 FR-28 通道治理补齐（破坏性 SPI 断代 + 加性契约）**：`IChannelUsageGuard` 改返回结构化 `ChannelUsageReport`/`ChannelUsageItem` 并删 `ChannelUsageCheck`；`IChannelConfigService` 新增 `GetUsageAsync`/`TestConnectivityAsync`；新增 `WeChatChannelConnectivityResult`/`WeChatChannelErrorCodes`；别名口径统一。前版 V0.3.0 2026-12-25 / V0.2.0 E1 内部只读目录契约 / V0.1.2 治理面三端点 + 在用守卫 / V0.1.1 密钥键收口 / V0.1.0 首发） | **框架**: .NET 10 | **依赖**: `TKWF.Domain`（IDomainService）+ `TKWF.CodeGeneration.Abstractions`（[ApiExpose]）+ `TKWF.Ext.Permissions.Abstractions`（[RequirePermission]）

---

## 一、定位

微信通道底座的**跨扩展消费契约**（L2 门控：扩展间只引 Abstractions，不引实现主包——`TKWF0022`）：

| 类型 | 说明 |
|------|------|
| `IChannelConfigService : IDomainService` | 通道配置门面契约——`GetAsync(appId)` / `GetByChannelIdAsync(channelId)` / `ListChannelsAsync()` / `SaveChannelAsync(SaveChannelRequest)` / `DeleteChannelAsync(id)` / **`GetUsageAsync(id)`（V0.4.0，Query，`GET /wechat-channels/channels/{id}/usage`，`ExposeGraphQL=false`）** / **`TestConnectivityAsync(id)`（V0.4.0，Manage，`POST /wechat-channels/channels/{id}/connectivity-test`，`ExposeGraphQL=false`）**；`[RequirePermission("WeChatChannels.Query/Manage")]` + `[ApiExpose]`（**7 方法全部暴露 REST**；除 `ListChannelsAsync`/`SaveChannelAsync` 外的 5 个方法显式 `ExposeGraphQL=false`） |
| `SaveChannelRequest` | wire DTO（AppSecret/Token/EncodingAESKey 明文可选，**null = 保持既有密文；非 null 空白 = 拒绝 `CHANNEL_CREDENTIAL_INVALID`；不支持清空**；经 body 传输） |
| `WeChatChannelConfigDto` | 投影 DTO（**不含凭证**——密文不回显；`HasCredentials` 布尔） |
| `IChannelUsageGuard` / `ChannelUsageReport` / `ChannelUsageItem` | **V0.4.0 断代**：`CheckAsync` 返回 `ChannelUsageReport(IReadOnlyList<ChannelUsageItem> Items)`（`InUse => Items.Count > 0` 派生）；`ChannelUsageItem(Domain, Category, long Count, Reason)`；删除 `ChannelUsageCheck`。`GetUsageAsync` 预检与 `DeleteChannelAsync` 门禁共用同一聚合；守卫读取异常直接传播（检查失败=操作失败）；空/空白 channelId 返回 `ChannelUsageReport.Empty` |
| `WeChatChannelConnectivityResult` | 连通性测试结果（`Success/ErrorCode/Message/UpstreamErrCode/LatencyMs/CheckedAtUtc`；脱敏不含 token/密钥/URL） |
| `WeChatChannelErrorCodes` | 领域错误码常量单源（`CHANNEL_NOT_FOUND/IN_USE/ALIAS_INVALID/ALIAS_IMMUTABLE/ALIAS_IN_USE/ID_IN_USE/APPID_IN_USE/CREDENTIAL_INVALID/ID_IMMUTABLE/APPID_IMMUTABLE/DISABLED` + 连通性 `WECHAT_*`/`CONNECTIVITY_TEST_RATE_LIMITED`） |
| `IWeChatChannelCatalogReader` / `WeChatChannelCatalogEntry` / `WeChatChannelCatalogSources` | **V0.2.0（E1）内部只读目录契约**（非 wire：`: IDomainService`，无 `[RequirePermission]`、无 `[ApiExpose]`、不进 `[GenerateController]` catalog）——`ListCatalogAsync` / `GetCatalogEntryAsync`；条目字段 `ChannelId/DisplayName/Alias/IsEnabled/ChannelForm/HasCredentials/Source`（`Source` = `Db` / `Static`，零凭证明文/密文）；供 `WeChatOperations` 目录门面与状态聚合消费，避免经 `IChannelConfigService` 引入 `WeChatChannels.Query` 权限传递 |

namespace：`TKWF.Ext.WeChatChannels`（跨程序集同 namespace——契约包与主包共享，消费方零歧义）。

## 二、消费方式

```xml
<PackageReference Include="TKWF.Ext.WeChatChannels.Abstractions" Version="0.1.0" />
```

```csharp
// 运营扩展（WeChatOperations）或消费方经 L2 契约消费（不引主包）
var channels = user.Use<IChannelConfigService>().ListChannelsAsync(ct);
```

## 三、版本与发布

- MinVerTagPrefix：`WeChatChannels.Abstractions/v`（独立版本线）
- 首发 V0.1.0（2026-11-05，run 41931855000 publish success）
- **V0.1.1（2026-11-05，密钥键收口——契约面破坏项）**：删除过渡常量 `WeChatChannelsKeyProviderKeys`（首发时占位，主框架 v4.10.104 已并入 `SymmetricKeyProviderKeys.WeChatChannels`）。**迁移**：消费方若引用该常量，改引 `TKWF.Domain` 的 `SymmetricKeyProviderKeys.WeChatChannels`（键名/派生路径不变，零行为差异）；其余契约（`IChannelConfigService`/wire DTO/投影 DTO）零变更。
- **V0.1.2（2026-12-25 已发布 tag `WeChatChannels.Abstractions/v0.1.2`，通道治理面三端点补暴露）**：`GetAsync`/`GetByChannelIdAsync`/`DeleteChannelAsync` 由 `ExposeRest=false` 改为显式 `[ApiExpose(RestRoute=..., RestMethod=..., ExposeGraphQL=false)]`——供通道治理面 UI（`WeChatChannels.UI.BlazorAntDesign`）消费；Gate 纪律：`ExposeRest=false ≠ 不暴露（GraphQL 默认开）`，故补 REST 时同时显式关 GraphQL。
  - **REST 面 = 加法**（新增 3 端点，不破坏存量 REST 消费方）；**GraphQL 面 = 收口**——这 3 方法原 `ExposeRest=false` 但 `ExposeGraphQL` 默认 true，即原本 GraphQL 可查；显式关 GraphQL 会移除其 GraphQL resolver。若存量 HotChocolate 消费方引用了这 3 方法，属 GraphQL schema 破坏性变更（仓内无 GraphQL 消费实证；外部消费方须自查）。**勿笼统标"不破坏存量"**。
  - **发布前测试义务（契约包变更，按 Agents §8 测试纪律矩阵）**：受影响面 = 契约实现方（`WeChatChannels`）+ 编排消费方（`WeChatOperations`，经 `User.Use<IChannelConfigService>`）+ 契约实现库链路；建议 L2 全量回归随发布执行。
  - 消费方 SG2 按能力清单自动生成对应控制器端点。
- **V0.2.0（2026-12-25，E1 / CO-EXT-UI1010，tag `WeChatChannels.Abstractions/v0.2.0`）**：新增 `IWeChatChannelCatalogReader` + `WeChatChannelCatalogEntry` + `WeChatChannelCatalogSources`（非 wire 内部只读目录契约，零凭证；`Source` 区分 DB 权威行 / 运行时静态源）。契约/端点增量，不改既有 `IChannelConfigService` 签名；`WeChatChannels.Abstractions` 0.2.0 + `WeChatChannels` 0.2.0 + `WeChatOperations` 0.13.0 同批交付。
- **V0.3.0（2026-12-25 已发布 tag `WeChatChannels.Abstractions/v0.3.0`）**：E1 配套版本头收口（无契约行为变更）。
- **V0.4.0（2027-01-02，已发布 tag `WeChatChannels.Abstractions/v0.4.0`）**：FR-28 通道治理补齐（破坏性 SPI 断代 + 加性契约）——`IChannelUsageGuard.CheckAsync` 改返回 `ChannelUsageReport`/`ChannelUsageItem`、删 `ChannelUsageCheck`；`IChannelConfigService` 新增 `GetUsageAsync`/`TestConnectivityAsync`；新增 `WeChatChannelConnectivityResult`/`WeChatChannelErrorCodes`；别名口径统一（对外路由别名，管理面按 ChannelId）。消费方/联动扩展需同步重编并适配新守卫签名；`WeChatChannels` 主包新增权限定义贡献者（消费方删除重复 `WeChatChannels.*` 权限定义）。
- **同步新增（V0.1.2）**：`IChannelUsageGuard`（在用守卫 SPI，`: IDomainService`）+ `ChannelUsageCheck` 记录——`DeleteChannelAsync` 枚举门禁；与上述三端点同属 V0.1.2 批次。**V0.4.0 断代**：`ChannelUsageCheck` 已删除，`CheckAsync` 改返回 `ChannelUsageReport`/`ChannelUsageItem`（见上 V0.4.0 条）。

<!-- EOF -->
