# TKWF.Ext.WeChatChannels 微信通道底座扩展技术规范

**状态**: 业务扩展（实体型——通道底座，平台模式装配，零运营依赖） | **版本**: V0.3.0（已发布 tag `WeChatChannels/v0.3.0`，2027-01-02；V0.3.0 FR-28 通道治理补齐：连通性测试 `TestConnectivityAsync` + `WeChatApiClient.ProbeCredentialsAsync`、`GetUsageAsync` 结构化影响预检 + `IChannelUsageGuard` 结构化断代、可选领域业务审计（事务内严格回滚/Commit 后发事件）、凭证与身份键 fail-closed（空白拒绝/不可变/三类冲突结构化错误码）、扩展内置权限定义贡献者、别名口径统一；前版 V0.2.1 兼容断代清理 / V0.2.0 E1 内部只读目录契约实现 / V0.1.2 治理面三端点 + 在用守卫 / V0.1.0 首发） | **框架**: .NET 10 | **依赖**: `TKWF.Ext.WeChatChannels.Abstractions`（契约包/L2）+ `TKWF.Federation.Abstractions`（通道编排契约）+ `TKWF.Federation.WeChat`（凭证解析/探测原语）+ `TKWF.Ext.Permissions.Abstractions`（权限标注/贡献者接口）+ `TKWF.Ext.AuditLogging.Abstractions`（可选业务审计契约）+ `Microsoft.Extensions.Caching.Memory`（连通性测试 IMemoryCache 节流）+ `TKWF.Domain` + FreeSql

**核心约束**: 门面继承 `DomainServiceBase` + `AddConstructibleService` 注册（ADR90）/ DataService 经 `User.Use<T>()` 懒加载（DI004）/ 禁手写 Store / 凭证 AES-GCM 密文落库（keyed `ISymmetricKeyProvider`——明文不入库不进日志）/ **非 Web 扩展形态**（不引 AspNetCore——端点由消费方 SG2 按 ADR47 生成控制器，对齐 Identity/Notifications/AuditLogging 先例）

---

## 一、定位

微信公众号**通道底座**——平台侧（Platform）多通道接入管理的轻量链，**零运营依赖**：

| 能力 | 说明 |
|------|------|
| **通道配置** | 表 `TKWF_WeChatChannelConfig`（四唯一键：ChannelId / AppId / (ChannelForm,ChannelId) / Alias）；凭证 AppSecret/Token/EncodingAESKey 均 AES-GCM 单段密文 |
| **门面** | `IChannelConfigService`（契约在 `WeChatChannels.Abstractions`）：`GetAsync(appId)` / `GetByChannelIdAsync(channelId)` / `ListChannelsAsync()` / `SaveChannelAsync(request)` / `DeleteChannelAsync(id)`；**内部只读目录契约 `IWeChatChannelCatalogReader`**（非 wire，无 `[RequirePermission]`；DB 权威行 + `IChannelRegistry` 运行时静态源并集，`Source=Db/Static`，零凭证）——供运营扩展目录/状态消费，无 `WeChatChannels.Query` 传递依赖 |
| **凭证两源并存** | `DbWeChatCredentialResolver`（`IWeChatCredentialResolver` 实现——DB 命中解密返回，未命中回退 `WeChatOptions.Channels`；非 AOP 帧自动降级 Options + Warning） |
| **通道注册源** | `WeChatChannelRegistrySource`（`IChannelSource` + `IUserBoundChannelSource`，Priority=100 恒先于静态源；含 disabled 全行投影；Token/EncodingAESKey 投影期解密进 Extra，AppSecret 不进公共列） |
| **能力派生** | `WeChatChannelCapabilityResolver`（ChannelForm × Verification → `ChannelCapabilities`，未知形态 fail-closed None） |
| **密钥** | keyed `ISymmetricKeyProvider`（键 **`SymmetricKeyProviderKeys.WeChatChannels`**——主框架常量（v4.10.104 并入，C11 第 6 扩展边界），跨扩展同信任域；过渡常量已删除收口） |
| **权限** | `WeChatChannels.Query`（读）/ `WeChatChannels.Manage`（写）——与运营扩展 `WeChatOperations.*` 独立授权；V0.3.0 内置 `WeChatChannelsPermissionDefinitionContributor`（扩展自身声明，消费方删除重复定义） |
| **V0.3.0 通道治理补齐** | 连通性测试 `TestConnectivityAsync(id)`（POST `/api/wechat-channels/channels/{id}/connectivity-test`，`Manage`；探测原语 `WeChatApiClient.ProbeCredentialsAsync` 不触碰生产缓存/不泄露 token；超时/节流领域 Options；停用通道允许诊断；**上游副作用**：探测签发新 token 会使微信侧旧 token 失效（约 5 分钟宽限）；仅模板消息 `SendTemplateMessageAsync` 遇 40001/42001 自动清缓存重试一次，菜单/OAuth 等直接使用本地缓存 token 的出站调用在本地缓存过期前（最长约 2 小时）可能持续 40001/42001，需重试/清缓存/重启或等待过期；`Microsoft.Extensions.Http` 默认 Information 日志会记录含 secret query 的 URL，生产建议置 Warning 或过滤）；影响预检 `GetUsageAsync(id)`（GET `/channels/{id}/usage`，`Query`；`IChannelUsageGuard` 结构化断代：`ChannelUsageReport(Items)`/`ChannelUsageItem(Domain,Category,Count,Reason)`，删除门禁同源，守卫异常传播）；业务审计（可选 `AuditLogging.Abstractions`，事务内 `SaveStrictAsync` 失败回滚、Commit 后发布 `ChannelConfigChanged`、`IsNoAuditActive` 跳过、脱敏无凭证）；凭证 `null`=保持、非空=轮换、空白拒绝 `CHANNEL_CREDENTIAL_INVALID`、不支持清空；`ChannelId`/`AppId` 不可变；冲突结构化 `CHANNEL_ID_IN_USE`/`CHANNEL_APPID_IN_USE`/`CHANNEL_ALIAS_IN_USE` |

## 二、安装与接线

```xml
<PackageReference Include="TKWF.Ext.WeChatChannels" Version="0.1.2" />
```

```csharp
[TKWFEnabledExtension(typeof(WeChatChannelsExtensionInitializer<>))]
public class PlatformDomainInitializer : DomainHostInitializerBase<MyUserInfo> { ... }
```

配置：

```jsonc
{
  "TKWF": {
    "WeChatChannels": {
      "SecretEncryptionKeyPath": "<AES-GCM 密钥文件路径>",  // 生产必配（缺钥 fail-fast）；开发随机兜底
      "IsProduction": true
    }
  }
}
```

⚠️ **运营模式（Merchant）须双白名单**：`WeChatChannelsExtensionInitializer<>` + `WeChatOperationsExtensionInitializer<>`（白名单无传递语义——漏声明 WeChatChannels → keyed provider/门面缺失 → 运行时解析失败）。

## 三、REST 端点（非 Web 扩展形态）

| 端点 | 门面方法 |
|------|---------|
| `GET /api/wechat-channels/channels` | `ListChannelsAsync` |
| `POST /api/wechat-channels/channels` | `SaveChannelAsync`（`SaveChannelRequest` [FromBody]，凭证明文 body 传输） |
| `GET /api/wechat-channels/channels/{channelId}` | `GetByChannelIdAsync`（详情单查；`ExposeGraphQL=false`） |
| `GET /api/wechat-channels/channels/by-app/{appId}` | `GetAsync`（按 AppId 单查；`by-app` 段靠段数隔离；`ExposeGraphQL=false`） |
| `DELETE /api/wechat-channels/channels/{id}` | `DeleteChannelAsync`（物理删；`ExposeGraphQL=false`；**在用通道禁硬删守卫已实现**，见 §六） |
| `GET /api/wechat-channels/channels/{id}/usage` | `GetUsageAsync`（V0.3.0 影响预检；`Query`；`ExposeGraphQL=false`） |
| `POST /api/wechat-channels/channels/{id}/connectivity-test` | `TestConnectivityAsync`（V0.3.0 连通性测试；`Manage`；`ExposeGraphQL=false`） |

RestRoute 为**全段**（含模块段，不含 RestBasePath）——URL = `RestBasePath`（缺省 `/api`）+ RestRoute。控制器由消费方 SG2 按 `GeneratedControllerCatalog`（`ModuleKey=WeChatChannels` / `InterfaceNames=IChannelConfigService` / `ImplementationTypes=ChannelConfigService`）生成（ADR47 能力清单机制）。

## 四、安全边界

- 凭证密文落库（AES-GCM 单段）；DTO 投影不含凭证（密文不回显，`HasCredentials` 仅布尔指示）
- 解密仅出站瞬时（`DbWeChatCredentialResolver`）；解密失败异常消息不含明文
- 注册表投影：Token/EncodingAESKey 解密进 Extra（事件验签信任根需明文）；AppSecret 不进公共列
- 权限标注在契约接口（`WeChatChannels.Query/Manage`）
- ✅ **在用通道硬删守卫（已实现 2026-11-27）**：`DeleteChannelAsync` 枚举已注册 `IChannelUsageGuard`（契约在 Abstractions），任一报告在用即抛 `DomainException`（ErrorCode=`CHANNEL_IN_USE`）；运营数据属主 `WeChatOperations` 实现 `WeChatOperationsChannelUsageGuard`（检查回复规则/菜单内容（快照 MenuJson 非空）/网关规则/下游端点等配置引用；菜单版本/日志类放行）。零守卫实现（平台独用）= 放行；治理 UI 建议默认停用（`IsEnabled=false`）
  - ✅ **覆盖范围收敛（E8 / CO-EXT-UI1010）**：已注册实现 = `WeChatOperationsChannelUsageGuard`（回复规则/菜单内容/网关规则/下游端点）+ `FollowChannelUsageGuard`（Federation：FollowEvent/FollowState 按 ChannelId 引用）+ `AuthorizationCodeChannelUsageGuard`（TrustCenter：AuthorizationCode 按 ChannelId 任意行保守拦截，过期清理后放行）；日志类/菜单版本等历史数据仍显式放行。**best-effort 边界不变**：检查-删除非原子，不替代 DB 约束；覆盖范围 = 已注册实现之和（其他自定义域持有 ChannelId 引用须自行实现 SPI）。

## 五、与既有资产边界

| 资产 | 归属 |
|------|------|
| `IChannelConfigService` 契约 + wire/投影 DTO + 键常量 | `WeChatChannels.Abstractions` |
| 通道实体 + 门面实现 + 凭证解析 + 注册源 + 能力派生 | **本扩展** |
| 运营 7 门面 + 网关 + 回复 handler | `TKWF.Ext.WeChatOperations`（依赖本扩展契约包） |
| 通讯/协议（WeChatApiClient / IWeChatCredentialResolver 契约 / 事件回复基类） | `TKWF.Federation.WeChat` |

## 六、版本记录

| 版本 | 内容 |
|------|------|
| V0.3.0（2027-01-02，已发布 tag `WeChatChannels/v0.3.0`） | **FR-28 通道治理补齐**——连通性测试契约/实现 + 平台库探测原语；结构化 `ChannelUsageReport`/`GetUsageAsync` 预检 + 删除门禁同源；可选领域业务审计（事务回滚/Commit 后发事件）；凭证空白拒绝/身份键不可变/三类冲突结构化错误码；`WeChatChannelsPermissionDefinitionContributor`；别名口径统一；Options 增超时/节流；联动更新 `Federation`/`TrustCenter`/`WeChatOperations` 守卫与 `Federation.WeChat` 0.22.0、`WeChatChannels.Abstractions` 0.4.0 |
| V0.2.1（2026-12-25） | **兼容断代清理**：注释/文档同步（无行为变更） |
| V0.2.0（2026-12-25，tag `WeChatChannels/v0.2.0`） | **E1 内部只读目录契约实现**——`WeChatChannelCatalogReader : IWeChatChannelCatalogReader`（非 wire 独立门面；DB 权威行 + `IChannelRegistry` 并集、`Source=Db/Static`、同 id DB 胜出、registry 未装配/异常降级 DB 行 + Warning；零凭证字段）；Initializer 追加 `AddConstructibleService<IWeChatChannelCatalogReader, WeChatChannelCatalogReader>()`；E7 v0.1.2 治理面行为零回退。契约包 `WeChatChannels.Abstractions/v0.2.0` 同批 |
| V0.1.2（2026-12-25 已发布 tag `WeChatChannels/v0.1.2`） | **通道治理面三端点补暴露 + 在用守卫**——`GetByChannelIdAsync`/`GetAsync`/`DeleteChannelAsync` 补 REST（`ExposeGraphQL=false`；REST 加法 + GraphQL 收口）；`IChannelUsageGuard` 契约 + `DeleteChannelAsync` 在用门禁（`CHANNEL_IN_USE`）；运营侧实现 `WeChatOperationsChannelUsageGuard`。契约包 `WeChatChannels.Abstractions/v0.1.2` 同批发布 |
| V0.1.1（2026-11-05 发布） | **密钥键收口（C11 第 6 扩展边界闭环）**——删除过渡常量 `WeChatChannelsKeyProviderKeys`，6 生产文件统一改引主框架 `SymmetricKeyProviderKeys.WeChatChannels`（v4.10.104 并入）；CPM lockstep 4.10.105；行为零变化（键名与密钥派生路径不变）；测试 **15** 用例全绿 |
| V0.1.0（2026-11-05 发布） | 拆分下沉首发：通道实体 + `IChannelConfigService` + 凭证两源并存 + 注册源（Priority=100）+ 能力派生 + keyed 密钥 + 非 Web 形态端点（`/api/wechat-channels/channels`）+ 权限键 `WeChatChannels.Query/Manage`；测试 15 用例全绿（契约 8 + Initializer 形态 6 + 特性 1） |

<!-- EOF -->
