using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain;
using TKW.Framework.Domain.BackgroundJobs;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.RateLimitChecks;
using TKWF.Ext.SmsCode;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// 认证中心扩展初始化器——v0.20.0 Phase 3（P3-1/P3-2/P3-3）：凭证/凭证切片契约（Abstractions）与 12 个单切片适配器；
/// 装配按能力组拆分为 partial 文件（Token / Account / Login / Authorization / Ticket），组清单单源
/// <see cref="AuthCenterCapabilityGroups"/>；保持 <c>AddConstructibleService</c> 守卫工厂、Domain/Web 正交、DataService 零手注册。
/// <para>v0.20.0 Phase 2c：短信统一委托 SmsCode（<see cref="ISmsCodeService"/>，缺引擎 503 <c>SMS_CODE_ENGINE_NOT_ENABLED</c>）。</para>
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
        "认证中心扩展——令牌体系（RS256 JWT + Refresh rotation + 黑名单）/ 认证矩阵 / 登录保护 / 票据换令牌（PKCE）/ 身份适配层 / 跨系统映射（短信验证码引擎唯一归 SmsCode，本扩展经 SmsCode.Abstractions 委托）";

    /// <summary>
    /// 注册认证中心服务（按 5 个能力组拆组）：
    /// 基础设施（Options fallback + IRateLimitCheck fallback）→ Token / Account / Login / Authorization / Ticket 组。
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
    }

    /// <summary>
    /// 幂等初始化——启动期配置诊断（v0.25.0 WP-F：AC-DIAG-001~006，重复 kid 等 Error 项 fail-fast）
    /// + 签名密钥 fail-fast 预检（生产缺 Issuer/密钥 → InvalidOperationException 拒绝启动；开发自动生成临时密钥 + Warning）。
    /// </summary>
    public override async Task InitializeAsync(IServiceProvider sp)
    {
        var host = sp.GetRequiredService<DomainHost<TUserInfo>>();
        await using var sysScope = await host.BeginSystemScopeAsync(); // 不传 sp——框架内部建子 scope

        // v0.25.0 WP-F：启动期配置诊断（AC-DIAG-001~006）——先于 EnsureKeysLoaded，避免密钥 fail-fast 掩盖配置诊断；
        // Error 项先记日志再 fail-fast（重复 kid），Warning 项仅告警不阻断既有消费方启动
        AuthCenterStartupDiagnostics.LogAndThrowIfErrors(
            sp.GetService<ILoggerFactory>()?.CreateLogger("AuthCenter.Startup") ?? NullLogger.Instance,
            sp.GetService<IOptions<AuthCenterOptions>>()?.Value ?? new AuthCenterOptions(),
            AuthCenterStartupDiagnostics.ResolveIsMemoryRateLimit(sp));

        var tokenService = sysScope.System.Use<ITokenService>();
        if (tokenService is TokenService concrete)
            concrete.EnsureKeysLoaded(); // 触发 _keys 懒加载（生产 fail-fast）

        // V0.21.0：黑名单过期清理周期调度（Enabled=true 且装配 Quartz/Hangfire Provider → EnqueueRecurringAsync；
        // 未装配 Provider → Warning 显式提示可手工调用 ITokenBlacklistCleanupService；配置非法 fail-fast）
        await TryScheduleBlacklistCleanupAsync(sp).ConfigureAwait(false);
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
}
