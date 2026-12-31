using TKWF.Ext.Testing.Shared;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.Interfaces;
using Xunit;

namespace TKWF.Ext.AuditLogging.Tests;

/// <summary>
/// 业务事实审计写入门面测试（v0.11.0 领域自治）：<c>IBusinessAuditWriter : IDomainService</c>
/// 经生产形态 <c>User.Use&lt;IBusinessAuditWriter&gt;()</c> 帧内解析（AddConstructibleService 守卫工厂），
/// DataService 经基类 <c>User.Use&lt;BusinessAuditEntityDataService&gt;()</c> 懒加载。
/// </summary>
public class BusinessAuditWriterTests
{
    private static IFreeSql CreateInMemoryFreeSql()
        => TestFreeSqlFactory.CreateSqlite("Data Source=:memory:", isDevelopment: true);

    private static ServiceProvider BuildProvider(IFreeSql fsql, Action<IServiceCollection>? configure = null)
        => AuditLoggingTestHost.BuildProductionProvider(fsql, configure);

    private static BusinessAuditEntityDataService CreateDataService(IFreeSql fsql)
        => AuditLoggingTestHost.CreateBusinessDataService(fsql);

    /// <summary>生产解析路径：BindScope + 帧内 <c>user.Use&lt;IBusinessAuditWriter&gt;()</c> 执行 action。</summary>
    private static async Task RunWriterAsync(
        IServiceProvider sp, Func<IBusinessAuditWriter, Task> action)
    {
        var user = AuditLoggingTestHost.CreateUser();
        await AuditLoggingTestHost.RunScopedInFrameAsync(sp, user, async () =>
        {
            var writer = user.Use<IBusinessAuditWriter>();
            await action(writer);
        });
    }

    [Fact]
    public void DefaultFailurePolicy_IsFailClosed()
        => Assert.False(new AuditFailurePolicyOptions().FailOpen);

    [Fact]
    public async Task SaveAsync_PersistsAndMasksBeforeAfter()
    {
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
        var hook = new RecordingFailureHook();
        using var sp = BuildProvider(fsql, s => s.AddSingleton<IAuditFailureHook>(hook));
        var diagnostics = sp.GetRequiredService<AuditDiagnostics>();

        await RunWriterAsync(sp, writer => writer.SaveAsync(new BusinessAuditEntry(
            Actor: AuditActor.Job("contract-expire"),
            Target: new AuditTarget("contract", "c-1"),
            ActionType: AuditActionType.StatusChanged,
            ExecutionTime: DateTimeOffset.UtcNow,
            Summary: "contract paused",
            Before: new Dictionary<string, object?> { ["password"] = "p@ss", ["name"] = "alice" },
            After: new Dictionary<string, object?> { ["status"] = "paused" },
            CorrelationId: "corr-w-1"), CancellationToken.None));

        var saved = await CreateDataService(fsql).EntityGetAsync(x => x.CorrelationId == "corr-w-1", CancellationToken.None);

        Assert.NotNull(saved);
        Assert.Equal("Job", saved!.ActorType);
        Assert.Equal("job:contract-expire", saved.ActorId);
        Assert.Equal("contract", saved.TargetType);
        Assert.Equal("c-1", saved.TargetId);
        Assert.Contains("***", saved.BeforeJson);
        Assert.DoesNotContain("p@ss", saved.BeforeJson);
        Assert.Contains("alice", saved.BeforeJson);
        Assert.Contains("paused", saved.AfterJson);
        Assert.Equal(0, diagnostics.Snapshot().WriteFailures);
        Assert.Empty(hook.Failures);
    }

    [Fact]
    public async Task SaveAsync_ExplicitFailOpen_InvokesHookAndSwallows()
    {
        // 显式 FailOpen=true：写失败吞并 + 恒触发 hook/诊断计数（缺省为 false fail-closed）
        var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
        var hook = new RecordingFailureHook();
        using var sp = BuildProvider(fsql, s =>
        {
            s.Configure<AuditFailurePolicyOptions>(o => o.FailOpen = true);
            s.AddSingleton<IAuditFailureHook>(hook);
        });
        var diagnostics = sp.GetRequiredService<AuditDiagnostics>();

        // 释放底层 FreeSql → DataService 写入失败
        fsql.Dispose();

        await RunWriterAsync(sp, writer => writer.SaveAsync(new BusinessAuditEntry(
            AuditActor.System(),
            new AuditTarget("merchant", "m-1"),
            AuditActionType.Created,
            DateTimeOffset.UtcNow,
            CorrelationId: "corr-w-2"), CancellationToken.None));

        Assert.Equal(1, diagnostics.Snapshot().WriteFailures);
        var failure = Assert.Single(hook.Failures);
        Assert.Equal(AuditFacet.Business, failure.Facet);
        Assert.Equal("corr-w-2", failure.CorrelationId);
    }

    [Fact]
    public async Task SaveAsync_DefaultFailClosed_ThrowsAfterHook()
    {
        // 缺省 FailOpen=false → 写失败抛出（不静默丢失），且 hook/诊断已触发
        var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
        var hook = new RecordingFailureHook();
        using var sp = BuildProvider(fsql, s => s.AddSingleton<IAuditFailureHook>(hook));
        var diagnostics = sp.GetRequiredService<AuditDiagnostics>();

        fsql.Dispose();

        await Assert.ThrowsAnyAsync<Exception>(() => RunWriterAsync(sp, writer => writer.SaveAsync(new BusinessAuditEntry(
            AuditActor.System(),
            new AuditTarget("merchant", "m-2"),
            AuditActionType.Created,
            DateTimeOffset.UtcNow), CancellationToken.None)));

        Assert.Single(hook.Failures);
        Assert.Equal(1, diagnostics.Snapshot().WriteFailures);
    }

    [Fact]
    public async Task SaveStrictAsync_FailOpenTrue_StillThrowsAfterHook()
    {
        var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
        var hook = new RecordingFailureHook();
        using var sp = BuildProvider(fsql, s =>
        {
            s.Configure<AuditFailurePolicyOptions>(o => o.FailOpen = true);
            s.AddSingleton<IAuditFailureHook>(hook);
        });
        var diagnostics = sp.GetRequiredService<AuditDiagnostics>();

        fsql.Dispose();

        await Assert.ThrowsAnyAsync<Exception>(() => RunWriterAsync(sp, writer => writer.SaveStrictAsync(new BusinessAuditEntry(
            AuditActor.System(),
            new AuditTarget("merchant", "m-strict-fail"),
            AuditActionType.Created,
            DateTimeOffset.UtcNow), CancellationToken.None)));

        Assert.Single(hook.Failures);
        Assert.Equal(1, diagnostics.Snapshot().WriteFailures);
    }

    [Fact]
    public async Task SaveAsync_NullActor_Throws()
    {
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
        using var sp = BuildProvider(fsql);

        await Assert.ThrowsAsync<ArgumentNullException>(() => RunWriterAsync(sp, writer => writer.SaveAsync(
            new BusinessAuditEntry(null!, new AuditTarget("merchant", "m"), AuditActionType.Created, DateTimeOffset.UtcNow),
            CancellationToken.None)));
    }

    [Fact]
    public async Task SaveAsync_NullActor_ProviderDerivesActor_Persists()
    {
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
        var provider = new StubActorProvider { Result = AuditActor.System() };
        using var sp = BuildProvider(fsql, s => s.AddSingleton<IAuditActorProvider>(provider));

        await RunWriterAsync(sp, writer => writer.SaveAsync(new BusinessAuditEntry(
            null!, new AuditTarget("merchant", "m-provider"), AuditActionType.Created, DateTimeOffset.UtcNow,
            CorrelationId: "corr-provider-1"), CancellationToken.None));

        var saved = await CreateDataService(fsql).EntityGetAsync(x => x.CorrelationId == "corr-provider-1", CancellationToken.None);
        Assert.NotNull(saved);
        Assert.Equal("System", saved!.ActorType);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task SaveAsync_NullActor_ProviderReturnsNull_ThrowsFailClosed()
    {
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
        var provider = new StubActorProvider { Result = null };
        using var sp = BuildProvider(fsql, s => s.AddSingleton<IAuditActorProvider>(provider));

        await Assert.ThrowsAsync<ArgumentNullException>(() => RunWriterAsync(sp, writer => writer.SaveAsync(
            new BusinessAuditEntry(null!, new AuditTarget("merchant", "m"), AuditActionType.Created, DateTimeOffset.UtcNow),
            CancellationToken.None)));
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task SaveAsync_NullActor_NoActorProviderRegistered_ThrowsFailClosed()
    {
        // 未注册 IAuditActorProvider（NullAuditActorProvider 默认）→ 仍 fail-closed
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
        using var sp = BuildProvider(fsql);

        await Assert.ThrowsAsync<ArgumentNullException>(() => RunWriterAsync(sp, writer => writer.SaveAsync(
            new BusinessAuditEntry(null!, new AuditTarget("merchant", "m-default"), AuditActionType.Created, DateTimeOffset.UtcNow),
            CancellationToken.None)));
    }

    [Fact]
    public async Task SaveAsync_ExplicitActor_ProviderNotCalled()
    {
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
        var provider = new StubActorProvider { Result = AuditActor.System(), ThrowOnCall = true };
        using var sp = BuildProvider(fsql, s => s.AddSingleton<IAuditActorProvider>(provider));

        await RunWriterAsync(sp, writer => writer.SaveAsync(new BusinessAuditEntry(
            AuditActor.User("u1", "alice"), new AuditTarget("merchant", "m-explicit"), AuditActionType.Created,
            DateTimeOffset.UtcNow, CorrelationId: "corr-provider-2"), CancellationToken.None));

        var saved = await CreateDataService(fsql).EntityGetAsync(x => x.CorrelationId == "corr-provider-2", CancellationToken.None);
        Assert.NotNull(saved);
        Assert.Equal("User", saved!.ActorType);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task SaveStrictAsync_NullActor_ProviderDerivesActor_Persists()
    {
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
        var provider = new StubActorProvider { Result = AuditActor.Job("nightly") };
        using var sp = BuildProvider(fsql, s => s.AddSingleton<IAuditActorProvider>(provider));

        await RunWriterAsync(sp, writer => writer.SaveStrictAsync(new BusinessAuditEntry(
            null!, new AuditTarget("merchant", "m-strict"), AuditActionType.Created, DateTimeOffset.UtcNow,
            CorrelationId: "corr-provider-3"), CancellationToken.None));

        var saved = await CreateDataService(fsql).EntityGetAsync(x => x.CorrelationId == "corr-provider-3", CancellationToken.None);
        Assert.NotNull(saved);
        Assert.Equal("Job", saved!.ActorType);
        Assert.Equal("job:nightly", saved.ActorId);
    }

    [Fact]
    public async Task SaveAsync_NonNumericTenant_Throws()
    {
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
        using var sp = BuildProvider(fsql);

        await Assert.ThrowsAsync<ArgumentException>(() => RunWriterAsync(sp, writer => writer.SaveAsync(
            new BusinessAuditEntry(AuditActor.System(), new AuditTarget("merchant", "m"), AuditActionType.Created, DateTimeOffset.UtcNow, TenantId: "abc"),
            CancellationToken.None)));
    }

    [Fact]
    public void Writer_OutsideUseScope_DirectDiResolution_ThrowsGuard()
    {
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<BusinessAuditEntity>();
        using var sp = BuildProvider(fsql);

        Assert.Throws<DomainGuardException>(() => sp.GetRequiredService<IBusinessAuditWriter>());
        Assert.Throws<DomainGuardException>(() => sp.GetRequiredService<BusinessAuditWriter>());
    }

    private sealed class StubActorProvider : IAuditActorProvider
    {
        public AuditActor? Result { get; init; }
        public bool ThrowOnCall { get; init; }
        public int Calls { get; private set; }

        public AuditActor? ResolveActor()
        {
            Calls++;
            if (ThrowOnCall) throw new InvalidOperationException("provider 不应在显式 Actor 时被调用");
            return Result;
        }
    }

    private sealed class RecordingFailureHook : IAuditFailureHook
    {
        public List<AuditPersistFailure> Failures { get; } = new();

        public void OnPersistFailed(AuditPersistFailure failure) => Failures.Add(failure);
    }
}
