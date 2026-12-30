# TKWF.Ext.AuthCenter.Client 认证中心客户端技术规范

**状态**: 无状态薄客户端库（**不启用扩展**——无 `[TKWFExtension]` / 无 Initializer / 无白名单 / 零实体 / 零 SG1 / 零持久化，不建表） | **版本**: **v0.1.0（已发布 tag `AuthCenter.Client/v0.1.0`，2026-12-30；本地部署完成，在线未发布）** | **框架**: .NET 10 | **依赖**: `TKWF.Ext.AuthCenter.Abstractions`（wire DTO 单一源；传递引用 `TKWF.Federation.Abstractions` 的 `FederatedTicketPayload`）+ `Microsoft.Extensions.Http`（`IHttpClientFactory` typed client）

**核心约束**: 只做**认证中心私有便捷面**的极简出站客户端（v0.1.0 = 业务兑票一个 typed client）/ **不是完整 SDK**（不做登录编排、令牌缓存、自动重试、账号模型抽象）/ **不引用 `TKWF.Ext.AuthCenter` 主包**（不启用扩展、不建 13 表）/ **票据单次消费不自动重试** / **不记录 ticket 与响应体明文**。

> 定位来源：`docs/AuthCenter/v0.25.0-接入治理与开发者复用面-开发方案.md` §三.1（WP-E）。边界台账：B-002 变更落痕（2026-12-30 用户裁定「历史需求、可变更」）→ 范围边界见 `docs/技术债与边界台账.md` B-013（目标 Profile v1 高级/非目标边界）、私有面过渡见 B-014。

---

## 一、定位与不做什么

| 项 | 说明 |
|----|------|
| **是什么** | 认证中心**私有便捷面**（当前 = 业务兑票 `POST {prefix}/login/ticket/redeem`）的无状态薄客户端：`IAuthCenterTicketClient` / `AuthCenterTicketClient` + RFC 9457 `errorCode` → 类型化异常 `AuthCenterClientException` + `AddAuthCenterClient()` DI 注册 + `AuthCenterClientTestHandler` 测试 handler |
| **不是什么** | **不是完整 SDK**：不做登录编排、会话/令牌缓存、自动重试、账号模型抽象、设备流/刷新逻辑 |
| **标准协议走哪** | **标准 OIDC/OAuth2 协议接入不走本包**——走标准 OIDC 客户端库或框架 `Utility.OAuthClient`（WP-B 标准协议端点/客户端注册表落地后）；本包 v0.1.0 只覆盖尚未进入标准协议的私有便捷面 |
| **与主包关系** | 不引用 `TKWF.Ext.AuthCenter` 主包：不启用扩展、无实体、无 SG1 分析器/CodeGeneration、不建表；wire DTO 复用 `AuthCenter.Abstractions`（`ExternalTicketRedeemRequest` / `FederatedTicketPayload`），不自建镜像 DTO |
| **私有面过渡提示（B-014）** | 本包消费的兑票端点属**过渡窗口私有便捷面**：文档只教标准路径方向、**新接入禁走旧私有面**；消费方迁移到标准面后该面逐项断代清理（见台账 B-014，清零节点 = WP-C/WP-D 消费方迁移完成） |

**v0.1.0 范围（仅此一项能力）**：业务兑票 typed client——`POST` 业务兑票端点 → 返回 `FederatedTicketPayload` 明文（不建会话、不发令牌）。

---

## 二、安装与引用

### 1. ProjectReference（源码模式）

```xml
<ProjectReference Include="..\_TKWF.Extensions\_Framework\AuthCenter.Client\TKWF.Ext.AuthCenter.Client.csproj" />
```

### 2. PackageReference（NuGet 模式）

```xml
<PackageReference Include="TKWF.Ext.AuthCenter.Client" />
```

> 传递依赖：`TKWF.Ext.AuthCenter.Abstractions`（→ `TKWF.Federation.Abstractions` / `TKWF.Ext.Permissions.Abstractions` 的编译期契约）+ `Microsoft.Extensions.Http`（→ DI / Options / Logging）。不引 AspNetCore、不引任何 SG1 分析器。

---

## 三、配置项 `AuthCenterClientOptions`

| 属性 | 类型 | 默认 | 约束（失败即 fail-fast `InvalidOperationException`，消息指明配置项） |
|------|------|------|------|
| `BaseAddress` | `Uri?` | 无（**必填**） | 认证中心宿主根地址，**绝对 http/https URI**；可含路径前缀（反代子路径部署）；不得含查询串/片段 |
| `TicketRedeemPath` | `string` | `/api/auth/login/ticket/redeem` | 非空白；**相对路径**（前导 `/` 被规范化为相对拼接）；不得是绝对 URL 或协议相对 URL（`//host/...`） |
| `Timeout` | `TimeSpan` | 15 秒 | `> TimeSpan.Zero`；赋给 `HttpClient.Timeout`，超时归并 `AUTH_CENTER_UNAVAILABLE` |

**URL 合并语义**（测试锁定）：BaseAddress 补尾斜杠 + TicketRedeemPath 去前导斜杠按相对 URI 解析（**保留 BaseAddress 的路径前缀**）。

| BaseAddress | TicketRedeemPath | 实际请求 URI |
|---|---|---|
| `https://auth.example.com` | 默认 | `https://auth.example.com/api/auth/login/ticket/redeem` |
| `https://auth.example.com/authcenter` 或 `.../authcenter/` | 默认 | `https://auth.example.com/authcenter/api/auth/login/ticket/redeem` |

> 约定：**宿主根地址写 BaseAddress（含反向代理子路径前缀），端点路径写 TicketRedeemPath**。

---

## 四、用法

### 1. DI 注册（推荐）

```csharp
using TKWF.Ext.AuthCenter.Client;

// ConfigureServices / Program.cs
services.AddAuthCenterClient(o =>
{
    o.BaseAddress = new Uri("https://auth.example.com");     // 必填：宿主根地址（可含路径前缀）
    // o.TicketRedeemPath = "/api/auth/login/ticket/redeem"; // 默认值（私有便捷面路由），按需覆盖
    // o.Timeout = TimeSpan.FromSeconds(15);                 // 默认值，须 > 0
});
```

- 注册内容：`AuthCenterClientOptions`（Options + configure）+ typed client `AddHttpClient<IAuthCenterTicketClient, AuthCenterTicketClient>`（`IHttpClientFactory` 托管生命周期，配置代理把 `BaseAddress` / `Timeout` 写入 `HttpClient`）。
- **fail-fast**：`AddAuthCenterClient` 在**注册期**即校验配置（缺 `BaseAddress` / 路径非法 / `Timeout` ≤ 0 → 立即抛 `InvalidOperationException`）；解析期再次校验兜底后续选项覆盖。
- 注册后解析：`sp.GetRequiredService<IAuthCenterTicketClient>()`。

### 2. 不依赖 DI 的直构

```csharp
using System.Net.Http;
using Microsoft.Extensions.Options;
using TKWF.Ext.AuthCenter.Client;

var options = new AuthCenterClientOptions
{
    BaseAddress = new Uri("https://auth.example.com"),
};

var http = new HttpClient();   // 生命周期由调用方自管（如 Singleton 客户端内长持）
var client = new AuthCenterTicketClient(http, Options.Create(options));
```

- 构造期同样校验配置（`InvalidOperationException`）；`HttpClient.BaseAddress` 未设时补设为 `options.BaseAddress`，`HttpClient.Timeout` 以 `options.Timeout` 为单一来源。`TicketRedeemPath` 缺省即为 `AuthCenterClientOptions.DefaultTicketRedeemPath`（显式设为空白/绝对 URL → 构造期拒绝）。

### 3. 兑票调用

```csharp
using TKWF.Ext.AuthCenter.Client;
using TKWF.Ext.Federation;

public sealed class TicketRedeemCoordinator(IAuthCenterTicketClient client)
{
    public async Task<FederatedTicketPayload> RedeemAsync(string ticket, CancellationToken ct)
    {
        try
        {
            return await client.RedeemTicketAsync(ticket, ct);
        }
        catch (AuthCenterClientException ex) when (ex.ErrorCode == AuthCenterClientErrorCodes.TicketInvalid)
        {
            // 票无效/过期/已用/篡改（票已消费）：重新走事件链取新票，不要重试同一张票
            throw;
        }
    }
}
```

**请求/响应 wire 契约**（对齐服务端既有端点，客户端不自造协议）：

- 请求：`POST` + `Content-Type: application/json` + body `{"ticket":"..."}`（`ExternalTicketRedeemRequest`，`JsonSerializerDefaults.Web`）。
- 成功（2xx）：body 为 `FederatedTicketPayload`（11 字段 + `extensions`，camelCase，与服务端契约键逐字一致）。

---

## 五、错误契约

| 场景 | 异常 | `ErrorCode` | `StatusCode` | `RetryAfterSeconds` | 说明 |
|------|------|-------------|--------------|---------------------|------|
| 空白/空 ticket | `ArgumentException` | — | — | — | 本地入参拒绝，不发请求 |
| 400 票无效/过期/已用/篡改 | `AuthCenterClientException` | `TICKET_INVALID` | 400 | null | 票**已消费**，重试需重新取票 |
| 400 账号冻结 / 禁用 | `AuthCenterClientException` | `ACCOUNT_FROZEN` / `ACCOUNT_DISABLED` | 400 | null | 冻结/禁用检查在核销**之后** → 票已消费，重试需重新取票 |
| 429 频控 | `AuthCenterClientException` | `RATE_LIMITED` | 429 | 有则可空（整数秒或 HTTP-date 换算） | 频控在兑票前 → 票**未消费**，可按 `RetryAfterSeconds` 退避后再试 |
| 503 票据服务未装配 | `AuthCenterClientException` | `TICKET_SERVICE_NOT_CONFIGURED` | 503 | null | 运维/装配缺陷，不是重试可解 |
| 其它无 `errorCode` 的服务端错误 | `AuthCenterClientException` | `HTTP_{statusCode}` 兜底 | 对应状态码 | 有则填 | 服务端 `errorCode` 原始码**始终透传**（未知码不折叠） |
| 网络失败（`HttpRequestException`） | `AuthCenterClientException` | `AUTH_CENTER_UNAVAILABLE` | null | null | `InnerException` 为原始异常 |
| `HttpClient` 超时 | `AuthCenterClientException` | `AUTH_CENTER_UNAVAILABLE` | null | null | `TaskCanceledException` 且**调用方 ct 未取消**；`InnerException` 为原始异常 |
| 调用方 `ct` 取消 | `OperationCanceledException`（原样透传） | — | — | — | **不包装**，调用方据此区分取消与失败 |
| 2xx 响应畸形 | `AuthCenterClientException` | `MALFORMED_RESPONSE` | null | null | 空体 / 非 JSON / 解析为 null / 关键字段（provider、channelId、externalUserId、jti）缺失 |

**错误码常量**（`AuthCenterClientErrorCodes`，最小集合，不复制业务错误码全集）：

| 常量 | 值 | 来源 |
|------|----|------|
| `TicketInvalid` | `TICKET_INVALID` | 服务端 |
| `AccountFrozen` | `ACCOUNT_FROZEN` | 服务端 |
| `AccountDisabled` | `ACCOUNT_DISABLED` | 服务端 |
| `RateLimited` | `RATE_LIMITED` | 服务端 |
| `TicketServiceNotConfigured` | `TICKET_SERVICE_NOT_CONFIGURED` | 服务端 |
| `Unavailable` | `AUTH_CENTER_UNAVAILABLE` | 客户端自产（网络/超时） |
| `MalformedResponse` | `MALFORMED_RESPONSE` | 客户端自产（响应畸形） |
| `InvalidRequest` | `INVALID_REQUEST` | 服务端契约通用入参拒绝码语义（本包不产出；供调用方统一判定） |

**`AuthCenterClientException` 属性**：`ErrorCode`（`string`）、`StatusCode`（`HttpStatusCode?`）、`RetryAfterSeconds`（`int?`）、`Title`（`string?`，ProblemDetails `title`）、`Detail`（`string?`，ProblemDetails `detail`）、`RawBody`（`string?`，响应体截断副本，**最多 2048 字符**，超出以 `…` 标记）。

**ProblemDetails 解析容错**：系统字段 `Title`/`Status`/`Detail`/`Type`/`Instance` 可能 PascalCase 或 camelCase，业务扩展 `errorCode` 为 camelCase——解析时全部**大小写不敏感**读取；非 JSON 错误体（网关 HTML/纯文本）不抛解析错，`ErrorCode` 走 `HTTP_{statusCode}` 兜底并保留截断 `RawBody`。`Retry-After` 支持整数秒与 HTTP-date（换算为相对当前时间的向上取整秒数，下限 0）；非法值忽略（`RetryAfterSeconds = null`，不抛）。

---

## 六、重试与取消语义

- **不自动重试**：票据是**单次消费**凭据（POST 无幂等键）——客户端绝不重试。是否重新取票由调用方按 `ErrorCode` 决定：`TICKET_INVALID` / `ACCOUNT_FROZEN` / `ACCOUNT_DISABLED` 票已消费 → 重新走事件链取新票；`RATE_LIMITED` 票未消费 → 按 `RetryAfterSeconds` 退避后再试；`AUTH_CENTER_UNAVAILABLE` 视业务需要重新取票（无法判定服务端是否已消费）。
- **取消**：调用方 `CancellationToken` 取消 → `OperationCanceledException` 原样透传（**不**转成 `AuthCenterClientException`）；`HttpClient.Timeout` 到期 → 归并 `AUTH_CENTER_UNAVAILABLE`（`InnerException` 保留原始 `TaskCanceledException`）。
- **安全**：客户端不写任何日志；异常消息与 `RawBody` 均限长且不含 ticket；`RawBody` 仅用于诊断，**切勿回显给终端用户**。

---

## 七、测试 handler（消费方单测/联调）

`AuthCenterClientTestHandler : HttpMessageHandler`（public，**不发任何真实网络请求**）：

```csharp
using System.Net;
using TKWF.Ext.AuthCenter.Client;

// 同步委托（常见场景）
var handler = new AuthCenterClientTestHandler(req => AuthCenterClientTestHandler.Json(
    """{"provider":"wechat","channelType":"mp_service","channelId":"gh_xxx","channelAlias":"main","externalUserId":"openid-1","unionId":null,"platformUid":"u-1","assurance":"base","iat":1,"exp":2,"jti":"jti-1","extensions":{}}""",
    HttpStatusCode.OK));

// 异步委托（完整控制：可按 ct 抛异常/延迟等）
var asyncHandler = new AuthCenterClientTestHandler(async (req, ct) =>
{
    await Task.Yield();
    return AuthCenterClientTestHandler.Json("""{"title":"票据无效","status":400,"detail":"ticket invalid","errorCode":"TICKET_INVALID"}""", HttpStatusCode.BadRequest);
});

// 直构
var client = new AuthCenterTicketClient(
    new HttpClient(handler),
    Microsoft.Extensions.Options.Options.Create(new AuthCenterClientOptions { BaseAddress = new Uri("https://auth.example.com") }));
```

DI 路径（把 handler 装进 typed client）：

```csharp
services.AddAuthCenterClient(o => o.BaseAddress = new Uri("https://auth.example.com"));
services.AddHttpClient<IAuthCenterTicketClient, AuthCenterTicketClient>()
        .ConfigurePrimaryHttpMessageHandler(() => handler);
```

**捕获成员**：`RequestCount`（调用次数/序号 = 索引 + 1）、`LastRequest` / `Requests`（Method / RequestUri / Headers 可读；Content 随客户端释放不可读）、`LastRequestBodyText`（最后一次请求体文本，断言 body 请用它）。

---

## 八、与标准 OIDC 的关系（后续 WP-B）及私有面过渡

- **目标方向**：认证中心的标准 OIDC/OAuth2 协议端点与客户端注册表属 WP-B（依赖框架 `Utility.OAuthServer` 内核，待框架组回执）；标准协议接入应使用**标准 OIDC 客户端库**或框架 `Utility.OAuthClient`，**不是本包**。
- **当前定位**：本包只覆盖**过渡窗口的私有便捷面**（业务兑票）。B-014 明确：文档只教标准路径方向、**新接入禁走旧私有面**；待 WP-C（标准登录交互 + 服务端哈希密码协议切换）/ WP-D（SCIM/导出/多租户）消费方迁移完成后，私有便捷面逐项断代清理（本包届时按台账清退，不做长期双轨）。
- **B-002 变更说明**：旧边界「不做完整 OIDC AS / 不新增 `AuthCenter.Client` SDK 包」已于 2026-12-30 经用户裁定（历史需求、可变更）销号，拆分为 B-013（Profile v1 高级/非目标边界，含「不做完整 SDK / 账号模型 provider 抽象」）与 B-014（过渡窗口私有面边界）。本包因此被允许，但**仍保持极简无状态薄客户端**定位，不是完整 SDK。

---

## 九、版本记录

| 版本 | 内容 |
|------|------|
| v0.1.0（已发布 tag `AuthCenter.Client/v0.1.0`，2026-12-30；本地部署完成，在线未发布） | 首版：`AuthCenterClientOptions` / `IAuthCenterTicketClient` / `AuthCenterTicketClient`（业务兑票 `POST` + 2xx 反序列化 `FederatedTicketPayload` + RFC 9457 ProblemDetails `errorCode`→`AuthCenterClientException`（`Retry-After` / 截断 `RawBody`）+ 网络/超时归并 `AUTH_CENTER_UNAVAILABLE` + 取消透传）/ `AuthCenterClientErrorCodes` / `AuthCenterClientServiceCollectionExtensions.AddAuthCenterClient`（注册期 fail-fast）/ `AuthCenterClientTestHandler` / README / manifest；配套测试项目 `_Tests/Extension.AuthCenter.Client.Tests` |

<!-- EOF -->
