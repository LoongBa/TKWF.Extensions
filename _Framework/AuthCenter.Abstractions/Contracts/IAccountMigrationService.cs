using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 账号迁移领域门面（v0.27.0 WP-D §3.1）——导出加密 JSONL 包 / 预检 / 导入。
/// <para>定位：<b>进程内领域门面</b>（自动化场景由消费方在运维进程内 <c>User.Use&lt;IAccountMigrationService&gt;()</c> 直接调用）；
/// HTTP 暴露面是可选的 opt-in 管理面通道（<c>MigrationEndpointsEnabled</c>，默认 false），与本门面共享同一实现（无双源）。</para>
/// <para>安全门（每方法首行 fail-closed）：<see cref="ExportAsync"/> 需 <c>AuthCenter.Migration.Export</c>
/// （<see cref="AccountExportRequest.IncludePasswordHashes"/>=true 时需独立更高权限键 <c>AuthCenter.Migration.ExportCredentials</c>）；
/// <see cref="PreviewImportAsync"/>/<see cref="ImportAsync"/> 需 <c>AuthCenter.Migration.Import</c>；
/// 领域开关 <c>AuthCenterOptions.Migration.Enabled</c>=false 时进程内直调亦拒绝。</para>
/// <para>审计：业务事实审计经 <c>IBusinessAuditWriter.SaveStrictAsync</c>（迁移面缺失即 fail-closed，不写库）；
/// 安全审计经 <c>ISecurityLogSink</c>（<c>MigrationExport</c>/<c>MigrationImport</c>）。日志/审计只记包字节数、计数、包 sha256，
/// 不记口令/密钥/哈希。</para>
/// <para>密码写路径：导入恢复一律经 <see cref="IAccountCredentialService.RestorePasswordHashAsync"/>
/// （<c>Source = AuthFactorSources.Migration</c>），不得绕过单写核直写口令列。</para>
/// <para>注册：<c>AddConstructibleService&lt;IAccountMigrationService, AccountMigrationService&gt;()</c>（AuthCenter <c>Lifecycle</c> 能力组）。</para>
/// </summary>
public interface IAccountMigrationService : IDomainService
{
    /// <summary>导出加密 JSONL 包（第 1 行明文 header 无凭据；第 2..N 行逐行 AES-256-GCM 加密记录；末行加密 footer 含计数与 sha256）。</summary>
    Task ExportAsync(AccountExportRequest request, Stream destination, CancellationToken ct = default);

    /// <summary>预检导入包（只读，不写库；返回可导入结论、计数与不含凭据/哈希值的错误原因码）。</summary>
    Task<ImportPlan> PreviewImportAsync(Stream package, CancellationToken ct = default);

    /// <summary>导入包（整包级前置校验通过后按 <see cref="ImportRequest.Policy"/> 逐账号导入，每账号独立 UoW）。</summary>
    Task<ImportResult> ImportAsync(ImportRequest request, Stream package, CancellationToken ct = default);
}

/// <summary>导出请求（v0.27.0 WP-D §3.1——无 passphrase 字段，包加密口令只来自领域配置 <c>AuthCenterOptions.Migration.BundlePassphrase</c>）。</summary>
/// <param name="IncludePasswordHashes">是否导出可恢复口令哈希（默认 false；true 需独立更高权限键 <c>AuthCenter.Migration.ExportCredentials</c>）。</param>
/// <param name="IncludeProfile">是否导出用户档案（默认 true）。</param>
/// <param name="IncludePlatformMaps">是否导出平台账号映射（默认 false）。</param>
public sealed record AccountExportRequest(
    bool IncludePasswordHashes = false,
    bool IncludeProfile = true,
    bool IncludePlatformMaps = false);

/// <summary>导入请求。</summary>
/// <param name="Policy">冲突策略（默认跳过既有账号）。</param>
/// <param name="ForceChangePassword">导入账号是否标记首次登录强制改密（true 时由恢复原语递增 TokenVersion）。</param>
/// <param name="AllowIssuerMismatch">是否允许包 issuer 与本实例不一致（默认 false 拒绝；true 时记审计并继续）。</param>
public sealed record ImportRequest(
    ImportConflictPolicy Policy = ImportConflictPolicy.Skip,
    bool ForceChangePassword = false,
    bool AllowIssuerMismatch = false);

/// <summary>导入冲突策略。</summary>
public enum ImportConflictPolicy
{
    /// <summary>跳过既有账号（默认：不改既有数据，计入 Skipped）。</summary>
    Skip = 0,

    /// <summary>预检发现任一冲突即整体中止、零写入。</summary>
    Fail = 1,

    /// <summary>覆盖更新（仅更新启用态/档案/externalId、按包替换因素集；受权限键 + 审计 + 显式参数三重约束）。</summary>
    Overwrite = 2,
}

/// <summary>导入预检计划（只读结论）。</summary>
/// <param name="CanImport">是否可导入（false 时原因见 <paramref name="Errors"/>）。</param>
/// <param name="SchemaVersion">包 header 声明的 schemaVersion（仅支持 "1"）。</param>
/// <param name="Issuer">包 header 声明的 issuer。</param>
/// <param name="IssuerMismatch">包 issuer 与本实例是否不一致。</param>
/// <param name="TotalAccounts">包内账号记录总数。</param>
/// <param name="ToCreate">将新建的账号数。</param>
/// <param name="Conflicts">冲突账号数。</param>
/// <param name="Skipped">将跳过的账号数。</param>
/// <param name="Errors">错误列表（只放<b>不含凭据与哈希值</b>的可读原因码/条号）。</param>
public sealed record ImportPlan(
    bool CanImport,
    string SchemaVersion,
    string Issuer,
    bool IssuerMismatch,
    int TotalAccounts,
    int ToCreate,
    int Conflicts,
    int Skipped,
    IReadOnlyList<string> Errors);

/// <summary>导入结果。</summary>
/// <param name="Imported">成功导入账号数。</param>
/// <param name="Skipped">跳过账号数。</param>
/// <param name="Failed">失败账号数。</param>
/// <param name="IssuerMismatch">本次导入是否发生 issuer 不一致（已由 <see cref="ImportRequest.AllowIssuerMismatch"/> 放行并记审计）。</param>
/// <param name="Items">逐账号结果明细。</param>
/// <param name="Errors">非阻塞错误码（可选；当前仅 <c>MIGRATION_POST_AUDIT_FAILED</c>——post 汇总审计失败时账号导入事实已生效、须以 preview/结果对账；null 表示无）。</param>
public sealed record ImportResult(
    int Imported,
    int Skipped,
    int Failed,
    bool IssuerMismatch,
    IReadOnlyList<ImportItemResult> Items,
    IReadOnlyList<string>? Errors = null);

/// <summary>单账号导入结果。</summary>
/// <param name="Uid">账号 UId。</param>
/// <param name="Outcome">结果（<c>Imported</c> / <c>Skipped</c> / <c>Failed</c>）。</param>
/// <param name="ReasonCode">原因码（失败/跳过时的可读原因码；不含凭据/哈希；成功为 null）。</param>
public sealed record ImportItemResult(
    string Uid,
    string Outcome,
    string? ReasonCode);
