# NuGet 发布卫生 — 遗留 4.x 版本 unlist 核查与清单（2026-12-24）

> **批次**：批 C · 项 3（发布卫生核查）｜**最终状态**：✅ **无需执行——30/30 版本均已 unlisted（已核实）**
> **核查时间**：2026-12-24（首次 flatcontainer 扫描 + 后续 listed 状态修正核验）
> **关联**：`../_TKWF/docs/03_扩展模块/变更记录.md`（2026-10-06 条目 / 2026-12-24 批 C 条目）、`README.md` NuGet 发布段、`docs/Permissions/权限扩展-使用指南.md`、`docs/Navigation/导航扩展-使用指南.md`

## 一、最终结论（含初判修正）

- **初判（2026-12-24，批 C 首次扫描）**：对 `_Framework/**/*.csproj` 全量 65 个项目（64 个显式 `<PackageId>` + `Permissions.Validation` `IsPackable=false` 无 PackageId；模板占位 `TKWF.Federation.{Namespace}` 不计入）逐个查询 **flatcontainer 版本索引**（`https://api.nuget.org/v3-flatcontainer/{id}/index.json`），59 个已上架、5 个 404 未上架；筛选主版本号 4.x 命中 `TKWF.Ext.Permissions` / `TKWF.Ext.Navigation` 各 15 个版本，当时误判为“遗留 4.x 压制 0.x 独立线、需 unlist”。
- **修正核验（2026-12-24，用户登录 nuget.org 后复核）**：flatcontainer 索引**包含 unlisted 版本、不暴露 listed 标志**，不能据此判断压制。三重核验结果：
  1. **Registration leaf `listed` 标志**（`https://api.nuget.org/v3/registration5-gz-semver2/{id}/{version}.json`）：两包各 15 个 4.x 版本全部 `listed=false`（`published=1900-01-01`，unlist 哨兵值）；`0.9.10` / `0.1.2` 为 `listed=true`。
  2. **nuget.org 包管理页 Listing 复选框**（`https://www.nuget.org/packages/{id}/manage` → Listing，登录态 LoongBa）：Permissions 与 Navigation 的 15 个 4.x 复选框全部**未勾选**（unlisted），`0.9.10` / `0.1.2` 已勾选（listed）。
  3. **无版本解析实测**（临时 `net10.0` 项目，`dotnet add package {id} --source https://api.nuget.org/v3/index.json`）：`TKWF.Ext.Permissions` 解析为 **0.9.10**、`TKWF.Ext.Navigation` 解析为 **0.1.2**（不会选 4.10.0）。
- **结论**：4.x 版本**已全部 unlisted，无需任何 unlist/delete 操作**（扩展组未执行任何写操作；浏览器仅核验读取）。`README.md`、`docs/Permissions/权限扩展-使用指南.md`、`docs/Navigation/导航扩展-使用指南.md` 中的显式版本警示已移除。
- **附注**：4.x 包本体仍保留在 flatcontainer（unlist 不物理删除，既有精确锁定 `--version 4.10.0` 的消费方可继续拉取），属预期行为。
- **复发防线**：后续发布卫生/压制判定须以 registration leaf `listed` 或搜索 API 的 versions 列表为准，**不得仅凭 flatcontainer index**。

## 二、核验结果明细

| 包 | 4.x 版本数 | 4.x `listed=false` | 0.x 线（listed=true 示例） | 无版本 `dotnet add package` 解析 |
|----|:---:|:---:|---|---|
| `TKWF.Ext.Permissions` | 15 | **15 / 15** | `0.9.10`（另有 `0.9.11-preview.0.69` 等 0.x listed） | **0.9.10** |
| `TKWF.Ext.Navigation` | 15 | **15 / 15** | `0.1.2`（另有 `0.1.3-preview.0.554` 等 0.x listed） | **0.1.2** |
| 其余 57 个已上架 PackageId | 0 | — | — | — |

> 搜索 API（`https://azuresearch-usnc.nuget.org/query?q=packageid:{id}&prerelease=true&semVerLevel=2.0.0`）两包返回的 `versions` 均为 0.x 线，无任何 4.x 版本。

### 2.1 两包 4.x 版本清单（版本集合相同，均 `listed=false`，无需操作）

| 版本 | 核验状态 |
|------|---------|
| `4.9.79` | 已 unlisted（`listed=false`） |
| `4.10.0` | 已 unlisted（`listed=false`；不再压制 0.x 解析） |
| `4.10.1-preview.0.1` | 已 unlisted（`listed=false`） |
| `4.10.1-preview.0.2` | 已 unlisted（`listed=false`） |
| `4.10.1-preview.0.4` | 已 unlisted（`listed=false`） |
| `4.10.1-preview.0.5` | 已 unlisted（`listed=false`） |
| `4.10.1-preview.0.6` | 已 unlisted（`listed=false`） |
| `4.10.1-preview.0.9` | 已 unlisted（`listed=false`） |
| `4.10.1-preview.0.21` | 已 unlisted（`listed=false`） |
| `4.10.1-preview.0.22` | 已 unlisted（`listed=false`） |
| `4.10.1-preview.0.26` | 已 unlisted（`listed=false`） |
| `4.10.1-preview.0.31` | 已 unlisted（`listed=false`） |
| `4.10.1-preview.0.32` | 已 unlisted（`listed=false`） |
| `4.10.1-preview.0.36` | 已 unlisted（`listed=false`） |
| `4.10.1-preview.0.40` | 已 unlisted（`listed=false`） |

## 三、状态

- [x] **已核实**：`TKWF.Ext.Permissions` 15/15、`TKWF.Ext.Navigation` 15/15 全部 `listed=false`（无需 unlist；未执行任何写操作）
- [x] **已核实**：无版本 `dotnet add package` 解析到 0.x 最新（Permissions `0.9.10` / Navigation `0.1.2`）
- [x] **文档**：README / Permissions 指南 / Navigation 指南显式版本警示已移除；清单修正并归档（无需用户执行 unlist；无需 API key）
- [x] **清单/目录**：manifest notes 不含瞬态 unlist 状态；`gen-versions.ps1` + `gen-catalog.ps1 -Check` 零漂移
