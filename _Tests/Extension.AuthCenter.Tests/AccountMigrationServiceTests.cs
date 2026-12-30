using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Utility.Cryptography;
using TKW.Framework.Utility.OAuthServer;
using TKW.Framework.Utility.OAuthServer.Spi;
using TKWF.Ext.AuditLogging;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter.Tests;

/// <summary>账号迁移领域门面测试（v0.27.0 WP-D §3 / §6.1：导出导入往返、冲突、哈希白名单、完整性、审计 fail-closed、权限、限流、上限）。</summary>
public class AccountMigrationServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Issuer = "https://auth.example.com/auth";
    private const string Passphrase = "passphrase-1";
    private const string Actor = "admin-1";

    private static WpdTestHost CreateHost(
        string issuer = Issuer,
        string passphrase = Passphrase,
        int kdfIterations = 100_000,
        int maxBundleBytes = 16 * 1024 * 1024,
        bool enabled = true,
        bool withAuditWriter = true,
        bool grantAll = true)
    {
        var host = WpdTestHost.Create(o =>
        {
            o.Issuer = issuer;
            o.Migration.Enabled = enabled;
            o.Migration.BundlePassphrase = passphrase;
            o.Migration.KdfIterations = kdfIterations;
            o.Migration.MaxBundleBytes = maxBundleBytes;
            o.Migration.ExportPerHourPerActor = 1000;
            o.Migration.ImportPerHourPerActor = 1000;
        }, withAuditWriter: withAuditWriter, actorUid: Actor);
        if (grantAll)
        {
            host.Permissions.Granted.Add(AuthCenterPermissionNames.MigrationExport);
            host.Permissions.Granted.Add(AuthCenterPermissionNames.MigrationExportCredentials);
            host.Permissions.Granted.Add(AuthCenterPermissionNames.MigrationImport);
        }
        return host;
    }

    private static async Task SeedAccountAsync(
        WpdTestHost host, string uid, bool isEnabled = true, string? nickname = null, string? email = null,
        string? externalId = null, string? phone = null, string? passwordAssembled = null)
    {
        await host.User.Use<IAuthAccountService>().CreateAsync(new AuthAccountEntity
        {
            UId = uid,
            IsEnabled = isEnabled,
            TokenVersion = 0,
            CreateTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow,
        }, Ct);
        if (nickname is not null || email is not null || externalId is not null)
            await host.User.Use<UserProfileEntityDataService>().SaveScimFieldsAsync(uid, nickname, email, externalId, Ct);
        if (phone is not null)
            await host.User.Use<IAuthFactorService>().BindAsync(uid, AuthFactorTypes.Sms, phone, null, false,
                AuthFactorSources.Provisioning, Ct);
        if (passwordAssembled is not null)
        {
            var blob = new FakeCredentialProtector().Protect(Encoding.UTF8.GetBytes(passwordAssembled));
            await host.User.Use<IAuthFactorService>().BindAsync(uid, AuthFactorTypes.Password, uid, blob, false,
                AuthFactorSources.Provisioning, Ct);
        }
    }

    private static async Task<byte[]> ExportAsync(WpdTestHost host, bool includePasswordHashes = true)
    {
        using var ms = new MemoryStream();
        await host.User.Use<IAccountMigrationService>().ExportAsync(
            new AccountExportRequest(includePasswordHashes, true, true), ms, Ct);
        return ms.ToArray();
    }

    [Fact]
    public async Task ExportImport_RoundTrip_RestoresAccountProfilePhoneExternalId_PasswordHash()
    {
        using var source = CreateHost();
        var assembled = PasswordHasher.HashPassword("Passw0rd!", 100_000);
        await SeedAccountAsync(source, "u-rt", isEnabled: true, nickname: "Alice", email: "alice@example.com",
            externalId: "ext-rt", phone: "13800005001", passwordAssembled: assembled);

        var package = await ExportAsync(source, includePasswordHashes: true);
        Assert.NotEmpty(package);
        var packageText = Encoding.UTF8.GetString(package);
        Assert.Contains("\"kind\":\"header\"", packageText);
        Assert.DoesNotContain(Passphrase, packageText);
        Assert.DoesNotContain("Passw0rd!", packageText);
        var exportAudit = source.Audit!.Entries.Single(e => e.ActionType == AuditActionType.Exported);
        Assert.Contains("accounts=1", exportAudit.Summary!);
        Assert.Contains("includePasswordHashes=True", exportAudit.Summary!);
        Assert.DoesNotContain(Passphrase, exportAudit.Summary!);
        Assert.Contains(source.SecurityLog.Entries, e => e.EventType == SecurityLogEventTypes.MigrationExport && e.UserName == Actor);

        using var target = CreateHost();
        var preview = await target.User.Use<IAccountMigrationService>().PreviewImportAsync(new MemoryStream(package), Ct);
        Assert.True(preview.CanImport);
        Assert.Equal("1", preview.SchemaVersion);
        Assert.Equal(Issuer, preview.Issuer);
        Assert.False(preview.IssuerMismatch);
        Assert.Equal(1, preview.TotalAccounts);
        Assert.Equal(1, preview.ToCreate);
        Assert.Equal(0, preview.Conflicts);
        Assert.Empty(preview.Errors);

        var result = await target.User.Use<IAccountMigrationService>().ImportAsync(
            new ImportRequest(), new MemoryStream(package), Ct);
        Assert.Equal(1, result.Imported);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(0, result.Failed);
        Assert.False(result.IssuerMismatch);
        Assert.Equal("Imported", result.Items.Single().Outcome);

        var account = await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-rt", Ct);
        Assert.NotNull(account);
        Assert.True(account!.IsEnabled);
        var profile = await target.User.Use<UserProfileEntityDataService>().GetByUIdAsync("u-rt", Ct);
        Assert.Equal("Alice", profile!.Nickname);
        Assert.Equal("alice@example.com", profile.Email);
        Assert.Equal("ext-rt", profile.ScimExternalId);
        Assert.Equal("13800005001", await target.User.Use<IAuthFactorService>().GetPrimaryPhoneAsync("u-rt", Ct));

        var passwordFactor = (await target.User.Use<AuthFactorEntityDataService>()
            .EntitySelectAsync(f => f.UId == "u-rt" && f.FactorType == (int)AuthFactorTypes.Password, ct: Ct)).Single();
        var restoredAssembled = Encoding.UTF8.GetString(new FakeCredentialProtector().Unprotect(passwordFactor.SecretHash!));
        Assert.Equal(assembled, restoredAssembled);
        Assert.True(PasswordHasher.VerifyPassword("Passw0rd!", restoredAssembled));
        Assert.False(passwordFactor.MustChange);
        var restoreRequest = target.Credential.RestoreRequests.Single();
        Assert.Equal(AuthFactorSources.Migration, restoreRequest.Source);
        Assert.Equal(Actor, restoreRequest.ActorUid);
        var history = await target.User.Use<PasswordHistoryEntityDataService>().GetRecentAsync("u-rt", 5, Ct);
        Assert.Contains(history, h => h.ClientHash == assembled);

        Assert.True(target.Audit!.Entries.Count >= 2);
        Assert.All(target.Audit.Entries, e =>
        {
            Assert.DoesNotContain(Passphrase, e.Summary ?? "");
            Assert.DoesNotContain(assembled, e.Summary ?? "");
        });
        Assert.Contains(target.SecurityLog.Entries, e => e.EventType == SecurityLogEventTypes.MigrationImport && e.UserName == Actor);
    }

    [Fact]
    public async Task Import_ForceChangePassword_MarksMustChange_AndBumpsTokenVersion()
    {
        using var source = CreateHost();
        var assembled = PasswordHasher.HashPassword("Passw0rd!", 100_000);
        await SeedAccountAsync(source, "u-force", passwordAssembled: assembled);
        var package = await ExportAsync(source, includePasswordHashes: true);

        using var target = CreateHost();
        var result = await target.User.Use<IAccountMigrationService>().ImportAsync(
            new ImportRequest(ForceChangePassword: true), new MemoryStream(package), Ct);
        Assert.Equal(1, result.Imported);
        var account = await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-force", Ct);
        Assert.Equal(1, account!.TokenVersion);
        var factor = (await target.User.Use<AuthFactorEntityDataService>()
            .EntitySelectAsync(f => f.UId == "u-force" && f.FactorType == (int)AuthFactorTypes.Password, ct: Ct)).Single();
        Assert.True(factor.MustChange);
        Assert.True(target.Credential.RestoreRequests.Single().MustChangePassword);
    }

    [Fact]
    public async Task Import_Conflicts_Skip_Fail_Overwrite()
    {
        using var source = CreateHost();
        var assembled = PasswordHasher.HashPassword("Passw0rd!", 100_000);
        await SeedAccountAsync(source, "u-conflict", isEnabled: true, nickname: "NewNick", email: "new@example.com",
            externalId: "ext-new", phone: "13800006001", passwordAssembled: assembled);
        var package = await ExportAsync(source, includePasswordHashes: true);

        // Skip
        using (var target = CreateHost())
        {
            await SeedAccountAsync(target, "u-conflict", isEnabled: false, nickname: "OldNick", email: "old@example.com",
                externalId: "ext-old", phone: "13900006001");
            var preview = await target.User.Use<IAccountMigrationService>().PreviewImportAsync(new MemoryStream(package), Ct);
            Assert.True(preview.CanImport);
            Assert.Equal(1, preview.Conflicts);
            Assert.Equal(1, preview.Skipped);
            Assert.Equal(0, preview.ToCreate);

            var skip = await target.User.Use<IAccountMigrationService>().ImportAsync(
                new ImportRequest(ImportConflictPolicy.Skip), new MemoryStream(package), Ct);
            Assert.Equal(0, skip.Imported);
            Assert.Equal(1, skip.Skipped);
            var account = await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-conflict", Ct);
            Assert.False(account!.IsEnabled);
            var profile = await target.User.Use<UserProfileEntityDataService>().GetByUIdAsync("u-conflict", Ct);
            Assert.Equal("OldNick", profile!.Nickname);
            Assert.Equal("13900006001", await target.User.Use<IAuthFactorService>().GetPrimaryPhoneAsync("u-conflict", Ct));

            // Fail：整体中止零写入
            var beforeAudit = target.Audit!.Entries.Count;
            var ex = await Assert.ThrowsAsync<DomainException>(() => target.User.Use<IAccountMigrationService>().ImportAsync(
                new ImportRequest(ImportConflictPolicy.Fail), new MemoryStream(package), Ct));
            Assert.Equal("MIGRATION_CONFLICT", ex.ErrorCode);
            var accountAfterFail = await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-conflict", Ct);
            Assert.False(accountAfterFail!.IsEnabled);
            Assert.Equal("OldNick", (await target.User.Use<UserProfileEntityDataService>().GetByUIdAsync("u-conflict", Ct))!.Nickname);
            Assert.Equal(beforeAudit, target.Audit.Entries.Count); // 预检阶段即中止（未写业务审计/未写库）

            // Overwrite：更新启用态/档案/externalId + 替换因素集（含口令恢复）
            var overwrite = await target.User.Use<IAccountMigrationService>().ImportAsync(
                new ImportRequest(ImportConflictPolicy.Overwrite), new MemoryStream(package), Ct);
            Assert.Equal(1, overwrite.Imported);
            var accountAfter = await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-conflict", Ct);
            Assert.True(accountAfter!.IsEnabled);
            var profileAfter = await target.User.Use<UserProfileEntityDataService>().GetByUIdAsync("u-conflict", Ct);
            Assert.Equal("NewNick", profileAfter!.Nickname);
            Assert.Equal("new@example.com", profileAfter.Email);
            Assert.Equal("ext-new", profileAfter.ScimExternalId);
            Assert.Equal("13800006001", await target.User.Use<IAuthFactorService>().GetPrimaryPhoneAsync("u-conflict", Ct));
            Assert.True(target.Credential.RestoreRequests.Count == 1);
        }

        // Overwrite 下手机已绑他号 → 跳过且不抢占
        using (var target = CreateHost())
        {
            await SeedAccountAsync(target, "u-other-phone", phone: "13800006001");
            var overwrite = await target.User.Use<IAccountMigrationService>().ImportAsync(
                new ImportRequest(ImportConflictPolicy.Overwrite), new MemoryStream(package), Ct);
            Assert.Equal(1, overwrite.Skipped);
            Assert.Equal(0, overwrite.Imported);
            Assert.Equal("PHONE_ALREADY_BOUND", overwrite.Items.Single().ReasonCode);
            Assert.Equal("u-other-phone", (await target.User.Use<IAuthFactorService>().GetByPhoneAsync("13800006001", Ct))!.UId);
        }
    }

    [Fact]
    public async Task Import_Overwrite_DisablingExistingAccount_RevokesTokens()
    {
        // P2-6 补测：Overwrite 把既有启用账号改为停用（包内 isEnabled=false）→ UpdateAsync(IsEnabled=false) 触发
        // SubjectDisabled 标准面联动 + ITokenService.RevokeAllForUserAsync("migration-deactivate") 私有面撤销。
        using var source = CreateHost();
        await SeedAccountAsync(source, "u-overwrite-off", isEnabled: false, nickname: "Disabled");
        var package = await ExportAsync(source, includePasswordHashes: false);

        using var target = CreateHost();
        await SeedAccountAsync(target, "u-overwrite-off", isEnabled: true, nickname: "Enabled");
        var tokenVersionBefore = (await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-overwrite-off", Ct))!.TokenVersion;

        // 预备活跃令牌：标准面会话 + 标准 refresh 族 + 私有面 refresh（access 黑名单 jti 来源）
        await target.User.Use<IAuthCenterOAuthSessionStore>().SaveAsync(
            new OidcSession("sid-mig-1", "u-overwrite-off", DateTimeOffset.UtcNow, ["pwd"], "urn:tk:acr:password", DateTimeOffset.UtcNow), Ct);
        await target.User.Use<IAuthCenterOAuthRefreshTokenStore>().StoreAsync(
            new RefreshTokenRecord("hash-mig-std-1", "fam-mig-1", "c1", "u-overwrite-off", "openid", "sid-mig-1",
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), null, null, null, null, null), Ct);
        await target.User.Use<AuthRefreshTokenEntityDataService>().CreateAsync(new AuthRefreshTokenEntity
        {
            Jti = "jti-mig-1",
            UserId = "u-overwrite-off",
            AuthType = "password",
            TokenHash = "hash-mig-1",
            TokenVersion = 0,
            ExpiresAt = DateTime.UtcNow.AddDays(1),
        }, Ct);

        var result = await target.User.Use<IAccountMigrationService>().ImportAsync(
            new ImportRequest(ImportConflictPolicy.Overwrite), new MemoryStream(package), Ct);
        Assert.Equal(1, result.Imported);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(0, result.Failed);

        var account = await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-overwrite-off", Ct);
        Assert.False(account!.IsEnabled);
        Assert.True(account.TokenVersion > tokenVersionBefore,
            $"expected TokenVersion bumped by RevokeAllForUserAsync, before={tokenVersionBefore}, after={account.TokenVersion}");

        // ① UpdateAsync(IsEnabled=false) → SubjectDisabled：标准会话删除 + 标准 refresh 族吊销
        Assert.Null(await target.User.Use<OAuthSessionEntityDataService>().GetBySessionIdAsync("sid-mig-1", Ct));
        var stdRefresh = await target.User.Use<OAuthRefreshTokenEntityDataService>().GetByTokenHashAsync("hash-mig-std-1", Ct);
        Assert.NotNull(stdRefresh);
        Assert.Equal("SubjectDisabled", stdRefresh!.RevokedReason);
        Assert.NotNull(stdRefresh!.RevokedAt);

        // ② RevokeAllForUserAsync("migration-deactivate")：私有 refresh 撤销 + access jti 进黑名单
        var privRefresh = await target.User.Use<AuthRefreshTokenEntityDataService>().GetByTokenHashAsync("hash-mig-1", Ct);
        Assert.True(privRefresh!.IsRevoked);
        var blacklist = await target.User.Use<AuthTokenBlacklistEntityDataService>().GetByJtiAsync("jti-mig-1", Ct);
        Assert.NotNull(blacklist);
        Assert.Equal("migration-deactivate", blacklist!.Reason);
    }

    [Fact]
    public async Task Import_AllowIssuerMismatch_WithFailPolicy_Conflict_RejectsWholePackage_ZeroWrite()
    {
        // P2-6 补测：issuer 不一致（AllowIssuerMismatch=true 放行）× policy=Fail 且有冲突 → 预检阶段整包中止、零写入。
        using var source = CreateHost();
        await SeedAccountAsync(source, "u-issuer-conflict", isEnabled: true, nickname: "NewNick", email: "new@example.com");
        var package = await ExportAsync(source, includePasswordHashes: false);

        using var target = CreateHost(issuer: "https://other.example.com/auth");
        await SeedAccountAsync(target, "u-issuer-conflict", isEnabled: false, nickname: "OldNick", email: "old@example.com");
        var service = target.User.Use<IAccountMigrationService>();

        // 顺序锁定：AllowIssuerMismatch=false 时 issuer 守卫先于 Fail 冲突预检拒绝（与默认策略同语义）
        var issuerRejected = await Assert.ThrowsAsync<DomainException>(() => service.ImportAsync(
            new ImportRequest(ImportConflictPolicy.Fail), new MemoryStream(package), Ct));
        Assert.Equal("MIGRATION_ISSUER_MISMATCH", issuerRejected.ErrorCode);
        Assert.Empty(target.Audit!.Entries);

        // AllowIssuerMismatch=true：issuer 放行后进入 Fail 冲突预检 → 整包中止（MIGRATION_CONFLICT）、零写入
        var conflictRejected = await Assert.ThrowsAsync<DomainException>(() => service.ImportAsync(
            new ImportRequest(ImportConflictPolicy.Fail, AllowIssuerMismatch: true), new MemoryStream(package), Ct));
        Assert.Equal("MIGRATION_CONFLICT", conflictRejected.ErrorCode);

        var account = await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-issuer-conflict", Ct);
        Assert.NotNull(account);
        Assert.False(account!.IsEnabled);
        Assert.Equal(0, account.TokenVersion);
        var profile = await target.User.Use<UserProfileEntityDataService>().GetByUIdAsync("u-issuer-conflict", Ct);
        Assert.Equal("OldNick", profile!.Nickname);
        Assert.Equal("old@example.com", profile.Email);
        Assert.Empty(target.Audit!.Entries);                     // Fail 预检先于 pre 汇总业务审计 → 无审计/无写入
        Assert.DoesNotContain(target.SecurityLog.Entries, e => e.EventType == SecurityLogEventTypes.MigrationImport);
    }

    [Fact]
    public async Task Import_IssuerMismatch_DefaultRejected_AllowContinuesAndReports()
    {
        using var source = CreateHost();
        await SeedAccountAsync(source, "u-issuer");
        var package = await ExportAsync(source, includePasswordHashes: false);

        using var target = CreateHost(issuer: "https://other.example.com/auth");
        var preview = await target.User.Use<IAccountMigrationService>().PreviewImportAsync(new MemoryStream(package), Ct);
        Assert.False(preview.CanImport);
        Assert.True(preview.IssuerMismatch);
        Assert.Contains("MIGRATION_ISSUER_MISMATCH", preview.Errors);

        var rejected = await Assert.ThrowsAsync<DomainException>(() => target.User.Use<IAccountMigrationService>().ImportAsync(
            new ImportRequest(), new MemoryStream(package), Ct));
        Assert.Equal("MIGRATION_ISSUER_MISMATCH", rejected.ErrorCode);
        Assert.Null(await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-issuer", Ct));

        var allowed = await target.User.Use<IAccountMigrationService>().ImportAsync(
            new ImportRequest(AllowIssuerMismatch: true), new MemoryStream(package), Ct);
        Assert.Equal(1, allowed.Imported);
        Assert.True(allowed.IssuerMismatch);
        Assert.NotNull(await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-issuer", Ct));
        Assert.Contains(target.Audit!.Entries, e => e.Summary!.Contains("issuerMismatch=True"));
    }

    [Fact]
    public async Task Import_InvalidHash_AbortsWholePackage_ZeroWrites()
    {
        using var target = CreateHost();
        var service = target.User.Use<IAccountMigrationService>();

        var goodAccount = """{"kind":"account","uid":"u-good","isEnabled":true,"tokenVersion":0,"factors":[]}""";
        var salt16 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        var hash32 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var invalidFactors = new (string Name, string FactorJson)[]
        {
            ("bcrypt", $$"""{"type":1,"identifier":"u-bad","state":0,"hashFormat":"bcrypt","iterations":100000,"salt":"{{salt16}}","hash":"{{hash32}}"}"""),
            ("iterations", $$"""{"type":1,"identifier":"u-bad","state":0,"hashFormat":"pbkdf2-sha256","iterations":1000,"salt":"{{salt16}}","hash":"{{hash32}}"}"""),
            ("salt17", $$"""{"type":1,"identifier":"u-bad","state":0,"hashFormat":"pbkdf2-sha256","iterations":100000,"salt":"{{Convert.ToBase64String(RandomNumberGenerator.GetBytes(17))}}","hash":"{{hash32}}"}"""),
            ("hash31", $$"""{"type":1,"identifier":"u-bad","state":0,"hashFormat":"pbkdf2-sha256","iterations":100000,"salt":"{{salt16}}","hash":"{{Convert.ToBase64String(RandomNumberGenerator.GetBytes(31))}}"}"""),
        };

        foreach (var (_, factorJson) in invalidFactors)
        {
            var badAccount = $$"""{"kind":"account","uid":"u-bad","isEnabled":true,"tokenVersion":0,"factors":[{{factorJson}}]}""";
            var package = BuildPackage(Passphrase, Issuer, [goodAccount, badAccount]);
            var ex = await Assert.ThrowsAsync<DomainException>(() => service.ImportAsync(
                new ImportRequest(), new MemoryStream(package), Ct));
            Assert.Equal("MIGRATION_HASH_INVALID", ex.ErrorCode);
            Assert.Null(await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-good", Ct));
            Assert.Null(await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-bad", Ct));

            var preview = await service.PreviewImportAsync(new MemoryStream(package), Ct);
            Assert.False(preview.CanImport);
            Assert.Contains("MIGRATION_HASH_INVALID", preview.Errors);
        }
    }

    [Fact]
    public async Task Import_Tamper_Truncation_WrongPassphrase_ShaMismatch_AreRejectedZeroWrite()
    {
        using var source = CreateHost();
        await SeedAccountAsync(source, "u-integrity", nickname: "Integrity");
        var package = await ExportAsync(source, includePasswordHashes: false);

        // 错误口令
        using (var target = CreateHost(passphrase: "wrong-passphrase"))
        {
            var ex = await Assert.ThrowsAsync<DomainException>(() => target.User.Use<IAccountMigrationService>().ImportAsync(
                new ImportRequest(), new MemoryStream(package), Ct));
            Assert.Equal("MIGRATION_PACKAGE_INVALID", ex.ErrorCode);
            Assert.Null(await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-integrity", Ct));
        }

        // 截断（缺 footer）
        using (var target = CreateHost())
        {
            var truncated = package[..(package.Length - 16)];
            var ex = await Assert.ThrowsAsync<DomainException>(() => target.User.Use<IAccountMigrationService>().ImportAsync(
                new ImportRequest(), new MemoryStream(truncated), Ct));
            Assert.True(ex.ErrorCode is "MIGRATION_FOOTER_MISMATCH" or "MIGRATION_PACKAGE_INVALID");
            Assert.Null(await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-integrity", Ct));
        }

        // 篡改密文（GCM tag 失败 / AAD 错）
        using (var target = CreateHost())
        {
            var text = Encoding.UTF8.GetString(package);
            var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var accountLine = lines[1].ToCharArray();
            accountLine[5] = accountLine[5] == 'A' ? 'B' : 'A';
            lines[1] = new string(accountLine);
            var tampered = Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n");
            var ex = await Assert.ThrowsAsync<DomainException>(() => target.User.Use<IAccountMigrationService>().ImportAsync(
                new ImportRequest(), new MemoryStream(tampered), Ct));
            Assert.True(ex.ErrorCode is "MIGRATION_PACKAGE_INVALID" or "MIGRATION_FOOTER_MISMATCH");
            Assert.Null(await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-integrity", Ct));
        }

        // footer sha256 不符（密文有效但哈希错）
        using (var target = CreateHost())
        {
            var accountJson = """{"kind":"account","uid":"u-sha","isEnabled":true,"tokenVersion":0,"factors":[]}""";
            var badPackage = BuildPackage(Passphrase, Issuer, [accountJson], footerShaOverride: new string('0', 64));
            var ex = await Assert.ThrowsAsync<DomainException>(() => target.User.Use<IAccountMigrationService>().ImportAsync(
                new ImportRequest(), new MemoryStream(badPackage), Ct));
            Assert.Equal("MIGRATION_FOOTER_MISMATCH", ex.ErrorCode);
            Assert.Null(await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-sha", Ct));
        }
    }

    [Fact]
    public async Task Permissions_FailClosed_AndDisabledRejects()
    {
        using var noPermission = CreateHost(grantAll: false);
        var service = noPermission.User.Use<IAccountMigrationService>();
        var exportForbidden = await Assert.ThrowsAsync<DomainException>(() =>
            service.ExportAsync(new AccountExportRequest(), new MemoryStream(), Ct));
        Assert.Equal(DomainException.ErrorCodes.Forbidden, exportForbidden.ErrorCode);
        var previewForbidden = await Assert.ThrowsAsync<DomainException>(() =>
            service.PreviewImportAsync(new MemoryStream(), Ct));
        Assert.Equal(DomainException.ErrorCodes.Forbidden, previewForbidden.ErrorCode);
        var importForbidden = await Assert.ThrowsAsync<DomainException>(() =>
            service.ImportAsync(new ImportRequest(), new MemoryStream(), Ct));
        Assert.Equal(DomainException.ErrorCodes.Forbidden, importForbidden.ErrorCode);

        // 仅 Export 权限：含口令哈希需独立更高权限键
        noPermission.Permissions.Granted.Add(AuthCenterPermissionNames.MigrationExport);
        var credentialsForbidden = await Assert.ThrowsAsync<DomainException>(() =>
            service.ExportAsync(new AccountExportRequest(IncludePasswordHashes: true), new MemoryStream(), Ct));
        Assert.Equal(DomainException.ErrorCodes.Forbidden, credentialsForbidden.ErrorCode);
        using var okStream = new MemoryStream();
        await service.ExportAsync(new AccountExportRequest(IncludePasswordHashes: false), okStream, Ct);
        Assert.True(okStream.Length > 0);

        // Import 权限同时覆盖预览与导入
        noPermission.Permissions.Granted.Add(AuthCenterPermissionNames.MigrationImport);
        var plan = await service.PreviewImportAsync(new MemoryStream(okStream.ToArray()), Ct);
        Assert.True(plan.CanImport);

        // Migration.Enabled=false：进程内直调拒绝（即使权限齐备）
        using var disabled = CreateHost(enabled: false);
        var disabledService = disabled.User.Use<IAccountMigrationService>();
        var exDisabled = await Assert.ThrowsAsync<DomainException>(() =>
            disabledService.ExportAsync(new AccountExportRequest(), new MemoryStream(), Ct));
        Assert.Equal("MIGRATION_DISABLED", exDisabled.ErrorCode);
        var exPreview = await Assert.ThrowsAsync<DomainException>(() =>
            disabledService.PreviewImportAsync(new MemoryStream(), Ct));
        Assert.Equal("MIGRATION_DISABLED", exPreview.ErrorCode);
        var exImport = await Assert.ThrowsAsync<DomainException>(() =>
            disabledService.ImportAsync(new ImportRequest(), new MemoryStream(), Ct));
        Assert.Equal("MIGRATION_DISABLED", exImport.ErrorCode);
    }

    [Fact]
    public async Task AuditMissing_OrWriteFailure_FailClosed_ZeroWrite()
    {
        using var source = CreateHost();
        await SeedAccountAsync(source, "u-audit");
        var package = await ExportAsync(source, includePasswordHashes: false);

        using (var target = CreateHost(withAuditWriter: false))
        {
            var service = target.User.Use<IAccountMigrationService>();
            using var ms = new MemoryStream();
            var ex = await Assert.ThrowsAsync<DomainException>(() =>
                service.ExportAsync(new AccountExportRequest(), ms, Ct));
            Assert.Equal("MIGRATION_AUDIT_UNAVAILABLE", ex.ErrorCode);
            Assert.Equal(0, ms.Length);

            var importEx = await Assert.ThrowsAsync<DomainException>(() =>
                service.ImportAsync(new ImportRequest(), new MemoryStream(package), Ct));
            Assert.Equal("MIGRATION_AUDIT_UNAVAILABLE", importEx.ErrorCode);
            Assert.Null(await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-audit", Ct));
        }

        using (var target = CreateHost())
        {
            target.Audit!.Throw = true;
            var service = target.User.Use<IAccountMigrationService>();
            using var ms = new MemoryStream();
            var ex = await Assert.ThrowsAsync<DomainException>(() =>
                service.ExportAsync(new AccountExportRequest(), ms, Ct));
            Assert.Equal("MIGRATION_AUDIT_UNAVAILABLE", ex.ErrorCode);
            Assert.Equal(0, ms.Length);

            var importEx = await Assert.ThrowsAsync<DomainException>(() =>
                service.ImportAsync(new ImportRequest(), new MemoryStream(package), Ct));
            Assert.Equal("MIGRATION_AUDIT_UNAVAILABLE", importEx.ErrorCode);
            Assert.Null(await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-audit", Ct));
        }
    }

    [Fact]
    public async Task Import_PostAuditFailure_ReturnsResultWithError_NotThrow_AccountsCommitted()
    {
        using var source = CreateHost();
        await SeedAccountAsync(source, "u-post-audit", nickname: "PostAudit");
        var package = await ExportAsync(source, includePasswordHashes: false);

        using var target = CreateHost();
        target.Audit!.FailOnCallNumber = 2;   // 第 1 次 = pre 汇总审计成功；第 2 次 = post 审计失败
        var result = await target.User.Use<IAccountMigrationService>().ImportAsync(
            new ImportRequest(), new MemoryStream(package), Ct);

        Assert.Equal(1, result.Imported);
        Assert.NotNull(result.Errors);
        Assert.Contains("MIGRATION_POST_AUDIT_FAILED", result.Errors!);
        Assert.NotNull(await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-post-audit", Ct));
    }

    [Fact]
    public async Task Import_PostAuditFailure_WithNullLogger_DoesNotThrow_AccountsCommitted()
    {
        // R2 修复回归（P2 null logger 空安全）：post 审计 catch 内 _logger?.LogError 在 logger=null 宿主下不抛 NullReferenceException，
        // 仍返回 ImportResult（Errors 含 MIGRATION_POST_AUDIT_FAILED）。直建服务（logger: null）。
        using var source = CreateHost();
        await SeedAccountAsync(source, "u-post-audit-null", nickname: "PostAuditNull");
        var package = await ExportAsync(source, includePasswordHashes: false);

        using var target = CreateHost();
        var nullLoggerService = new AccountMigrationService(
            target.User,
            Options.Create(target.AuthOptions),
            target.Provider.GetRequiredService<ICredentialProtector>(),
            target.RateLimit,
            serviceProvider: target.Provider,
            logger: null);
        target.Audit!.FailOnCallNumber = 2;   // 第 1 次 = pre 汇总审计成功；第 2 次 = post 审计失败

        var result = await nullLoggerService.ImportAsync(new ImportRequest(), new MemoryStream(package), Ct);

        Assert.Equal(1, result.Imported);
        Assert.NotNull(result.Errors);
        Assert.Contains("MIGRATION_POST_AUDIT_FAILED", result.Errors!);
        Assert.NotNull(await target.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-post-audit-null", Ct));
    }

    [Fact]
    public async Task RateLimit_ExportAndImport_Return429()
    {
        using var host = CreateHost();
        host.AuthOptions.Migration.ExportPerHourPerActor = 1;
        host.AuthOptions.Migration.ImportPerHourPerActor = 1;
        await SeedAccountAsync(host, "u-rate");
        var service = host.User.Use<IAccountMigrationService>();

        using var first = new MemoryStream();
        await service.ExportAsync(new AccountExportRequest(), first, Ct);
        var limitedExport = await Assert.ThrowsAsync<RateLimitedException>(() =>
            service.ExportAsync(new AccountExportRequest(), new MemoryStream(), Ct));
        Assert.True(limitedExport.RetryAfterSeconds >= 1);

        await service.PreviewImportAsync(new MemoryStream(first.ToArray()), Ct);
        var limitedPreview = await Assert.ThrowsAsync<RateLimitedException>(() =>
            service.PreviewImportAsync(new MemoryStream(first.ToArray()), Ct));
        Assert.True(limitedPreview.RetryAfterSeconds >= 1);
    }

    [Fact]
    public async Task MaxBundleBytes_ExportAndImport_AbortAndWebBinding413()
    {
        using var source = CreateHost();
        await SeedAccountAsync(source, "u-limit", nickname: "Limit");
        var package = await ExportAsync(source, includePasswordHashes: false);
        Assert.True(package.Length > 200);

        // 导出超限：MigrationBundleTooLargeException，不产出截断包
        using (var smallExport = CreateHost(maxBundleBytes: 100))
        {
            using var ms = new MemoryStream();
            await Assert.ThrowsAsync<MigrationBundleTooLargeException>(() =>
                smallExport.User.Use<IAccountMigrationService>().ExportAsync(new AccountExportRequest(), ms, Ct));
            Assert.Equal(0, ms.Length);
            Assert.Contains(smallExport.SecurityLog.Entries,
                e => e.EventType == SecurityLogEventTypes.MigrationExport && e.Result == SecurityLogEventTypes.ResultFailed);
        }

        // 导入超限：非可寻址流提前中断（不读完整个流）+ 零写入
        using (var smallImport = CreateHost(maxBundleBytes: 100))
        {
            var counting = new SmallChunkCountingStream(package, chunkSize: 32);
            await Assert.ThrowsAsync<MigrationBundleTooLargeException>(() =>
                smallImport.User.Use<IAccountMigrationService>().ImportAsync(
                    new ImportRequest(), counting, Ct));
            Assert.True(counting.TotalRead < package.Length, $"expected early abort, read={counting.TotalRead}, total={package.Length}");
            Assert.Null(await smallImport.User.Use<AuthAccountEntityDataService>().GetByUIdAsync("u-limit", Ct));
        }

        // HTTP 绑定 ContentLength 预检快路径 → 413 ProblemDetails MIGRATION_BUNDLE_TOO_LARGE
        using (var smallHttp = CreateHost(maxBundleBytes: 100))
        {
            var ctx = new DefaultHttpContext();
            ctx.Items["DomainUser"] = smallHttp.User;
            ctx.RequestServices = smallHttp.Provider;
            ctx.Request.Method = "POST";
            ctx.Request.ContentType = "application/octet-stream";
            ctx.Request.ContentLength = 1000;
            ctx.Response.Body = new MemoryStream();
            await AuthCenterMigrationHttpBinding.HandleMigrationImportAsync(ctx);
            Assert.Equal(413, ctx.Response.StatusCode);
            ctx.Response.Body.Position = 0;
            var body = await new StreamReader(ctx.Response.Body).ReadToEndAsync();
            Assert.Contains("MIGRATION_BUNDLE_TOO_LARGE", body);
        }
    }

    // ─── 测试用包构造（与领域实现同一格式：A256GCM + PBKDF2-SHA256 + AAD schema|idx|kind + footer sha256） ───

    private static byte[] BuildPackage(
        string passphrase, string issuer, IReadOnlyList<string> accountJsonLines, string? footerShaOverride = null)
    {
        const string schema = "1";
        var salt = RandomNumberGenerator.GetBytes(16);
        const int iterations = 100_000;
        var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, iterations,
            HashAlgorithmName.SHA256, 32);

        var header = $$$"""
        {"kind":"header","schemaVersion":"1","issuer":"{{{issuer}}}","exportedAt":"{{{DateTime.UtcNow:O}}}","exportedBy":"admin-1","counts":{"accounts":{{{accountJsonLines.Count}}}},"encryption":{"alg":"A256GCM","kdf":"PBKDF2-SHA256","iterations":{{{iterations}}},"salt":"{{{Convert.ToBase64String(salt)}}}"}}
        """;

        using var output = new MemoryStream();
        void WriteLine(string line)
        {
            var bytes = Encoding.UTF8.GetBytes(line);
            output.Write(bytes, 0, bytes.Length);
            output.WriteByte((byte)'\n');
        }

        WriteLine(header);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var recordIndex = 0;
        foreach (var accountJson in accountJsonLines)
        {
            recordIndex++;
            var line = Encrypt(key, schema, recordIndex, "account", Encoding.UTF8.GetBytes(accountJson));
            sha.AppendData(Encoding.UTF8.GetBytes(line));
            WriteLine(line);
        }
        var shaHex = footerShaOverride ?? Convert.ToHexString(sha.GetCurrentHash()).ToLowerInvariant();
        var footer = $$"""{"kind":"footer","records":{{accountJsonLines.Count}},"accounts":{{accountJsonLines.Count}},"sha256":"{{shaHex}}"}""";
        recordIndex++;
        WriteLine(Encrypt(key, schema, recordIndex, "footer", Encoding.UTF8.GetBytes(footer)));
        return output.ToArray();
    }

    private static string Encrypt(byte[] key, string schema, int recordIndex, string kind, byte[] plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        var aad = Encoding.UTF8.GetBytes($"{schema}|{recordIndex}|{kind}");
        using (var aes = new AesGcm(key, 16))
            aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
        var output = new byte[12 + ciphertext.Length + 16];
        Buffer.BlockCopy(nonce, 0, output, 0, 12);
        Buffer.BlockCopy(ciphertext, 0, output, 12, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, output, 12 + ciphertext.Length, 16);
        return Convert.ToBase64String(output);
    }

    private sealed class SmallChunkCountingStream(byte[] data, int chunkSize) : Stream
    {
        private int _position;
        public long TotalRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = data.Length - _position;
            if (remaining <= 0) return 0;
            var toRead = Math.Min(Math.Min(count, chunkSize), remaining);
            Buffer.BlockCopy(data, _position, buffer, offset, toRead);
            _position += toRead;
            TotalRead += toRead;
            return toRead;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var remaining = data.Length - _position;
            if (remaining <= 0) return ValueTask.FromResult(0);
            var toRead = Math.Min(Math.Min(buffer.Length, chunkSize), remaining);
            data.AsSpan(_position, toRead).CopyTo(buffer.Span);
            _position += toRead;
            TotalRead += toRead;
            return ValueTask.FromResult(toRead);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
