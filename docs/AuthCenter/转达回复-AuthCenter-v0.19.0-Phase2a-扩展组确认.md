# 转达回复：AuthCenter v0.19.0（Phase 2a）平台凭证下线 — 扩展组确认

> **日期**：2026-12-24 ｜ **提交方**：TKWF.Extensions（扩展模块组）
> **回执对象**：DMP-Lite `docs/02-迭代开发/适配通知/AuthCenter-v0.19.0-Phase2a-平台凭证下线-消费方回执.md`
> **关联方案**：`docs/AuthCenter/v0.19.0-Phase2a-PlatformCredential下线-开发方案.md`
> **版本参照**：`AuthCenter/v0.20.0`（2026-12-22，Phase 1 + 2a/2b/2c + Phase 3 合并 tag）、`AuthCenter/v0.21.0`（2026-12-24，最新）；权威源 `docs/versions.json`

---

## 一、核实结论（逐项）

| 项 | 你们的回执 | 扩展组核实 | 结论 |
|---|---|---|---|
| ① 配置清理 | 3 处删除（DMP `Merchant.WebApi/appsettings.json`、`Merchant.Domain.Test/appsettings.Test.json`、`EduPlatform.Web/appsettings.json`）；保留项为其他扩展同名键 | 与 Phase 2a 通知一致；扩展侧已删除 `PlatformCredentialEntity` / `IPlatformCredentialService` / `PlatformCredentialService` / `AuthCenterOptions.SecretEncryptionKeyPath` 及 keyed `ISymmetricKeyProvider` 注册（实体 15→14）；所列保留项确系其他扩展（WeChatChannels / MFA / Federation / TrustCenter / AuthSurface）的同名键 | ✅ **确认完成，扩展侧无遗留动作** |
| ② DBA 清点/归档 | 脚本已备，待 DBA 执行回传行数 | 脚本清点/归档方向正确；存在**幂等**与**租户库缺表容错**两处建议补强（见 §二） | ⏳ **待 DBA 执行**（按 §二 修正后执行并回传） |
| ③ lockstep 重编译 | 部署 refs 实测 `AuthCenter 0.21.1.0` + 框架 `4.10.191.0`，双 slnx 0 警告 0 错误 | 部署 refs 已为含 Phase 2a 的新 DLL（旧包中的 `SecretEncryptionKeyPath` / `PlatformCredentialService` 字符串扫描已消失）；所报版本号系 refs `FileVersion` 自增显示，非权威版本（见 §三） | ✅ **视为闭环**（版本口径按 §三 纠正） |

> ③ 的历史阻塞说明（"部署包未更新 v0.19.0 前"）已随 refs 刷新失效，按 2026-12-24 状态闭环；本项无需再保留阻塞跟踪。

---

## 二、DBA 脚本核对（`DMP-Lite/scripts/authcenter-v0.19.0-platformcredential-cleanup.sql`）

脚本归属 DMP 仓（本组不改 DMP 文件），仅就执行口径给三点建议：

### 1. 归档路径幂等（建议修正）

- 现脚本步骤 2b：`CREATE TABLE IF NOT EXISTS public."TKWF_PlatformCredential_archive_v0190"` + **无条件** `INSERT ... SELECT`；归档表无主键/无唯一约束。
  - 若非零路径被重复执行（如工单重跑/多轮执行）→ **重复插入**（行数翻倍，`ArchivedAt` 不同）。
  - 注释"归档表含执行时间戳，避免覆盖"**表述不准确**：`ArchivedAt` 是每行的时间戳列，**表名不含时间戳**，重跑不会"避免覆盖"而是"重复追加"。
- 建议（任选其一）：
  1. **最简**：脚本写明"非零路径仅执行一次"，由执行工单锁定；
  2. **幂等守卫**：`INSERT ... SELECT ... WHERE NOT EXISTS (SELECT 1 FROM public."TKWF_PlatformCredential_archive_v0190")`（或归档表加主键/唯一键后 `ON CONFLICT DO NOTHING`）；
  3. **时间戳表名**：归档表命名为 `..._archive_v0190_YYYYMMDDHHMMSS`（每次归档独立表，不重名）。

### 2. 租户库缺表容错（建议前置探测）

- 步骤 3 在每个 `DMP_Lite_Merchant_*` 租户库直接 `SELECT COUNT(*) FROM public."TKWF_PlatformCredential"`；**若某租户库无该表**（未创建/已清理），该句会报错并可能中断遍历。
- 建议先探测再计数：

```sql
SELECT to_regclass('public."TKWF_PlatformCredential"') AS tbl;  -- NULL = 该库无此表，跳过
-- 或 DO $$ BEGIN IF to_regclass('public."TKWF_PlatformCredential"') IS NOT NULL THEN
--   EXECUTE 'SELECT COUNT(*) FROM public."TKWF_PlatformCredential"';
-- END IF; END $$;
```

### 3. 回传口径（请 DBA 对每个库回传）

| 字段 | 说明 |
|---|---|
| 库名 | 平台库 `DMP_Lite_Platform` + 每个命中的 `DMP_Lite_Merchant_*` |
| `total_rows` / `enabled_rows` | 步骤 1 清点结果（`earliest_create` / `latest_update` 一并） |
| 分布 | `Platform` / `AppType` 分布（非零时） |
| 归档 | 非零时：归档表名 + 归档行数 + 是否与源表一致 |
| 处置 | 零存量 = `DROP` 已执行；非零存量 = 仅归档、**待项目组确认后再 DROP**（不自动删数据）；无表 = `to_regclass` 为 NULL，登记"无需处置" |

> 归档表含 `AppSecretEncrypted` 密文（即便密文受控），归档表同样按受控访问管理。

---

## 三、版本口径纠正（重要）

- DMP 回执所写 **`AuthCenter 0.21.1.0`** 与框架 **`4.10.191.0`** 是部署根 `build\refs\` DLL 的 **`FileVersion`**：
  - MinVer 在 tag 之后构建会对下一版本显示自增（先例：框架 tag `v4.10.112` 之后的 refs DLL 曾显示 `4.10.113.0`；AuthCenter 同理）。
  - 二者**不是**已发布/可用版本号，不得用于 CPM 锁定或发布判定。
- **权威版本源**：
  - 扩展侧 = 扩展仓 git tag / `docs/versions.json`（本仓唯一机器可读清单）：
    - AuthCenter 最新已发布 tag：**`AuthCenter/v0.21.0`**（2026-12-24）；
    - Phase 2a 已并入合并 tag **`AuthCenter/v0.20.0`**（2026-12-22，含 Phase 1 + Phase 2a/2b/2c + Phase 3）；
    - 不存在 `AuthCenter/v0.21.1`（本仓未打该 tag）。
  - 框架侧 = 主框架 git tag + `$(TKWFDeployPath)\local-feed\TKWF.CodeGeneration.*.nupkg` 文件名版本；不得用 refs DLL `FileVersion` 反推。
- **EduPlatform 过渡窗口关闭确认**：AuthCenter v0.19.0+ 已移除 keyed `ISymmetricKeyProvider` 注册 → "旧 DLL + 已删 `SecretEncryptionKeyPath`" 的 `IsProduction=true` fail-fast 窗口随 refs 刷新关闭。EduPlatform 已用当前 refs 重编译（0 errors）即满足；**仍请确认 EduPlatform 引用的是最新 refs 批次**（其余 2 个既存警告不属本项）。

---

## 四、状态与收尾

| 项 | 状态 |
|---|---|
| ① 配置清理 | ✅ 已闭环（确认完成；扩展侧无遗留动作） |
| ③ lockstep 重编译 | ✅ 已闭环（refs 已刷新；版本口径按 §三 更正） |
| ② DBA 清点/归档 | ⏳ 待 DBA 按 §二 执行并回传（DMP 任务看板 A1 继续跟踪；A1 闭环后本回执可归档） |

- 本回复为文字通知，**不设回执门禁**；DBA 清点结果直接落 DMP 侧 A1 跟踪项即可，扩展组不再要求独立回执文档。
- 扩展侧确认：本迭代无任何 `_TKWF.Extensions` 代码/版本遗留动作（Phase 2a 已随 v0.20.0 交付闭环）。
