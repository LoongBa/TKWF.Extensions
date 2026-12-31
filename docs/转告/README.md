# 转告索引（跨组转达正文已统一迁至框架仓）

> **2026-11-29 统一裁定**：扩展组发起的跨组转达正文统一落框架仓 `../_TKWF/docs/03_扩展模块/转达/`（权威纪律见该目录 `_转达-回复-通知纪律与模板.md`）。
> 本目录**不再新增正文**；仅保留本索引，供历史链接与检索跳转。

## 迁移映射（旧路径 → 框架仓规范路径）

| 旧路径（本仓，已删） | 新路径（框架仓） |
|---|---|
| `docs/转告/2026-11-20-B1B2三方处置转告.md` | `_TKWF/docs/03_扩展模块/转达/转达-B1B2三方处置记录-请框架组核实.md` |

## 转达索引（扩展仓发起 → 框架仓 `docs/03_扩展模块/转达/`；闭环后按纪律归档）

> 当前活跃 **1 项**（见下表）：2026-12-31 发起 `转达-请框架组提供非泛型AmbientDomainUser访问器-扩展侧过渡说明.md`（非阻塞建议；扩展侧当前以框架公开 `StaticDomainInterceptor.CurrentContext.DomainUser` 闭环 AuditLogging Writer 领域自治整改）；2026-12-31 发起 `转达-请框架组安排最新框架包在线发布以解锁扩展在线发布.md`（扩展已完成合并批次 v0.29.0 单 tag + 本地部署；nuget.org 框架最新仍 4.10.210，框架 v4.10.245 已在线发布成功（13 个 CPM 包实测均含 4.10.245），本地进一步推进至 v4.10.246；扩展 CPM 已 lockstep 4.10.246 + 4.10.246-local + Quartz 4.11.0 + 本地部署，待框架 v4.10.246 在线发布成功通知后切正式号、NuGet 模式复验并在线发布扩展 26 tags（用户已授权条件性在线发布））。

| 日期 | 转达正文（框架仓 `../_TKWF/docs/03_扩展模块/转达/`） | 摘要 | 状态 |
| 2026-12-31 | `BD-013-logout双映射冲突-评估与回执.md` | 主协调转达 DMP-Lite 实测 `POST /api/auth/logout` 500 `AmbiguousMatchException`（框架 SG2 `IAuthController.LogoutAsync` 默认路由与扩展 `ITokenLogoutEndpoint` 同映射）；扩展侧评估推荐 **A+**（框架侧收口内置 AuthController 默认 REST 暴露面/控制器级排除开关，扩展保持现有 Bearer 吊销语义零改动）；已转框架组 `ses_d38cb9702ffeBSSuADzgBXyeKA` 复核评审并请回传扩展组会话 `ses_d397c0ab4ffeYymlfJ8ccJCcl3` | ✅ 框架组 oracle R1 PASS WITH CONDITIONS 回执：定案 **A+ 机制升级版**（框架契约路径接入 ApiExposeSpec 单源 + `IAuthController` 接口级 `ExposeRest=false` + 启动期路由占用登记 fail-fast），✅ 用户已授权立项（目标框架 v4.10.250，A+），扩展侧保持零代码改动、待框架落版后按主协调分派执行 lockstep/指南/回归；**扩展侧零代码改动**（保持 `POST /api/auth/logout`，指南补 `/api/auth/*` 唯一归属说明）；回执 `../_TKWF/docs/02-迭代开发/V4/BD-013-logout双映射冲突-框架组评估回执.md`（9bc9cecd），已回传主协调提请用户立项确认 |
|---|---|---|---|
| 2026-12-31 | `转达-请框架组提供非泛型AmbientDomainUser访问器-扩展侧过渡说明.md` | 非阻塞建议：接线型组件（`IAuditLogStore`/`IEmailSender` 实现）在域 AOP 帧内缺非泛型 ambient user 取用路径；扩展侧当前已用框架公开 `StaticDomainInterceptor.CurrentContext.DomainUser` + `user.Use<DataService>()` 闭环（AuditLogging v0.11.0 / Emailing v0.5.0，DMP-04 阻塞已解），请框架组评估一等非泛型访问器 API | 🟡 活跃（非阻塞） |
| 2026-12-31 | `转达-请框架组安排最新框架包在线发布以解锁扩展在线发布.md` | 扩展侧已完成 AuthCenter 合并批次 v0.29.0（2a+2b+WP-C+WP-D）单 tag（`AuthCenter/v0.29.0`、`AuthCenter.Abstractions/v0.8.0`、`SecurityLog.Abstractions/v0.3.0`）+ 本地部署，CPM lockstep 4.10.246（Analyzer `4.10.246-local` + Quartz `4.11.0`）；框架 v4.10.245 已在线发布、v4.10.246 仅本地 tag + local-feed → 扩展 NuGet 模式发布门禁 BLOCKED；请框架组在线发布 v4.10.246 并回执；扩展收到通知后按用户授权在线发布 26 tags（无需框架代码改动；Discovery `authorization_response_iss_parameter_supported` 为未来非阻塞提案线索） | ✅ 已闭环（框架 4.10.245/246 已在线发布；扩展切正式号 4.10.246 + NuGet 模式复验全绿 + dispatch run 52862073930 success：11 published / 15 skipped / 0 failed） |

> 2026-12-31 发起 `转达-WebAppBuilder会话键提取预读表单体导致下游rawbody为空-请框架组修复.md`（附 v4.10.243 适配通知 §三.5 订正）已由框架组 v4.10.244 回执并修复（`../_TKWF/docs/02-迭代开发/V4/v4.10.244-WebAppBuilder表单会话键预读请求体修复-框架组回执.md`：`AllowFormSessionKey=false` 关态不再预读 `Request.Form`，开启态 `EnableBuffering` 回卷；适配通知 §三.5 已订正），按框架纪律归档后删除本索引行。2026-12-30 发起项 `转达-AuthCenter标准协议内核与OP归属澄清-请框架组实施.md` 已由框架组 v4.10.243 实施并回执（`../_TKWF/docs/02-迭代开发/V4/v4.10.243-AuthCenter标准协议内核与OP归属澄清-框架组回执.md`）：框架交付 `Utility.OAuthServer` 内核 + Issuer SPI + `ISigningKeyRing`；扩展侧已 CPM lockstep `4.10.243`、WP-A/WP-B 2a 已消费该内核，并按框架纪律归档（2026-12-31 用户转达框架组核实适配情况后删除本索引行）。2026-12-30 发起项（曾疑 xCodeGen 对非唯一 `TKWFIX_*` 索引重生成 Conditions 双前缀）经复核为误报——实为扩展仓前批注释替换误伤 `ManagedFileEntity.cs` 两处 `[Index]` 特性名（`TKWFTKWFIX_*`），修复特性名并重建元数据后重跑 xcodegen 生成零内容差异；转达已撤回，框架组无需处理。2026-12-28 发起的 `转达-PasswordHasher盐长校验与SecurePassword32字节盐冲突-请框架组统一.md` 已由框架组 v4.10.236 回执（`../_TKWF/docs/02-迭代开发/V4/v4.10.236-PasswordHasher盐长双契约裁定-框架组回执.md`）并闭环：扩展侧已删除 `IdentityPasswordVerifier` 32-byte 自持分支、统一委托框架 `PasswordHasher`，**D-010 清零**（`docs/适配通知/v4.10.236-增量适配通知.md`）；源转达正文按框架纪律归档至 `../_TKWF/docs/03_扩展模块/历史归档/README.md`。2026-12-24 四项转达（BuildImportDefinition、DataPort 流式续传评估、ExposeGraphqlQuery fail-open、Metrics Funnel/SpecValidator）与 v4.10.193 T2/T3 两项转达均已在框架侧闭环归档；历史索引见框架仓 `../_TKWF/docs/03_扩展模块/历史归档/README.md`，对应闭环证据见各迭代审核报告与 `docs/适配通知/v4.10.189-适配通知.md`、`v4.10.191-适配通知.md`、`v4.10.193-适配通知.md`。



## 规则

- 新增转达：直接在框架仓 `docs/03_扩展模块/转达/` 按 `转达-{主题}-{请框架组...}.md` 命名创建。
- 框架组回执：落 `_TKWF/docs/02-迭代开发/V4/v{版本}-{主题}-框架组回执.md`；扩展组核验后在源转达状态行更新。
- 闭环：按框架纪律「结论入正式文档 → `历史归档/README.md` 登记 → `git rm` 正文」，本索引同步删除对应行。
