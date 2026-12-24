# ADR-Federation.WeChat-模板消息出站API

> **版本**：v0.1
> **状态**：✅ 已实施（`v0.19.0`，2026-12-24）
> **关联**：开发方案 `docs/Federation.WeChat/v0.19.0-模板消息出站API-开发方案.md`；旧 ADR `docs/Federation.WeChat/ADR/ADR-Federation.WeChat-菜单出站API与凭证解析可插拔.md`（D1 不引 Senparc 保持；「模板消息延后」边界由本 ADR 收窄）；跨组回复 `docs/MFA/转达回复-微信口令MFA通道-Q1-Q5裁定.md`（Q2）；配套方案 `docs/MFA/v0.4.0-微信口令MFA通道-开发方案.md`
> **日期**：2026-12-24

---

## 目的与目标

为 `TKWF.Federation.WeChat` 平台库（大使馆/纯库）新增**公众号模板消息出站能力**：`WeChatApiClient.SendTemplateMessageAsync(string appId, WeChatTemplateMessage message, CancellationToken ct = default)` 与公共载荷 `WeChatTemplateMessage(ToUserOpenId, TemplateId, Data, Url?)`。读者 3 句话内明白：① MFA 微信口令等场景需要经公众号模板消息（`cgi-bin/message/template/send`）下发短消息，平台库此前只有 OAuth/事件/菜单出站面、无模板消息 API；② 本次自实现该出站 API（手写 HttpClient + System.Text.Json，不引第三方 SDK，保持旧 ADR D1），复用既有 token L1 缓存/并发锁与 `IWeChatCredentialResolver` 凭证自持链；③ 错误按框架异常语义分层——上游微信/协议/网络故障统一 `UpstreamServiceException`（`wechat:template`，502 语义）、本地凭证未配置为 `ServiceNotConfiguredException`（`wechat:template`，503 语义），`errcode=40001/42001` 清缓存重试一次；使消费方（MFA sender / 宿主异常映射）能稳定区分上游故障与配置错误。

## 问题

### 问题现象

1. **出站能力缺口**：`WeChatApiClient` 现有公开方法仅 `GetAccessTokenAsync` / `GetOpenIdAsync` / `GetUserInfoAsync` / `GetFollowStateAsync` / `CreateMenuAsync` / `GetCurrentSelfMenuInfoAsync` / `DeleteMenuAsync`——无模板消息发送 API。DMP-Lite 微信口令 MFA 通道需要向绑定公众号 openid 下发 6 位口令（Q2 裁定走公众号模板消息）。
2. **错误语义无法分层**：既有出站方法失败一律抛 `InvalidOperationException`（含原始响应 JSON）。MFA 投递失败语义要求「微信接口失败（errcode≠0/网络/超时）→ 502 语义」（`UpstreamServiceException`），与「本地凭证未配置 → 503 语义」（`ServiceNotConfiguredException`，框架异常文档明确区分「没配置」与「配了但对面坏了」，`../_TKWF/_Framework/Core/UpstreamServiceException.cs` L8-10）、「用户未绑定 openid（业务提示）」「sender 未装配（503 fail-closed）」区分；模板消息若沿用 `InvalidOperationException`，消费方无法可靠判定上游故障以做降级/重试/提示。
3. **token 提前失效无自愈**：`GetAccessTokenAsync` 仅在**取 token 端点**返回 40001/42001 时清缓存（FW-06）；**业务接口调用时**微信返回 40001/42001（token 被微信侧提前失效/多实例缓存漂移）无「清缓存 → 重取 → 重试一次」路径，模板消息（时效性口令）首次失败即造成用户侧发送失败。
4. **旧 ADR 边界**：`ADR-Federation.WeChat-菜单出站API与凭证解析可插拔.md` 的「不适用边界」把「群发/模板消息/客服消息」列为延后；本次需求只涉及模板消息，需要收窄边界并保持旧 ADR 永久记录不删除。

### 触发场景

- MFA 微信口令通道：消费方 sender 领域服务查 openid 后调用 `SendTemplateMessageAsync(appId, message, ct)` 下发口令模板。
- 其它消费方主动出站：账户安全通知、审批待办、业务提醒等按模板 ID + 字段键值下发公众号模板消息。
- 多公众号配置：调用方按 `appId` 选区；token 缓存与凭证解析按 `appId`（Ordinal）独立。
- 上游 token 失效（40001/42001）时的自动恢复：清缓存重取 token 并重试一次。

### 现有方案的不足

- **消费方自行拼 HTTP 调用**：绕过 `WeChatApiClient` 的 token L1 缓存、并发锁与 `IWeChatCredentialResolver`（Options / DB / WeChatChannels 多源并存）——形成第二套 token/凭证事实源（违反 P2 单一权威事实源），多消费方重复实现。
- **raw JSON 透传（对齐菜单 `CreateMenuAsync`）**：调用方直接面对 `{"data":{"key":{"value":"..."}}}` 协议细节，MFA sender 桥接样板多、易错，且缺少公共契约自解释性。
- **引入第三方 SDK（Senparc 等）**：旧 ADR D1 已裁定不引（四层传递依赖含 Newtonsoft.Json，与本仓库 STJ 栈相悖，破坏平台库轻量纯库定位）——为单模板消息 API 引入代价不成比例。
- **沿用 `InvalidOperationException`**：无法与框架既有 `UpstreamServiceException`（502 / `UPSTREAM_SERVICE_ERROR`）对齐，消费方异常映射需字符串匹配。

## 使用场景

### 场景清单

| 场景 | 使用方式 |
|---|---|
| MFA 微信口令投递（本迭代驱动场景） | 消费方 `IMfaWeChatCodeSender` 领域服务解析 `UserId → openid`（AuthCenter 外部身份映射）+ 读领域配置（`ChannelId`/`AppId`/`TemplateId`/字段映射）→ 组装 `WeChatTemplateMessage` → `SendTemplateMessageAsync(appId, message, ct)` |
| 业务通知模板消息（其他消费方） | 按业务模板配置组装 `Data` 键值（`code`/`title`/`time` 等）→ 同一 API 调用 |
| 多公众号出站 | 按 `appId` 传对应公众号 AppId；`IWeChatCredentialResolver`（Options 缺省 / DB 实现）按 `appId` 解析凭证；token 缓存按 `appId` 隔离 |
| token 提前失效自愈 | 客户端内部：`errcode=40001/42001` → 清该 `appId` 缓存 → `GetAccessTokenAsync` 重取 → 重试一次；仍失败 → `UpstreamServiceException("wechat:template", ..., statusCode=errcode)`（502） |
| 消费方异常映射示例 | `MfaWeChatNotBoundException`（用户未绑定，业务提示）<br>`MfaMockForbiddenException`（sender 未装配/构造失败，503 fail-closed）<br>`ServiceNotConfiguredException`（微信本地凭证未配置，503——补配置/告警运维，重试无效）<br>`UpstreamServiceException`（上游 502——可重试/降级提示）<br>`InvalidOperationException`（MFA 频控/重发抑制，429 识别桥） |
| 两种出站形态并存 | 既有菜单三件套 `CreateMenuAsync(accessToken, ...)` 等为**调用方显式传 token 型**（零改动）；`SendTemplateMessageAsync(appId, ...)` 为**token 内聚型**（客户端内取 token/缓存/失效重试）——新增出站 API 一律采用内聚型 |

### 不适用边界

- **非微信公众号平台**（QQ / Alipay / WeCom / OIDC）：不适用——模板消息是微信公众平台协议。
- **群发消息 / 客服消息 / 订阅通知**：仍在本 ADR 边界之外（旧 ADR 仅「模板消息」项被本次收窄移出；群发/客服/订阅通知若未来需要，另行 ADR 评估）。
- **模板列表管理（`get_all_private_template`）/ 模板行业变更 / 模板申请**：不在本迭代范围（运营后台人工在微信公众平台维护模板，消费方只配置 `TemplateId`）。
- **`miniprogram` 小程序跳转 / 字段 `color` / `client_msg_id`**：本迭代不建模（YAGNI）；如未来需要，按新 ADR/小版本在 `WeChatTemplateMessage` 追加可选参数。
- **消费方业务配置（模板 ID、字段键名、URL、目标公众号选择）**：不属平台库——归消费方领域层（P13）；平台库不做业务字段语义硬编码。
- **多实例共享 token 缓存/分布式限流**：沿用既有内存 L1 缓存语义（与库既有出站方法一致），非本 ADR 范围。

---

## 关键决策记录

| # | 决策 | 理由 |
|---|------|------|
| D1 | **不引第三方 SDK，自实现模板消息出站**（手写 HttpClient + `System.Text.Json`，遵循旧 ADR D1） | 保持平台库「轻量纯库」定位（四层依赖 SDK 破坏 STJ 栈）；单个模板消息 API 自实现面小可控；旧 ADR D1 继续有效 |
| D2 | **公共载荷 `WeChatTemplateMessage(string ToUserOpenId, string TemplateId, IReadOnlyDictionary<string,string> Data, string? Url = null)`**（typed record；`Data` 映射为协议 `{"key":{"value":"..."}}`；`Url` 空白时省略字段） | 调用方零协议细节（MFA sender 只给键值）；`IReadOnlyDictionary` 接受任意只读字典；位置参数尾部可选便于未来追加参数；协议包装细节隔离在客户端私有 DTO |
| D3 | **方法签名 `SendTemplateMessageAsync(string appId, WeChatTemplateMessage message, CancellationToken ct = default)`**——内部取 token（`appType="mp"`）并经既有 `GetAccessTokenAsync` 缓存/并发锁/凭证解析 | 调用方只关心 appId + 载荷；token/凭证单一权威（P2）；与 `GetAccessTokenAsync(appId, appType, ct)` 选区模型一致；多公众号天然隔离 |
| D4 | **`errcode=40001/42001` 清该 appId 缓存并重试一次；仍失败或其它 `errcode≠0`/协议/网络/超时/HTTP 非 2xx → `UpstreamServiceException`（`UpstreamName="wechat:template"`，`UpstreamStatusCode=errcode` 或 HTTP 状态码）**；重试期再遇 40001/42001 才再清缓存，重试返回其它 errcode 时保留刚重取的新 token；调用方取消原样传播；参数非法抛 `ArgumentException` | 与框架 `UpstreamServiceException`（502 / `UPSTREAM_SERVICE_ERROR`）语义对齐，消费方可稳定分层（与 MFA 失败语义分级配套）；重试一次上限防循环（模板请求 1 或 2 次，无第三次）；失效 token 清缓存避免长期滞留；网络/协议/网关异常 fail-closed 归 502；参数错误非上游故障。**已知边界**：`40014 invalid access_token` 未纳入重试集合（与既有方法一致），不重试且缓存滞留至过期（提前 5 分钟刷新兜底）——后续按需扩展重试集合 |
| D9 | **本地凭证未配置分离为 `ServiceNotConfiguredException`（`ServiceName="wechat:template"`，503）**：token 获取失败路径复查 `IWeChatCredentialResolver.ResolveAsync(appId)`（仅失败路径，happy path 零开销）——返回 null → 503；非 null（已配置但 token 端点/网络/超时失败）→ `UpstreamServiceException`（502，inner 原异常）；复查自身异常 → 502 兜底 | 遵循框架异常类型语义（「没配置」vs「配了但对面坏了」，`UpstreamServiceException.cs` L8-10）；`ResolveAsync` 未命中返回 null 是权威判据，零字符串匹配；502/503 处置路径不同（重试 vs 补配置），混归 502 会误导用户「稍后重试」；D4 内部自洽（R1 P1-1 闭环） |
| D10 | **两种出站形态并存显式记录**：既有方法（显式传 token 型）零改动；本方法为 token 内聚型；新增出站 API 一律内聚型 | token 内聚是失效自愈与凭证/token 单一权威（P2）的前提；显式记录防消费方照抄错形态（R1 P2-1） |
| D5 | **异常消息不得含 `access_token`/`AppSecret`/请求 URL/响应体/`Data` 明文值**（仅 appId、HTTP 状态码、errcode、errmsg 或固定描述；原始异常经 `InnerException` 保留）；响应片段仅经脱敏截断（200 字符 + 遮蔽 token/secret 参数值）进 `LogWarning` | 安全红线（MFA 口令为 6 位短码明文——不得落日志；网关错误页可能回显请求 URL 含 `access_token`，异常消息与日志均不得直出）；token 与 secret 不因异常扩散 |
| D6 | **旧 ADR 边界收窄注记、旧 ADR 保留不删**；新 ADR 记录演进；旧 ADR「群发/模板消息/客服消息」行追加「模板消息已由新 ADR 纳入」注记 | ADR 永久记录不可删（AGENTS §4 生命周期）；边界收窄显式记录可追溯；群发/客服仍未纳入 |
| D7 | **`Url` 非空白才输出 `url` 字段；缺失/空白 `url` 合法**（微信协议允许） | 最小请求体；避免传 `url: ""` 触发微信参数异常（47003 等） |
| D8 | **既有出站方法（菜单/OAuth/关注状态）零改动，错误语义保持 `InvalidOperationException`** | 新增 API 面无存量调用方，统一新语义；既有方法破坏性改动无收益且会影响既有消费方（菜单等）回归 |

---

## 验收（开发方案 §四 摘要）

- [x] `WeChatTemplateMessage` record 落地（`Data` 序列化为 `{key:{value}}`；`Url` 空白省略）——请求体 JSON 语义断言通过
- [x] `SendTemplateMessageAsync` 正常路径：POST `cgi-bin/message/template/send?access_token=...`，token 经既有 `GetAccessTokenAsync` 缓存；参数预检（无 HTTP 调用）
- [x] `errcode=40001/42001` → 清对应 appId token 缓存并重试一次成功；两次仍失败 → `UpstreamServiceException`（`UpstreamName="wechat:template"`，`UpstreamStatusCode` = 微信 errcode），请求恰 2 次
- [x] 其它 `errcode≠0` 不重试 → `UpstreamServiceException`（含 errcode/errmsg，不含 token/URL）
- [x] 网络异常 / HttpClient 超时 / 非 JSON / 缺 errcode / HTTP 非 2xx → `UpstreamServiceException`（HTTP 非 2xx 时 `UpstreamStatusCode`=HTTP 状态码）；调用方取消 → `OperationCanceledException`
- [x] token 获取失败分层：本地凭证未配置（`ResolveAsync` 返回 null）→ `ServiceNotConfiguredException`（503）；已配置但 token 端点 errcode/网络/超时 → `UpstreamServiceException`（502，inner 原异常）；重试期 token 获取失败 → 502 且模板请求恰 1 次（无第三次）
- [x] 两种出站形态并存已在 README/ADR 显式记录（内聚型 vs 显式传 token 型）
- [x] 异常消息不含 access_token / AppSecret / 请求 URL / 响应体 / Data 明文值；响应片段仅脱敏截断后进日志
- [x] 新 ADR 落地 + 旧 ADR 边界收窄注记（旧 ADR 不删）+ README/使用指南/manifest 同步
- [x] slnx 构建 0 错误 + `Extension.Federation.WeChat.Tests` 全绿（模板消息 23 项 + 既有回归；总计 179）
- [x] tag `Federation.WeChat/v0.19.0`（经用户同意）+ 本地 refs 刷新；`gen-catalog.ps1 -Check` 零漂移；审核报告适配状态行

---

## 生命周期注记

- 本 ADR 为**新增记录**——不废弃旧 ADR `ADR-Federation.WeChat-菜单出站API与凭证解析可插拔.md`（其 D1「不引 Senparc」、D2 凭证解析可插拔、D3 两源并存、D4/D5 仍全部有效）；仅其「不适用边界」中**模板消息**项由本 ADR 收窄移出（旧 ADR 追加注记、原文其余不动）。
- 「群发/客服消息」仍由旧 ADR 边界约束（延后）；若未来扩展至群发/客服或引入第三方 SDK，须新 ADR 记录并引用本 ADR。
- 若未来模板消息能力需要 `miniprogram`/`color`/`client_msg_id`/模板列表管理等扩展面，应新增 ADR 或修订本 ADR（记录版本与日期），保持决策可追溯。
- 本 ADR 在 Oracle 评审通过并实施完成后更新状态为「已实施（V0.19.0）」并补实施日期。

<!-- EOF -->
