using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Utility.OAuthServer.KeyRing;
using TKW.Framework.Utility.RateLimitChecks;

namespace TKWF.Ext.AuthCenter;

/// <summary>启动期配置诊断记录（<see cref="AuthCenterStartupDiagnostics"/> 的输出单元——确定性、可测试）。</summary>
/// <param name="Code">诊断码（<c>AC-DIAG-001</c>~<c>AC-DIAG-006</c>；v0.28.0 增 <c>AC-DIAG-010</c>~<c>AC-DIAG-013</c>）。</param>
/// <param name="Severity">级别（<c>Error</c> → 启动 fail-fast；<c>Warning</c> → 日志告警不阻断）。</param>
/// <param name="Message">可操作中文消息（含配置项名与整改建议，不泄密）。</param>
internal sealed record AuthCenterStartupDiagnostic(string Code, LogLevel Severity, string Message);

/// <summary>
/// 启动期诊断的外部前置事实（v0.26.0 WP-C §6.3——<b>仅保留凭据保护器可用性一项</b>；不含 <c>AuthorizationCodeIssuerAvailable</c>，
/// 不对 2b 守卫工厂服务做启动期探测）。null 视为可用（既有调用方/测试源兼容）。
/// </summary>
/// <param name="CredentialProtectorUsable"><c>ICredentialProtector</c> 可解析且非 <c>NullCredentialProtector</c>（AC-DIAG-008 ④）。</param>
internal sealed record AuthCenterStartupPrerequisites(bool CredentialProtectorUsable = true);

/// <summary>
/// v0.25.0 WP-F 启动期配置诊断——纯领域层只读 <see cref="AuthCenterOptions"/>（<b>除 AC-DIAG-010 判定 master
/// 开关外不读取</b> <c>TKWF:AuthCenter:Web</c> 暴露面开关，P13 配置分层；校验开关不可配，始终按规则执行）。
/// <para>v0.28.0（标准协议面 v1 2a）新增 <c>AC-DIAG-010</c>~<c>AC-DIAG-013</c>：其中 <c>AC-DIAG-010</c> 是唯一跨层判定
/// （读取 <see cref="AuthCenterEndpointOptions.OAuthProtocolEndpointsEnabled"/> master 暴露面开关，仅用于决定是否要求标准
/// Issuer 形态，<b>不改变 P13 配置归属</b>）；<c>AC-DIAG-011</c>/<c>AC-DIAG-012</c> 由 <c>AuthCenterSigningKeyRingProvider.EnsureLoaded()</c>
/// 预检失败映射（另含明显配置的静态检查）；<c>AC-DIAG-013</c> 校验 CORS 白名单。同批配置校验
/// （<see cref="OAuthProtocolOptions.SessionIdleTimeoutMinutes"/>、<see cref="OAuthProtocolOptions.Cleanup"/>）不新增诊断码，
/// 由 <see cref="ValidateOAuthConfiguration"/> 抛 <see cref="ArgumentException"/>/<see cref="ArgumentOutOfRangeException"/> fail-fast。</para>
/// <para>诊断规则 <c>AC-DIAG-001</c>~<c>AC-DIAG-006</c>、<c>AC-DIAG-010</c>~<c>AC-DIAG-013</c> 的唯一明细源（码/级别/触发条件/处置动作）是
/// <c>docs/AuthCenter/部署形态与接入方式-使用指南.md</c>「启动期诊断」小节；本类只承载判定逻辑与可操作中文消息。</para>
/// <para>接入：<c>AuthCenterExtensionInitializer.InitializeAsync</c> 在 <c>AuthCenterSigningKeyRingProvider.EnsureLoaded()</c> 之前调用
/// <see cref="ValidateOAuthConfiguration"/> 与 <see cref="LogAndThrowIfErrors"/>——Error 项先记日志再抛 <see cref="InvalidOperationException"/>
/// （fail-fast），Warning 项仅记日志不阻断启动（既有消费方 Issuer 非 URL / 缺 Audience 只告警）。</para>
/// <para>边界：<c>CurrentKid</c> 不在 <c>SigningKeys</c> 中<b>不报错</b>（既有合法行为——<c>SigningKeyPath</c> 签发密钥自动补入验证集）；
/// <c>Issuer</c> 空白不重复报 <c>AC-DIAG-001</c>（由密钥预检 fail-fast 处理）；开发模式（<c>IsProduction=false</c>）仅
/// <c>AC-DIAG-003</c>/<c>AC-DIAG-004</c> 与 <c>AC-DIAG-013</c> 的 <c>*</c>/非法解析项生效（重复/空 kid/通配符恒为配置缺陷）；
/// <c>AC-DIAG-003</c>/<c>AC-DIAG-004</c> <b>仅在配置模式（非 manifest）生效</b>——manifest 模式（<c>OAuth.SigningKeyManifestPath</c> 非空）
/// 下 <c>SigningKeys</c> 不再作为密钥源，残留配置不得阻断启动或产生误导告警。</para>
/// </summary>
internal static class AuthCenterStartupDiagnostics
{
    /// <summary>AC-DIAG-001：生产环境 <c>Issuer</c> 非绝对 http/https URL（Warning）。</summary>
    internal const string IssuerNotAbsoluteUrlCode = "AC-DIAG-001";

    /// <summary>AC-DIAG-002：生产环境 <c>Audience</c> 为空（Warning）。</summary>
    internal const string AudienceMissingCode = "AC-DIAG-002";

    /// <summary>AC-DIAG-003：<c>SigningKeys</c> 存在重复的非空 <c>Kid</c>（Error，启动 fail-fast；<b>配置模式（非 manifest）生效</b>）。</summary>
    internal const string DuplicateKidCode = "AC-DIAG-003";

    /// <summary>AC-DIAG-004：<c>SigningKeys</c> 存在空白 <c>Kid</c> 条目（Warning；<b>配置模式（非 manifest）生效</b>）。</summary>
    internal const string BlankKidCode = "AC-DIAG-004";

    /// <summary>AC-DIAG-005：生产环境频控为进程内 <c>MemoryRateLimitCheck</c>（Warning）。</summary>
    internal const string MemoryRateLimitInProductionCode = "AC-DIAG-005";

    /// <summary>AC-DIAG-006：生产环境 <c>RedirectUriWhitelist</c> 为空或 null（Warning）。</summary>
    internal const string RedirectUriWhitelistEmptyCode = "AC-DIAG-006";

    /// <summary>AC-DIAG-007：<c>ScimEndpointsEnabled=true</c> 且 <c>Scim.AllowedClientIds</c> 为空/null（Error，启动 fail-fast；v0.27.0 WP-D §5.3）。</summary>
    internal const string ScimConfigurationInvalidCode = "AC-DIAG-007";

    /// <summary>AC-DIAG-009：迁移启用且 <c>IBusinessAuditWriter</c> 缺失（Error fail-fast）/ SCIM 启用缺失（Warning；v0.27.0 WP-D §5.3）。</summary>
    internal const string LifecycleAuditUnavailableCode = "AC-DIAG-009";

    /// <summary>AC-DIAG-010：标准协议面启用（<c>OAuthProtocolEndpointsEnabled=true</c>）且 <c>Issuer</c> 非绝对 https / 非法要素 / 不以 <c>/auth</c> 结尾（Error，启动 fail-fast）。</summary>
    internal const string OAuthIssuerInvalidCode = "AC-DIAG-010";

    /// <summary>AC-DIAG-011：KeyRing 构建 fail-loud（配置模式静态检查或 <c>EnsureLoaded()</c> 失败；Error，启动 fail-fast）。</summary>
    internal const string KeyRingInvalidCode = "AC-DIAG-011";

    /// <summary>AC-DIAG-012：manifest 模式加载失败 / manifest Active kid ≠ <c>CurrentKid</c> / manifest 缺少 RS256 Active 条目（Error，启动 fail-fast）。</summary>
    internal const string SigningKeyManifestInvalidCode = "AC-DIAG-012";

    /// <summary>AC-DIAG-008：登录交互配置非法 / 登录交互暴露面启用却缺 <c>LoginUiUrl</c> / 生产非 https / <c>ICredentialProtector</c> 不可用（Error，启动 fail-fast；v0.26.0 WP-C §6.3 + v0.29.0 2b §4.5）。</summary>
    internal const string LoginInteractionInvalidCode = "AC-DIAG-008";

    /// <summary>AC-DIAG-013：<c>OAuth.CorsAllowedOrigins</c> 含 <c>*</c> 或（生产）非 https 源 / 非法解析（Error，启动 fail-fast）。</summary>
    internal const string CorsOriginInvalidCode = "AC-DIAG-013";

    /// <summary>AC-DIAG-015：标准协议面 <c>/authorize</c> 启用（<c>AuthorizeEndpointEnabled=true</c>）但登录交互步骤 API 未暴露（<c>LoginInteractionEndpointsEnabled=false</c>，半接线；Error，启动 fail-fast；v0.29.0 2b §4.5）。</summary>
    internal const string OAuthProtocolHalfWiredCode = "AC-DIAG-015";

    /// <summary>
    /// 收集启动期诊断（纯函数，测试可直调）。
    /// <para>规则判定：AC-DIAG-001/002/005/006 仅生产模式；AC-DIAG-003（Error）/AC-DIAG-004（Warning）<b>配置模式（非 manifest）</b>生效
    /// （manifest 模式 <c>OAuth.SigningKeyManifestPath</c> 非空时 <c>SigningKeys</c> 不再作为密钥源，跳过 003/004——残留配置不得阻断/告警误导）；
    /// AC-DIAG-010 仅在 <paramref name="endpointOptions"/> 的 master 开关 <c>OAuthProtocolEndpointsEnabled=true</c> 时判定；
    /// AC-DIAG-011（配置模式明显错误：Alg 非白名单 / 仅公钥条目 / CurrentKid 非 RS256）与 AC-DIAG-013 全模式生效
    /// （manifest 模式下 <c>SigningKeys</c> 不再作为密钥源，静态 011 跳过，由 <c>EnsureLoaded()</c> 预检覆盖 → AC-DIAG-012）。</para>
    /// </summary>
    /// <param name="options">认证中心领域配置（只读）。</param>
    /// <param name="isMemoryRateLimit">解析到的 <see cref="IRateLimitCheck"/> 是否为默认的 <see cref="MemoryRateLimitCheck"/>。</param>
    /// <param name="endpointOptions">表现层 Web 开关（仅 AC-DIAG-010 判定 master <c>OAuthProtocolEndpointsEnabled</c> 使用；null 视为 master=false）。</param>
    /// <param name="prerequisites">启动期外部前置事实（v0.26.0 WP-C §6.3：仅 <c>ICredentialProtector</c> 可用性；null 视为可用）。</param>
    /// <returns>按规则顺序排列的诊断列表（无问题时为空列表）。</returns>
    internal static IReadOnlyList<AuthCenterStartupDiagnostic> Collect(
        AuthCenterOptions options,
        bool isMemoryRateLimit,
        AuthCenterEndpointOptions? endpointOptions = null,
        AuthCenterStartupPrerequisites? prerequisites = null,
        bool? hasBusinessAuditWriter = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var diagnostics = new List<AuthCenterStartupDiagnostic>();
        var oauth = options.OAuth ?? new OAuthProtocolOptions();

        // AC-DIAG-001：Issuer 空白由 TokenService 密钥预检既有 fail-fast 处理（生产抛 / 开发 Warning），此处不重复报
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

        // 配置模式（非 manifest）专属静态检查；manifest 模式下 SigningKeys 不再作为密钥源（残留配置不得阻断/告警误导）
        var manifestMode = !string.IsNullOrWhiteSpace(oauth.SigningKeyManifestPath);

        // AC-DIAG-003（Error，配置模式（非 manifest）生效）：重复的非空 Kid（Ordinal 比较）
        if (!manifestMode)
        {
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

            // AC-DIAG-004（Warning，配置模式（非 manifest）生效）：空白 Kid 条目
            var blankKidCount = CountBlankKids(options.SigningKeys);
            if (blankKidCount > 0)
            {
                diagnostics.Add(new AuthCenterStartupDiagnostic(
                    BlankKidCode,
                    LogLevel.Warning,
                    $"AC-DIAG-004：AuthCenterOptions.SigningKeys 存在 {blankKidCount} 个空白 Kid 的条目——空白 kid 条目会被忽略（不进入验证密钥集）；"
                    + "请移除这些条目或补齐 Kid。"));
            }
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

        // AC-DIAG-010（Error）：标准协议面启用（master 开关 true）且 Issuer 非法
        if (endpointOptions?.OAuthProtocolEndpointsEnabled == true && !IsValidOAuthIssuer(options.Issuer, out var issuerIssue))
        {
            diagnostics.Add(new AuthCenterStartupDiagnostic(
                OAuthIssuerInvalidCode,
                LogLevel.Error,
                $"AC-DIAG-010：标准协议面已启用（TKWF:AuthCenter:Web:OAuthProtocolEndpointsEnabled=true），但 AuthCenterOptions.Issuer 非法"
                + $"（当前值：{options.Issuer ?? "<null>"}；原因：{issuerIssue}）——标准模式 Discovery 端点 URL 由 Issuer 基址拼接"
                + "（jwks_uri=Issuer+\"/jwks\" 等），必须为绝对 https URL、不得含 query/fragment，且路径须以宿主根协议前缀 /auth 结尾"
                + "（含路径保留，如 https://<host>[/<path>]/auth）；请修正 Issuer 或关闭标准协议面 master 开关（默认 false）。"));
        }

        // AC-DIAG-011（Error）：配置模式明显错误静态检查（manifest 模式 SigningKeys 非密钥源，跳过 → EnsureLoaded 映射 AC-DIAG-012）
        if (!manifestMode)
        {
            var keyRingIssues = FindSigningKeyConfigIssues(options);
            if (keyRingIssues.Count > 0)
            {
                diagnostics.Add(new AuthCenterStartupDiagnostic(
                    KeyRingInvalidCode,
                    LogLevel.Error,
                    $"AC-DIAG-011：AuthCenterOptions 签名密钥配置无法构建 KeyRing（{string.Join("；", keyRingIssues)}）"
                    + "——KeyRing 构建 fail-loud（仅允许 RS256/ES256、每个非 CurrentKid 条目须提供私钥 PEM、"
                    + "旧 TokenService 签发需要 RS256 Active 条目）；请修正配置或改用 OAuth.SigningKeyManifestPath；"
                    + "其余构建错误由启动预检 EnsureLoaded() 捕获并同样映射 AC-DIAG-011。"));
            }
        }

        // AC-DIAG-013（Error）：CORS 白名单含 * / 非法源 / 生产非 https
        var invalidCorsOrigins = FindInvalidCorsOrigins(oauth.CorsAllowedOrigins, options.IsProduction);
        if (invalidCorsOrigins.Count > 0)
        {
            diagnostics.Add(new AuthCenterStartupDiagnostic(
                CorsOriginInvalidCode,
                LogLevel.Error,
                $"AC-DIAG-013：AuthCenterOptions.OAuth.CorsAllowedOrigins 存在非法项（{string.Join("；", invalidCorsOrigins)}）"
                + "——CORS 精确 Origin 白名单禁止通配符 *，且必须为绝对源（生产仅允许 https；Origin 不得含路径/query/fragment）；"
                + "请修正白名单或移除非法项。"));
        }

        // AC-DIAG-008（Error；v0.26.0 WP-C §6.3 四条件 + v0.29.0 2b 联动）：
        // ① LoginUiUrl 非空但非法（非合法 URL / 绝对 URL 与 Issuer 非同源 / 含 query/fragment）；
        // ② 登录交互暴露面启用（master 且 LoginInteractionEndpointsEnabled 或 AuthorizeEndpointEnabled）且 LoginUiUrl 空白；
        // ③ 生产 LoginUiUrl 为绝对 URL 但 scheme ≠ https；
        // ④ 登录交互暴露面启用且 ICredentialProtector 不可用（含 NullCredentialProtector）。
        var loginInteraction = options.LoginInteraction ?? new LoginInteractionOptions();
        // 登录交互暴露面启用 = (master 且 LoginInteractionEndpointsEnabled) 或 AuthorizeEndpointEnabled（2b §4.5 条件②联动）
        var loginInteractionExposed = (endpointOptions?.OAuthProtocolEndpointsEnabled == true
                && endpointOptions.LoginInteractionEndpointsEnabled)
            || endpointOptions?.AuthorizeEndpointEnabled == true;
        var loginUiUrl = loginInteraction.LoginUiUrl;
        var loginUiBlank = string.IsNullOrWhiteSpace(loginUiUrl);
        var loginUiIssues = new List<string>();
        if (!loginUiBlank)
            loginUiIssues.AddRange(FindLoginUiUrlIssues(loginUiUrl!, options.Issuer, options.IsProduction));
        if (loginInteractionExposed && loginUiBlank)
        {
            loginUiIssues.Add(
                "登录交互暴露面已启用（OAuthProtocolEndpointsEnabled=true 且 LoginInteractionEndpointsEnabled/AuthorizeEndpointEnabled 启用）"
                + "但 LoginInteraction.LoginUiUrl 空白——/authorize 与登录步骤 API 需要登录 UI 跳转目标");
        }
        if (loginInteractionExposed && prerequisites?.CredentialProtectorUsable == false)
        {
            loginUiIssues.Add(
                "ICredentialProtector 不可用（未配置 DomainOptions.Auth.CredentialProtectionKeyBase64 或注册为 NullCredentialProtector）"
                + "——登录交互绑定 cookie（__Secure-ac-lr）与 SSO 会话 cookie（__Secure-ac-sess）均不可用");
        }
        if (loginUiIssues.Count > 0)
        {
            diagnostics.Add(new AuthCenterStartupDiagnostic(
                LoginInteractionInvalidCode,
                LogLevel.Error,
                $"AC-DIAG-008：登录交互配置非法（{string.Join("；", loginUiIssues)}）——"
                + "请修正 AuthCenterOptions.LoginInteraction.LoginUiUrl（相对路径以 / 开头，或与 Issuer scheme+host+port 同源的绝对 URL，无 query/fragment）、"
                + "配置 CredentialProtectionKeyBase64 或关闭登录交互/授权端点开关。"));
        }

        // AC-DIAG-007（Error；v0.27.0 WP-D §5.3）：SCIM 端点启用且领域 AllowedClientIds 为空/null（fail-closed）
        var scim = options.Scim ?? new ScimOptions();
        if (endpointOptions?.ScimEndpointsEnabled == true
            && (scim.AllowedClientIds is null || scim.AllowedClientIds.Count == 0))
        {
            diagnostics.Add(new AuthCenterStartupDiagnostic(
                ScimConfigurationInvalidCode,
                LogLevel.Error,
                "AC-DIAG-007：SCIM 2.0 协议面已启用（ScimEndpointsEnabled=true）但 AuthCenterOptions.Scim.AllowedClientIds 为空"
                + "——默认拒绝所有客户端（fail-closed），SCIM 端点不可用；请在 TKWF:AuthCenter:Scim:AllowedClientIds 配置允许的 OAuth client_id 列表，"
                + "或关闭 ScimEndpointsEnabled。"));
        }

        // AC-DIAG-009（v0.27.0 WP-D §5.3）：业务审计不可用（hasBusinessAuditWriter != true，null 视为不可用 fail-closed）
        var auditWriterMissing = hasBusinessAuditWriter != true;
        if (auditWriterMissing && endpointOptions?.MigrationEndpointsEnabled == true)
        {
            diagnostics.Add(new AuthCenterStartupDiagnostic(
                LifecycleAuditUnavailableCode,
                LogLevel.Error,
                "AC-DIAG-009：账号迁移端点已启用（MigrationEndpointsEnabled=true）但 IBusinessAuditWriter 不可用"
                + "——导出/导入凭据包必须写业务事实审计；请装配 AuditLogging 扩展（IBusinessAuditWriter）或关闭 MigrationEndpointsEnabled。"));
        }
        else if (auditWriterMissing && endpointOptions?.ScimEndpointsEnabled == true)
        {
            diagnostics.Add(new AuthCenterStartupDiagnostic(
                LifecycleAuditUnavailableCode,
                LogLevel.Warning,
                "AC-DIAG-009：SCIM 端点已启用但 IBusinessAuditWriter 不可用——安全审计（ISecurityLogSink）仍生效，"
                + "业务事实审计省略（建议生产装配 AuditLogging 扩展）。"));
        }

        // AC-DIAG-015（Error；v0.29.0 2b §4.5）：master + AuthorizeEndpointEnabled 但 LoginInteractionEndpointsEnabled=false（半接线）
        if (endpointOptions?.OAuthProtocolEndpointsEnabled == true
            && endpointOptions.AuthorizeEndpointEnabled
            && !endpointOptions.LoginInteractionEndpointsEnabled)
        {
            diagnostics.Add(new AuthCenterStartupDiagnostic(
                OAuthProtocolHalfWiredCode,
                LogLevel.Error,
                "AC-DIAG-015：标准协议面 /authorize 已启用（AuthorizeEndpointEnabled=true）但登录交互步骤 API 未暴露"
                + "（LoginInteractionEndpointsEnabled=false）——/authorize 需要登录交互时必然失败（半接线）；"
                + "请同时开启 LoginInteractionEndpointsEnabled 或关闭 AuthorizeEndpointEnabled。"));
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
    /// <param name="endpointOptions">表现层 Web 开关（仅 AC-DIAG-010 master 判定；null 视为 master=false）。</param>
    /// <param name="prerequisites">启动期外部前置事实（仅 <c>ICredentialProtector</c> 可用性；null 视为可用）。</param>
    /// <exception cref="InvalidOperationException">存在 Error 级诊断（配置缺陷 fail-fast）。</exception>
    internal static void LogAndThrowIfErrors(
        ILogger logger,
        AuthCenterOptions options,
        bool isMemoryRateLimit,
        AuthCenterEndpointOptions? endpointOptions = null,
        AuthCenterStartupPrerequisites? prerequisites = null,
        bool? hasBusinessAuditWriter = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        var diagnostics = Collect(options, isMemoryRateLimit, endpointOptions, prerequisites, hasBusinessAuditWriter);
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
    /// v0.28.0 同批配置校验（<b>不新增诊断码</b>；fail-fast 抛 <see cref="ArgumentException"/>/<see cref="ArgumentOutOfRangeException"/>）：
    /// <list type="bullet">
    /// <item><c>OAuth.SessionIdleTimeoutMinutes &lt;= 0</c> → <see cref="ArgumentOutOfRangeException"/></item>
    /// <item><c>OAuth.Cleanup.Enabled=true</c> 时：<c>Cron</c> 空白 → <see cref="ArgumentException"/>；<c>BatchSize/MaxRounds &lt; 1</c> → <see cref="ArgumentOutOfRangeException"/></item>
    /// </list>
    /// </summary>
    internal static void ValidateOAuthConfiguration(AuthCenterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var oauth = options.OAuth ?? new OAuthProtocolOptions();

        if (oauth.SessionIdleTimeoutMinutes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                oauth.SessionIdleTimeoutMinutes,
                $"AuthCenterOptions.OAuth.SessionIdleTimeoutMinutes 必须 >= 1（当前值：{oauth.SessionIdleTimeoutMinutes}）——会话空闲 TTL 配置非法");
        }

        var cleanup = oauth.Cleanup ?? new OAuthSessionCleanupOptions();
        if (cleanup.Enabled)
        {
            if (string.IsNullOrWhiteSpace(cleanup.Cron))
            {
                throw new ArgumentException(
                    "AuthCenterOptions.OAuth.Cleanup.Cron 不能为空（Unix 5-field cron）", nameof(options));
            }

            if (cleanup.BatchSize < 1 || cleanup.MaxRounds < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    $"OAuth.Cleanup.BatchSize/MaxRounds 必须 >= 1（当前值：BatchSize={cleanup.BatchSize}, MaxRounds={cleanup.MaxRounds}）");
            }
        }

        // v0.29.0 2b §4.2 同批配置校验：RateLimits 全部字段 >= 1（补齐 2a 未校验字段 + Authorize/Token 新阈值）
        var rateLimits = oauth.RateLimits ?? new OAuthRateLimitOptions();
        RequirePositiveRateLimit(rateLimits.IntrospectPerMinutePerClient, "OAuth.RateLimits.IntrospectPerMinutePerClient");
        RequirePositiveRateLimit(rateLimits.RevokePerMinutePerClient, "OAuth.RateLimits.RevokePerMinutePerClient");
        RequirePositiveRateLimit(rateLimits.UserInfoPerMinutePerIp, "OAuth.RateLimits.UserInfoPerMinutePerIp");
        RequirePositiveRateLimit(rateLimits.EndSessionPerMinutePerIp, "OAuth.RateLimits.EndSessionPerMinutePerIp");
        RequirePositiveRateLimit(rateLimits.DiscoveryPerMinutePerIp, "OAuth.RateLimits.DiscoveryPerMinutePerIp");
        RequirePositiveRateLimit(rateLimits.JwksPerMinutePerIp, "OAuth.RateLimits.JwksPerMinutePerIp");
        RequirePositiveRateLimit(rateLimits.AuthFailurePerMinutePerIp, "OAuth.RateLimits.AuthFailurePerMinutePerIp");
        RequirePositiveRateLimit(rateLimits.AuthorizePerMinutePerIp, "OAuth.RateLimits.AuthorizePerMinutePerIp");
        RequirePositiveRateLimit(rateLimits.TokenPerMinutePerClient, "OAuth.RateLimits.TokenPerMinutePerClient");
    }

    /// <summary>
    /// v0.26.0 WP-C §6.1 同批配置校验（<b>不新增诊断码</b>；fail-fast 抛 <see cref="ArgumentOutOfRangeException"/>/<see cref="ArgumentException"/>）：
    /// <list type="bullet">
    /// <item><c>LoginInteraction.AuthRequestTtlSeconds</c> 不在 <c>[60, 900]</c> → <see cref="ArgumentOutOfRangeException"/></item>
    /// <item><c>LoginInteraction.SecondFactorProofTtlSeconds</c> 不在 <c>[1, 120]</c> → <see cref="ArgumentOutOfRangeException"/></item>
    /// <item><c>LoginInteraction.EmailOtp</c> 数值项 <c>&lt; 1</c> → <see cref="ArgumentOutOfRangeException"/></item>
    /// <item><c>LoginInteraction.RateLimits</c> 全部字段 <c>&lt; 1</c> → <see cref="ArgumentOutOfRangeException"/></item>
    /// </list>
    /// </summary>
    internal static void ValidateLoginInteractionConfiguration(AuthCenterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var login = options.LoginInteraction ?? new LoginInteractionOptions();

        if (login.AuthRequestTtlSeconds is < 60 or > 900)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                login.AuthRequestTtlSeconds,
                $"AuthCenterOptions.LoginInteraction.AuthRequestTtlSeconds 必须在 [60, 900] 范围（当前值：{login.AuthRequestTtlSeconds}）");
        }

        if (login.SecondFactorProofTtlSeconds is < 1 or > 120)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                login.SecondFactorProofTtlSeconds,
                $"AuthCenterOptions.LoginInteraction.SecondFactorProofTtlSeconds 必须在 [1, 120] 范围（当前值：{login.SecondFactorProofTtlSeconds}）");
        }

        var emailOtp = login.EmailOtp ?? new EmailOtpOptions();
        if (emailOtp.TtlSeconds < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options), emailOtp.TtlSeconds,
                $"AuthCenterOptions.LoginInteraction.EmailOtp.TtlSeconds 必须 >= 1（当前值：{emailOtp.TtlSeconds}）");
        }
        if (emailOtp.MaxAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options), emailOtp.MaxAttempts,
                $"AuthCenterOptions.LoginInteraction.EmailOtp.MaxAttempts 必须 >= 1（当前值：{emailOtp.MaxAttempts}）");
        }
        if (emailOtp.ResendIntervalSeconds < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options), emailOtp.ResendIntervalSeconds,
                $"AuthCenterOptions.LoginInteraction.EmailOtp.ResendIntervalSeconds 必须 >= 1（当前值：{emailOtp.ResendIntervalSeconds}）");
        }

        var rateLimits = login.RateLimits ?? new LoginInteractionRateLimitOptions();
        RequirePositiveRateLimit(rateLimits.MetaPerMinutePerIp, "LoginInteraction.RateLimits.MetaPerMinutePerIp");
        RequirePositiveRateLimit(rateLimits.ChallengePerMinutePerIdentifier, "LoginInteraction.RateLimits.ChallengePerMinutePerIdentifier");
        RequirePositiveRateLimit(rateLimits.ChallengePerMinutePerIp, "LoginInteraction.RateLimits.ChallengePerMinutePerIp");
        RequirePositiveRateLimit(rateLimits.VerifyPerTenMinutesPerIdentifier, "LoginInteraction.RateLimits.VerifyPerTenMinutesPerIdentifier");
        RequirePositiveRateLimit(rateLimits.VerifyPerHourPerIp, "LoginInteraction.RateLimits.VerifyPerHourPerIp");
        RequirePositiveRateLimit(rateLimits.ProofPerMinutePerIdentifier, "LoginInteraction.RateLimits.ProofPerMinutePerIdentifier");
        RequirePositiveRateLimit(rateLimits.EmailOtpResendPerInterval, "LoginInteraction.RateLimits.EmailOtpResendPerInterval");
        RequirePositiveRateLimit(rateLimits.EmailOtpPerHourPerIdentifier, "LoginInteraction.RateLimits.EmailOtpPerHourPerIdentifier");
        RequirePositiveRateLimit(rateLimits.EmailOtpPerDayPerIdentifier, "LoginInteraction.RateLimits.EmailOtpPerDayPerIdentifier");
        RequirePositiveRateLimit(rateLimits.CompletePerMinutePerIp, "LoginInteraction.RateLimits.CompletePerMinutePerIp");
    }

    /// <summary>
    /// v0.27.0 WP-D §5.3 同批配置校验（不新增诊断码；fail-fast）：Scim/Migration 数值与必填校验。
    /// </summary>
    internal static void ValidateScimMigrationConfiguration(AuthCenterOptions options, AuthCenterEndpointOptions? endpointOptions = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var scim = options.Scim ?? new ScimOptions();
        if (string.IsNullOrWhiteSpace(scim.RequiredScope))
            throw new ArgumentException("AuthCenterOptions.Scim.RequiredScope 不能为空", nameof(options));
        if (scim.DefaultPageSize < 1) throw new ArgumentOutOfRangeException(nameof(options), scim.DefaultPageSize, "AuthCenterOptions.Scim.DefaultPageSize 必须 >= 1");
        if (scim.MaxPageSize < 1) throw new ArgumentOutOfRangeException(nameof(options), scim.MaxPageSize, "AuthCenterOptions.Scim.MaxPageSize 必须 >= 1");
        if (scim.DefaultPageSize > scim.MaxPageSize) throw new ArgumentOutOfRangeException(nameof(options), scim.DefaultPageSize, "AuthCenterOptions.Scim.DefaultPageSize 不得大于 MaxPageSize");
        if (scim.RequestsPerMinutePerClient < 1) throw new ArgumentOutOfRangeException(nameof(options), scim.RequestsPerMinutePerClient, "AuthCenterOptions.Scim.RequestsPerMinutePerClient 必须 >= 1");
        if (scim.WritesPerMinutePerClient < 1) throw new ArgumentOutOfRangeException(nameof(options), scim.WritesPerMinutePerClient, "AuthCenterOptions.Scim.WritesPerMinutePerClient 必须 >= 1");
        if (scim.AuthAttemptsPerMinutePerIp < 1) throw new ArgumentOutOfRangeException(nameof(options), scim.AuthAttemptsPerMinutePerIp, "AuthCenterOptions.Scim.AuthAttemptsPerMinutePerIp 必须 >= 1");
        if (scim.MaxRequestBodyBytes < 1) throw new ArgumentOutOfRangeException(nameof(options), scim.MaxRequestBodyBytes, "AuthCenterOptions.Scim.MaxRequestBodyBytes 必须 >= 1");
        if (scim.MaxPatchOperations < 1) throw new ArgumentOutOfRangeException(nameof(options), scim.MaxPatchOperations, "AuthCenterOptions.Scim.MaxPatchOperations 必须 >= 1");

        var migration = options.Migration ?? new MigrationOptions();
        if (migration.KdfIterations < 100000) throw new ArgumentOutOfRangeException(nameof(options), migration.KdfIterations, "AuthCenterOptions.Migration.KdfIterations 必须 >= 100000");
        if (migration.MaxBundleBytes < 1) throw new ArgumentOutOfRangeException(nameof(options), migration.MaxBundleBytes, "AuthCenterOptions.Migration.MaxBundleBytes 必须 >= 1");
        if (migration.ExportPerHourPerActor < 1) throw new ArgumentOutOfRangeException(nameof(options), migration.ExportPerHourPerActor, "AuthCenterOptions.Migration.ExportPerHourPerActor 必须 >= 1");
        if (migration.ImportPerHourPerActor < 1) throw new ArgumentOutOfRangeException(nameof(options), migration.ImportPerHourPerActor, "AuthCenterOptions.Migration.ImportPerHourPerActor 必须 >= 1");
        if ((migration.Enabled || endpointOptions?.MigrationEndpointsEnabled == true)
            && string.IsNullOrWhiteSpace(migration.BundlePassphrase))
        {
            throw new ArgumentException("AuthCenterOptions.Migration.BundlePassphrase 不能为空（启用迁移时必填）", nameof(options));
        }
    }

    private static void RequirePositiveRateLimit(int value, string name)
    {
        if (value < 1)
        {
            throw new ArgumentOutOfRangeException(
                name, value, $"AuthCenterOptions.{name} 必须 >= 1（当前值：{value}）——频控阈值配置非法");
        }
    }

    /// <summary>LoginUiUrl 非法项（AC-DIAG-008 ①/③）：空白由调用方判定；相对路径以 <c>/</c> 开头且无 query/fragment；
    /// 绝对 URL 仅 http/https、无 query/fragment、origin（scheme+host+port）与 <c>Issuer</c> 一致；生产绝对 URL 须 https。</summary>
    private static List<string> FindLoginUiUrlIssues(string? loginUiUrl, string? issuer, bool isProduction)
    {
        var issues = new List<string>();
        if (loginUiUrl is null)
            return issues;
        if (!string.Equals(loginUiUrl, loginUiUrl.Trim(), StringComparison.Ordinal))
            issues.Add("LoginUiUrl 含首尾空白");
        var value = loginUiUrl.Trim();
        if (value.Length == 0)
            return issues;

        if (value.StartsWith("//", StringComparison.Ordinal))
        {
            issues.Add("LoginUiUrl 不支持协议相对 URL");
            return issues;
        }

        if (value.StartsWith("/", StringComparison.Ordinal))
        {
            if (value.Contains('?') || value.Contains('#'))
                issues.Add("LoginUiUrl 相对路径不得含 query/fragment");
            return issues;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            issues.Add("LoginUiUrl 既不是以 / 开头的相对路径，也不是合法绝对 URL");
            return issues;
        }

        var isHttp = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        var isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        if (!isHttp && !isHttps)
        {
            issues.Add($"LoginUiUrl scheme 不受支持（当前：{uri.Scheme}）");
            return issues;
        }

        if (!string.IsNullOrEmpty(uri.Query))
            issues.Add("LoginUiUrl 不得含 query");
        if (!string.IsNullOrEmpty(uri.Fragment))
            issues.Add("LoginUiUrl 不得含 fragment");

        if (string.IsNullOrWhiteSpace(issuer) || !Uri.TryCreate(issuer, UriKind.Absolute, out var issuerUri))
        {
            issues.Add("LoginUiUrl 为绝对 URL 但无法与 AuthCenterOptions.Issuer 比对同源（Issuer 非法或为空）");
        }
        else if (!string.Equals(uri.Scheme, issuerUri.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uri.Host, issuerUri.Host, StringComparison.OrdinalIgnoreCase)
            || uri.Port != issuerUri.Port)
        {
            issues.Add(
                $"LoginUiUrl 为绝对 URL 但 origin（{uri.Scheme}://{uri.Host}:{uri.Port}）与 AuthCenterOptions.Issuer 的 origin"
                + $"（{issuerUri.Scheme}://{issuerUri.Host}:{issuerUri.Port}）不一致（不支持跨源登录 UI）");
        }

        if (isProduction && !isHttps)
            issues.Add("生产环境（IsProduction=true）LoginUiUrl 为绝对 URL 时须使用 https");

        return issues;
    }

    /// <summary>
    /// v0.28.0：KeyRing 单一实例启动预检（<c>AuthCenterSigningKeyRingProvider.EnsureLoaded()</c>）。
    /// <para>失败按模式映射诊断码并 fail-fast：manifest 模式（<c>OAuth.SigningKeyManifestPath</c> 非空）→
    /// <c>AC-DIAG-012</c>（manifest 加载失败 / Active kid ≠ <c>CurrentKid</c> / 缺少 RS256 Active 条目）；
    /// 配置模式 → <c>AC-DIAG-011</c>（KeyRing 构建失败，消息含 <see cref="SigningKeyRingException.ErrorCode"/> 要点）；
    /// 两种模式均校验存在 RS256 Active 条目（旧 <c>TokenService</c> 签发固定使用 RS256——配置模式经
    /// <c>GetActiveSigningKeyAsync("RS256")</c> 即 AC-DIAG-011，manifest 模式显式校验条目即 AC-DIAG-012）。</para>
    /// </summary>
    internal static async Task EnsureKeyRingLoadedAsync(IServiceProvider sp, AuthCenterOptions options, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(sp);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        var manifestMode = !string.IsNullOrWhiteSpace(options.OAuth?.SigningKeyManifestPath);
        var provider = sp.GetService(typeof(AuthCenterSigningKeyRingProvider)) as AuthCenterSigningKeyRingProvider;
        if (provider is null)
        {
            var missing = BuildKeyRingFailureException(
                manifestMode,
                new InvalidOperationException("AuthCenterSigningKeyRingProvider 未注册（OAuth 能力组/TokenInfrastructure 注册缺失）"));
            logger.LogError(missing, "{Message}", missing.Message);
            throw missing;
        }

        try
        {
            provider.EnsureLoaded();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failure = BuildKeyRingFailureException(manifestMode, ex);
            logger.LogError(ex, "{Message}", failure.Message);
            throw failure;
        }

        if (manifestMode)
        {
            IReadOnlyList<SigningKeyInfo> keys;
            try
            {
                keys = await provider.Ring.GetKeysAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var failure = BuildKeyRingFailureException(manifestMode: true, ex);
                logger.LogError(ex, "{Message}", failure.Message);
                throw failure;
            }

            var hasCurrentActive = keys.Any(k =>
                k.State == SigningKeyState.Active
                && string.Equals(k.Kid, options.CurrentKid, StringComparison.Ordinal));
            if (!hasCurrentActive)
            {
                var activeKids = keys.Where(k => k.State == SigningKeyState.Active).Select(k => k.Kid).ToList();
                var mismatch = BuildKeyRingFailureException(
                    manifestMode: true,
                    new InvalidOperationException(
                        $"manifest Active kid（[{string.Join(", ", activeKids)}]）与 AuthCenterOptions.CurrentKid（'{options.CurrentKid}'）不一致"));
                logger.LogError(mismatch, "{Message}", mismatch.Message);
                throw mismatch;
            }

            // AC-DIAG-012：manifest 模式同样要求存在 RS256 Active 条目——旧 TokenService 私有面签发固定使用 RS256
            // （配置模式由下方 GetActiveSigningKeyAsync("RS256") 覆盖；manifest 模式在 GetKeysAsync 元数据上显式校验）
            var hasRs256Active = keys.Any(k =>
                k.State == SigningKeyState.Active
                && string.Equals(k.Algorithm, "RS256", StringComparison.Ordinal));
            if (!hasRs256Active)
            {
                var activeAlgorithms = keys
                    .Where(k => k.State == SigningKeyState.Active)
                    .Select(k => k.Algorithm)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                var activeAlgText = activeAlgorithms.Count == 0 ? "<无>" : string.Join(", ", activeAlgorithms);
                var missingRs256 = BuildKeyRingFailureException(
                    manifestMode: true,
                    new InvalidOperationException(
                        $"manifest 缺少 RS256 Active 条目（现有 Active alg：{activeAlgText}）——TokenService 私有面签发需要 RS256 Active；"
                        + "请提供 RS256 Active 条目或另建标准面专用签名域"));
                logger.LogError(missingRs256, "{Message}", missingRs256.Message);
                throw missingRs256;
            }

            return;
        }

        try
        {
            using var handle = await provider.Ring.GetActiveSigningKeyAsync("RS256").ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failure = BuildKeyRingFailureException(manifestMode: false, ex);
            logger.LogError(ex, "{Message}", failure.Message);
            throw failure;
        }
    }

    /// <summary>
    /// KeyRing 预检失败 → fail-fast 异常（manifest 模式 <c>AC-DIAG-012</c>；配置模式 <c>AC-DIAG-011</c>；
    /// 消息含 <see cref="SigningKeyRingException.ErrorCode"/> 要点）。
    /// </summary>
    internal static InvalidOperationException BuildKeyRingFailureException(bool manifestMode, Exception cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        var code = manifestMode ? SigningKeyManifestInvalidCode : KeyRingInvalidCode;
        var errorCodeDetail = cause is SigningKeyRingException ringException
            ? $"（SigningKeyRingException.ErrorCode={ringException.ErrorCode}）"
            : string.Empty;
        var scope = manifestMode
            ? "OAuth.SigningKeyManifestPath manifest 加载失败，或 manifest Active kid 与 AuthCenterOptions.CurrentKid 不一致，或缺少 RS256 Active 条目"
            : "KeyRing 构建失败（重复/空 kid、非法密钥材料、仅公钥条目、无 Active、Alg 非白名单、CurrentKid 不在条目、或无 RS256 Active 条目）";
        return new InvalidOperationException(
            $"{code}：{scope}{errorCodeDetail}：{cause.Message}（fail-fast，请修正密钥配置/manifest 后重启）", cause);
    }

    /// <summary>
    /// 标准协议面启用时的 Issuer 严格校验：绝对 <c>https</c> URL、无 query/fragment、主机非空、无首尾空白、
    /// 绝对路径以宿主根协议前缀 <c>/auth</c> 结尾（允许路径前缀，如 <c>https://host/tenant/auth</c>；尾斜杠容忍）。
    /// </summary>
    internal static bool IsValidOAuthIssuer(string? issuer, out string reason)
    {
        if (string.IsNullOrWhiteSpace(issuer))
        {
            reason = "Issuer 为空";
            return false;
        }

        if (!string.Equals(issuer, issuer.Trim(), StringComparison.Ordinal))
        {
            reason = "Issuer 含首尾空白";
            return false;
        }

        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var uri))
        {
            reason = "不是绝对 URL";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            reason = $"scheme 必须为 https（当前：{uri.Scheme}）";
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            reason = "缺少主机名";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Query))
        {
            reason = "不得含 query";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Fragment))
        {
            reason = "不得含 fragment";
            return false;
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        if (!path.EndsWith("/auth", StringComparison.OrdinalIgnoreCase))
        {
            reason = $"路径须以宿主根协议前缀 /auth 结尾（当前绝对路径：{uri.AbsolutePath}）";
            return false;
        }

        reason = string.Empty;
        return true;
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

    /// <summary>
    /// 配置模式签名密钥静态检查（AC-DIAG-011）：Alg 仅 RS256/ES256、非 <c>CurrentKid</c> 条目须提供私钥 PEM
    /// （仅公钥条目已收紧为 Error）、<c>CurrentKid</c> 条目须为 RS256（旧 <c>TokenService</c> 签发需要 RS256 Active）。
    /// </summary>
    private static List<string> FindSigningKeyConfigIssues(AuthCenterOptions options)
    {
        var issues = new List<string>();
        if (options.SigningKeys is null)
            return issues;

        foreach (var key in options.SigningKeys)
        {
            var kid = key?.Kid;
            if (string.IsNullOrWhiteSpace(kid))
                continue;   // 空白 kid 归 AC-DIAG-004

            var alg = key!.Alg;
            if (!IsSupportedSigningAlgorithm(alg))
            {
                issues.Add($"kid '{kid}' 的 Alg '{alg ?? "<null>"}' 不受支持（仅允许 RS256/ES256）");
            }

            if (string.IsNullOrWhiteSpace(key.PrivateKeyPath)
                && !string.Equals(kid, options.CurrentKid, StringComparison.Ordinal))
            {
                issues.Add($"kid '{kid}' 仅配置公钥（PrivateKeyPath 为空）——KeyRing 需要私钥 PEM 条目（旧仅公钥验签条目已收紧为 Error）");
            }

            if (string.Equals(kid, options.CurrentKid, StringComparison.Ordinal)
                && IsSupportedSigningAlgorithm(alg)
                && !string.Equals(alg, "RS256", StringComparison.Ordinal))
            {
                issues.Add($"CurrentKid '{kid}' 的 Alg='{alg}'——旧 TokenService 签发固定使用 RS256，无 RS256 Active 条目");
            }
        }

        return issues;
    }

    /// <summary>CORS 白名单非法项（AC-DIAG-013）：空白、含 <c>*</c>、非绝对 URL、非 http/https、生产非 https、含路径/query/fragment。</summary>
    private static List<string> FindInvalidCorsOrigins(string[]? origins, bool isProduction)
    {
        var invalid = new List<string>();
        if (origins is null)
            return invalid;

        foreach (var raw in origins)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                invalid.Add("(空白项)");
                continue;
            }

            var origin = raw.Trim();
            if (origin.Contains('*'))
            {
                invalid.Add($"{raw}（禁止通配符 *）");
                continue;
            }

            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
            {
                invalid.Add($"{raw}（非绝对 URL / 解析失败）");
                continue;
            }

            var isHttp = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
            var isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
            if (isProduction && !isHttps)
            {
                invalid.Add($"{raw}（生产环境仅允许 https 源）");
                continue;
            }

            if (!isProduction && !isHttp && !isHttps)
            {
                invalid.Add($"{raw}（仅允许 http/https 源）");
                continue;
            }

            if (!string.IsNullOrEmpty(uri.Query)
                || !string.IsNullOrEmpty(uri.Fragment)
                || uri.AbsolutePath.Trim('/').Length != 0)
            {
                invalid.Add($"{raw}（Origin 不得含路径/query/fragment）");
            }
        }

        return invalid;
    }

    /// <summary>是否支持的签名算法（仅 <c>RS256</c>/<c>ES256</c>，Ordinal）。</summary>
    private static bool IsSupportedSigningAlgorithm(string? alg)
        => string.Equals(alg, "RS256", StringComparison.Ordinal)
           || string.Equals(alg, "ES256", StringComparison.Ordinal);

    /// <summary>是否为绝对 http/https URL（含非空主机；空白值另行由密钥预检 fail-fast 处理）。</summary>
    private static bool IsAbsoluteHttpUrl(string? value)
        => !string.IsNullOrWhiteSpace(value)
            && Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && !string.IsNullOrWhiteSpace(uri.Host);
}
