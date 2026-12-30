using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Transactions;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.AuditLogging;
using TKWF.Ext.Permissions.Abstractions;
using TKWF.Ext.SecurityLog;

namespace TKWF.Ext.AuthCenter;

/// <summary>迁移包超过 <c>AuthCenterOptions.Migration.MaxBundleBytes</c>（v0.27.0 WP-D §3.3——不继承 DomainException，
/// 避免 HttpStatus 白名单不可控；Web handler 捕获后输出 413 RFC 9457 / 响应已开始则 ctx.Abort）。</summary>
internal sealed class MigrationBundleTooLargeException : Exception
{
    public MigrationBundleTooLargeException(string message) : base(message) { }
}

/// <summary>
/// 账号迁移领域门面实现（internal，v0.27.0 WP-D §3.1~§3.5——<see cref="IAccountMigrationService"/>）：
/// <list type="bullet">
/// <item>权限守卫（每方法首行 fail-closed）：<c>AuthCenter.Migration.Export</c>（含哈希时另需独立更高权限键
/// <c>AuthCenter.Migration.ExportCredentials</c>）/ <c>AuthCenter.Migration.Import</c>；操作者 <c>User.UserId</c> 空白 → <c>AUTH_REQUIRED</c>；
/// 领域开关 <c>Migration.Enabled=false</c> 进程内直调亦拒绝（<c>MIGRATION_DISABLED</c>）。</item>
/// <item>包格式：第 1 行明文 header（无凭据）；第 2..N 行逐行 AES-256-GCM 加密记录（PBKDF2-SHA256 口令派生，AAD = <c>schemaVersion|recordIndex|recordKind</c>）；
/// 末行加密 footer（记录数 + 前序密文行 sha256）；逐行可流式解密、完整性校验；上限 <c>MaxBundleBytes</c> 有界读取/写出。</item>
/// <item>导入：整包级前置校验（header/schema/issuer/footer/哈希白名单/uid 字符集）→ 业务审计（缺失或写失败 fail-closed
/// <c>MIGRATION_AUDIT_UNAVAILABLE</c> 零写入）→ 每账号独立 UoW（失败回滚该条 + 记入 Items，不中断整包）。</item>
/// <item>密码写路径：一律经 <see cref="IAccountCredentialService.RestorePasswordHashAsync"/>
/// （<c>Source = AuthFactorSources.Migration</c>），不绕过单写核直写口令列。</item>
/// <item>业务事实审计：<see cref="IBusinessAuditWriter"/> 经 ctor 可空 <see cref="IServiceProvider"/> / <c>User.GetOptionalService</c> 解析
/// （**禁 <c>User.Use&lt;IBusinessAuditWriter&gt;()</c>**）；安全审计经 <c>User.Use&lt;ISecurityLogSink&gt;()</c>（best-effort）。</item>
/// </list>
/// </summary>
[DiContractIgnore]
internal sealed class AccountMigrationService : DomainServiceBase, IAccountMigrationService
{
    private const string SupportedSchemaVersion = "1";
    private const string KindHeader = "header";
    private const string KindAccount = "account";
    private const string KindFooter = "footer";
    private const string AlgA256Gcm = "A256GCM";
    private const string KdfPbkdf2Sha256 = "PBKDF2-SHA256";
    private const string HashFormatPbkdf2 = "pbkdf2-sha256";

    private const int KeyBytes = 32;
    private const int SaltBytes = 16;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const int MinKdfIterations = 100_000;
    private const int MaxKdfIterations = 5_000_000;
    private const int MinHashIterations = 100_000;
    private const int MaxHashIterations = 5_000_000;
    private const int MaxUidLength = 128;
    private const int MaxExternalIdLength = 128;
    private const int MaxNicknameLength = 128;
    private const int MaxAvatarLength = 512;
    private const int MaxGenderLength = 32;
    private const int MaxEmailLength = 64;
    private const int MaxIdentifierLength = 256;

    private static readonly TimeSpan RateLimitWindow = TimeSpan.FromHours(1);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly IOptions<AuthCenterOptions> _authOptions;
    private readonly ICredentialProtector _credentialProtector;
    private readonly IRateLimitCheck _rateLimit;
    private readonly IServiceProvider? _serviceProvider;
    private readonly ILogger<AccountMigrationService>? _logger;

    private AuthAccountEntityDataService? _accountsDs;
    private AuthAccountEntityDataService AccountRows => _accountsDs ??= User.Use<AuthAccountEntityDataService>();
    private IAuthAccountService? _accounts;
    private IAuthAccountService Accounts => _accounts ??= User.Use<IAuthAccountService>();
    private UserProfileEntityDataService? _profiles;
    private UserProfileEntityDataService Profiles => _profiles ??= User.Use<UserProfileEntityDataService>();
    private AuthFactorEntityDataService? _factorRows;
    private AuthFactorEntityDataService FactorRows => _factorRows ??= User.Use<AuthFactorEntityDataService>();
    private IAuthFactorService? _factors;
    private IAuthFactorService Factors => _factors ??= User.Use<IAuthFactorService>();
    private ITokenService? _tokens;
    private ITokenService Tokens => _tokens ??= User.Use<ITokenService>();
    private PlatformAccountMapEntityDataService? _platformMaps;
    private PlatformAccountMapEntityDataService PlatformMaps => _platformMaps ??= User.Use<PlatformAccountMapEntityDataService>();

    public AccountMigrationService(
        IDomainUser user,
        IOptions<AuthCenterOptions> authOptions,
        ICredentialProtector credentialProtector,
        IRateLimitCheck rateLimit,
        IServiceProvider? serviceProvider = null,
        ILogger<AccountMigrationService>? logger = null) : base(user)
    {
        _authOptions = authOptions ?? throw new ArgumentNullException(nameof(authOptions));
        _credentialProtector = credentialProtector ?? throw new ArgumentNullException(nameof(credentialProtector));
        _rateLimit = rateLimit ?? throw new ArgumentNullException(nameof(rateLimit));
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    // ─── 导出 ───

    public async Task ExportAsync(AccountExportRequest request, Stream destination, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(destination);

        var actorUid = await EnsurePermissionAsync(AuthCenterPermissionNames.MigrationExport, ct).ConfigureAwait(false);
        if (request.IncludePasswordHashes)
            await EnsurePermissionAsync(AuthCenterPermissionNames.MigrationExportCredentials, ct).ConfigureAwait(false);

        var migration = EnsureMigrationReady();
        await EnforceRateLimitAsync("export", actorUid, migration.ExportPerHourPerActor).ConfigureAwait(false);

        var auditWriter = ResolveBusinessAuditWriter();
        if (auditWriter is null)
            throw AuditUnavailable();

        var maxBytes = Math.Max(1, migration.MaxBundleBytes);
        var passphrase = migration.BundlePassphrase;
        var iterations = Math.Clamp(migration.KdfIterations, MinKdfIterations, MaxKdfIterations);

        using var staging = new MemoryStream();
        long totalBytes = 0;
        try
        {
            var accounts = await AccountRows.EntitySelectAsync(
                null, 0, int.MaxValue, q => q.OrderBy(a => a.Id), ct).ConfigureAwait(false);

            var salt = RandomNumberGenerator.GetBytes(SaltBytes);
            var key = DeriveKey(passphrase, salt, iterations);
            var header = new MigrationPackageHeader
            {
                Kind = KindHeader,
                SchemaVersion = SupportedSchemaVersion,
                Issuer = _authOptions.Value.Issuer ?? string.Empty,
                ExportedAt = DateTime.UtcNow.ToString("O"),
                ExportedBy = actorUid,
                Counts = new MigrationPackageCounts { Accounts = accounts.Count },
                Encryption = new MigrationPackageEncryption
                {
                    Alg = AlgA256Gcm,
                    Kdf = KdfPbkdf2Sha256,
                    Iterations = iterations,
                    Salt = Convert.ToBase64String(salt),
                },
            };
            totalBytes = WriteStagedLine(staging, totalBytes, JsonSerializer.SerializeToUtf8Bytes(header, JsonOpts), maxBytes);

            using var contentSha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var recordIndex = 0;
            var accountCount = 0;

            foreach (var account in accounts)
            {
                var profile = await Profiles.GetByUIdAsync(account.UId, ct).ConfigureAwait(false);
                var factorEntities = await FactorRows.EntitySelectAsync(
                    f => f.UId == account.UId, 0, int.MaxValue,
                    q => q.OrderBy(f => f.FactorType).ThenBy(f => f.Id), ct).ConfigureAwait(false);
                var factorRecords = new List<MigrationPackageFactor>(factorEntities.Count);
                foreach (var factor in factorEntities)
                {
                    var record = new MigrationPackageFactor
                    {
                        Type = factor.FactorType,
                        Identifier = factor.Identifier,
                        State = factor.State,
                        BoundAt = factor.BoundAt,
                        VerifiedAt = factor.VerifiedAt,
                        MustChange = factor.MustChange,
                    };
                    if (factor.FactorType == (int)AuthFactorTypes.Password
                        && request.IncludePasswordHashes
                        && !string.IsNullOrEmpty(factor.SecretHash))
                    {
                        if (TryUnprotectPasswordHash(factor.SecretHash, out var hashIterations, out var saltB64, out var hashB64))
                        {
                            record.HashFormat = HashFormatPbkdf2;
                            record.Iterations = hashIterations;
                            record.Salt = saltB64;
                            record.Hash = hashB64;
                        }
                        else
                        {
                            _logger?.LogWarning("迁移导出：密码因素哈希解保护/格式解析失败——已省略该哈希（UId={UId}）", account.UId);
                        }
                    }
                    factorRecords.Add(record);
                }

                List<MigrationPackagePlatformMap>? maps = null;
                if (request.IncludePlatformMaps)
                {
                    var mapEntities = await PlatformMaps.EntitySelectAsync(
                        m => m.PlatformAccountId == account.UId, 0, int.MaxValue,
                        q => q.OrderBy(m => m.BusinessAppId).ThenBy(m => m.BusinessLocalId), ct).ConfigureAwait(false);
                    if (mapEntities.Count > 0)
                    {
                        maps = mapEntities.Select(m => new MigrationPackagePlatformMap
                        {
                            BusinessAppId = m.BusinessAppId,
                            BusinessLocalId = m.BusinessLocalId,
                        }).ToList();
                    }
                }

                var accountRecord = new MigrationPackageAccount
                {
                    Kind = KindAccount,
                    Uid = account.UId,
                    IsEnabled = account.IsEnabled,
                    TokenVersion = account.TokenVersion,
                    ScimExternalId = profile?.ScimExternalId,
                    Profile = request.IncludeProfile && profile is not null
                        ? new MigrationPackageProfile
                        {
                            Nickname = profile.Nickname,
                            Avatar = profile.Avatar,
                            Birthday = profile.Birthday,
                            Gender = profile.Gender,
                            Email = profile.Email,
                            ProfileSource = profile.ProfileSource,
                            LastProfileSourceAt = profile.LastProfileSourceAt,
                        }
                        : null,
                    Factors = factorRecords,
                    PlatformMaps = maps,
                };

                recordIndex++;
                var plaintext = JsonSerializer.SerializeToUtf8Bytes(accountRecord, JsonOpts);
                var encryptedLine = EncryptRecord(key, recordIndex, KindAccount, plaintext);
                contentSha.AppendData(Encoding.UTF8.GetBytes(encryptedLine));
                totalBytes = WriteStagedLine(staging, totalBytes, Encoding.UTF8.GetBytes(encryptedLine), maxBytes);
                accountCount++;
            }

            var footer = new MigrationPackageFooter
            {
                Kind = KindFooter,
                Records = accountCount,
                Accounts = accountCount,
                Sha256 = Convert.ToHexString(contentSha.GetCurrentHash()).ToLowerInvariant(),
            };
            recordIndex++;
            var footerLine = EncryptRecord(key, recordIndex, KindFooter, JsonSerializer.SerializeToUtf8Bytes(footer, JsonOpts));
            totalBytes = WriteStagedLine(staging, totalBytes, Encoding.UTF8.GetBytes(footerLine), maxBytes);

            var bundle = staging.ToArray();
            var bundleSha256 = Convert.ToHexString(SHA256.HashData(bundle)).ToLowerInvariant();

            // 导出前写业务事实审计（严格；写失败即不导出）
            var auditEntry = new BusinessAuditEntry(
                Actor: AuditActor.User(actorUid),
                Target: new AuditTarget("AuthCenter.Migration", "export"),
                ActionType: AuditActionType.Exported,
                ExecutionTime: DateTimeOffset.UtcNow,
                Summary: $"accounts={accountCount};includePasswordHashes={request.IncludePasswordHashes};bundleSha256={bundleSha256}",
                Attributes: new Dictionary<string, object?>
                {
                    ["accounts"] = accountCount,
                    ["includePasswordHashes"] = request.IncludePasswordHashes,
                    ["includeProfile"] = request.IncludeProfile,
                    ["includePlatformMaps"] = request.IncludePlatformMaps,
                    ["bundleSha256"] = bundleSha256,
                    ["bundleBytes"] = bundle.Length,
                });
            try
            {
                await auditWriter.SaveStrictAsync(auditEntry, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw AuditUnavailable(ex);
            }

            await destination.WriteAsync(bundle.AsMemory(0, bundle.Length), ct).ConfigureAwait(false);
            await WriteSecurityLogAsync(
                SecurityLogEventTypes.MigrationExport,
                actorUid,
                $"operation=export;accounts={accountCount};includePasswordHashes={request.IncludePasswordHashes};bundleSha256={bundleSha256};bytes={bundle.Length}",
                SecurityLogEventTypes.ResultSuccess,
                ct).ConfigureAwait(false);
        }
        catch (MigrationBundleTooLargeException)
        {
            await WriteSecurityLogAsync(
                SecurityLogEventTypes.MigrationExport,
                actorUid,
                $"operation=export;result=failed;reason=bundle_too_large;limit={maxBytes}",
                SecurityLogEventTypes.ResultFailed,
                ct).ConfigureAwait(false);
            throw;
        }
    }

    // ─── 预检 ───

    public async Task<ImportPlan> PreviewImportAsync(Stream package, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var actorUid = await EnsurePermissionAsync(AuthCenterPermissionNames.MigrationImport, ct).ConfigureAwait(false);
        var migration = EnsureMigrationReady();
        await EnforceRateLimitAsync("import", actorUid, migration.ImportPerHourPerActor).ConfigureAwait(false);

        var maxBytes = Math.Max(1, migration.MaxBundleBytes);
        await using var prepared = await PreparePackageAsync(package, maxBytes, ct).ConfigureAwait(false);

        var (headerSchemaVersion, headerIssuer) = await TryReadHeaderInfoAsync(prepared, ct).ConfigureAwait(false);
        var records = new List<PreviewAccountInfo>();
        try
        {
            var summary = await ScanPackageAsync(prepared, migration, maxBytes, async (account, token) =>
            {
                var phone = account.Factors?.FirstOrDefault(f => f.Type == (int)AuthFactorTypes.Sms)?.Identifier;
                records.Add(new PreviewAccountInfo(account.Uid, phone, NormalizeExternalId(account.ScimExternalId)));
                await Task.CompletedTask;
            }, ct).ConfigureAwait(false);

            var conflicts = 0;
            foreach (var record in records)
            {
                if (await HasConflictAsync(record, ct).ConfigureAwait(false) is not null)
                    conflicts++;
            }
            var total = summary.TotalAccounts;
            var errors = new List<string>();
            if (summary.IssuerMismatch)
                errors.Add("MIGRATION_ISSUER_MISMATCH");
            var canImport = !summary.IssuerMismatch;
            return new ImportPlan(
                CanImport: canImport,
                SchemaVersion: summary.SchemaVersion,
                Issuer: summary.Issuer,
                IssuerMismatch: summary.IssuerMismatch,
                TotalAccounts: total,
                ToCreate: Math.Max(0, total - conflicts),
                Conflicts: conflicts,
                Skipped: conflicts,
                Errors: errors);
        }
        catch (DomainException ex)
        {
            return new ImportPlan(
                CanImport: false,
                SchemaVersion: headerSchemaVersion ?? string.Empty,
                Issuer: headerIssuer ?? string.Empty,
                IssuerMismatch: false,
                TotalAccounts: 0,
                ToCreate: 0,
                Conflicts: 0,
                Skipped: 0,
                Errors: [string.IsNullOrWhiteSpace(ex.ErrorCode) ? "MIGRATION_PACKAGE_INVALID" : ex.ErrorCode]);
        }
    }

    // ─── 导入 ───

    public async Task<ImportResult> ImportAsync(ImportRequest request, Stream package, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(package);

        var actorUid = await EnsurePermissionAsync(AuthCenterPermissionNames.MigrationImport, ct).ConfigureAwait(false);
        var migration = EnsureMigrationReady();
        if (!Enum.IsDefined(request.Policy))
            throw new DomainException("迁移导入冲突策略非法") { ErrorCode = "MIGRATION_PACKAGE_INVALID" };
        await EnforceRateLimitAsync("import", actorUid, migration.ImportPerHourPerActor).ConfigureAwait(false);

        var auditWriter = ResolveBusinessAuditWriter();
        if (auditWriter is null)
            throw AuditUnavailable();

        var maxBytes = Math.Max(1, migration.MaxBundleBytes);
        await using var prepared = await PreparePackageAsync(package, maxBytes, ct).ConfigureAwait(false);

        // ① 整包级前置校验（任何写入之前）：header/schema/逐行解密/footer 计数+sha/哈希白名单/uid 字符集
        var summary = await ScanPackageAsync(prepared, migration, maxBytes, null, ct).ConfigureAwait(false);

        // ② issuer 比对（规范化末尾斜杠；本地 issuer 为空按不一致处理）
        var issuerMismatch = summary.IssuerMismatch;
        if (issuerMismatch && !request.AllowIssuerMismatch)
            throw new DomainException("迁移包 issuer 与本实例不一致（AllowIssuerMismatch=false 拒绝）")
            {
                ErrorCode = "MIGRATION_ISSUER_MISMATCH",
            };
        if (issuerMismatch)
        {
            _logger?.LogWarning(
                "迁移导入：包 issuer（{PackageIssuer}）与本实例不一致——AllowIssuerMismatch=true 继续",
                summary.Issuer);
        }

        // ③ Fail 策略预检冲突（整体中止零写入）
        if (request.Policy == ImportConflictPolicy.Fail)
        {
            await ScanPackageAsync(prepared, migration, maxBytes, async (account, token) =>
            {
                var phone = account.Factors?.FirstOrDefault(f => f.Type == (int)AuthFactorTypes.Sms)?.Identifier;
                var info = new PreviewAccountInfo(account.Uid, phone, NormalizeExternalId(account.ScimExternalId));
                var conflict = await HasConflictAsync(info, token).ConfigureAwait(false);
                if (conflict is not null)
                    throw new DomainException($"迁移导入冲突（policy=Fail）：{conflict}") { ErrorCode = "MIGRATION_CONFLICT" };
            }, ct).ConfigureAwait(false);
        }

        // ④ 审计 fail-closed：预检通过后、逐账号写库之前写 1 条汇总业务审计（失败即整包零写入）
        var preEntry = new BusinessAuditEntry(
            Actor: AuditActor.User(actorUid),
            Target: new AuditTarget("AuthCenter.Migration", "import"),
            ActionType: AuditActionType.Created,
            ExecutionTime: DateTimeOffset.UtcNow,
            Summary: $"policy={request.Policy};forceChangePassword={request.ForceChangePassword};issuerMismatch={issuerMismatch};accounts={summary.TotalAccounts};bundleSha256={summary.BundleSha256}",
            Attributes: new Dictionary<string, object?>
            {
                ["policy"] = request.Policy.ToString(),
                ["forceChangePassword"] = request.ForceChangePassword,
                ["issuerMismatch"] = issuerMismatch,
                ["accounts"] = summary.TotalAccounts,
                ["bundleSha256"] = summary.BundleSha256,
            });
        try
        {
            await auditWriter.SaveStrictAsync(preEntry, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw AuditUnavailable(ex);
        }

        // ⑤ 逐账号导入（每个 account 独立 UoW；失败回滚该条 + 记入 Items，不中断整包）
        var items = new List<ImportItemResult>();
        var imported = 0;
        var skipped = 0;
        var failed = 0;
        try
        {
            await ScanPackageAsync(prepared, migration, maxBytes, async (account, token) =>
            {
                var item = await ImportAccountAsync(account, request, actorUid, token).ConfigureAwait(false);
                items.Add(item);
                switch (item.Outcome)
                {
                    case "Imported": imported++; break;
                    case "Skipped": skipped++; break;
                    default: failed++; break;
                }
            }, ct).ConfigureAwait(false);
        }
        catch (DomainException)
        {
            // 第二遍扫描的整包级异常（不应发生——已预检通过）；保持 fail-closed 向上抛出
            throw;
        }

        var postEntry = new BusinessAuditEntry(
            Actor: AuditActor.User(actorUid),
            Target: new AuditTarget("AuthCenter.Migration", "import"),
            ActionType: AuditActionType.Created,
            ExecutionTime: DateTimeOffset.UtcNow,
            Summary: $"imported={imported};skipped={skipped};failed={failed};issuerMismatch={issuerMismatch};bundleSha256={summary.BundleSha256}",
            Attributes: new Dictionary<string, object?>
            {
                ["imported"] = imported,
                ["skipped"] = skipped,
                ["failed"] = failed,
                ["issuerMismatch"] = issuerMismatch,
                ["bundleSha256"] = summary.BundleSha256,
            });
        List<string>? postErrors = null;
        try
        {
            await auditWriter.SaveStrictAsync(postEntry, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // P1-2 定稿（评审条件）：pre 审计失败 = 零写入 fail-closed；post 阶段账号已按条 commit，
            // 事实优先可观测——记 Error + 返回 ImportResult（Errors 含 MIGRATION_POST_AUDIT_FAILED），不抛 500 掩盖结果。
            _logger?.LogError(ex,
                "迁移导入 post 业务审计失败——账号导入事实已生效（imported={Imported}, skipped={Skipped}, failed={Failed}）；返回结果并标记 MIGRATION_POST_AUDIT_FAILED",
                imported, skipped, failed);
            postErrors = ["MIGRATION_POST_AUDIT_FAILED"];
        }

        var result = new ImportResult(imported, skipped, failed, issuerMismatch, items, postErrors);

        await WriteSecurityLogAsync(
            SecurityLogEventTypes.MigrationImport,
            actorUid,
            $"operation=import;imported={imported};skipped={skipped};failed={failed};issuerMismatch={issuerMismatch};bundleSha256={summary.BundleSha256}",
            SecurityLogEventTypes.ResultSuccess,
            ct).ConfigureAwait(false);
        return result;
    }

    // ─── 权限 / 开关 / 限流 / 审计可用性 ───

    private async Task<string> EnsurePermissionAsync(string permission, CancellationToken ct)
    {
        var actorUid = User.UserId;
        if (string.IsNullOrWhiteSpace(actorUid))
            throw new DomainException("迁移操作须在已认证用户帧内执行（User.UserId 为空）")
            {
                ErrorCode = DomainException.ErrorCodes.AuthRequired,
            };

        IPermissionChecker checker;
        try
        {
            checker = User.Use<IPermissionChecker>();
        }
        catch (Exception ex) when (ex is DomainGuardException or InvalidOperationException)
        {
            throw new DomainException("认证中心迁移权限未启用（Permissions 未装配 / IPermissionChecker 不可用），fail-closed 拒绝")
            {
                ErrorCode = DomainException.ErrorCodes.Forbidden,
            };
        }

        bool granted;
        try
        {
            granted = await checker.IsGrantedAsync(permission).ConfigureAwait(false);
        }
        catch (DomainException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new DomainException($"权限判定异常（{ex.GetType().Name}），fail-closed 拒绝")
            {
                ErrorCode = DomainException.ErrorCodes.Forbidden,
            };
        }

        if (!granted)
            throw new DomainException($"未获得所需权限（All 策略）: {permission}")
            {
                ErrorCode = DomainException.ErrorCodes.Forbidden,
            };
        return actorUid!;
    }

    private MigrationOptions EnsureMigrationReady()
    {
        var migration = _authOptions.Value.Migration ?? new MigrationOptions();
        if (!migration.Enabled)
            throw new DomainException("账号迁移领域能力未启用（AuthCenterOptions.Migration.Enabled=false）")
            {
                ErrorCode = "MIGRATION_DISABLED",
            };
        if (string.IsNullOrWhiteSpace(migration.BundlePassphrase)
            || migration.KdfIterations < MinKdfIterations
            || migration.MaxBundleBytes < 1)
            throw new DomainException("账号迁移配置不完整（BundlePassphrase/KdfIterations/MaxBundleBytes 非法）")
            {
                ErrorCode = "MIGRATION_NOT_CONFIGURED",
            };
        return migration;
    }

    private async Task EnforceRateLimitAsync(string operation, string actorUid, int maxPerWindow)
    {
        var key = $"migration:{operation}:{actorUid}";
        if (!_rateLimit.TryAcquire(key, Math.Max(1, maxPerWindow), RateLimitWindow, out _))
        {
            throw new RateLimitedException(
                RetryAfterSeconds.From(_rateLimit.GetRetryAfter(key, RateLimitWindow)), key);
        }
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private IBusinessAuditWriter? ResolveBusinessAuditWriter()
    {
        if (_serviceProvider is not null)
        {
            var fromContainer = _serviceProvider.GetService(typeof(IBusinessAuditWriter)) as IBusinessAuditWriter;
            if (fromContainer is not null)
                return fromContainer;
        }
        return User.GetOptionalService<IBusinessAuditWriter>();
    }

    private static DomainException AuditUnavailable(Exception? inner = null)
        => new(
            "账号迁移业务事实审计写入器不可用（须装配 AuditLogging 的 IBusinessAuditWriter；审计留痕失败即中止）",
            "MIGRATION_AUDIT_UNAVAILABLE",
            inner);

    private async Task WriteSecurityLogAsync(string eventType, string userName, string detail, string result, CancellationToken ct)
    {
        try
        {
            var sink = User.Use<ISecurityLogSink>();
            await sink.SaveAsync(new SecurityLogEntry(
                EventType: eventType,
                EventCategory: SecurityLogEventTypes.CategoryAuthentication,
                UserName: userName,
                UserId: null,
                IpAddress: null,
                UserAgent: null,
                Result: result,
                Detail: detail,
                CorrelationId: null), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "迁移安全审计写入失败——best-effort 降级（EventType={EventType}）", eventType);
        }
    }

    // ─── 单账号导入 ───

    private async Task<ImportItemResult> ImportAccountAsync(
        MigrationPackageAccount account, ImportRequest request, string actorUid, CancellationToken ct)
    {
        var uid = account.Uid;
        var existing = await Accounts.GetByUIdAsync(uid, ct).ConfigureAwait(false);
        var phone = account.Factors?.FirstOrDefault(f => f.Type == (int)AuthFactorTypes.Sms)?.Identifier;
        var externalId = NormalizeExternalId(account.ScimExternalId);

        var phoneConflict = false;
        var phoneInvalid = false;
        if (!string.IsNullOrWhiteSpace(phone))
        {
            try
            {
                var boundPhone = await Factors.GetByPhoneAsync(phone, ct).ConfigureAwait(false);
                phoneConflict = boundPhone is not null && !string.Equals(boundPhone.UId, uid, StringComparison.Ordinal);
            }
            catch (Exception ex) when (ex is ArgumentException or System.Security.Authentication.AuthenticationException)
            {
                phoneInvalid = true;
            }
        }
        if (phoneInvalid)
            return new ImportItemResult(uid, "Failed", "PHONE_INVALID");

        var externalTaken = externalId is not null
            && await Profiles.IsScimExternalIdTakenAsync(externalId, uid, ct).ConfigureAwait(false);

        switch (request.Policy)
        {
            case ImportConflictPolicy.Skip:
                if (existing is not null) return new ImportItemResult(uid, "Skipped", "ACCOUNT_EXISTS");
                if (phoneConflict) return new ImportItemResult(uid, "Skipped", "PHONE_ALREADY_BOUND");
                if (externalTaken) return new ImportItemResult(uid, "Skipped", "EXTERNAL_ID_ALREADY_USED");
                break;
            case ImportConflictPolicy.Overwrite:
                if (phoneConflict) return new ImportItemResult(uid, "Skipped", "PHONE_ALREADY_BOUND");
                if (externalTaken) return new ImportItemResult(uid, "Skipped", "EXTERNAL_ID_ALREADY_USED");
                break;
            case ImportConflictPolicy.Fail:
                if (existing is not null) return new ImportItemResult(uid, "Failed", "ACCOUNT_EXISTS");
                if (phoneConflict) return new ImportItemResult(uid, "Failed", "PHONE_ALREADY_BOUND");
                if (externalTaken) return new ImportItemResult(uid, "Failed", "EXTERNAL_ID_ALREADY_USED");
                break;
        }

        var transactionManager = User.GetOptionalService<ITransactionManager>();
        using var scope = transactionManager is null ? null : await transactionManager.BeginAsync(ct: ct).ConfigureAwait(false);
        try
        {
            await ImportAccountCoreAsync(account, existing, request, actorUid, ct).ConfigureAwait(false);
            if (scope is not null) await scope.CommitAsync(ct).ConfigureAwait(false);
            return new ImportItemResult(uid, "Imported", null);
        }
        catch (OperationCanceledException)
        {
            if (scope is not null) await scope.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            if (scope is not null) await scope.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            return new ImportItemResult(uid, "Failed", SafeReasonCode(ex));
        }
    }

    private async Task ImportAccountCoreAsync(
        MigrationPackageAccount account,
        AuthAccountEntity? existing,
        ImportRequest request,
        string actorUid,
        CancellationToken ct)
    {
        var uid = account.Uid;
        var isEnabled = account.IsEnabled ?? true;
        var now = DateTime.UtcNow;

        if (existing is null)
        {
            await Accounts.CreateAsync(new AuthAccountEntity
            {
                UId = uid,
                IsEnabled = isEnabled,
                TokenVersion = 0,
                CreateTime = now,
                UpdateTime = now,
            }, ct).ConfigureAwait(false);
        }
        else if (existing.IsEnabled != isEnabled)
        {
            existing.IsEnabled = isEnabled;
            existing.UpdateTime = now;
            await Accounts.UpdateAsync(existing, ct).ConfigureAwait(false);
            if (!isEnabled)
                await Tokens.RevokeAllForUserAsync(uid, "migration-deactivate", ct).ConfigureAwait(false);
        }

        var externalId = NormalizeExternalId(account.ScimExternalId);
        if (account.Profile is not null || externalId is not null)
        {
            var profileEntity = new UserProfileEntity
            {
                UId = uid,
                Nickname = account.Profile?.Nickname,
                Avatar = account.Profile?.Avatar,
                Birthday = account.Profile?.Birthday,
                Gender = account.Profile?.Gender,
                Email = account.Profile?.Email,
                ProfileSource = account.Profile?.ProfileSource,
                LastProfileSourceAt = account.Profile?.LastProfileSourceAt,
                ScimExternalId = externalId,
            };
            await Profiles.SaveMigrationProfileAsync(profileEntity, ct).ConfigureAwait(false);
        }

        var packageNonPassword = account.Factors is null
            ? new List<MigrationPackageFactor>()
            : account.Factors.Where(f => f.Type != (int)AuthFactorTypes.Password).ToList();
        var packageKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var factor in packageNonPassword)
        {
            try
            {
                var bound = await Factors.BindAsync(
                    uid, (AuthFactorTypes)factor.Type, factor.Identifier, null, factor.MustChange,
                    AuthFactorSources.Migration, ct).ConfigureAwait(false);
                packageKeys.Add($"{bound.FactorType}|{bound.Identifier}");
                if (factor.VerifiedAt.HasValue)
                {
                    try { await Factors.VerifyAsync(uid, bound.Id, ct).ConfigureAwait(false); }
                    catch (System.Security.Authentication.AuthenticationException) { /* 验证时间元数据仅尽力恢复 */ }
                }
            }
            catch (System.Security.Authentication.AuthenticationException ex) when (ex.Message == IAuthFactorService.FACTOR_ALREADY_BOUND)
            {
                throw new DomainException("迁移导入因素冲突：标识已绑定其他账号") { ErrorCode = "FACTOR_ALREADY_BOUND" };
            }
            catch (System.Security.Authentication.AuthenticationException ex) when (ex.Message == IAuthFactorService.IDENTIFIER_TOO_LONG)
            {
                throw new DomainException("迁移导入因素标识超长") { ErrorCode = "IDENTIFIER_TOO_LONG" };
            }
        }

        var passwordFactor = account.Factors?.FirstOrDefault(f =>
            f.Type == (int)AuthFactorTypes.Password
            && f.Iterations.HasValue
            && !string.IsNullOrEmpty(f.Salt)
            && !string.IsNullOrEmpty(f.Hash));
        if (passwordFactor is not null)
        {
            IAccountCredentialService credentialService;
            try
            {
                credentialService = User.Use<IAccountCredentialService>();
            }
            catch (Exception ex) when (ex is DomainGuardException or InvalidOperationException)
            {
                throw new DomainException("凭据写核 IAccountCredentialService 未装配")
                {
                    ErrorCode = "MIGRATION_CREDENTIAL_SERVICE_UNAVAILABLE",
                };
            }

            var assembled = $"{passwordFactor.Iterations!.Value}.{passwordFactor.Salt}.{passwordFactor.Hash}";
            var mustChange = request.ForceChangePassword || passwordFactor.MustChange;
            var restored = await credentialService.RestorePasswordHashAsync(
                new RestorePasswordHashRequest(uid, assembled, mustChange, AuthFactorSources.Migration, actorUid),
                ct).ConfigureAwait(false);
            if (!restored.Succeeded)
            {
                throw new DomainException($"迁移导入口令哈希恢复失败：{restored.FailureCode}")
                {
                    ErrorCode = string.IsNullOrWhiteSpace(restored.FailureCode) ? "MIGRATION_HASH_INVALID" : restored.FailureCode,
                };
            }
        }

        if (existing is not null)
        {
            var existingFactors = await Factors.ListByUIdAsync(uid, ct).ConfigureAwait(false);
            foreach (var factor in existingFactors)
            {
                if (factor.FactorType == (int)AuthFactorTypes.Password) continue;
                if (packageKeys.Contains($"{factor.FactorType}|{factor.Identifier}")) continue;
                try
                {
                    await Factors.UnbindAsync(uid, factor.Id, null, ct).ConfigureAwait(false);
                }
                catch (System.Security.Authentication.AuthenticationException ex) when (ex.Message == IAuthFactorService.LAST_FACTOR_CANNOT_UNBIND)
                {
                    throw new DomainException("迁移覆盖无法移除最后登录凭据") { ErrorCode = "LAST_FACTOR_CANNOT_UNBIND" };
                }
            }
        }

        if (account.PlatformMaps is { Count: > 0 })
        {
            foreach (var map in account.PlatformMaps)
            {
                if (string.IsNullOrWhiteSpace(map.BusinessAppId) || string.IsNullOrWhiteSpace(map.BusinessLocalId))
                    continue;
                var exists = await PlatformMaps.EntityGetAsync(
                    m => m.PlatformAccountId == uid
                         && m.BusinessAppId == map.BusinessAppId
                         && m.BusinessLocalId == map.BusinessLocalId, ct).ConfigureAwait(false);
                if (exists is not null) continue;
                try
                {
                    await PlatformMaps.EntityCreateAsync(new PlatformAccountMapEntity
                    {
                        PlatformAccountId = uid,
                        BusinessAppId = map.BusinessAppId,
                        BusinessLocalId = map.BusinessLocalId,
                        CreateTime = now,
                        UpdateTime = now,
                    }, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (OAuthStoreMapping.IsUniqueConstraintViolation(ex))
                {
                    // 并发/重复导入：唯一索引兜底视为已存在
                }
            }
        }
    }

    private static string SafeReasonCode(Exception ex)
    {
        if (ex is DomainException de && !string.IsNullOrWhiteSpace(de.ErrorCode)
            && !string.Equals(de.ErrorCode, DomainException.ErrorCodes.DomainError, StringComparison.Ordinal))
            return de.ErrorCode;
        if (ex is System.Security.Authentication.AuthenticationException ae
            && ae.Message is IAuthFactorService.FACTOR_ALREADY_BOUND
                or IAuthFactorService.LAST_FACTOR_CANNOT_UNBIND
                or IAuthFactorService.IDENTIFIER_TOO_LONG)
            return ae.Message;
        return "IMPORT_FAILED";
    }

    // ─── 冲突判定（预览/Fail 预检） ───

    private async Task<string?> HasConflictAsync(PreviewAccountInfo record, CancellationToken ct)
    {
        if (await Accounts.GetByUIdAsync(record.Uid, ct).ConfigureAwait(false) is not null)
            return "ACCOUNT_EXISTS";
        if (record.Phone is not null)
        {
            try
            {
                var bound = await Factors.GetByPhoneAsync(record.Phone, ct).ConfigureAwait(false);
                if (bound is not null && !string.Equals(bound.UId, record.Uid, StringComparison.Ordinal))
                    return "PHONE_ALREADY_BOUND";
            }
            catch (Exception ex) when (ex is ArgumentException or System.Security.Authentication.AuthenticationException)
            {
                // 非法手机号在逐账号导入时按 PHONE_INVALID 失败处理（不阻断预检）
            }
        }
        if (record.ExternalId is not null
            && await Profiles.IsScimExternalIdTakenAsync(record.ExternalId, record.Uid, ct).ConfigureAwait(false))
            return "EXTERNAL_ID_ALREADY_USED";
        return null;
    }

    // ─── 包扫描/解密（header + 逐行记录 + footer 完整性） ───

    private async Task<PackageSummary> ScanPackageAsync(
        PreparedPackage package,
        MigrationOptions migration,
        int maxBytes,
        Func<MigrationPackageAccount, CancellationToken, Task>? onAccount,
        CancellationToken ct)
    {
        package.Reset();
        using var bounded = new BoundedReadStream(package.Stream, maxBytes);
        using var reader = new StreamReader(bounded, StrictUtf8, detectEncodingFromByteOrderMarks: false, bufferSize: 64 * 1024, leaveOpen: true);

        string? headerLine;
        try
        {
            headerLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
        }
        catch (DecoderFallbackException)
        {
            throw PackageInvalid("header is not valid UTF-8");
        }
        if (string.IsNullOrWhiteSpace(headerLine))
            throw PackageInvalid("header line is missing");
        if (headerLine.Length > 64 * 1024)
            throw PackageInvalid("header line is too large");

        MigrationPackageHeader? header;
        try
        {
            header = JsonSerializer.Deserialize<MigrationPackageHeader>(headerLine, JsonOpts);
        }
        catch (JsonException)
        {
            throw PackageInvalid("header is not valid JSON");
        }
        if (header is null || !string.Equals(header.Kind, KindHeader, StringComparison.Ordinal))
            throw PackageInvalid("header kind is invalid");
        if (!string.Equals(header.SchemaVersion, SupportedSchemaVersion, StringComparison.Ordinal))
            throw new DomainException($"不支持的迁移包 schemaVersion：{header.SchemaVersion ?? "<null>"}")
            {
                ErrorCode = "MIGRATION_SCHEMA_VERSION_UNSUPPORTED",
            };
        var encryption = header.Encryption;
        if (encryption is null
            || !string.Equals(encryption.Alg, AlgA256Gcm, StringComparison.Ordinal)
            || !string.Equals(encryption.Kdf, KdfPbkdf2Sha256, StringComparison.Ordinal)
            || encryption.Iterations < MinKdfIterations
            || encryption.Iterations > MaxKdfIterations)
            throw PackageInvalid("header encryption is invalid");
        byte[] salt;
        try
        {
            salt = Convert.FromBase64String(encryption.Salt ?? string.Empty);
        }
        catch (FormatException)
        {
            throw PackageInvalid("header encryption salt is invalid");
        }
        if (salt.Length != SaltBytes)
            throw PackageInvalid("header encryption salt length is invalid");

        var key = DeriveKey(migration.BundlePassphrase, salt, encryption.Iterations);
        using var contentSha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var packageSha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        packageSha.AppendData(Encoding.UTF8.GetBytes(headerLine));
        packageSha.AppendData(new byte[] { (byte)'\n' });

        var recordIndex = 0;
        var accountCount = 0;
        var footerSeen = false;
        string? footerSha = null;
        int? footerRecords = null;

        while (true)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            }
            catch (DecoderFallbackException)
            {
                throw PackageInvalid("package line is not valid UTF-8");
            }
            if (line is null) break;
            if (line.Length == 0)
                throw PackageInvalid("blank line is not allowed");
            if (footerSeen)
                throw FooterMismatch("unexpected content after footer");

            recordIndex++;
            packageSha.AppendData(Encoding.UTF8.GetBytes(line));
            packageSha.AppendData(new byte[] { (byte)'\n' });

            byte[] blob;
            try
            {
                blob = Convert.FromBase64String(line);
            }
            catch (FormatException)
            {
                throw PackageInvalid($"record line {recordIndex} is not valid base64");
            }
            if (blob.Length < NonceBytes + TagBytes)
                throw PackageInvalid($"record line {recordIndex} is too short");

            var accountPlain = TryDecrypt(key, recordIndex, KindAccount, blob);
            if (accountPlain is not null)
            {
                MigrationPackageAccount? account;
                try
                {
                    account = JsonSerializer.Deserialize<MigrationPackageAccount>(accountPlain, JsonOpts);
                }
                catch (JsonException)
                {
                    throw PackageInvalid($"account record line {recordIndex} is not valid JSON");
                }
                if (account is null || !string.Equals(account.Kind, KindAccount, StringComparison.Ordinal))
                    throw PackageInvalid($"account record line {recordIndex} kind is invalid");
                ValidateAccountRecord(account, recordIndex);
                contentSha.AppendData(Encoding.UTF8.GetBytes(line));
                accountCount++;
                if (onAccount is not null)
                    await onAccount(account, ct).ConfigureAwait(false);
                continue;
            }

            var footerPlain = TryDecrypt(key, recordIndex, KindFooter, blob);
            if (footerPlain is not null)
            {
                MigrationPackageFooter? footer;
                try
                {
                    footer = JsonSerializer.Deserialize<MigrationPackageFooter>(footerPlain, JsonOpts);
                }
                catch (JsonException)
                {
                    throw PackageInvalid("footer is not valid JSON");
                }
                if (footer is null || !string.Equals(footer.Kind, KindFooter, StringComparison.Ordinal))
                    throw PackageInvalid("footer kind is invalid");
                footerRecords = footer.Records;
                footerSha = footer.Sha256;
                if (footer.Accounts != accountCount)
                    throw FooterMismatch("footer accounts count mismatch");
                footerSeen = true;
                continue;
            }

            // 双边解密均失败：口令错误 / 篡改 / 重排 / 删行
            throw PackageInvalid($"record line {recordIndex} authentication failed");
        }

        if (!footerSeen)
            throw FooterMismatch("footer is missing");
        var expectedSha = Convert.ToHexString(contentSha.GetCurrentHash()).ToLowerInvariant();
        if (!string.Equals(footerSha, expectedSha, StringComparison.OrdinalIgnoreCase))
            throw FooterMismatch("footer sha256 mismatch");
        if (footerRecords != accountCount)
            throw FooterMismatch("footer records count mismatch");

        var localIssuer = _authOptions.Value.Issuer ?? string.Empty;
        var packageIssuer = header.Issuer ?? string.Empty;
        var issuerMismatch = string.IsNullOrWhiteSpace(localIssuer)
            || !string.Equals(NormalizeIssuer(localIssuer), NormalizeIssuer(packageIssuer), StringComparison.Ordinal);

        return new PackageSummary(
            header.SchemaVersion!,
            packageIssuer,
            issuerMismatch,
            accountCount,
            Convert.ToHexString(packageSha.GetCurrentHash()).ToLowerInvariant());
    }

    private static void ValidateAccountRecord(MigrationPackageAccount account, int lineIndex)
    {
        if (!account.IsEnabled.HasValue)
            throw PackageInvalid($"account line {lineIndex} is missing isEnabled");
        var uid = account.Uid;
        if (string.IsNullOrWhiteSpace(uid) || uid.Length > MaxUidLength || !IsValidUid(uid))
            throw PackageInvalid($"account line {lineIndex} uid is invalid");
        if (account.ScimExternalId is { Length: > MaxExternalIdLength })
            throw PackageInvalid($"account line {lineIndex} externalId is too long");
        if (account.Profile is not null)
        {
            if (account.Profile.Nickname is { Length: > MaxNicknameLength }
                || account.Profile.Avatar is { Length: > MaxAvatarLength }
                || account.Profile.Gender is { Length: > MaxGenderLength }
                || account.Profile.Email is { Length: > MaxEmailLength })
                throw PackageInvalid($"account line {lineIndex} profile field is too long");
        }
        if (account.Factors is not null)
        {
            foreach (var factor in account.Factors)
            {
                if (factor is null)
                    throw PackageInvalid($"account line {lineIndex} factor is null");
                if (factor.Type is < 1 or > 6)
                    throw PackageInvalid($"account line {lineIndex} factor type is invalid");
                if (string.IsNullOrWhiteSpace(factor.Identifier) || factor.Identifier.Length > MaxIdentifierLength)
                    throw PackageInvalid($"account line {lineIndex} factor identifier is invalid");

                var hasHashFields = factor.HashFormat is not null || factor.Iterations.HasValue
                    || factor.Salt is not null || factor.Hash is not null;
                if (!hasHashFields) continue;
                if (factor.Type != (int)AuthFactorTypes.Password)
                    throw HashInvalid($"line={lineIndex};reason=hash-on-non-password");
                ValidateHashWhitelist(factor, lineIndex);
            }
        }
        if (account.PlatformMaps is not null)
        {
            foreach (var map in account.PlatformMaps)
            {
                if (map is null || string.IsNullOrWhiteSpace(map.BusinessAppId) || map.BusinessAppId.Length > 64
                    || string.IsNullOrWhiteSpace(map.BusinessLocalId) || map.BusinessLocalId.Length > 128)
                    throw PackageInvalid($"account line {lineIndex} platform map is invalid");
            }
        }
    }

    private static void ValidateHashWhitelist(MigrationPackageFactor factor, int lineIndex)
    {
        if (!string.Equals(factor.HashFormat, HashFormatPbkdf2, StringComparison.Ordinal))
            throw HashInvalid($"line={lineIndex};reason=unsupported-algorithm");
        if (factor.Iterations is null || factor.Iterations < MinHashIterations || factor.Iterations > MaxHashIterations)
            throw HashInvalid($"line={lineIndex};reason=iterations-out-of-range");
        byte[] salt;
        try
        {
            salt = Convert.FromBase64String(factor.Salt ?? string.Empty);
        }
        catch (FormatException)
        {
            throw HashInvalid($"line={lineIndex};reason=salt-not-base64");
        }
        if (salt.Length is not (16 or 32))
            throw HashInvalid($"line={lineIndex};reason=salt-length-invalid");
        byte[] hash;
        try
        {
            hash = Convert.FromBase64String(factor.Hash ?? string.Empty);
        }
        catch (FormatException)
        {
            throw HashInvalid($"line={lineIndex};reason=hash-not-base64");
        }
        if (hash.Length != 32)
            throw HashInvalid($"line={lineIndex};reason=hash-length-invalid");
    }

    private static bool IsValidUid(string uid)
    {
        if (string.IsNullOrEmpty(uid) || uid.Length > MaxUidLength) return false;
        if (uid.Any(char.IsWhiteSpace) || uid.Any(char.IsControl)) return false;
        foreach (var ch in uid)
        {
            var ok = (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9')
                || ch is '.' or '_' or '-' or '@' or '+';
            if (!ok) return false;
        }
        return true;
    }

    private static string NormalizeExternalId(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NormalizeIssuer(string value) => value.Trim().TrimEnd('/');

    private static DomainException PackageInvalid(string detail)
        => new($"迁移包非法：{detail}") { ErrorCode = "MIGRATION_PACKAGE_INVALID" };

    private static DomainException HashInvalid(string detail)
        => new($"迁移包哈希不符合白名单（PBKDF2-SHA256；{detail}）") { ErrorCode = "MIGRATION_HASH_INVALID" };

    private static DomainException FooterMismatch(string detail)
        => new($"迁移包 footer/完整性校验失败：{detail}") { ErrorCode = "MIGRATION_FOOTER_MISMATCH" };

    private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations)
        => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, iterations, HashAlgorithmName.SHA256, KeyBytes);

    private static string EncryptRecord(byte[] key, int recordIndex, string kind, byte[] plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagBytes];
        var aad = Encoding.UTF8.GetBytes($"{SupportedSchemaVersion}|{recordIndex}|{kind}");
        using (var aes = new AesGcm(key, TagBytes))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
        }
        var output = new byte[NonceBytes + ciphertext.Length + TagBytes];
        Buffer.BlockCopy(nonce, 0, output, 0, NonceBytes);
        Buffer.BlockCopy(ciphertext, 0, output, NonceBytes, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, output, NonceBytes + ciphertext.Length, TagBytes);
        return Convert.ToBase64String(output);
    }

    private static byte[]? TryDecrypt(byte[] key, int recordIndex, string kind, byte[] blob)
    {
        if (blob.Length < NonceBytes + TagBytes)
            return null;
        var nonce = blob.AsSpan(0, NonceBytes);
        var ciphertext = blob.AsSpan(NonceBytes, blob.Length - NonceBytes - TagBytes);
        var tag = blob.AsSpan(blob.Length - TagBytes, TagBytes);
        var plaintext = new byte[ciphertext.Length];
        var aad = Encoding.UTF8.GetBytes($"{SupportedSchemaVersion}|{recordIndex}|{kind}");
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
            return plaintext;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static long WriteStagedLine(MemoryStream staging, long totalBytes, byte[] lineBytes, int maxBytes)
    {
        totalBytes += lineBytes.Length + 1;
        if (totalBytes > maxBytes)
            throw new MigrationBundleTooLargeException($"迁移包超过上限 MaxBundleBytes={maxBytes}");
        staging.Write(lineBytes, 0, lineBytes.Length);
        staging.WriteByte((byte)'\n');
        return totalBytes;
    }

    private bool TryUnprotectPasswordHash(string protectedBlob, out int iterations, out string saltB64, out string hashB64)
    {
        iterations = 0;
        saltB64 = string.Empty;
        hashB64 = string.Empty;
        try
        {
            var assembled = Encoding.UTF8.GetString(_credentialProtector.Unprotect(protectedBlob));
            var parts = assembled.Split('.', 3);
            if (parts.Length != 3) return false;
            if (!int.TryParse(parts[0], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out iterations)) return false;
            if (iterations < MinHashIterations || iterations > MaxHashIterations) return false;
            var salt = Convert.FromBase64String(parts[1]);
            if (salt.Length is not (16 or 32)) return false;
            var hash = Convert.FromBase64String(parts[2]);
            if (hash.Length != 32) return false;
            saltB64 = parts[1];
            hashB64 = parts[2];
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    private async Task<PreparedPackage> PreparePackageAsync(Stream package, int maxBytes, CancellationToken ct)
    {
        if (package.CanSeek)
        {
            var startPosition = package.Position;
            if (package.Length - startPosition > maxBytes)
                throw new MigrationBundleTooLargeException($"迁移包超过上限 MaxBundleBytes={maxBytes}");
            return new PreparedPackage(package, startPosition, ownsStream: false);
        }

        var buffered = new MemoryStream();
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await package.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                buffered.Dispose();
                throw new MigrationBundleTooLargeException($"迁移包超过上限 MaxBundleBytes={maxBytes}");
            }
            buffered.Write(buffer, 0, read);
        }
        buffered.Position = 0;
        return new PreparedPackage(buffered, 0, ownsStream: true);
    }

    private async Task<(string? SchemaVersion, string? Issuer)> TryReadHeaderInfoAsync(PreparedPackage package, CancellationToken ct)
    {
        try
        {
            package.Reset();
            using var bounded = new BoundedReadStream(package.Stream, int.MaxValue);
            using var reader = new StreamReader(bounded, StrictUtf8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            var headerLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(headerLine) || headerLine.Length > 64 * 1024)
                return (null, null);
            var header = JsonSerializer.Deserialize<MigrationPackageHeader>(headerLine, JsonOpts);
            return (header?.SchemaVersion, header?.Issuer);
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or FormatException)
        {
            return (null, null);
        }
    }

    // ─── 内部类型 ───

    private sealed class PreviewAccountInfo(string uid, string? phone, string? externalId)
    {
        public string Uid { get; } = uid;
        public string? Phone { get; } = phone;
        public string? ExternalId { get; } = externalId;
    }

    private sealed record PackageSummary(
        string SchemaVersion,
        string Issuer,
        bool IssuerMismatch,
        int TotalAccounts,
        string BundleSha256);

    private sealed class PreparedPackage(Stream stream, long startPosition, bool ownsStream) : IAsyncDisposable
    {
        public Stream Stream { get; } = stream;

        public void Reset() => Stream.Position = startPosition;

        public ValueTask DisposeAsync()
        {
            if (ownsStream)
                Stream.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>有界读流：累计从流读取的字节数，超过上限立即抛出 <see cref="MigrationBundleTooLargeException"/>（提前中断、不整包缓冲）。</summary>
    private sealed class BoundedReadStream(Stream inner, long maxBytes) : Stream
    {
        private long _totalRead;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            Advance(read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            Advance(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            Advance(read);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private void Advance(int read)
        {
            if (read <= 0) return;
            _totalRead += read;
            if (_totalRead > maxBytes)
                throw new MigrationBundleTooLargeException($"迁移包超过上限 MaxBundleBytes={maxBytes}");
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

// ─── 迁移包 DTO（JSONL 行；camelCase 序列化） ───

internal sealed class MigrationPackageHeader
{
    public string? Kind { get; set; }
    public string? SchemaVersion { get; set; }
    public string? Issuer { get; set; }
    public string? ExportedAt { get; set; }
    public string? ExportedBy { get; set; }
    public MigrationPackageCounts? Counts { get; set; }
    public MigrationPackageEncryption? Encryption { get; set; }
}

internal sealed class MigrationPackageCounts
{
    public int Accounts { get; set; }
}

internal sealed class MigrationPackageEncryption
{
    public string? Alg { get; set; }
    public string? Kdf { get; set; }
    public int Iterations { get; set; }
    public string? Salt { get; set; }
}

internal sealed class MigrationPackageFooter
{
    public string? Kind { get; set; }
    public int Records { get; set; }
    public int Accounts { get; set; }
    public string? Sha256 { get; set; }
}

internal sealed class MigrationPackageAccount
{
    public string? Kind { get; set; }
    public string Uid { get; set; } = string.Empty;
    public bool? IsEnabled { get; set; }
    public int TokenVersion { get; set; }
    public string? ScimExternalId { get; set; }
    public MigrationPackageProfile? Profile { get; set; }
    public List<MigrationPackageFactor>? Factors { get; set; }
    public List<MigrationPackagePlatformMap>? PlatformMaps { get; set; }
}

internal sealed class MigrationPackageProfile
{
    public string? Nickname { get; set; }
    public string? Avatar { get; set; }
    public DateTime? Birthday { get; set; }
    public string? Gender { get; set; }
    public string? Email { get; set; }
    public string? ProfileSource { get; set; }
    public DateTime? LastProfileSourceAt { get; set; }
}

internal sealed class MigrationPackageFactor
{
    public int Type { get; set; }
    public string Identifier { get; set; } = string.Empty;
    public int State { get; set; }
    public DateTime? BoundAt { get; set; }
    public DateTime? VerifiedAt { get; set; }
    public bool MustChange { get; set; }
    public string? HashFormat { get; set; }
    public int? Iterations { get; set; }
    public string? Salt { get; set; }
    public string? Hash { get; set; }
}

internal sealed class MigrationPackagePlatformMap
{
    public string BusinessAppId { get; set; } = string.Empty;
    public string BusinessLocalId { get; set; } = string.Empty;
}
