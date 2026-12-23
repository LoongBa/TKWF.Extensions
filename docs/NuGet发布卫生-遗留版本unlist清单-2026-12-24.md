# NuGet 发布卫生 — 遗留 4.x 版本 unlist 执行清单（2026-12-24）

> **批次**：批 C · 项 3（发布卫生核查）｜**性质**：**用户执行清单**（扩展组无 nuget.org 账号/权限，不代执行）
> **核查时间**：2026-12-24（实时查询 `https://api.nuget.org/v3-flatcontainer/{id}/index.json`）
> **关联**：`../_TKWF/docs/03_扩展模块/扩展模块设计思路与状态跟踪.md:112`、`../_TKWF/docs/03_扩展模块/变更记录.md:113`、`README.md` NuGet 发布段、`docs/Permissions/权限扩展-使用指南.md`、`docs/Navigation/导航扩展-使用指南.md`

## 一、核查结论

对仓库在册 NuGet 包（`_Framework/**/*.csproj` 共 65 个：64 个显式 `<PackageId>` + `Permissions.Validation`（`IsPackable=false` 无 PackageId，不独立发布）；模板占位 `TKWF.Federation.{Namespace}` 不计入）逐个实时查询 flatcontainer 版本列表（其中 5 个在 nuget.org 无上架/404：模板占位占 1、`TKWF.Sms.*` 三件套与 `TKWF.Ext.SmsCode.Abstractions` 未上架/无包；59 个已上架）。筛选主版本号 4.x（历史 lockstep 主框架版本号遗留线）：

| 包 | 4.x 遗留版本数 | 压制现状（0.x 独立线最新 tag） |
|----|:---:|---|
| `TKWF.Ext.Permissions` | **15** | `Permissions/v0.9.10`（nuget 上 4.10.0 稳定版版本序高于 0.9.10 → `dotnet add package` 无版本会选旧代码 4.10.0） |
| `TKWF.Ext.Navigation` | **15** | `Navigation/v0.1.2`（同上，4.10.0 压制 0.1.2） |
| 其余已上架 57 个 PackageId | 0 | 无 4.x 遗留（全量扫描均无命中） |

> 注：`docs/versions.json` 键为 tag 前缀（如 `Captcha` 对应包 `TKWF.Ext.Captcha`），不能直接当 NuGet PackageId 查询（曾误命中同名第三方 `Captcha` 4.x）；本清单按 csproj `<PackageId>` 全量查询避免误查。扫描口径：65 csproj → 去模板占位/无 PackageId → 64 PackageId → nuget flatcontainer 查询（5 个 404 未上架，59 个存在，其中命中 4.x 共 2 个包）。

## 二、待用户执行 unlist 清单（包名 + 版本 + 动作）

**动作统一为 `unlist`（取消 Listing），不是 `delete`**：nuget.org 不可物理删除；unlist 后搜索与无版本解析不再选择该版本，但 flatcontainer 仍保留包本体（既有锁定 `--version 4.10.0` 的消费方可恢复/继续拉取），符合 ADR99/2026-10-10 `TKWF.Ext.Federation` 先例。执行入口：nuget.org → 对应包 → **Manage package → Unlist**（逐版本勾选）。

### 2.1 `TKWF.Ext.Permissions`（15 个版本 → 全部 unlist）

| 版本 | 动作 |
|------|------|
| `4.9.79` | unlist |
| `4.10.0` | unlist（**最高优先级**：稳定号直接压制 0.x 独立线） |
| `4.10.1-preview.0.1` | unlist |
| `4.10.1-preview.0.2` | unlist |
| `4.10.1-preview.0.4` | unlist |
| `4.10.1-preview.0.5` | unlist |
| `4.10.1-preview.0.6` | unlist |
| `4.10.1-preview.0.9` | unlist |
| `4.10.1-preview.0.21` | unlist |
| `4.10.1-preview.0.22` | unlist |
| `4.10.1-preview.0.26` | unlist |
| `4.10.1-preview.0.31` | unlist |
| `4.10.1-preview.0.32` | unlist |
| `4.10.1-preview.0.36` | unlist |
| `4.10.1-preview.0.40` | unlist |

### 2.2 `TKWF.Ext.Navigation`（15 个版本 → 全部 unlist）

| 版本 | 动作 |
|------|------|
| `4.9.79` | unlist |
| `4.10.0` | unlist（**最高优先级**：稳定号直接压制 0.x 独立线） |
| `4.10.1-preview.0.1` | unlist |
| `4.10.1-preview.0.2` | unlist |
| `4.10.1-preview.0.4` | unlist |
| `4.10.1-preview.0.5` | unlist |
| `4.10.1-preview.0.6` | unlist |
| `4.10.1-preview.0.9` | unlist |
| `4.10.1-preview.0.21` | unlist |
| `4.10.1-preview.0.22` | unlist |
| `4.10.1-preview.0.26` | unlist |
| `4.10.1-preview.0.31` | unlist |
| `4.10.1-preview.0.32` | unlist |
| `4.10.1-preview.0.36` | unlist |
| `4.10.1-preview.0.40` | unlist |

## 三、执行后验证

1. **搜索面**：nuget.org 搜索 `TKWF.Ext.Permissions` / `TKWF.Ext.Navigation` 不再显示 4.x；页面列出最新 0.x（Permissions `0.9.10` / Navigation `0.1.2`）。
2. **无版本试装**（临时目录）：`dotnet add package TKWF.Ext.Permissions` 解析到 `0.9.10`；`dotnet add package TKWF.Ext.Navigation` 解析到 `0.1.2`（不再选 4.10.0）。
3. **flatcontainer 保留**（可选）：`https://api.nuget.org/v3-flatcontainer/tkwf.ext.permissions/index.json` 仍含 4.x 条目属预期（unlist 不删包；仅 unlisted 标记，搜索/解析排除；flatcontainer 元数据不直接反映 listed 标志）。
4. unlist 完成后：README/指南中的"须显式指定版本"警示可移除（本批先保留；unlist 未完成前不得删）。

## 四、文档配合（本批已落）

- `README.md` NuGet 发布段：新增显式版本指引（`dotnet add package TKWF.Ext.Permissions --version 0.9.10` / Navigation `--version 0.1.2`）与 4.x 遗留待 unlist 说明。
- `docs/Permissions/权限扩展-使用指南.md`、`docs/Navigation/导航扩展-使用指南.md`：快速入门/引用段补显式版本警示。
- `docs/versions.json`：`gen-versions.ps1` 重生成；catalog `gen-catalog.ps1 -CheckNuget` 在线可用性结果为本清单核对输入。
- `_Framework/{Permissions,Navigation}/extension.manifest.json`：不放瞬态"待 unlist"状态（避免 unlist 后二次 catalog churn）；清单文档/README/指南承载警示。
- 本清单为一次性执行台账；unlist 完成后由用户告知，扩展组再移除文档警示并归档本清单。

## 五、状态

- [ ] **待用户执行**：在 nuget.org 执行 30 个版本 unlist（2 包 × 15）——扩展组于 2026-12-24 尝试执行前核验环境：无 `NUGET_API_KEY` 等凭据、无 `nuget` CLI、`gh` 未登录；nuget.org unlist 需账号/API key 权限，扩展组无法代为执行。可选：① 用户在 nuget.org → 对应包 → Manage package → 逐版本 Unlist（本清单 §二）；② 或提供具备 PackagePush/Unlist 权限的 API key，由扩展组以 `dotnet nuget delete <PackageId> <Version> --source https://api.nuget.org/v3/index.json --api-key $env:NUGET_API_KEY --non-interactive` 逐版本执行（nuget.org 上 delete 即 unlist，非物理删除）。
- [ ] 验证无版本 `dotnet add package` 解析到 0.x 最新
- [x] 文档警示与清单已落盘（本批；**unlist 未完成前保留** README / Permissions 指南 / Navigation 指南中的显式版本警示，完成后移除）
