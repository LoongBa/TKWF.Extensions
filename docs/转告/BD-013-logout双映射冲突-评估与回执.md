# BD-013：`POST /api/auth/logout` 双映射冲突（框架 SG2 AuthController vs 扩展 ITokenLogoutEndpoint）——扩展侧评估与回执

> **发起**：2026-12-31 主协调转达（DMP-Lite Bearer E2E 实测 `POST /api/auth/logout` → 500 `AmbiguousMatchException`）｜**转达对象**：框架组（`ses_d38cb9702ffeBSSuADzgBXyeKA`）｜**抄送**：主协调（`ses_d39ec2ad7ffeg05E3KMfV6aNDo`）
> **状态**：⏳ 待框架组评审回执（扩展侧未改源码、未绕行；收到结论后按 A+/B 执行并回传主协调）

## 一、事实与证据

| 侧 | 位置 | 映射/语义 |
|----|------|-----------|
| 扩展 | `_Framework/AuthCenter.Abstractions/Contracts/Endpoints/TokenEndpoints.cs:21` | `[ApiExpose(RestRoute = "/logout", RestMethod = "POST")] ITokenLogoutEndpoint.RevokeCurrentSessionAsync`；`AuthCenterWebExtension` 在 `LogoutEndpointEnabled`（默认 true）时 `registry.MapGenerated<ITokenLogoutEndpoint>` → 组前缀 `auth` → `POST /api/auth/logout`；语义：取 ambient `jti` 落黑名单（Bearer 必需，200） |
| 框架 | `../_TKWF/_Framework/Domain/AuthController/IAuthController.cs:42` | `LogoutAsync` 无显式关闭 `[ApiExpose]`，SG2 默认生成 REST 路由 `/api/auth/logout`（DMP 中 `AuthRestEndpoints.Logout`）；实现 `AuthController.cs:84-90` 仅 `await User.Logout()` + 返回 `LoginPayload`（会话登出，**不吊销 Bearer jti**） |
| 冲突 | 两模块同时启用 | ASP.NET 同模板双端点 → `AmbiguousMatchException` 500（DMP 实测） |

根因跨仓：`/api/auth/*` 是 AuthCenter 扩展声明的模块前缀（`[ExtensionModule("AuthCenter","auth")]`），框架内置 `IAuthController` 的默认 SG2 路由同样落在 `/api/auth/*`——是「框架通用认证控制器」与「认证中心扩展」在同一路由命名空间并存的归属边界问题，不只是单端点撞名。

## 二、候选方案评估

| 方案 | 内容 | 评价 |
|------|------|------|
| **A（推荐，A+ 加强版）** | **框架侧**：收口内置 `IAuthController` 的默认 REST 暴露面——为控制器级提供受支持的排除/开关（或默认 REST 基路径迁出 `/api/auth/*`；至少 `LogoutAsync` 显式 `ExposeRest=false`/独立会话登出路径）；消费方启用 AuthCenter 扩展时排除框架内置 AuthController REST。**扩展侧**：保持 `POST /api/auth/logout`（Bearer 必需、jti 吊销）不变，零代码改动；长期按 B-014 收敛到标准 `/auth/revoke` + `/auth/end_session` | **设计最优**：单一权威（启用 AuthCenter = 该宿主唯一认证权威）；无破坏；避免「假登出」安全语义缺口；长期演进一致 |
| A（最小版） | 仅把框架 `IAuthController.LogoutAsync` 移出 `/api/auth/logout`（独立路由或 `ExposeRest=false`） | 可接受：解决撞名，但未根治框架通用控制器与 AuthCenter 的命名空间归属边界 |
| B（扩展让路） | 扩展改 `ITokenLogoutEndpoint` 为客户不冲突路由（如 `/api/auth/token/logout`）+ 适配通知 | 不推荐：破坏既有文档化契约与 SDK/消费方依赖；且框架 `/api/auth/logout` 仅会话登出不吊销 Bearer jti，Bearer 客户端调用后令牌仍有效到期（安全语义缺口），需框架同时补齐吊销或引导改用标准 `/auth/revoke` |
| C（仅规避） | 消费方置 `LogoutEndpointEnabled=false` | 不推荐：消除歧义但 `/api/auth/logout` 落到框架会话登出，不满足 Bearer 吊销语义 |

**推荐结论**：**A+（框架侧收口 `IAuthController` 默认 REST 暴露面，让出 `/api/auth/*` 给 AuthCenter 扩展）**；A 最小版可接受；B/C 仅规避不解决归属与语义根因。

## 三、请求框架组评审并回执

- 请框架组按 R1/R2 评审确认 A+ / A / B 定案（含是否提供控制器级 REST 排除开关、框架 `DomainClientUser.LogoutAsync` 在启用/未启用 AuthCenter 宿主的路径）。
- 回执请落框架仓 `../_TKWF/docs/02-迭代开发/V4/v{版本}-{主题}-框架组回执.md`，并回传到扩展组会话 `ses_d397c0ab4ffeYymlfJ8ccJCcl3`（及主协调 `ses_d39ec2ad7ffeg05E3KMfV6aNDo`）。
- 扩展侧待框架回执后：若 A/A+ → 补 AuthCenter 使用指南「`/api/auth/logout` 唯一归属」说明 + 回归 + lockstep/适配通知；若 B → 按 R1/R2 评审破坏性补丁方案 + 适配通知；随后回传主协调闭环。

## 四、进展记录

| 日期 | 动作 | 结果/证据 |
|------|------|-----------|
| 2026-12-31 | 扩展侧完成根因定位与方案评估，向主协调回传评估（delivered=true） | 本会话 `ses_d397c0ab4ffeYymlfJ8ccJCcl3` |
| 2026-12-31 | 按用户指示向框架组会话 `ses_d38cb9702ffeBSSuADzgBXyeKA` 转发前因后果、评估与 A+ 建议，请框架组复核评审并回传 | 见本文件 §一–§三；框架组回执前扩展侧不改源码、不绕行 |
