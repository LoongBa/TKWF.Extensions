# TKWF.Ext.Federation 联邦互联技术规范

**状态**: 核心业务扩展 (Core Business Extension) | **版本**: **V0.23.0（已发布 tag `Federation/v0.23.0`，2027-01-02；V0.23.0 FR-28：`FollowChannelUsageGuard` 结构化升级（`ChannelUsageReport`，Domain=Federation，FollowEvent/FollowState 计数项），`IChannelUsageGuard` 依赖 MinVersion 升至 0.4.0-preview.0；依赖 WeChatChannels.Abstractions 0.4.0）**／**前版本**: **V0.22.0（已发布 tag `Federation/v0.22.0`，2026-12-30——D-009 断代清理：删除无生产读者的 `FederationEndpointOptions.RoutePrefix`（`TKWF:Federation:Web:RoutePrefix`），出站链接组装唯一真源 = `FederationEventReplyOptions.RoutePrefix`（`TKWF:Federation:EventReply:RoutePrefix`）；适配通知 `docs/适配通知/v0.22.0-Federation-D009-RoutePrefix断代清理-适配通知.md`；本地部署完成，在线未发布）**／**前版本**: **V0.21.0（已发布 tag `Federation/v0.21.0`，2026-12-27——对齐框架 v4.10.211 / ADR174：`DeclareProtocolEndpoints` 全 14 条协议端点经 `IProtocolEndpointBuilder.OnHostRoot()` 挂宿主根 `/feberation/*`，`DefaultPrefix="feberation"` 不变，微信事件/OAuth 回调 URL 不变；CPM 11 包 `4.10.211` + Analyzer `4.10.211-local` 本地部署，在线未发布；适配见 `docs/适配通知/v4.10.211-适配通知.md`）** | **前版本**: V0.20.0（2026-12-25——**E9 断代移除 Federation DB 通道注册表系（`ISsoChannelRegistryService`/`SsoChannelRegistryService`/`SsoChannelRegistryEntity`/`DbChannelRegistry`）+ E8 通道在用守卫 `FollowChannelUsageGuard`（FollowEvent/FollowState）**；微信通道 DB 权威唯一归 WeChatChannels；含 V0.19.0 OAuth 回调装配层修复 / V0.17.0 D03 阶段 3/4） | **框架**: .NET 10 | **依赖**: 主框架 TKWF.Domain + `TKWF.Federation.Abstractions` 联邦契约包（I2-1 收口通道契约 + 关注域契约）+ `TKWF.Ext.TrustCenter.Abstractions` 信任契约包 + `TKWF.Ext.AuthCenter.Abstractions` 契约包（SsoProfileService 桥接消费）+ **`TKWF.Ext.WeChatChannels.Abstractions`（E8 通道在用守卫 SPI 契约）** + FreeSql + Microsoft.AspNetCore.App（`/feberation/*` 端点装配，V0.7.0 路由命名空间）+ Microsoft.Extensions.Caching.Memory

**中文名**: **联邦互联**（2026-10-05 用户裁定——"联邦认证"偏窄，落脚点"互联"宽于认证：Federation 层职责含应用注册/信任建立/身份映射/多 IdP 连接；与"认证中心"对仗：内部中心 + 外部互联）

⚠️ **重构说明**：信任内核（token2/accesscode/应用注册/`ISsoChannel` 契约定义）已迁 **`TKWF.Ext.TrustCenter`**——本包定位为**对外连接层壳**（通道选区/连接编排/`/feberation/*` 端点/外部 IdP 桥接）。**E9（2026-12-25 用户裁定）**：原连接层 DB 通道注册表系已整批断代移除（禁 `[Obsolete]`/无兼容过渡），微信通道 DB 权威唯一归 `WeChatChannels`（`WeChatChannelRegistrySource` Priority=100）；消费方适配见 `docs/适配通知/v0.20.0-Federation-E9注册表断代移除与E8守卫覆盖-适配通知.md` 与 §八 破坏性变更段。

**核心约束**: 手写 ES256 JWT（零第三方 JWT 库）/ **独立密钥域**（ECDSA P-256 PEM + kid 轮换 + JWKS，与 Authentication RS256 完全独立）/ 授权码 accesscode（120s 单次原子 CAS + SHA256 存储 + PKCE 可选）/ 应用注册（origin 白名单防开放重定向 + scope + client credential AES-GCM + per-channel HMAC）/ 数据访问红线合规（全走 SG1 DataService）/ 经 AuthCenter.Abstractions 契约消费认证内核（组合式，L2 门控）/ **外部 IdP 桥接委托非双实现**（ExternalIdpAuthenticator 借道平台库通道——根因修复）

---

## 一、定位（2026-10-09 三层架构重定位）

认证体系**三层架构**（`v0.1.0-TrustCenter剥离与三层架构-开发方案.md`）中的**对外连接层**——认证中心实例的对外**统一出口**：内网（AuthCenter 身份 + TrustCenter 信任）零外部协议依赖，Federation 承载所有对外连接（平台 IdP 接入、`/feberation/*` 端点、外部身份桥接）。

```
┌──────────── 内网（零外部协议依赖） ───────────────────────┐
│  AuthCenter（身份）── TrustCenter（信任·纯签发）            │
└──────────────┬────────────────────────────────────────────┘
               │ 经 Abstractions 契约（不引主包）
┌──────────────▼────────────────────────────────────────────┐
│  Federation（对外连接层壳）                                │
│   ├─ 装配面：Initializer+WebExtension（/feberation/* 端点）│
│   ├─ 通道选区设施（IChannelRegistry 系列）                  │
│   ├─ 连接执行：平台库集合（实现 ISsoChannel）               │
│   ├─ 编排（SsoLogin + ISsoChannelFactory）                  │
│   ├─ ExternalIdpAuthenticator（实现 AuthCenter 桥接）      │
│   └─ profile API（server-to-server，scope 强制 + 审计）     │
└───────────────────────────────────────────────────────────┘
```

| 能力 | 说明 |
|------|------|
| 连接执行 | **平台库集合**（`TKWF.Federation.{平台}` 实现 Federation.Abstractions `ISsoChannel`——**I2-1 契约归属迁 FA**，平台库直引收口）经 DI 扩展方法装配进集合，**未装配库 = 空集合自然跳过**（F5） |
| 编排门面 | `ISsoLogin`（登录编排——认证→查号→建号→发码→换 token2）+ `ISsoChannelFactory`（按 channelId 构造通道实例）——经用户 `User.Use<>()` 帧内解析 |
| 多通道设施 | `IChannelRegistry`（按 `IChannelSource.Priority` 降序合并选区：平台静态源 0 + WeChatChannels DB 源 100，高优先首命中覆盖低优先）+ `ChannelConfig`（公共列 + Extra 扩展字典）+ ChannelAlias 双键（对外别名）；E9 后无 Federation 自持 DB 通道表 |
| 通道 DB 权威（E9 后） | 微信通道 DB 权威唯一归 `WeChatChannels`（`WeChatChannelRegistrySource` Priority=100 `IChannelSource`）；Federation 仅组合 `IChannelSource` 集合（平台静态源 Priority 0 + 微信 DB 源 Priority 100）——**原 DB 注册表系（`ISsoChannelRegistryService`/`SsoChannelRegistryService`/`SsoChannelRegistryEntity`/`DbChannelRegistry`）已整批断代移除（无 `[Obsolete]`/无过渡）**；DMP `ChannelSeedCommand` 须迁 WeChatChannels；E8 新增 `FollowChannelUsageGuard`（FollowEvent/FollowState 按 ChannelId 引用即拒删） |
| `/feberation/*` 端点 | `FederationWebExtension<TUserInfo>`（T3 装配面，IWebExtension）——**平台集成面**：`POST {prefix}/{platformId}/login`/`{prefix}/{platformId}/login/{channelId}`（登录编排——platformId=平台族 `ChannelConfig.PlatformType` 开放注册表，Ordinal 校验；多活跃通道省略通道段 → 400 `CHANNEL_REQUIRED`，单活跃通道降级）/ `POST {prefix}/{platformId}/event[/{channelId}]`（平台事件推送接收——channelType 按平台段权威推导 `{PlatformType}_event`）/ `GET {prefix}/{platformId}/oauth[/{channelId}]/callback`（IdP 回调，子应用委托——无通道段形态单活跃通道降级/多活跃通道 400 `CHANNEL_REQUIRED`；**装配层服务端可信注入（V0.19.0——QQ-1/AL-1 P0 + Oidc 同源收口）**：redirect_uri = 当前请求完整 URL（Scheme://Host + PathBase + Path，最后写覆盖 query 伪造值防回调域劫持——QQ/Alipay/OIDC 回调必败根除）+ 支付宝 auth_code → code 归一；**authorize/start 落点（B4 收口）**：CallbackBaseUrl 服务端填充为**回调端点全 URL** `{mount}/{platformId}/oauth[/{channelId}]/callback`（挂载前缀从请求路径推导，非配置项；platformId 经 channel registry 选区）——start/callback 两段 redirect_uri 逐字节一致）；**信任/委托面**（根级不挂平台段）：`GET {prefix}/jwks`（JWKS 公钥分发——信任内核职责经 `IToken2Service.GetJwksJson`）/ `POST {prefix}/authorize/start`·`POST {prefix}/trust/issue`·`POST {prefix}/identity/claim`（子应用委托 4 端点中根级 3 个——callback 已列上方，协议见 `v0.7.0-子应用消费方接入-开发方案.md`）——匿名游客帧 + 配置分层 `TKWF:Federation:Web`（端点开关）；**v4.10.211 / ADR174 起全部协议端点经 `IProtocolEndpointBuilder.OnHostRoot()` 挂宿主根 + `[assembly: ExtensionModule("Federation","feberation")]` 模块前缀 → 默认 `/feberation/*`，与业务 REST 根 `TKWF:Api:RestBasePath` 解耦** |
| 外部 IdP 桥接 | `ExternalIdpAuthenticator : IExternalIdpAuthenticator`（契约在 AuthCenter.Abstractions）——**委托平台库通道认证（协议单源，非双实现）**；AuthCenter 内网经 `IExternalIdpLoginService` 借道本桥接完成外部认证（根因修复：删除 AuthCenter 内微信 Provider 双源，P2 唯一事实源） |
| profile API | `ISsoProfileService`——server-to-server（scope 强制 + ILogger 审计 + 永不返回 openid/channel_id/phone） |
| 依赖方向 | 平台库 → `Federation.Abstractions`（I2-1 契约迁入后实现 `ISsoChannel`）+ `Federation`（装配）；Federation → `TrustCenter.Abstractions`（编排调签发）+ `AuthCenter.Abstractions`（桥接 + profile 消费）——单向无环 |

> **端点数对齐（2026-11-28 复核；v4.10.211 / ADR174 挂载根更新）**：`FederationWebExtension.DeclareProtocolEndpoints` 经 `IProtocolEndpointBuilder.OnHostRoot().Map(...)` 注册协议端点（宿主根 + 模块前缀 `/feberation/*`）——平台集成面（`/{platformId}/login[/{channelId}]`、`/{platformId}/oauth[/{channelId}]/callback`、`/{platformId}/event[/{channelId}]` 的 GET/POST 双形态）+ 信任/委托面（jwks/authorize/start/trust/issue/identity/claim）+ test 端点（`/{platformId}/test/{channelId}/{ticket}`）。⚠️ 端点数量随平台/委托面演进，不再以固定数字对外承诺；`trust/issue` 无 `AllowAnonymous`（已认证——未认证 401，端点粒度精确判定）。
>
> **事件回复 handler 分层（2026-10-17 V0.9.0——方案 `docs/Federation/v0.4.0-Wechat事件回复Handler基类与二级分发-开发方案.md` Oracle PASS WITH CONDITIONS + ADR `docs/Federation/ADR/ADR-Federation-平台特定事件回复Handler基类与二级分发.md`）**：主包 `EventReplyHandlerBase` **保留不动**（平台无关**签票基类**——事件→签密封票据→图文链接，供"事件→登录链接"业务 handler 沿用）；**`TestEventReplyHandler` 已删除**（能力迁平台层 `WechatTemplateEventReplyHandler`/`WechatProbeEventReplyHandler`——见 Federation.WeChat README；Oracle P1-1：平台基类 `WechatEventReplyHandlerBase` **不继承**主包基类，两基类并列）；`TestEventReplyHandlerEnabled` 开关移除（`TestTicketEndpointBaseUrl`/`RoutePrefix` 保留）；handler 迭代唯一归口编排器 `EventOrchestrator`（双桶：绑定桶优先 → ChannelType 桶回退）；`IEventReplyHandler` 契约**零变化**（方案 §五 #1/#5、ADR D7）。

> **Iteration 2 渠道关注关系域（2026-10-20，V0.11.0（已发布 v0.11.1）——方案 `docs/Federation/v0.5.0-I2-渠道关注关系域-开发方案.md` v0.5.1 Oracle APPROVE WITH CONDITIONS，P0-1/P1-1/P1-2/P1-3/P2-2 已闭环）**：**① 通道契约归属纠正（I2-1）**——`ISsoChannel.cs` 整文件自 `TrustCenter.Abstractions` 迁入 `Federation.Abstractions`（namespace 改 `TKWF.Ext.Federation`），FA 解除 TC 项目引用，依赖图单向化（TrustCenter（内核）⟂ Federation（连接层））；**② 传输/语义分层（I2-2）**——`SsoChannelEventContext`→`ChannelInboundContext`（传输层）+ `ChannelEvent`/`ChannelEventOutcome`（NotApplicable/Parsed/Rejected）/`ChannelEventDispatch`（语义层）+ `ChannelCapabilities`（[Flags] DIM 默认 None fail-closed——能力不足编排层直接跳过）；**③ 编排改造（I2-3/I2-6）**——`EventOrchestrator` 时序重构（解析→uid 只读查询→handler 业务回复优先→`FollowStateService.RecordAsync` **记录在后**（R3，防 PG 事务中毒））+ `FollowChangedEvent` 域事件（仅 `StateChanged==true` 时经 `User.GetService<ILocalEventBus>()` 发布，UoW 提交后派发）+ 陈旧注释修复；**④ 关注域实体（I2-4）**——`FollowEventEntity`（`TKWF_FollowEvent` 追加写 + DedupeKey UNIQUE 幂等）+ `FollowStateEntity`（`TKWF_FollowState` 聚合根——`(ChannelId, ExternalUserId)` UNIQUE + `LastEventAt` 排序守卫两段比较，旧事件不覆盖新状态）；**⑤ 关注域门面（I2-5）**——`IFollowStateService`（契约在 FA）+ `FollowStateService` 实现（RecordAsync 幂等/GetAsync/GetByExternalUserIdAsync/GetDailyStatsAsync/RebuildAsync/PurgeEventsAsync——经 SG1 DataService 组合零手写 Store）+ `ChannelEvent.ReceivedAt`；**⑥ 微信免登闭环（I2-8）**——`ILoginEntryService`（契约在 FA——`BuildTicketUrlAsync`/`BuildSilentAuthorizeUrlAsync`，实现建立在框架 `ISealedTicketService<FederatedIdentity>` 之上，基址复用 `FederationEventReplyOptions` 单一事实源）+ `FederationLoginEntryOptions`（`TKWF:Federation:LoginEntry`——Enabled=false 默认/TicketPath=/login/ticket/TicketTtlSeconds=300/ChannelBaseUrls）+ `EventReplyHandlerBase` URL 组装委托（逐字节等价）；平台库 `WeChatChannelSource.Capabilities` 声明（Event|Follow|FollowQuery|Menu+SilentAuthorize）+ `IFollowChannelQuery`（cgi-bin/user/info 反查——状态修复/对账，不在事件路径调用）；**测试 Federation.Tests 114 用例全绿**（79→114：+35 关注域/编排/域事件/免登；WeChat 110 / WeChatOperations 143+2 受影响面全绿）。

**组合矩阵**（消费方按需装配，4 档装配梯度——见使用指南 §一 组合矩阵）：
- 只引 `TKWF.Ext.AuthCenter` = AuthCenter 内部认证（单应用登录）
- **AuthCenter + TrustCenter = 信任中枢实例**（内部认证 + 跨应用 token2/accesscode，内网两层，无外连端点）
- **+ TrustCenter.Abstractions 契约消费**（业务层直连信任契约——`IToken2Service`/面① `ISealedTicketService<T>`/面② `IAuthorizationCodeService` 经 L2 间接层）
- **AuthCenter + TrustCenter + Federation + 平台库 = 认证中心完整形态**（内网两层 + 对外连接层 + 平台 IdP 接入）

**不包含**：具体平台适配扩展（微信/QQ/Google/Apple/微软 channel 实现，独立立项 `TKWF.Federation.{平台}`，引目标 Federation.Abstractions）；**信任内核**（token2/accesscode/应用注册 → `TKWF.Ext.TrustCenter`）；我方多实例互通（默认不做，iss 域隔离）。

## 二、安装与接线

### 1. 消费方引用 + 白名单启用

```xml
<!-- 源码模式 -->
<ProjectReference Include="..\_TKWF.Extensions\_Framework\Federation\TKWF.Ext.Federation.csproj" />
<ProjectReference Include="..\_TKWF.Extensions\_Framework\TrustCenter\TKWF.Ext.TrustCenter.csproj" />   <!-- 组合式：信任内核（token2/accesscode） -->
<ProjectReference Include="..\_TKWF.Extensions\_Framework\AuthCenter\TKWF.Ext.AuthCenter.csproj" />    <!-- 组合式：认证中心实例 -->
<ProjectReference Include="..\_TKWF.Extensions\_Framework\TrustCenter.Abstractions\TKWF.Ext.TrustCenter.Abstractions.csproj" />  <!-- 信任契约包（编排类型引用） -->
```

```csharp
using TKWF.Ext.Federation;
using TKWF.Ext.TrustCenter;    // 信任契约命名空间（IToken2Service/ISsoChannel/IAuthorizationCodeService——随内核迁出；面① ISealedTicketService<T> 在主框架 Domain.Ticket）

[TKWFEnabledExtension(typeof(TrustCenterExtensionInitializer<>))]   // 信任内核（token2/accesscode）
[TKWFEnabledExtension(typeof(FederationExtensionInitializer<>))]    // 对外连接层（编排/端点/桥接）
[TKWFEnabledExtension(typeof(AuthCenterExtensionInitializer<>))]   // 组合式：认证中心实例
public class MyDomainInitializer : DomainHostInitializerBase<MyUserInfo> { ... }
```

### 2. 接入平台网关库（`TKWF.Federation.{平台}`）——外交部经 `ISsoChannel` 集合窄适配编排

Federation 连接层**拥有 `ISsoChannel` 集合编排权**（契约在 Federation.Abstractions，Oracle P1-1——**I2-1 契约归属迁 FA**），但**不实现任何通道**——通道由平台网关库（`TKWF.Federation.WeChat`/`.QQ`/`.Google`/...）实现并经其 DI 扩展方法注册进集合（开发方案 §5.4 Oracle P1-4）。消费方装配链路：

```csharp
// ① 消费方（认证中心实例）领域初始化器——白名单声明 TrustCenter + Federation（三钩子接线）
using TKWF.Ext.Federation;
using TKWF.Ext.TrustCenter;

[TKWFEnabledExtension(typeof(TrustCenterExtensionInitializer<>))]
[TKWFEnabledExtension(typeof(FederationExtensionInitializer<>))]
[TKWFEnabledExtension(typeof(AuthCenterExtensionInitializer<>))]   // 组合式：认证中心实例
public class MyDomainInitializer : DomainHostInitializerBase<MyUserInfo> { ... }

// ② Program.cs（Web 装配层）——装配 TKWF.Federation.WeChat 平台网关库
//    库侧 AddWeChatFederationChannels() 内部 TryAddEnumerableConstructible<ISsoChannel, X>（ADR92 集合版守卫工厂）
builder.Services.AddWeChatFederationChannels();
//    通道配置经 TKWF:Federation:WeChat 配置节绑定（SG1 [Options] 自动），或编程覆盖：
builder.Services.Configure<WeChatOptions>(o => { /* 按 AppId 选区 Channels */ });

// ③ 装配 FederationWebExtension（/feberation/* 端点——T3 装配面，锚点 AfterRouting）
builder.ConfigWebAppDomain<MyUserInfo, MyDomainInitializer, DomainWebOptions>(...)
    .UseWebSession()
    .UseWebExtensions(e => e.Add<FederationWebExtension<MyUserInfo>>(x =>
    {
        x.ConfigureOptions = o => { /* 可编程覆盖端点 Options（TKWF:Federation:Web） */ };
    }))
    .Build(...);

// ④ 编排——端点 handler 经游客帧 guest.Use<门面>() 帧内枚举/构造 ISsoChannel：
var result = await user.Use<ISsoLogin>().LoginAsync(channelId, context, ct);
//    ⛔ 禁止 [FromServices] IEnumerable<ISsoChannel> 预绑定（帧外枚举抛守卫）
```

- **依赖方向**：`TKWF.Federation.{平台}` 库 → `TKWF.Ext.TrustCenter.Abstractions`（实现 `ISsoChannel`，**L2 门控——引目标随内核迁出更新，方案 §6.1 #1**）+ `TKWF.Ext.Federation` 扩展 → `TrustCenter.Abstractions` + `AuthCenter.Abstractions` + 主框架（Oracle P1-1，单向无环）。
- **未装配库 = 空集合**：Federation 初始器零 `ISsoChannel` 元素注册——未引用任何平台网关库时 `IEnumerable<ISsoChannel>` 帧内解析为空数组，"未注册通道自然跳过"（验收 F5）；装配库后元素自动进集合。
- **注册责任归属**：库无 Initializer（纯库判据）——由库侧 `AddWeChatFederationChannels()` 扩展方法注册（`Microsoft.Extensions.DependencyInjection` 命名空间）；Federation 扩展不强制引库保持连接层轻量。
- **⚠️ 装配约束**：`FederationWebExtension` **须与 `UseWebSession` 同装配**（ContextExtraction 阶段 2 写游客 DomainUser——匿名端点 handler 经游客帧 `guest.Use<门面>()` 调用守卫工厂门面；未装配 → 抛守卫 = 正确 fail 非静默降级）。

### 3. 配置（连接层两节 + 端点节）

```jsonc
{
  "TKWF": {
    "Federation": {
      // ⚠️ 信任内核配置已迁 TKWF:TrustCenter 节（Issuer/SigningKeyPath/CurrentKid/SigningKeys/AccessCode*/SecretEncryptionKeyPath/IsProduction）

      "ChannelRegistry": {                 // 连接层通道注册表加密密钥节（TrustCenter 剥离后独立承载）
        "SecretEncryptionKeyPath": "C:\\keys\\federation-domain-aes.key",  // keyed Federation 对称密钥（SsoSubAppBridge state HMAC 等；前 32 字节，生产必填）
        "IsProduction": true
      },
      "Web": {                             // 对外端点表现层（FederationWebExtension，配置分层 AGENTS §8——平台集成面含 {platformId} 平台段，信任/委托面根级）
        // 本节点无路由前缀属性（D-009 已断代清理）：端点挂载固定 = v4.10.211 / ADR174 OnHostRoot 宿主根
        // + [assembly: ExtensionModule("Federation","feberation")] → /feberation/*
        // 出站链接组装唯一真源 = TKWF:Federation:EventReply:RoutePrefix（见下方，默认 /feberation）
        "LoginEndpointEnabled": true,      // POST /feberation/{platformId}/login[ /{channelId}]
        "JwksEndpointEnabled": true,       // GET {prefix}/jwks（根级）
        "EventEndpointEnabled": true,      // POST {prefix}/{platformId}/event[/{channelId}]
        "AuthorizeEndpointEnabled": true,  // POST {prefix}/authorize/start（子应用委托，根级）
        "OauthCallbackEndpointEnabled": true, // GET {prefix}/{platformId}/oauth[/{channelId}]/callback
        "TrustIssueEndpointEnabled": true,   // POST {prefix}/trust/issue（子应用委托，根级）
        "IdentityClaimEndpointEnabled": true // POST {prefix}/identity/claim（子应用委托，根级）
      },
      "EventReply": {
        "RoutePrefix": "/feberation"         // 图文链接/免登/子应用回调 URL 拼接单一真源（非挂载开关）
      }
      // 平台库各自配置节：TKWF:Federation:WeChat / :QQ / ...（Channels 列表）
    }
  }
}
```

> ⚠️ **配置节变更（破坏性）**：原 `TKWF:Federation` 签发/授权配置（Issuer/SigningKeyPath/CurrentKid/SigningKeys/AccessCodeExpirationSeconds/SecretEncryptionKeyPath/IsProduction）**迁移至 `TKWF:TrustCenter`**（·TrustCenter 的 token2/accesscode/密钥路径）；Federation 连接层仅保留通道注册表节 `TKWF:Federation:ChannelRegistry`（AES-GCM 密钥路径）+ 平台库通道节 + 端点节 `TKWF:Federation:Web`。生产 fail-fast 语义不变（按各自 `IsProduction` 门）。

**生成 EC 私钥 PEM**（生产，PKCS#8——消费方改为 TrustCenter 配置）：
```bash
openssl ecparam -name prime256v1 -genkey -noout -out sso-ec-private.pem   # PKCS#8 EC 私钥
openssl ec -in sso-ec-private.pem -pubout -out sso-ec-public.pem
```

### 4. 消费（应用端起——token2 契约经 TrustCenter）

```csharp
using TKWF.Ext.TrustCenter;    // 信任契约命名空间（随内核迁出）

// 门面帧内解析（AddConstructibleService 守卫工厂——禁止 [FromServices] 预绑定）
public class AppSessionService(DomainUser<MyUserInfo> user)
{
    // token2 验签（应用端离线验证：ES256 + JWKS 公钥；aud 须 == 自身 app_id）——信任内核职责
    public async Task<Token2ValidationResult> VerifyAsync(string token2)
        => await user.Use<IToken2Service>().ValidateToken2Async(token2);

    // profile 拉取（server-to-server：Bearer app client credential + X-App-Id）——连接层职责
    public async Task<SsoProfileDto?> GetProfileAsync(string appId, string uid, string[] scopes)
        => await user.Use<ISsoProfileService>().GetProfileAsync(appId, uid, scopes, null);
}
```

## 三、令牌契约（token2，ES256——**已迁 TrustCenter，见其 README §三**）

token2 签发/验签契约（`IToken2Service`/`Token2IssueRequest`/`Token2ValidationResult`）随信任内核迁入 **`TKWF.Ext.TrustCenter`**（命名空间 `TKWF.Ext.TrustCenter`）。契约形态不变（ES256 + kid 轮换 + JWKS）；Federation 编排链经 `User.Use<IToken2Service>()` 调签发。**消费方 token2 相关类型引用改 `using TKWF.Ext.TrustCenter;`**。契约详情移师 `_Framework/TrustCenter/README.md` §三。

```json
{ "alg": "ES256", "kid": "sso-key-2026-10", "typ": "JWT",
  "iss": "https://api.lexue.loongba.cn", "sub": "<uid>", "aud": "<target_app_id>",
  "iat": 1722240000, "exp": 1722240300, "jti": "<32B base64url>", "scope": "profile:basic" }
```

## 四、accesscode 契约（授权码 + 安全数据投递——**拆分命名 ADR109 D4 后已删，改两面契约**）

> **⚠️ 2026-10-16 拆分命名（ADR109 D4）落地 + v0.8.1 删旧过渡（用户裁定）**：旧 `IAccessCodeService`/`AccessCodeIssueRequest`/`AccessCodeEntity`/`AccessCodeService` 已删除——accesscode 概念拆两面，消费方按语义选用：
> - **面① 密封票据 + 安全数据投递**：`ISealedTicketService<T>`（主框架 `TKW.Framework.Domain.Ticket`）+ TrustCenter `SealedTicketService<T>` DB 后端（表 `TKWF_SealedTicket`）——`IssueAsync(payload, ttl, options)` / `RedeemAsync(ticket, context)` / `CleanupExpiredAsync`；Federation 事件链路与子应用委托面均消费此契约；配置键 `SealedTicketExpirationSeconds`/`SealedTicketRetentionDays`。
> - **面② OAuth 授权码**：`IAuthorizationCodeService`（`TrustCenter.Abstractions`）+ `AuthorizationCodeService`（表 `TKWF_AuthorizationCode`）——`IssueAsync(request)` / `ConsumeAsync(code, verifier, ip)` / `CleanupExpiredAsync`（SSO 联邦流）；配置键 `AuthorizationCodeExpirationSeconds`/`AuthorizationCodeRetentionDays`。
>
> 契约详情移师 `_Framework/TrustCenter/README.md` §四。**消费方引用改 `using TKWF.Ext.TrustCenter;`（面②）/ `using TKW.Framework.Domain.Ticket;`（面①）**。子应用消费方委托面（`SsoSubAppBridge`）已迁面①密封票据（`ISealedTicketService<FederatedIdentity>`）——子应用协议 `code` 参数 = ticket。

**表名变更（破坏性）**：`TKWF_SsoAccessCode` → **`TKWF_AccessCode`**（2026-10-09 剥离时改名）→ **2026-10-16 拆分后 `TKWF_SealedTicket`/`TKWF_AuthorizationCode` 双表**（旧 `TKWF_AccessCode` 不复存在）。存量 DBA 依消费方实际使用场景迁移（面①/面②取舍，若存量，方案 ADR109 D4）。

**错误码（面① 密封票据契约不泄露判因——`RedeemAsync` 失败返回 null）**：子应用 `ACCESS_CODE_NOT_FOUND`（兑现失败）/ `TICKET_STATE_MISMATCH`（PKCE——面②）等；测试端点 `TICKET_NOT_FOUND`（v0.8.1）。

**与 AuthCenter `IOAuthTicketService` 边界**（并列不迁移）：既有 = 单应用票据（login/bind + PKCE + TTL 5min，服务认证中心内部"票据换令牌"）；accesscode = 联邦互联授权码 + 安全数据投递（channel_id + target_app_id + scope + Payload）——语义不同，各自独立（ADR-SSO 3.3 并存路径）。

## 五、安全边界

- **数据访问红线合规**：全部实体 SG1 + `*EntityDataService` 委托（零 IFreeSql / 零 IEntityDAC 直注入）；Federation 经 Abstractions 契约消费信任内核（`IToken2Service`/面① `ISealedTicketService<T>`/面② `IAuthorizationCodeService`）与认证内核（`ISsoAccountQueryService`），敏感字段不出契约包。
- **密钥安全**：信任内核（token2 EC 私钥 PEM / AccessCode AES-GCM）密钥归 **TrustCenter**（`TrustCenterOptions`）管理——生产缺密钥 fail-fast；连接层 keyed `ISymmetricKeyProvider`（`SymmetricKeyProviderKeys.Federation`——主框架常量）供 `SsoSubAppBridge` state 票据 HMAC 与 `LoginEntryService` dev 门控；E9 后不再用于通道注册表实体（原用途已删除）。
- **防开放重定向**：`target_app_id → 注册精确 origin（scheme+host）` 白名单（TrustCenter `SsoClientService.IsOriginAllowedAsync`，Ordinal 精确匹配）；不接受自由 `redirect_uri` 参数。
- **外部 IdP 桥接 fail-hard（P7）**：`IExternalIdpAuthenticator`（契约在 AuthCenter.Abstractions）实现注册于 Federation——未装配 Federation 时 AuthCenter `User.Use<IExternalIdpAuthenticator>()` 抛守卫（不静默降级）；桥接**委托平台库通道认证（协议单源非双实现）**。
- **`/feberation/*` 端点匿名** + 游客帧（`guest.Use<门面>()`，须 UseWebSession 同装配）；事件端点只中转——事件验签由平台库通道内部完成（WeChatEventCrypto 一票否决）。
- **profile 审计**：ILogger 结构化日志（app_id/uid/scopes/ip/ts）——SsoProfileAuditEntity 归后续迭代（复用 SecurityLog 或自建表另议）。

## 六、架构决策记录

- 三层架构开发方案：`docs/TrustCenter/v0.1.0-TrustCenter剥离与三层架构-开发方案.md`（Oracle 初评 PASS WITH CONDITIONS + 批判性复评附条件通过——5 项条件全部吸收）
- 既有 ADR：`docs/AuthCenter/ADR/ADR-AuthCenter-归层与命名.md`（四层归层模型——本方案在其上三层化演进）；`docs/SSO/ADR/ADR-SSO-模块立项与契约归属.md`（令牌契约与密钥管理基础）
- 需求设计文档：`_TCloud/docs/协作/记录/20261005-01-认证中心设计方案.md`（v4，将归档）

## 七、版本记录

> **口径**：本表为**功能线时间线**（记录每个功能迭代，含未打 tag 的领先功能）；"已发布 tag"以 `docs/versions.json` / `git tag` 为准（当前最新 **v0.22.0**）。

| 版本 | 内容 |
|------|------|
| V0.22.0（2026-12-30，tag `Federation/v0.22.0`） | **D-009 断代清理（Federation 配置单源）**：删除无生产读者的 `FederationEndpointOptions.RoutePrefix`（`TKWF:Federation:Web:RoutePrefix`）；出站链接组装唯一真源 = `FederationEventReplyOptions.RoutePrefix`（`TKWF:Federation:EventReply:RoutePrefix`）；同步 README/使用指南/`ISsoSubAppBridge` 与 `FederationWebExtension` 注释及测试锁定（`ConfigLayering` 断言 Web Options 无路由前缀属性）；适配通知 `docs/适配通知/v0.22.0-Federation-D009-RoutePrefix断代清理-适配通知.md`（消费方若配过 `Web:RoutePrefix` 自查删除——此前从未生效）；**已打 tag `Federation/v0.22.0` 并本地部署**（2026-12-30，在线未发布） |
| V0.21.0（2026-12-27，tag `Federation/v0.21.0`） | **v4.10.211 / ADR174 宿主根协议端点归属（破坏性外部 URL 归属断代）**：`DeclareProtocolEndpoints` 全部 14 条声明经 `IProtocolEndpointBuilder.OnHostRoot()` 挂宿主根 + 模块前缀 `/feberation/*`，与 `TKWF:Api:RestBasePath` 解耦；`[assembly: ExtensionModule("Federation","feberation")]` DefaultPrefix 恒不变，微信事件回调 `/feberation/{platformId}/event` 与 OAuth 回调契约不变；测试常量/排除前缀/QQ·OIDC 注入 URL 同步 + REST 根 404 负向锁；链接组装单一真源 `EventReply:RoutePrefix`；CPM 11 包 `4.10.211` + Analyzer `4.10.211-local`；存量债 `D-009` 登记（`Web:RoutePrefix` 死属性，下一迭代断代删除）；L0 0 错误 / L1 12 项目 1263 通过 / 0 失败、健康自检 P0/P1/P2=0、清单零漂移；适配通知 `docs/适配通知/v4.10.211-适配通知.md`（本地部署，在线未发布） |
| V0.20.0（2026-12-25，tag `Federation/v0.20.0`） | **E8+E9 / CO-EXT-UI1010 守卫补齐 + E9 注册表断代移除（破坏性）**：① **E9 整批删除** `ISsoChannelRegistryService`/`SsoChannelRegistryService`/`SsoChannelRegistryEntity`（含全部 `.g.cs`/DTO/Conditions/DataService）/`DbChannelRegistry` 系（**无 `[Obsolete]`/无兼容过渡**，用户裁定）；`FederationExtensionInitializer` 移除相关注册，保留 `IChannelRegistry` Composite + keyed `ISymmetricKeyProvider`（`SsoSubAppBridge` 仍用）与 `FederationChannelRegistryOptions`（`CacheTtlSeconds`/`IsProduction`/`SecretEncryptionKeyPath` 仍有活消费者）；`CompositeChannelRegistry` 注释同步；② **E8 新增** `FollowChannelUsageGuard : IChannelUsageGuard`（FollowEvent/FollowState 按 ChannelId 存在即拒删，`TryAddEnumerableConstructible` 注册；`[TKWFExtensionDependency(IChannelUsageGuard, 0.1.2)]`；csproj 引 `WeChatChannels.Abstractions`）；③ 测试：删除旧写面用例，新增 `CompositeChannelRegistryTests` + `FollowChannelUsageGuardTests`（Federation 192 全绿）；④ 适配通知 `docs/适配通知/v0.20.0-Federation-E9注册表断代移除与E8守卫覆盖-适配通知.md`（DMP `ChannelSeedCommand` 迁 WeChatChannels、旧表 `TKWF_SsoChannelRegistry` 停写/可选 drop） |
| V0.19.0（2026-11-09，规划） | **OAuth 回调装配层修复（C 档——方案 `docs/Federation/v0.1.1-oauth回调装配层修复-开发方案.md` v0.1.1 Oracle PASS WITH CONDITIONS）**：① `HandleOAuthCallback` 服务端可信注入 redirect_uri = 当前请求完整 URL（覆盖 query 伪造值——**QQ-1（P0）** 302 回调仅 code+state → `QQ_REDIRECT_URI_REQUIRED` 必败根除；**AL-1（P0）** 同源根治）+ auth_code → code 归一（支付宝回调键名）+ **OIDC 同源（B3）**——OidcChannelBase 软读出站换取携带真实 redirect_uri（零通道代码改动，派生 Google/Microsoft 经基类自动受益）；② `HandleAuthorizeStart` B4 收口——CallbackBaseUrl = **回调端点全 URL**（挂载前缀从当前请求路径 Ordinal 推导，非 Options.RoutePrefix——框架 Module 前缀模型 /api/feberation；platformId 经 channel registry 选区 GetByAliasOrIdAsync/默认通道降级，fail-closed）——子应用委托形态 authorize/start → oauth/callback 真正可走通；③ Federation.Alipay `code ?? auth_code` 双键防御（零装配直调亦可用）+ 注释失实修正；QQ/Alipay 通道硬拒码保留防御语义；测试 Federation 169（165 基线 + 4 注入/B4 闭环）+ QQ 19（+1 注入正用例）+ Alipay 15（+1 双键防御）+ Oidc（+1 出站换取携带断言）+ WeChat 141 回归全绿 |
| V0.18.0（2026-11-05 发布） | **需求 B：免登裸票注入与落地 URL 生成**（方案 `docs/Federation/v0.3.0-免登裸票注入与落地URL生成-开发方案.md` v0.5 + `ADR-Federation-免登裸票注入与落地URL生成`）——① `ILoginEntryService.IssueTicketAsync` 新增（一次签票返回 `TicketIssueResult(Ticket, Url)` 同票双形态，裸票零日志出口）；② `BuildTicketUrlAsync` 基址三级链（`ChannelBaseUrls`（空白视同未配置）→ `TestTicketEndpointBaseUrl` → 请求 Host 推导）全空产**相对路径**（原 fail-closed null）；③ 显式 TTL 运行时钳制 `[1, MaxTicketTtlSeconds]`（原仅钳上限）；④ URL 组装异常 fail-closed（不吞已签票的事件回复）；⑤ `CombineUrl` null `routePrefix` 归一；⑥ `TicketIssueResult.ToString` 脱敏（类型层票据零日志防护）；Oracle6 复审 PASS WITH CONDITIONS（C1/C2/C3 闭环）+ code-reviewer 附条件通过（M1 + m1~m11 闭环）；测试 **183** 用例全绿 |
| V0.17.0（2026-10-30，已发布） | **D03 阶段 3/4 收口（降级分级 + URL 模板三级回退 + 运营配置面契约）**：① **1.8 降级分级**——`FederationEventReplyOptions` 增 `UnknownChannelReplyEnabled`（S2 未知通道开关，默认 false 404 静默防探测）/`DisabledChannelReplyTemplate`（S3 停用提示文案）/`DefaultReplyText`（S5 兜底）；`HandleEvent` 分级（S2 开关开 → 200 空防微信重试风暴、S3 停用 → 200 空 + Warning——不再 403 抛错；S1/S4 保持；提示文案 XML 渲染归 handler 层，主包不构造微信协议信封）；② **1.5 URL 模板三级回退**——`EventReplyHandlerBase` URL 构造改 LinkTemplate → `IOperationsConfigQuery.UrlTemplate`（运营配置面 DB 权威）→ 内置测试端点；读运营配置 fail-safe（未装配 GetService null / 异常 Warning 降级，微信 5 秒约束不阻塞）；ctor 增可选 `ILogger`；③ **1.10 运营配置面契约**——FA 新增 `IOperationsConfigQuery`（只读契约：GetArticleReplyUrlTemplateAsync/GetReplyTextConfigAsync/GetUnknownChannelReplyEnabledAsync/GetTicketConfigAsync + `ReplyTextConfigDto`/`TicketConfigDto`；WeChatOperations 实现 DB 源，未配置 null → Options 降级——Federation 编排链消费入口）；测试 164 全绿 |
| V0.16.0（2026-10-26） | **测试设施增强（Q1 类型可区分 + Q2 uid 体现 + P2 转义回归锁）**：① `ILoginEntryService.BuildTestTicketUrlAsync` 尾部追加 `uId` 参数（P4 教训——参数追加尾部；编排层 uid 命中透传签票载荷 → 测试端点展示页体现已绑定用户，未绑定 null → 签空串零回归）；`WechatEventReplyHandlerBase.ResolveTestTicketUrlAsync` 透传 `ctx.UId`；② 占位符扩展 `{msg_type}`/`{event}` + 合并占位符 `{type}`（MsgType 分流：event 消息显示 Event（CLICK/VIEW/subscribe），普通消息显示 MsgType（text/image）——内置"链路测试"卡片标题体现触发源，测试反馈可区分）；③ P2 转义回归锁 `TestTicket_HtmlEscapesExternalInput`（恶意 `<script>` external_user_id → `&lt;script&gt;`）；测试 Federation 124 + WeChat 126 + Operations 143 全绿 |
| V0.15.0（2026-10-26） | **测试端点 HTML 化（HandleTestTicket 微信点击无反应修复——DMP 实机冒烟反馈）**：成功兑票 200 从裸 JSON 改 `text/html; charset=utf-8` 内联样式展示页（uid/channel_id/external_user_id/channel_type——微信内置浏览器 X5/XWEB 对 application/json 渲染空白 = 点击无反应；字段 `WebUtility.HtmlEncode` 防注入），404/400 错误路径保持 JSON 契约（机器可读）；测试 `TestTicket_ByPlatformAndChannel_ReturnsPayload` 改 HTML 断言（Content-Type + 字段值 + 中文标题）；Federation 123 + WeChat 124 + Operations 143 全绿 |
| V0.14.0（2026-10-26） | **内置测试卡片 link 走测试端点（复审 P5 缺口修复）**：`ILoginEntryService` 新增 `BuildTestTicketUrlAsync` 契约（测试端点路径 `{baseUrl}{RoutePrefix}/{platformId}/test/{channelId}/{ticket}`，不经 `LoginEntry.Enabled` 门控——零配置冒烟直达解票展示）+ `LoginEntryService` 实现（三级基址 + 签票）+ `WechatEventReplyHandlerBase.ResolveTestTicketUrlAsync` + 内置模板分支（`IsBuiltInTestTemplate` ReferenceEquals）弃用免登 URL（免登走 SPA，Platform.Web 无前端点击 404 死链）；回归锁 `Template_BuiltIn_UsesTestEndpointUrl`；Federation 123 + WeChat 124 + Operations 143 全绿 |
| V0.13.0（2026-10-26） | **图文模板解析链 4 级 + 免登链接基址三级链（请求 Host 推导）**：`ReplacePlaceholders` 解析精化（模板 → 链接基址 → 宿主 Host 四级链）——`{ticket}` 免登链接不再依赖固定配置，Host 推导兜底（微信后台零重配）；V0.18.0 免登裸票注入与落地 URL 生成方案前置铺垫 | 
| V0.12.0（2026-10-25） | **事件回复 Handler 排他单模型（模板基座 + uid 绑定门 + 排他守卫 + /land 端点）**：模板 handler 解除 sealed 升级为可继承 T1 基座（未覆盖分支天然模板兜底）；`RequireUidForTicket` uid 绑定门（登录卡只发已绑定用户，默认 false）；排他守卫 fail-fast（同 ChannelType 至多一业务 handler）；`/land` 免登落地端点（两步登录闭环，`LandEndpointEnabled`/`LandRedirectUrl` 默认关）；测试 384/384 全绿 |
| V0.11.0（2026-10-20，已发布 v0.11.1） | **Iteration 2 渠道关注关系域（方案 `docs/Federation/v0.5.0-I2-渠道关注关系域-开发方案.md` v0.5.1 Oracle APPROVE WITH CONDITIONS——P0-1/P1-1/P1-2/P1-3/P2-2 闭环）**：① **契约归属纠正（I2-1）**——`ISsoChannel.cs` 迁入 `Federation.Abstractions`（namespace 改 `TKWF.Ext.Federation`），FA 解除 TC 项目引用；② **传输/语义分层（I2-2）**——`SsoChannelEventContext`→`ChannelInboundContext` + `ChannelEvent`/`ChannelEventOutcome`/`ChannelEventDispatch` + `ChannelCapabilities`（[Flags] DIM None fail-closed）；③ **编排改造（I2-3/I2-6）**——`EventOrchestrator` 记录在后（R3——handler 业务回复优先，`DedupeKey` 冲突不先中毒事务；附条件：并发重投同事务业务写会回滚——接受的已知代价）+ `FollowChangedEvent` 域事件（仅 `StateChanged==true` 经 `User.GetService<ILocalEventBus>()` 发布）+ 陈旧注释修复；④ **关注域实体（I2-4）**——`FollowEventEntity`（`TKWF_FollowEvent` 追加写 + DedupeKey UNIQUE）+ `FollowStateEntity`（`TKWF_FollowState` 聚合根——UNIQUE + `LastEventAt` 排序守卫两段比较）；⑤ **关注域门面（I2-5）**——`IFollowStateService` + `FollowStateService`（Record/Get/GetByExternalUserId/GetDailyStats/Rebuild/Purge——经 SG1 DataService 零手写 Store）+ `ChannelEvent.ReceivedAt`；⑥ **微信免登闭环（I2-8）**——`ILoginEntryService`（框架 `ISealedTicketService<FederatedIdentity>` 之上，基址复用 `FederationEventReplyOptions` 单一事实源）+ `FederationLoginEntryOptions`（`TKWF:Federation:LoginEntry`——Enabled 默认 false/TicketPath=/login/ticket/Ttl=300/ChannelBaseUrls）+ `EventReplyHandlerBase` URL 组装委托（逐字节等价）；**测试 Federation.Tests 114 用例全绿**（79→114：+35 关注域/编排/域事件/免登） |
| V0.10.0（2026-10-18） | **Federation.Abstractions 契约包新建（P2 裁定）+ 7 库改引契约包**：`IChannelRegistry`/`IChannelSource`/`ChannelConfig`/`IEventReplyHandler`/`IEventOrchestrator` 迁入（namespace 保持 `TKWF.Ext.Federation` 跨程序集同——消费方零 using 迁移）；7 平台库 + WeChatOperations 改引契约包（替代直引 Federation 主包）；Federation 主包实现契约；Template 脚手架同步；测试 6 项目全绿 + slnx 0 错误 |
| V0.9.0（2026-10-17） | **事件回复测试设施迁移（`TestEventReplyHandler` 替换——方案 `docs/Federation/v0.4.0-Wechat事件回复Handler基类与二级分发-开发方案.md` Oracle PASS WITH CONDITIONS）**：`TestEventReplyHandler` **删除** + `FederationEventReplyOptions.TestEventReplyHandlerEnabled` **移除**（探针开关迁平台库 `TKWF:Federation:WeChat:EventReply:ProbeEventReplyHandlerEnabled`）+ `EventReplyHandlerBase.TestEventReplyHandlerEnabled` protected 属性移除（仅 TestEventReplyHandler 消费——grep 核查）；`EventReplyHandlerBase` **保留不动**（平台无关签票基类）；`TestTicketEndpointBaseUrl`/`RoutePrefix` 保留（主包 `FederationEventReplyOptions`）；`NewsReplyTemplateKey` 常量迁平台层（Oracle P2-2）；`IEventReplyHandler` 契约零变化；破坏性（编译）——消费方若注册/继承测试 handler → 改平台层 Template/Probe（方案 §五 #3）；Federation.Tests 79 + WeChat.Tests 86 全绿 |
| V0.8.1（2026-10-16） | **测试端点路径与 ticket 改名联动（用户裁定 4 点 + 删旧过渡）**：测试端点 `GET {prefix}/test/accesscode/{code}` → **`GET {prefix}/{platformId}/test/{channelId}/{ticket}`**（对齐正常端点风格——平台段 + 通道段 + ticket 段，选区经 `ResolveChannelAsync` 校验，防跨平台错配；原路径废弃）；`TestAccessCodeEndpointEnabled`/`TestAccessCodeEndpointBaseUrl` → `TestTicketEndpointEnabled`/`TestTicketEndpointBaseUrl`（承载面① `ISealedTicketService` ticket 语义）；`HandleTestAccessCode` → `HandleTestTicket`（返回 JSON 含 `channel_id`——取自签入载荷 `FederatedIdentity.ChannelId`，与选区分支无关；错误码 `TICKET_NOT_FOUND`）；图文链接 `BuildTestAccessCodeUrl` → `BuildTestTicketUrl(ticket, platformId, channelId)`——platformId 经 `IChannelRegistry` 从 identity.ChannelId 反查 `PlatformType`（查不到 → 不回复），BaseUrl 空 → 相对路径 `/feberation/…/test/…`（默认指向本服务同源，微信可点击；原"空 = null"语义反转）；TrustCenter 旧 `IAccessCodeService`/`AccessCodeEntity`/`AccessCodeService` 过渡保留全删（用户裁定：项目组已适配，零兼容层）；端点数对齐 14 注册 |
| V0.8.0（2026-10-16） | **测试端点迁移面① SealedTicket 命名联动（拆分命名 Step 4）**：测试端点/图文链路/事件回复基座面①对齐 `ISealedTicketService` ticket 语义（AccessCode 拆分命名 ADR109 D4 联动——旧 accesscode 过渡保留）；内置测试 handler（方案 `docs/Federation/EventReplyHandlerBase与内置测试Handler-开发方案.md` Oracle APPROVE WITH CONDITIONS）；v4.10.76 HttpAuth 匿名端点排除机制适配（消费方零配置免认证） |
| V0.7.1（2026-10-14） | **外部身份联邦 E1-E3 适配（框架 v4.10.74 ADR107 配套）+ CPM lockstep 4.10.72 → 4.10.74**：会话绑定守卫 + `ISealedTicketService` + `LoginAsFederatedAsync`——Federation 信任面适配（E3）；**V0.7.1 同批**：TrustCenter v0.2.2 SsoClient 注册契约缺口修复（`RegisterAsync` 返回一次性明文 client_secret，OAuth 动态注册 RFC 7591）**已于本 tag 发布** | 
| V0.7.0（2026-10-11） | **对外路由命名空间迭代（`/sso` → `/feberation` + 平台段，方案 `docs/Federation/v0.7.0-对外路由命名空间-开发方案.md`）**：根前缀默认 `/feberation`（`FederationEndpointOptions.RoutePrefix` 可配保留）；平台集成面二级平台段 `{platformId}`（= `ChannelConfig.PlatformType` 开放注册表 `wechat/qq/dingtalk/wecom/alipay/oidc/google/microsoft`，Ordinal 校验防跨平台错配 → 统一 404 `CHANNEL_NOT_FOUND`）+ 三级端点组（login/oauth/event）+ 四级通道实例；信任/委托面根级不挂平台段（`jwks`/`authorize/start`/`trust/issue`/`identity/claim` 仅换前缀）；**B 守卫**（多活跃通道省略通道段 → 400 `CHANNEL_REQUIRED`，单活跃通道降级）；**event 缺陷修复**（channelType 按平台段权威推导 `{PlatformType}_event`——原 null 分支白名单排除 `*_event` 致通道不可达）；alias 全局解析 + 平台段额外校验层；`TKWF:Federation:Web` 端点开关全集收录（含子应用委托 4 开关 `Authorize/OauthCallback/TrustIssue/IdentityClaimEndpointEnabled`，承接 `v0.7.0-子应用消费方接入-开发方案.md`——README 首次收录） |
| V0.6.0（2026-10-11） | **子应用消费方接入（仅共享 Federation / 直接接入两模式）**：子应用经 Federation 共享登录 + 直接接入双模式；同批 v4.10.71 OAuth 资源服务器中间件适配 + CPM lockstep + 测试纪律 |
| V0.5.0（2026-10-09，已发布 v0.5.0） | **三层架构重构（TrustCenter 剥离，连接层壳重定位，Phase 1-4）**：信任内核（token2/accesscode/应用注册/`ISsoChannel` 契约定义）迁出至 `TKWF.Ext.TrustCenter`（MinVerTagPrefix `TrustCenter/v`）；平台库引目标改 `TrustCenter.Abstractions`（包名保留 `TKWF.Federation.{平台}`）；**新建 `FederationWebExtension<TUserInfo>`**（T3 装配面——`POST /sso/login[ /{channelId}]`/`GET /sso/jwks`/`POST /sso/event/{channelId}` + `FederationEndpointOptions` `TKWF:Federation:Web` 配置分层）；编排面（`ISsoLogin`/`ISsoChannelFactory`）+ 多通道设施（`IChannelRegistry` 系列；原 DB 通道注册表系已于 V0.20.0 E9 删除）**保留归本包**；**新建 `ExternalIdpAuthenticator : IExternalIdpAuthenticator`**（AuthCenter.Abstractions 契约——委托平台库通道认证非双实现，根因修复）；`FederationChannelRegistryOptions` `TKWF:Federation:ChannelRegistry` 独立承载通道注册表密钥；配置节拆分（签发配置迁 `TKWF:TrustCenter`）；破坏性变更段 §八；测试重划（Federation.Tests 连接层 + TrustCenter.Tests 信任内核）+ 全量回归 0 失败（Phase 1-4 累计 1913 用例） |
| V0.4.0（2026-10-08/10） | **多通道联邦 Phase 2/3（DB 动态权威 + ChannelAlias 双键）**：`SsoChannelRegistryEntity`（`TKWF_SsoChannelRegistry`——AppSecret/ExtraJson AES-GCM 密文列）+ `DbChannelRegistry` + `CompositeChannelRegistry`（DB 命中优先 → 静态回退）+ `ISsoChannelRegistryService` 写入门面（Register/Update/Unregister）；`ChannelConfig.Alias` 双键 + `IChannelRegistry.GetByAliasOrIdAsync`（alias 精确匹配 → ChannelId）+ `SsoChannelRegistryEntity.ChannelAlias` 列；（阶段说明详见使用指南 §3.5b/§3.5c；tag Federation/v0.4.0 2026-10-10） |
| V0.3.0（2026-10-07/08） | **多通道联邦 Phase 1**（方案 `docs/Federation/v0.1.0-多通道联邦-开发方案.md` Oracle PASS）：`IChannelRegistry`/`StaticChannelRegistry`/`CompositeChannelRegistry` + `IChannelSource`（平台库投影）+ `ISsoChannelFactory`（按 channelId 构造）+ `ISsoLogin`（编排门面 + 默认降级）——替代 6 平台库 14 处 `Channels.FirstOrDefault()`；凭证模型公共列（AppId/AppSecret/IsDefault/IsEnabled）+ Extra 扩展字典；41 项目 1888 用例全绿（tag Federation/v0.3.0 2026-10-08） |
| V0.2.0（2026-10-06） | **E4 密钥管理抽象**（框架 v4.10.61 配套）：删 `FederationSecretKeyStore`/`DevEcKeyCache` 静态密钥类——密钥迁移框架 `ISymmetricKeyProvider`（keyed "Federation"，`SymmetricKeyProviderKeys.Federation`）+ `DevKeyCache<Token2Service.EcKeySet>`（Utility.Caching）；删 `FederationSecretKeyStore` 死钩子 `ResetForTests`（零调用）；AES-GCM 格式统一单段（AeadEncryptionUtil）；23 测试全绿 + 全量回归通过 |
| V0.1.1（2026-10-05） | **Development 模式启动崩溃修复**（同 AuthCenter V0.5.4 defect——方案 A' 复制链）：`InitializeAsync` 的 `BeginSystemScopeAsync(sp)` 传 root 不建子 scope，ValidateScopes（Development）下 Scoped 守卫工厂从根解析必崩 → 改不传参（框架内部 CreateScope 建子 scope） |
| V0.1.0（2026-10-05） | Federation 联邦层内核（归层后命名，原 SSO）：应用注册（origin 白名单 + scope + AES-GCM credential + per-channel HMAC）/ accesscode（120s 原子 CAS + SHA256 + PKCE）/ token2（手写 ES256 独立密钥域 + kid 轮换 + JWKS）/ profile API（scope 强制 + 审计）/ ISsoChannel 契约；**以上信任内核已随 V0.5.0 迁 TrustCenter**；前置 `Authentication.Abstractions` 契约包拆出（Federation 消费面：ISsoAccountQueryService/ISsoChannelMapService + DTO，零实体零 SG1）；联盟锚点数据模型（AuthAccount.FederationAnchorOpenId 列 + PlatformAccountMap 扩展）；19 测试全绿 + 全量回归通过 |

## 八、破坏性变更与消费方适配（2026-10-09 三层架构——用户裁定通知各方适配）

| # | 变更 | 级别 | 消费方适配 |
|---|------|------|-----------|
| 1 | **命名空间迁移（token2/accesscode/ISsoChannel）** | 破坏性（编译） | `using TKWF.Ext.Federation` → **`using TKWF.Ext.TrustCenter;`**（`IToken2Service`/`IAccessCodeService`/`ISsoChannel`/`SsoChannelAuthContext`/`SsoChannelAuthResult` 等类型）+ 项目引用增 TrustCenter/TrustCenter.Abstractions |
| 2 | **配置节 `TKWF:Federation` 签发配置** | 破坏性（配置） | Issuer/SigningKeyPath/CurrentKid/SigningKeys/AccessCodeExpirationSeconds/SecretEncryptionKeyPath/IsProduction → **`TKWF:TrustCenter` 节**；Federation 连接层仅留 `TKWF:Federation:ChannelRegistry`（新增）/`TKWF:Federation:Web`（新增）/平台库通道节（不变） |
| 3 | **表名 `TKWF_SsoAccessCode` → `TKWF_AccessCode`** | 破坏性（DB） | 存量 DBA RENAME（若存量）；SyncStructure 开发环境自动 |
| 4 | **平台库引目标改 `TrustCenter.Abstractions`** | 破坏性（依赖） | 平台库 csproj 由引 `TKWF.Ext.Federation` 改引 `TKWF.Ext.TrustCenter.Abstractions`（实现 `ISsoChannel`，L2 门控）；包名/命名空间 `TKWF.Federation.{平台}` 保留不变 |
| 5 | **`TKWF.Ext.Federation` 信任内核 API 移除** | 破坏性（API） | `IToken2Service`/`ISsoAccessCodeService`→`IAccessCodeService`/`ISsoClientService`/`SsoAccessCodeService`/`Token2Service` 定义迁 TrustCenter（Federation 侧不经 `ISsoClientService`——信任注册归 TrustCenter） |
| 6 | **白名单声明组合更新** | 破坏性（装配） | 认证中心实例：`[TKWFEnabledExtension]` 增声明 `TrustCenterExtensionInitializer<>`（信任内核）+ `FederationExtensionInitializer<>`（连接层）——内部信任域独立启用场景只声明 TrustCenter |
| 7 | **NuGet 包线** | 发布 | 新线 `TKWF.Ext.TrustCenter` 独立 tag 独立发布（待框架组 SymmetricKeyProviderKeys 并入后统一发布）；`TKWF.Ext.Federation` 旧包 unlist 计划（清单见 `docs/TrustCenter/转告-SymmetricKeyProviderKeys申请并入TrustCenter键.md` 附录，用户核查 nuget.org 后 unlist）；8 平台库保留不 unlist |
| 8 | **`ISsoChannel.cs` 契约归属迁 `Federation.Abstractions`（I2-1，2026-10-20）** | 破坏性（编译） | `ISsoChannel`/`SsoChannelAuthContext`/`SsoChannelAuthResult`/`SsoChannelAuthorizeContext`/`SsoChannelAuthorizeResult`/`EventReplyResult`/`EventReplyNewsArticle` 自 `TrustCenter.Abstractions` 迁入 `TKWF.Federation.Abstractions`——消费方 `using TKWF.Ext.TrustCenter;` 改/增 `using TKWF.Ext.Federation;` + 契约包改引 `TKWF.Federation.Abstractions`；Google/Microsoft 平台库引用替换（TC→FA） |
| 9 | **传输/语义分层（I2-2）** | 破坏性（编译） | `SsoChannelEventContext` → `ChannelInboundContext`（传输层）；`ISsoChannel.HandleEventAsync` 返回 `ChannelEventOutcome`（NotApplicable/Parsed/Rejected）；`IEventReplyHandler.HandleAsync(ChannelEventDispatch)`；`IEventOrchestrator.OrchestrateAsync(channelId, channelType, ChannelInboundContext)`——事件通道实现/消费方 handler 重写解析段 |
| 10 | **新契约进 `Federation.Abstractions 0.2.0`（关注域 + 免登 + 能力）** | 非破坏（新增） | `IFollowStateService`（+ `FollowRecordResult`/`FollowStateDto`/`FollowDailyStatDto`）/`IFollowChannelQuery`（+ `FollowStateSnapshot`）/`FollowChangedEvent`/`ILoginEntryService`（+ `FederationLoginEntryOptions`）/`ChannelEvent` 系列/`ChannelCapabilities`/`IChannelSource.Capabilities`（DIM 默认 None fail-closed）——消费方按需使用；配置新增 `TKWF:Federation:LoginEntry` 节 |

> **用户裁定（2026-10-10）**：迁移**不必考虑兼容性**——通知各方适配即可；`SymmetricKeyProviderKeys.TrustCenter` 等框架组适配**发布后统一发布**。

## 版本记录补充

- **V0.20.1（2026-12-25）**：兼容断代清理——注释/文档同步（通道选区/别名/默认选区/协议类型回退语义澄清，无行为变更）

<!-- EOF -->
