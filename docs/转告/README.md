# 转告索引（跨组转达正文已统一迁至框架仓）

> **2026-11-29 统一裁定**：扩展组发起的跨组转达正文统一落框架仓 `../_TKWF/docs/03_扩展模块/转达/`（权威纪律见该目录 `_转达-回复-通知纪律与模板.md`）。
> 本目录**不再新增正文**；仅保留本索引，供历史链接与检索跳转。

## 迁移映射（旧路径 → 框架仓规范路径）

| 旧路径（本仓，已删） | 新路径（框架仓） |
|---|---|
| `docs/转告/2026-11-20-B1B2三方处置转告.md` | `_TKWF/docs/03_扩展模块/转达/转达-B1B2三方处置记录-请框架组核实.md` |

## 转达索引（扩展仓发起 → 框架仓 `docs/03_扩展模块/转达/`；闭环后按纪律归档）

> 当前活跃 **1 项**（见下表）。2026-12-30 发起项（曾疑 xCodeGen 对非唯一 `TKWFIX_*` 索引重生成 Conditions 双前缀）经复核为误报——实为扩展仓前批注释替换误伤 `ManagedFileEntity.cs` 两处 `[Index]` 特性名（`TKWFTKWFIX_*`），修复特性名并重建元数据后重跑 xcodegen 生成零内容差异；转达已撤回，框架组无需处理。2026-12-28 发起的 `转达-PasswordHasher盐长校验与SecurePassword32字节盐冲突-请框架组统一.md` 已由框架组 v4.10.236 回执（`../_TKWF/docs/02-迭代开发/V4/v4.10.236-PasswordHasher盐长双契约裁定-框架组回执.md`）并闭环：扩展侧已删除 `IdentityPasswordVerifier` 32-byte 自持分支、统一委托框架 `PasswordHasher`，**D-010 清零**（`docs/适配通知/v4.10.236-增量适配通知.md`）；源转达正文按框架纪律归档至 `../_TKWF/docs/03_扩展模块/历史归档/README.md`。2026-12-24 四项转达（BuildImportDefinition、DataPort 流式续传评估、ExposeGraphqlQuery fail-open、Metrics Funnel/SpecValidator）与 v4.10.193 T2/T3 两项转达均已在框架侧闭环归档；历史索引见框架仓 `../_TKWF/docs/03_扩展模块/历史归档/README.md`，对应闭环证据见各迭代审核报告与 `docs/适配通知/v4.10.189-适配通知.md`、`v4.10.191-适配通知.md`、`v4.10.193-适配通知.md`。

| 日期 | 转达正文（框架仓 `../_TKWF/docs/03_扩展模块/转达/`） | 摘要 | 状态 |
|---|---|---|---|
| 2026-12-30 | `转达-AuthCenter标准协议内核与OP归属澄清-请框架组实施.md` | AuthCenter 标准协议目标架构 D2：T1 澄清三处框架边界（ADR103 决策 7 / §五.8、ADR105：协议原语 + Issuer SPI 落框架 `Utility.OAuthServer`、用户账号域 OP 归 AuthCenter、`client_credentials`/token exchange 归 AuthCenter 签发域）；T2 请求排期 `Utility.OAuthServer` 内核 + Issuer SPI + `ISigningKeyRing`（承接已废弃 KeyStore 的未触发演进）；T3 per-issuer JWKS 路由 + P11 判据补充建议。T1 确认前 WP-A/WP-B 不启动。关联：`docs/AuthCenter/ADR/ADR-AuthCenter-OIDC标准协议与可替换性目标架构.md` | 🔴 活跃 |

## 规则

- 新增转达：直接在框架仓 `docs/03_扩展模块/转达/` 按 `转达-{主题}-{请框架组...}.md` 命名创建。
- 框架组回执：落 `_TKWF/docs/02-迭代开发/V4/v{版本}-{主题}-框架组回执.md`；扩展组核验后在源转达状态行更新。
- 闭环：按框架纪律「结论入正式文档 → `历史归档/README.md` 登记 → `git rm` 正文」，本索引同步删除对应行。
