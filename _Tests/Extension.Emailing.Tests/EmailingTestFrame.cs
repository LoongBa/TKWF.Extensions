using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Interception;
using TKWF.Ext.Testing.Shared;

namespace TKWF.Ext.Emailing.Tests;

/// <summary>
/// 邮件发送测试域帧辅助——驱动真实生产拦截器（<see cref="StaticDomainInterceptor"/>）构造 AOP 帧，
/// 使 <c>StaticDomainInterceptor.CurrentContext.DomainUser</c> 可读（SmtpEmailSender 记录写入经 ambient user 解析
/// <see cref="EmailRecordEntityDataService"/>，v0.5.0 领域自治整改）。BindScope 为进程级静态，信号量串行化防并行串扰。
/// </summary>
internal static class EmailingTestFrame
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task RunInFrameAsync(IServiceProvider provider, Func<Task> action)
    {
        var user = new DomainUser<TestUserInfo> { UserInfo = new TestUserInfo("u-1", "测试") };
        var interceptor = new StaticDomainInterceptor(
            new TestFrameHost(user),
            provider.GetRequiredService<IServiceScopeFactory>());
        var context = new InvocationContext(new object(), new FrameTarget(), nameof(FrameTarget.Invoke), []);

        await Gate.WaitAsync();
        try
        {
            DomainUser<TestUserInfo>.BindScope(provider);
            try
            {
                await interceptor.InterceptAsync(context, action);
            }
            finally
            {
                DomainUser<TestUserInfo>.UnBindScope();
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private sealed class FrameTarget
    {
        public void Invoke() { }
    }

    private sealed class TestFrameHost(DomainUser<TestUserInfo> user) : IDomainHost
    {
        public DomainContext NewDomainContext(InvocationContext invocation, IServiceProvider sp)
            => new DomainContext<TestUserInfo>(user, invocation, new DomainContracts<TestUserInfo>(), sp, NullLoggerFactory.Instance);

        public IReadOnlyList<DomainFilterAttribute> GlobalFilters => Array.Empty<DomainFilterAttribute>();
        public ILoggerFactory LoggerFactory => NullLoggerFactory.Instance;
        public DefaultExceptionLoggerFactory? ExceptionLoggerFactory => null;
    }
}
