using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.BackgroundJobs;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.AuthCenter;

/// <summary>
/// OAuth 会话过期清理周期作业（v0.28.0 §4.5——完全对齐 <see cref="AuthTokenBlacklistCleanupJob"/> 先例）：
/// <c>[BackgroundJob]</c> 注册 + Initializer 启动期经 <c>IRecurringBackgroundJobManager.EnqueueRecurringAsync&lt;OAuthSessionCleanupJob&gt;</c>
/// 周期调度（领域节 <c>TKWF:AuthCenter:OAuth:Cleanup</c>；<c>Enabled=false</c> → 不动作）。
/// <para>执行帧：BackgroundJobWorker SystemActor（经 <see cref="IAuthCenterSystemUserProvider"/> 取系统用户后
/// <c>User.Use&lt;IOAuthSessionCleanupService&gt;().CleanupExpiredAsync(batchSize, maxRounds, ct)</c>）。
/// SystemActor 缺失 → Warning 跳过本次（不抛）；清理幂等（只删 <c>ExpiresAt &lt;= now</c> 行）；其它失败向外传播（Worker 记录失败）。</para>
/// </summary>
[BackgroundJob(DisplayName = "认证中心 OAuth 会话过期清理")]
public sealed class OAuthSessionCleanupJob : IBackgroundJob
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IOptions<AuthCenterOptions> _options;
    private readonly ILogger<OAuthSessionCleanupJob>? _logger;

    public OAuthSessionCleanupJob(
        IServiceProvider serviceProvider,
        IOptions<AuthCenterOptions> options,
        ILogger<OAuthSessionCleanupJob>? logger = null)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(object args, CancellationToken ct = default)
    {
        var cleanup = _options.Value.OAuth.Cleanup;
        if (!cleanup.Enabled)
            return;

        IDomainUser user;
        try
        {
            user = _serviceProvider.GetRequiredService<IAuthCenterSystemUserProvider>().GetSystemUser();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "认证中心 OAuth 会话清理作业：SystemActor 用户帧缺失——无法访问清理服务（跳过本次；检查 BackgroundJob Worker 装配）");
            return;
        }

        var deleted = await user.Use<IOAuthSessionCleanupService>()
            .CleanupExpiredAsync(cleanup.BatchSize, cleanup.MaxRounds, ct);
        _logger?.LogInformation("认证中心 OAuth 会话过期清理完成：删除 {Deleted} 行", deleted);
    }
}
