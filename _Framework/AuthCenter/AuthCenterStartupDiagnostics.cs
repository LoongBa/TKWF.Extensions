using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Utility.RateLimitChecks;

namespace TKWF.Ext.AuthCenter;

/// <summary>启动期配置诊断记录（<see cref="AuthCenterStartupDiagnostics"/> 的输出单元——确定性、可测试）。</summary>
/// <param name="Code">诊断码（<c>AC-DIAG-001</c>~<c>AC-DIAG-006</c>）。</param>
/// <param name="Severity">级别（<c>Error</c> → 启动 fail-fast；<c>Warning</c> → 日志告警不阻断）。</param>
/// <param name="Message">可操作中文消息（含配置项名与整改建议，不泄密）。</param>
internal sealed record AuthCenterStartupDiagnostic(string Code, LogLevel Severity, string Message);

/// <summary>
/// v0.25.0 WP-F 启动期配置诊断——纯领域层只读 <see cref="AuthCenterOptions"/>（<b>不读取</b>
/// <c>TKWF:AuthCenter:Web</c> 暴露面开关，P13 配置分层；校验开关不可配，始终按规则执行）。
/// <para>诊断规则 <c>AC-DIAG-001</c>~<c>AC-DIAG-006</c> 的唯一明细源（码/级别/触发条件/处置动作）是
/// <c>docs/AuthCenter/部署形态与接入方式-使用指南.md</c>「启动期诊断」小节；本类只承载判定逻辑与可操作中文消息。</para>
/// <para>接入：<c>AuthCenterExtensionInitializer.InitializeAsync</c> 在 <c>EnsureKeysLoaded()</c> 之前调用
/// <see cref="LogAndThrowIfErrors"/>——Error 项先记日志再抛 <see cref="InvalidOperationException"/>（fail-fast），
/// Warning 项仅记日志不阻断启动（既有消费方 Issuer 非 URL / 缺 Audience 只告警）。</para>
/// <para>边界：<c>CurrentKid</c> 不在 <c>SigningKeys</c> 中<b>不报错</b>（TokenService 既有合法行为——签发密钥自动补入验证集）；
/// <c>Issuer</c> 空白不重复报 <c>AC-DIAG-001</c>（由 <c>TokenService.LoadKeysCore</c> 既有 fail-fast 处理）；
/// 开发模式（<c>IsProduction=false</c>）仅 <c>AC-DIAG-003</c>/<c>AC-DIAG-004</c> 生效（重复/空 kid 恒为配置缺陷）。</para>
/// </summary>
internal static class AuthCenterStartupDiagnostics
{
    /// <summary>AC-DIAG-001：生产环境 <c>Issuer</c> 非绝对 http/https URL（Warning）。</summary>
    internal const string IssuerNotAbsoluteUrlCode = "AC-DIAG-001";

    /// <summary>AC-DIAG-002：生产环境 <c>Audience</c> 为空（Warning）。</summary>
    internal const string AudienceMissingCode = "AC-DIAG-002";

    /// <summary>AC-DIAG-003：<c>SigningKeys</c> 存在重复的非空 <c>Kid</c>（Error，启动 fail-fast）。</summary>
    internal const string DuplicateKidCode = "AC-DIAG-003";

    /// <summary>AC-DIAG-004：<c>SigningKeys</c> 存在空白 <c>Kid</c> 条目（Warning）。</summary>
    internal const string BlankKidCode = "AC-DIAG-004";

    /// <summary>AC-DIAG-005：生产环境频控为进程内 <c>MemoryRateLimitCheck</c>（Warning）。</summary>
    internal const string MemoryRateLimitInProductionCode = "AC-DIAG-005";

    /// <summary>AC-DIAG-006：生产环境 <c>RedirectUriWhitelist</c> 为空或 null（Warning）。</summary>
    internal const string RedirectUriWhitelistEmptyCode = "AC-DIAG-006";

    /// <summary>
    /// 收集启动期诊断（纯函数，测试可直调）。
    /// <para>规则判定：AC-DIAG-001/002/005/006 仅生产模式；AC-DIAG-003（Error）/AC-DIAG-004（Warning）所有模式生效。</para>
    /// </summary>
    /// <param name="options">认证中心领域配置（只读）。</param>
    /// <param name="isMemoryRateLimit">解析到的 <see cref="IRateLimitCheck"/> 是否为默认的 <see cref="MemoryRateLimitCheck"/>。</param>
    /// <returns>按规则顺序排列的诊断列表（无问题时为空列表）。</returns>
    internal static IReadOnlyList<AuthCenterStartupDiagnostic> Collect(AuthCenterOptions options, bool isMemoryRateLimit)
    {
        ArgumentNullException.ThrowIfNull(options);
        var diagnostics = new List<AuthCenterStartupDiagnostic>();

        // AC-DIAG-001：Issuer 空白由 TokenService.LoadKeysCore 既有 fail-fast 处理（生产抛 / 开发 Warning），此处不重复报
        if (options.IsProduction
            && !string.IsNullOrWhiteSpace(options.Issuer)
            && !IsAbsoluteHttpUrl(options.Issuer))
        {
            diagnostics.Add(new AuthCenterStartupDiagnostic(
                IssuerNotAbsoluteUrlCode,
                LogLevel.Warning,
                $"AC-DIAG-001：生产环境（IsProduction=true）AuthCenterOptions.Issuer 不是绝对 http/https URL（当前值：{options.Issuer}）"
                + "——对外 Discovery/JWKS 自动发现与资源服务器校验无法按 issuer 定位（AuthCenter 自验场景不受影响）；"
                + "请配置为对外基址形态，如 https://<host>/<path>（与宿主根协议端点 /auth 前缀一致）。"));
        }

        // AC-DIAG-002
        if (options.IsProduction && string.IsNullOrWhiteSpace(options.Audience))
        {
            diagnostics.Add(new AuthCenterStartupDiagnostic(
                AudienceMissingCode,
                LogLevel.Warning,
                "AC-DIAG-002：生产环境（IsProduction=true）AuthCenterOptions.Audience 为空——跨服务资源服务器接入将因缺 aud 拒收（missing_aud，401）；"
                + "AuthCenter 自验场景不受影响；请配置 Audience 值（资源服务器标识），并让业务资源服务器 Audiences 含同值。"));
        }

        // AC-DIAG-003（Error，所有模式生效）：重复的非空 Kid（Ordinal 比较）
        var duplicateKids = FindDuplicateKids(options.SigningKeys);
        if (duplicateKids.Count > 0)
        {
            diagnostics.Add(new AuthCenterStartupDiagnostic(
                DuplicateKidCode,
                LogLevel.Error,
                $"AC-DIAG-003：AuthCenterOptions.SigningKeys 存在重复 kid（{string.Join(", ", duplicateKids)}）"
                + "——重复 kid 的生效行为为后配置覆盖先配置，验证密钥集不可预期；"
                + "请修正 AuthCenterOptions.SigningKeys 使每个 kid 唯一（区分大小写 Ordinal 比较）。"));
        }

        // AC-DIAG-004（Warning，所有模式生效）：空白 Kid 条目
        var blankKidCount = CountBlankKids(options.SigningKeys);
        if (blankKidCount > 0)
        {
            diagnostics.Add(new AuthCenterStartupDiagnostic(
                BlankKidCode,
                LogLevel.Warning,
                $"AC-DIAG-004：AuthCenterOptions.SigningKeys 存在 {blankKidCount} 个空白 Kid 的条目——空白 kid 条目会被忽略（不进入验证密钥集）；"
                + "请移除这些条目或补齐 Kid。"));
        }

        // AC-DIAG-005：生产环境频控仍为进程内默认实现 → 多实例频控失效
        if (options.IsProduction && isMemoryRateLimit)
        {
            diagnostics.Add(new AuthCenterStartupDiagnostic(
                MemoryRateLimitInProductionCode,
                LogLevel.Warning,
                "AC-DIAG-005：生产环境（IsProduction=true）IRateLimitCheck 解析为进程内 MemoryRateLimitCheck——多实例部署时频控不跨实例（可被绕过）；"
                + "请显式注册 RateLimiting 扩展的 SQL 版：services.AddSingleton<IRateLimitCheck, SqlCountRateLimitCheck>()（独立计数表 TKWF_RateLimitCounter）。"));
        }

        // AC-DIAG-006：生产环境票据 redirect_uri 白名单为空
        if (options.IsProduction
            && (options.RedirectUriWhitelist is null || options.RedirectUriWhitelist.Length == 0))
        {
            diagnostics.Add(new AuthCenterStartupDiagnostic(
                RedirectUriWhitelistEmptyCode,
                LogLevel.Warning,
                "AC-DIAG-006：生产环境（IsProduction=true）AuthCenterOptions.RedirectUriWhitelist 为空——票据相关端点运行时将拒绝所有 redirect_uri"
                + "（TICKET_REDIRECT_URI_NOT_ALLOWED 语义）；请按实际客户端回调地址配置白名单，或确认不使用票据流。"));
        }

        return diagnostics;
    }

    /// <summary>
    /// 输出诊断日志并在存在 <see cref="LogLevel.Error"/> 诊断时 fail-fast。
    /// <para>先逐条记日志（Error→LogError / Warning→LogWarning），再抛出 <see cref="InvalidOperationException"/>
    /// （消息包含全部 Error 诊断消息）。Warning 项不阻断启动。</para>
    /// </summary>
    /// <param name="logger">启动诊断日志器（<c>AuthCenter.Startup</c> 类别；未注册日志时传 <c>NullLogger.Instance</c>）。</param>
    /// <param name="options">认证中心领域配置（只读）。</param>
    /// <param name="isMemoryRateLimit">解析到的 <see cref="IRateLimitCheck"/> 是否为默认 <see cref="MemoryRateLimitCheck"/>。</param>
    /// <exception cref="InvalidOperationException">存在 Error 级诊断（配置缺陷 fail-fast）。</exception>
    internal static void LogAndThrowIfErrors(ILogger logger, AuthCenterOptions options, bool isMemoryRateLimit)
    {
        ArgumentNullException.ThrowIfNull(logger);
        var diagnostics = Collect(options, isMemoryRateLimit);
        var errors = new List<AuthCenterStartupDiagnostic>();
        foreach (var diagnostic in diagnostics)
        {
            switch (diagnostic.Severity)
            {
                case LogLevel.Error:
                    errors.Add(diagnostic);
                    logger.LogError("{Message}", diagnostic.Message);
                    break;
                case LogLevel.Warning:
                    logger.LogWarning("{Message}", diagnostic.Message);
                    break;
                default:
                    logger.LogInformation("{Message}", diagnostic.Message);
                    break;
            }
        }

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                "认证中心启动诊断发现配置错误（fail-fast，请修正后重启）：" + string.Join("；", errors.Select(e => e.Message)));
        }
    }

    /// <summary>
    /// 判定当前注册的 <see cref="IRateLimitCheck"/> 是否为默认进程内 <see cref="MemoryRateLimitCheck"/>（供 AC-DIAG-005）。
    /// <para>自定义 Provider（如 RateLimiting 扩展的 <c>SqlCountRateLimitCheck</c>）构造期在领域帧内解析守卫工厂门面，
    /// <b>启动期裸解析会抛领域架构守卫</b>（<see cref="DomainGuardException"/>）——捕获后按「非内存实现」处理，
    /// 既不实例化（避免单例捕获启动子作用域的陈旧 user），也不误报 AC-DIAG-005。</para>
    /// </summary>
    /// <param name="sp">服务提供者（启动期可解析 <c>IOptions&lt;T&gt;</c> 的同一容器）。</param>
    /// <returns><c>true</c> = 解析到（或未覆盖时的默认）<see cref="MemoryRateLimitCheck"/>；否则 <c>false</c>。</returns>
    internal static bool ResolveIsMemoryRateLimit(IServiceProvider sp)
    {
        ArgumentNullException.ThrowIfNull(sp);
        try
        {
            return sp.GetService(typeof(IRateLimitCheck)) is MemoryRateLimitCheck;
        }
        catch (Exception)
        {
            // 已覆盖为需域帧解析的自定义 Provider（如 SqlCountRateLimitCheck）或其他解析异常——启动期不可裸解析，
            // 按「非内存实现」处理（不中断启动、不误报 AC-DIAG-005）
            return false;
        }
    }

    /// <summary>去重排序的非空重复 kid 列表（Ordinal 比较；空白 kid 归 AC-DIAG-004 不参与重复判定）。</summary>
    private static List<string> FindDuplicateKids(List<SigningKeyConfig>? keys)
    {
        if (keys is null || keys.Count == 0)
            return [];

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            var kid = key?.Kid;
            if (string.IsNullOrWhiteSpace(kid))
                continue;
            if (!seen.Add(kid))
                duplicates.Add(kid);
        }

        return duplicates.OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    /// <summary>空白（null/空串/空白）Kid 条目计数（含 null 条目——配置缺陷按空白处理）。</summary>
    private static int CountBlankKids(List<SigningKeyConfig>? keys)
        => keys is null ? 0 : keys.Count(k => string.IsNullOrWhiteSpace(k?.Kid));

    /// <summary>是否为绝对 http/https URL（含非空主机；空白值另行由 TokenService fail-fast 处理）。</summary>
    private static bool IsAbsoluteHttpUrl(string? value)
        => !string.IsNullOrWhiteSpace(value)
            && Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && !string.IsNullOrWhiteSpace(uri.Host);
}
