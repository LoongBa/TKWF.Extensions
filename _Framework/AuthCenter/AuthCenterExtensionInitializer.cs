using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.AuthController;
using TKW.Framework.Domain.BackgroundJobs;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.AuditLogging;
using TKWF.Ext.SmsCode;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心扩展初始化器——v0.20.0 Phase 3（P3-1/P3-2/P3-3）：凭证/凭证切片契约（Abstractions）与 12 个单切片适配器；
/// 装配按能力组拆分为 partial 文件（Token / Account / Login / Authorization / Ticket / v0.28.0 OAuth），组清单单源
/// <see cref="AuthCenterCapabilityGroups"/>；保持 <c>AddConstructibleService</c> 守卫工厂、Domain/Web 正交、DataService 零手注册。
/// <para>v0.20.0 Phase 2c：短信统一委托 SmsCode（<see cref="ISmsCodeService"/>，缺引擎 503 <c>SMS_CODE_ENGINE_NOT_ENABLED</c>）。</para>
/// <para>v0.28.0（标准协议面 v1 2a）：OAuth 能力组注册 + KeyRing 单一实例预检（<c>AuthCenterSigningKeyRingProvider.EnsureLoaded()</c>）
/// + 启动诊断 AC-DIAG-010~013 + <c>OAuth.Cleanup</c> 会话过期清理周期调度 + <c>OAuth.SeedClients</c> 只读补缺 seed。</para>
/// </summary>
[TKWFExtension("AuthCenter")]
[TKWFExtensionCapability(ServiceType = typeof(ITokenService), QuerySurface = "FullIQueryable")]
[TKWFExtensionDependency(DependencyType = typeof(TKWF.Ext.Emailing.IEmailSender), MinVersion = "0.1.1")]
[TKWFExtensionDependency(DependencyType = typeof(ISmsCodeService), MinVersion = "0.1.0-preview.0")]
[TKWFExtensionDependency(DependencyType = typeof(TKWF.Ext.Permissions.Abstractions.IPermissionChecker), MinVersion = "0.2.1")]
public partial class AuthCenterExtensionInitializer<TUserInfo> : ExtensionInitializer<TUserInfo>
    where TUserInfo : class, IUserInfo, new()
{
    /// <summary>扩展名称。</summary>
    public override string Name => "AuthCenter";

    /// <summary>扩展描述。</summary>
    public override string Description =>
        "认证中心扩展——令牌体系（RS256 JWT + Refresh rotation + 黑名单）/ 认证矩阵 / 登录保护 / 票据换令牌（PKCE）/ 身份适配层 / 跨系统映射（短信验证码引擎唯一归 SmsCode，本扩展经 SmsCode.Abstractions 委托）/ 标准协议面 v1 2a（Discovery/JWKS/UserInfo/Introspect/Revoke/EndSession，默认关 opt-in）";

    /// <summary>
    /// 注册认证中心服务（按 6 个能力组拆组）：
    /// 基础设施（Options fallback + IRateLimitCheck fallback）→ Token / Account / Login / Authorization / Ticket / OAuth 组。
    /// </summary>
    public override void ConfigureServices(IServiceCollection services)
    {
        // Options 默认值兜底（门面 ctor 依赖 IOptions<AuthCenterOptions>；SG1 [Options] 已在消费方自动绑定 TKWF:AuthCenter 节）
        services.AddOptions<AuthCenterOptions>();

        // 频控 fallback（V4.10.53）：消费方注册 SqlCountRateLimitCheck 可覆盖（TryAdd 语义业务可覆盖）
        services.TryAddSingleton<IRateLimitCheck, MemoryRateLimitCheck>();

        RegisterTokenGroup(services);
        RegisterAccountGroup(services);
        RegisterLoginGroup(services);
        RegisterAuthorizationGroup(services);
        RegisterTicketGroup(services);
        // v0.28.0：OAuth 标准协议面能力组（SPI 适配器/KeyRing 单例 provider/协议门面/管理面；单源清单 AuthCenterCapabilityGroups）
        AuthCenterCapabilityGroups.RegisterGroup(services, AuthCenterCapabilityGroups.OAuth);
        // v0.26.0 WP-C：登录交互能力组（4 因子 + ILoginInteractionCoordinator + ILoginInteractionStepService；紧随 OAuth 组之后）
        AuthCenterCapabilityGroups.RegisterGroup(services, AuthCenterCapabilityGroups.LoginInteraction);
        // v0.27.0 WP-D：Lifecycle 组（SCIM 协议面 + 账号迁移门面）
        AuthCenterCapabilityGroups.RegisterGroup(services, AuthCenterCapabilityGroups.Lifecycle);

        // V0.21.0 黑名单清理周期作业接线（镜像 WeChatOperations 先例）：
        //   IDomainUserAccessor<TUserInfo> 桥（SystemActor）+ 内部系统用户供给器（非泛型作业闭包 TUserInfo）
        //   + 作业类瞬态注册（Worker 经 sp.GetRequiredService(jobType) 解析）
        services.TryAddSingleton<IDomainUserAccessor<TUserInfo>, StandaloneDomainUserAccessor<TUserInfo>>();
        services.AddSingleton<IAuthCenterSystemUserProvider>(sp =>
        {
            var accessor = sp.GetRequiredService<IDomainUserAccessor<TUserInfo>>();
            return new DelegateAuthCenterSystemUserProvider(() => accessor.DomainUser);
        });
        services.AddTransient<AuthTokenBlacklistCleanupJob>();
        services.AddTransient<IBackgroundJob>(sp => sp.GetRequiredService<AuthTokenBlacklistCleanupJob>());
        // v0.28.0：OAuth 会话过期/空闲清理周期作业（对齐黑名单清理先例；IOAuthSessionCleanupService 由 OAuth 能力组提供）
        services.AddTransient<OAuthSessionCleanupJob>();
        services.AddTransient<IBackgroundJob>(sp => sp.GetRequiredService<OAuthSessionCleanupJob>());
    }

    /// <summary>
    /// 幂等初始化——启动期配置诊断（v0.25.0 AC-DIAG-001~006 + v0.28.0 AC-DIAG-010~013；Error 项 fail-fast）
    /// + OAuth 同批配置校验（不新增诊断码）+ KeyRing 单一实例预检（<c>AuthCenterSigningKeyRingProvider.EnsureLoaded()</c>，
    /// 替代旧 <c>TokenService.EnsureKeysLoaded()</c>）+ 周期清理调度（黑名单 + OAuth 会话）+ 客户端只读 seed。
    /// </summary>
    public override async Task InitializeAsync(IServiceProvider sp)
    {
        ArgumentNullException.ThrowIfNull(sp);
        var host = sp.GetRequiredService<DomainHost<TUserInfo>>();
        await using var sysScope = await host.BeginSystemScopeAsync(); // 不传 sp——框架内部建子 scope

        var logger = sp.GetService<ILoggerFactory>()?.CreateLogger("AuthCenter.Startup") ?? NullLogger.Instance;
        var options = sp.GetService<IOptions<AuthCenterOptions>>()?.Value ?? new AuthCenterOptions();
        var endpointOptions = sp.GetService<IOptions<AuthCenterEndpointOptions>>()?.Value;

        // v0.28.0：OAuth 域配置校验（不新增诊断码；非法值 fail-fast 抛 ArgumentException/ArgumentOutOfRangeException）
        AuthCenterStartupDiagnostics.ValidateOAuthConfiguration(options);
        // v0.26.0 WP-C §6.1：登录交互域配置校验（AuthRequestTtlSeconds/SecondFactorProofTtlSeconds/EmailOtp/RateLimits）
        AuthCenterStartupDiagnostics.ValidateLoginInteractionConfiguration(options);
        // v0.27.0 WP-D §5.3：SCIM/迁移域配置校验（不新增诊断码）
        AuthCenterStartupDiagnostics.ValidateScimMigrationConfiguration(options, endpointOptions);

        // v0.25.0 WP-F + v0.28.0 + v0.26.0 WP-C + v0.27.0 WP-D：启动期配置诊断（AC-DIAG-001~009 + 010/011/013/015）——先于 KeyRing 预检，
        // 避免密钥 fail-fast 掩盖配置诊断；Error 项先记日志再 fail-fast，Warning 项仅告警不阻断既有消费方启动；
        // AC-DIAG-008 ④：仅解析 ICredentialProtector 普通单例（不调用、不探测守卫工厂服务、不建作用域）；
        // AC-DIAG-009：在 sysScope.System 内 GetOptionalService<IBusinessAuditWriterAvailability>() 判可用（非守卫投影，不探测守卫工厂接口）
        AuthCenterStartupDiagnostics.LogAndThrowIfErrors(
            logger,
            options,
            AuthCenterStartupDiagnostics.ResolveIsMemoryRateLimit(sp),
            endpointOptions,
            new AuthCenterStartupPrerequisites(sp.GetService<ICredentialProtector>() is not (null or NullCredentialProtector)),
            sysScope.System.GetOptionalService<IBusinessAuditWriterAvailability>() is not null);

        // v0.28.0：KeyRing 单一实例预检（T2 AuthCenterSigningKeyRingProvider.EnsureLoaded()）——失败映射
        // AC-DIAG-011（配置模式 KeyRing 构建 fail-loud）/ AC-DIAG-012（manifest 加载失败或 Active kid ≠ CurrentKid）
        await AuthCenterStartupDiagnostics.EnsureKeyRingLoadedAsync(sp, options, logger).ConfigureAwait(false);

        // V0.21.0：黑名单过期清理周期调度（Enabled=true 且装配 Quartz/Hangfire Provider → EnqueueRecurringAsync；
        // 未装配 Provider → Warning 显式提示可手工调用 ITokenBlacklistCleanupService；配置非法 fail-fast）
        await TryScheduleBlacklistCleanupAsync(sp).ConfigureAwait(false);

        // v0.28.0：OAuth 会话过期/空闲清理周期调度（同黑名单先例；未装配 Provider → Warning 提示可手工调用 IOAuthSessionCleanupService）
        await TryScheduleSessionCleanupAsync(sp).ConfigureAwait(false);

        // v0.28.0：OAuth.SeedClients 只读补缺（DB 权威单源；仅插入不存在的 ClientId，不覆盖既有行；不接受明文 secret）
        await SeedOAuthClientsAsync(sysScope.System, options, logger).ConfigureAwait(false);
    }

    /// <summary>
    /// 注册黑名单清理周期作业（V0.21.0——internal 供单测直调）。
    /// <para>Enabled=false → 不动作；cron 空白/批次非法 → ArgumentException fail-fast；
    /// <see cref="IRecurringBackgroundJobManager"/> 不可解析（仅配 Default 进程内宿主）→ LogWarning 不抛；
    /// Enqueue 失败（非法 cron / Provider 异常）向外传播（启动期显式失败）。</para>
    /// </summary>
    internal static async Task<bool> TryScheduleBlacklistCleanupAsync(IServiceProvider sp)
    {
        var options = sp.GetService<IOptions<AuthCenterOptions>>()?.Value ?? new AuthCenterOptions();
        var cleanup = options.BlacklistCleanup;
        if (!cleanup.Enabled)
            return false;
        if (string.IsNullOrWhiteSpace(cleanup.Cron))
            throw new ArgumentException("AuthCenterOptions.BlacklistCleanup.Cron 不能为空（Unix 5-field cron）", nameof(options));
        if (cleanup.BatchSize < 1 || cleanup.MaxRounds < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "BlacklistCleanup.BatchSize/MaxRounds 必须 >= 1");

        var logger = sp.GetService<ILoggerFactory>()?.CreateLogger("AuthCenter.BlacklistCleanup");
        var manager = sp.GetService<IRecurringBackgroundJobManager>();
        if (manager is null)
        {
            logger?.LogWarning(
                "IRecurringBackgroundJobManager 未注册（未装配 Quartz/Hangfire Provider）——跳过黑名单过期清理周期调度（AuthCenter.BlacklistCleanup.Cron={Cron}）；可手工调用 ITokenBlacklistCleanupService.CleanupExpiredAsync",
                cleanup.Cron);
            return false;
        }

        await manager.EnqueueRecurringAsync<AuthTokenBlacklistCleanupJob>(
            cleanup.Cron, args: null, tenantId: null, runImmediately: false, ct: CancellationToken.None);
        logger?.LogInformation("认证中心黑名单过期清理周期作业已注册（cron={Cron}）", cleanup.Cron);
        return true;
    }

    /// <summary>
    /// 注册 OAuth 会话过期/空闲清理周期作业（v0.28.0——internal 供单测直调；对齐 <see cref="TryScheduleBlacklistCleanupAsync"/> 先例）。
    /// <para><c>OAuth.Cleanup.Enabled=false</c> → 不动作；<c>Cron</c> 空白 → <see cref="ArgumentException"/> fail-fast；
    /// <c>BatchSize/MaxRounds &lt; 1</c> → <see cref="ArgumentOutOfRangeException"/> fail-fast；
    /// <see cref="IRecurringBackgroundJobManager"/> 不可解析 → LogWarning 不抛（提示可手工调用 <c>IOAuthSessionCleanupService</c>）；
    /// Enqueue 失败向外传播（启动期显式失败）。</para>
    /// </summary>
    internal static async Task<bool> TryScheduleSessionCleanupAsync(IServiceProvider sp)
    {
        ArgumentNullException.ThrowIfNull(sp);
        var options = sp.GetService<IOptions<AuthCenterOptions>>()?.Value ?? new AuthCenterOptions();
        var cleanup = options.OAuth?.Cleanup ?? new OAuthSessionCleanupOptions();
        if (!cleanup.Enabled)
            return false;
        if (string.IsNullOrWhiteSpace(cleanup.Cron))
            throw new ArgumentException("AuthCenterOptions.OAuth.Cleanup.Cron 不能为空（Unix 5-field cron）", nameof(options));
        if (cleanup.BatchSize < 1 || cleanup.MaxRounds < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "OAuth.Cleanup.BatchSize/MaxRounds 必须 >= 1");

        var logger = sp.GetService<ILoggerFactory>()?.CreateLogger("AuthCenter.OAuthSessionCleanup");
        var manager = sp.GetService<IRecurringBackgroundJobManager>();
        if (manager is null)
        {
            logger?.LogWarning(
                "IRecurringBackgroundJobManager 未注册（未装配 Quartz/Hangfire Provider）——跳过 OAuth 会话过期清理周期调度（AuthCenter.OAuth.Cleanup.Cron={Cron}）；可手工调用 IOAuthSessionCleanupService.CleanupExpiredAsync",
                cleanup.Cron);
            return false;
        }

        await manager.EnqueueRecurringAsync<OAuthSessionCleanupJob>(
            cleanup.Cron, args: null, tenantId: null, runImmediately: false, ct: CancellationToken.None);
        logger?.LogInformation("认证中心 OAuth 会话过期清理周期作业已注册（cron={Cron}）", cleanup.Cron);
        return true;
    }

    /// <summary>
    /// 校验 <c>OAuth.SeedClients</c> 列表（v0.28.0——internal 供单测直调）：逐项规则 + 列表内 <c>ClientId</c> 不得重复。
    /// </summary>
    internal static void ValidateSeedClients(IReadOnlyList<OAuthSeedClientOptions>? seeds)
    {
        if (seeds is null || seeds.Count == 0)
            return;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var seed in seeds)
        {
            if (seed is null)
                throw new ArgumentException("AuthCenterOptions.OAuth.SeedClients 不得包含 null 项", nameof(seeds));
            ValidateSeedClient(seed);
            var clientId = seed.ClientId.Trim();
            if (!seen.Add(clientId))
                throw new ArgumentException($"AuthCenterOptions.OAuth.SeedClients 存在重复 ClientId '{clientId}'", nameof(seeds));
        }
    }

    /// <summary>
    /// 校验单个 <c>SeedClients</c> 项（v0.28.0 §4.1——DB 为权威单源，seed 只补缺；不接受明文 secret）：
    /// <c>ClientId</c> 非空、<c>ClientType</c> ∈ {1 Confidential, 2 Public}；
    /// Public 必须 <c>SecretHash</c> 为空且 <c>AuthMethods=["none"]</c>；
    /// Confidential 必须 <c>SecretHash</c> 为 <c>sha256:&lt;64 位 hex&gt;</c> 且 <c>AuthMethods</c> 不含 <c>none</c>；
    /// 含 <c>client_credentials</c> 授权类型时必须配置 <c>Audiences</c>。
    /// </summary>
    internal static void ValidateSeedClient(OAuthSeedClientOptions seed)
    {
        ArgumentNullException.ThrowIfNull(seed);
        var clientId = seed.ClientId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(clientId))
            throw new ArgumentException("AuthCenterOptions.OAuth.SeedClients 项 ClientId 不能为空", nameof(seed));
        if (clientId.Contains(':'))
            throw new ArgumentException(
                $"OAuth.SeedClients['{clientId}'] 的 ClientId 不得包含 ':'（SCIM Secret Token 约定 {{client_id}}:{{client_secret}} 的切分分隔符）", nameof(seed));

        if (seed.ClientType is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(
                nameof(seed), seed.ClientType,
                $"OAuth.SeedClients['{clientId}'].ClientType 仅允许 1=Confidential / 2=Public");
        }

        var methods = seed.AuthMethods ?? [];
        if (seed.ClientType == 2)
        {
            if (!string.IsNullOrWhiteSpace(seed.SecretHash))
            {
                throw new ArgumentException(
                    $"OAuth.SeedClients['{clientId}'] 为 Public 客户端，不得配置 SecretHash（Public 必须 SecretHash=null）", nameof(seed));
            }

            if (methods.Length != 1 || !string.Equals(methods[0], "none", StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"OAuth.SeedClients['{clientId}'] 为 Public 客户端，AuthMethods 必须为 [\"none\"]", nameof(seed));
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(seed.SecretHash) || !IsValidSecretHashFormat(seed.SecretHash))
            {
                throw new ArgumentException(
                    $"OAuth.SeedClients['{clientId}']（Confidential）必须提供 SecretHash 且格式为 sha256:<64 位 hex>（不接受明文 secret）", nameof(seed));
            }

            if (methods.Length == 0 || methods.Any(m => string.IsNullOrWhiteSpace(m) || string.Equals(m, "none", StringComparison.Ordinal)))
            {
                throw new ArgumentException(
                    $"OAuth.SeedClients['{clientId}']（Confidential）的 AuthMethods 不能为空且不得包含 none", nameof(seed));
            }
        }

        var grantTypes = seed.GrantTypes ?? [];
        if (grantTypes.Any(g => string.Equals(g, "client_credentials", StringComparison.Ordinal))
            && (seed.Audiences is null || seed.Audiences.Length == 0))
        {
            throw new ArgumentException(
                $"OAuth.SeedClients['{clientId}'] 含 client_credentials 授权类型时必须配置 Audiences", nameof(seed));
        }
    }

    /// <summary>
    /// <c>SeedClients</c> 项 → <see cref="OAuthClientEntity"/>（JSON 数组列固定序列化，空数组存 <c>[]</c>；UTC 时间列）。
    /// </summary>
    internal static OAuthClientEntity ToSeedClientEntity(OAuthSeedClientOptions seed)
    {
        ArgumentNullException.ThrowIfNull(seed);
        var now = DateTime.UtcNow;
        return new OAuthClientEntity
        {
            ClientId = seed.ClientId.Trim(),
            ClientType = seed.ClientType,
            SecretHash = seed.ClientType == 2 ? null : seed.SecretHash,
            AuthMethods = JsonSerializer.Serialize(seed.AuthMethods ?? []),
            RedirectUris = JsonSerializer.Serialize(seed.RedirectUris ?? []),
            PostLogoutRedirectUris = JsonSerializer.Serialize(seed.PostLogoutRedirectUris ?? []),
            GrantTypes = JsonSerializer.Serialize(seed.GrantTypes ?? []),
            Scopes = JsonSerializer.Serialize(seed.Scopes ?? []),
            Audiences = JsonSerializer.Serialize(seed.Audiences ?? []),
            RequirePkce = seed.RequirePkce,
            Trusted = seed.Trusted,
            IsEnabled = seed.IsEnabled,
            CreateTime = now,
            UpdateTime = now,
        };
    }

    /// <summary>
    /// <c>OAuth.SeedClients</c> 只读补缺（v0.28.0 §4.1）：先整体校验（非法配置 fail-fast，不产生半写入），
    /// 再对 DB 不存在的 <c>ClientId</c> 插入；已存在行跳过不更新（DB 权威单源；删除/轮换只走管理 API）。
    /// 返回新增行数。
    /// </summary>
    internal static async Task<int> SeedOAuthClientsAsync(
        IDomainUser systemUser,
        AuthCenterOptions options,
        ILogger? logger = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(systemUser);
        ArgumentNullException.ThrowIfNull(options);
        var seeds = options.OAuth?.SeedClients;
        if (seeds is null || seeds.Count == 0)
            return 0;

        ValidateSeedClients(seeds);

        var dataService = systemUser.Use<OAuthClientEntityDataService>();
        var inserted = 0;
        foreach (var seed in seeds)
        {
            var clientId = seed.ClientId.Trim();
            var existing = await dataService.EntityGetAsync(r => r.ClientId == clientId, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                logger?.LogInformation("OAuth.SeedClients：ClientId={ClientId} 已存在，跳过（不覆盖既有行）", clientId);
                continue;
            }

            try
            {
                await dataService.EntityCreateAsync(ToSeedClientEntity(seed), ct).ConfigureAwait(false);
                inserted++;
                logger?.LogInformation("OAuth.SeedClients：已新增 ClientId={ClientId}", clientId);
            }
            catch (Exception ex) when (OAuthStoreMapping.IsUniqueConstraintViolation(ex))
            {
                // P2-4：多实例首次同时启动并发 seed——先查后插非原子，唯一索引冲突视为「已存在」幂等跳过
                logger?.LogInformation("OAuth.SeedClients：ClientId={ClientId} 并发已由其它实例写入，跳过", clientId);
            }
        }

        return inserted;
    }

    /// <summary>SecretHash 格式校验：<c>sha256:</c> + 64 位十六进制（仅存散列，不接受明文 secret）。</summary>
    private static bool IsValidSecretHashFormat(string? value)
    {
        const string prefix = "sha256:";
        if (string.IsNullOrEmpty(value) || !value.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        var hex = value.AsSpan(prefix.Length);
        if (hex.Length != 64)
            return false;
        foreach (var ch in hex)
        {
            if (!Uri.IsHexDigit(ch))
                return false;
        }

        return true;
    }
}
