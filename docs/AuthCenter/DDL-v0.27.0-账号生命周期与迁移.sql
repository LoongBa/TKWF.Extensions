-- ============================================================================
-- AuthCenter v0.27.0（WP-D 账号生命周期与迁移）—— UId 类列宽扩宽 + UserProfile.ScimExternalId 新列/索引 DDL
--   1) UId 类列宽 32/50/100 → VARCHAR(128)：13 张表 / 14 列（全量清单见 v0.27.0 方案 §2.7.1）
--      AuthAccount.UId、UserProfile.UId、AuthFactor.UId、AuthFactorEvent.UId/OperatorUId、
--      AuthAccountFreeze.UId、PasswordHistory.UId、PasswordResetCode.UId、
--      AuthTokenBlacklist.UserId、AuthRefreshToken.UserId、OAuthTicket.UserId、
--      AuthGrant.UserId（50→128）、PlatformAccountMap.PlatformAccountId、
--      AuthLoginAttempt.UserIdentity（100→128）
--   2) TKWF_UserProfile 新增可空列 ScimExternalId VARCHAR(128) + 唯一索引 TKWFIX_UserProfile_ScimExtId
--
-- 说明：
--   * 这也是「账号生命周期与迁移」合并批次 DDL；本批相对前序批次表数 +0（不新增表）。
--   * **生产环境须由 DBA 手工执行本脚本**；开发/测试环境（UseAutoSyncStructure=true）只自动建新表/加新列，
--     **不会 ALTER 已有列宽，也不自动创建唯一索引**——已有库须手工执行本脚本（未执行的环境在 UId > 旧宽时写库会失败/截断）。
--   * 存量数据兼容：列宽扩大对既有值零影响（无截断、无需回填）；ScimExternalId 新列全 NULL（唯一索引对 NULL 放行）。
--   * 列宽扩大后原唯一索引（TKWFIX_AuthAccount_UId、TKWFIX_UserProfile_UId、
--     TKWFIX_PlatformAccountMap、TKWFIX_AuthLoginAttempt_UserAuthTime 等）**不重建**。
--   * SQLite 无列宽约束（TEXT 亲和类型），列宽扩宽段对 SQLite **无需执行**；仅需执行 ADD COLUMN + CREATE UNIQUE INDEX 段。
--   * 表/索引命名前缀：TKWF_ / TKWFIX_（ADR100）。
-- ============================================================================


-- ============================================================================
-- 一、PostgreSQL 版
-- ============================================================================

-- ── 1) UId 类列宽扩大（13 表 14 列）──
ALTER TABLE "TKWF_AuthAccount"        ALTER COLUMN "UId"             TYPE VARCHAR(128);
ALTER TABLE "TKWF_UserProfile"        ALTER COLUMN "UId"             TYPE VARCHAR(128);
ALTER TABLE "TKWF_AuthFactor"         ALTER COLUMN "UId"             TYPE VARCHAR(128);
ALTER TABLE "TKWF_AuthFactorEvent"    ALTER COLUMN "UId"             TYPE VARCHAR(128);
ALTER TABLE "TKWF_AuthFactorEvent"    ALTER COLUMN "OperatorUId"     TYPE VARCHAR(128);
ALTER TABLE "TKWF_AuthAccountFreeze"  ALTER COLUMN "UId"             TYPE VARCHAR(128);
ALTER TABLE "TKWF_PasswordHistory"    ALTER COLUMN "UId"             TYPE VARCHAR(128);
ALTER TABLE "TKWF_PasswordResetCode"  ALTER COLUMN "UId"             TYPE VARCHAR(128);
ALTER TABLE "TKWF_AuthTokenBlacklist" ALTER COLUMN "UserId"          TYPE VARCHAR(128);
ALTER TABLE "TKWF_AuthRefreshToken"   ALTER COLUMN "UserId"          TYPE VARCHAR(128);
ALTER TABLE "TKWF_OAuthTicket"        ALTER COLUMN "UserId"          TYPE VARCHAR(128);
ALTER TABLE "TKWF_AuthGrant"          ALTER COLUMN "UserId"          TYPE VARCHAR(128);
ALTER TABLE "TKWF_PlatformAccountMap" ALTER COLUMN "PlatformAccountId" TYPE VARCHAR(128);
ALTER TABLE "TKWF_AuthLoginAttempt"   ALTER COLUMN "UserIdentity"    TYPE VARCHAR(128);

-- ── 2) UserProfile.ScimExternalId 新列 + 唯一索引 ──
ALTER TABLE "TKWF_UserProfile" ADD COLUMN "ScimExternalId" VARCHAR(128) NULL;
CREATE UNIQUE INDEX "TKWFIX_UserProfile_ScimExtId" ON "TKWF_UserProfile" ("ScimExternalId");


-- ============================================================================
-- 二、SQLite 版
-- ============================================================================

-- ── 1) UId 类列宽扩大 ──
-- SQLite 无列宽约束（列声明为 TEXT，宽度不参与类型/约束校验），列宽扩宽对 SQLite **无需执行**；
-- 本段仅作声明核对（实体 [MaxLength] 声明与实际 TEXT 列一致）。

-- ── 2) UserProfile.ScimExternalId 新列 + 唯一索引 ──
ALTER TABLE "TKWF_UserProfile" ADD COLUMN "ScimExternalId" TEXT NULL;
CREATE UNIQUE INDEX "TKWFIX_UserProfile_ScimExtId" ON "TKWF_UserProfile" ("ScimExternalId");
