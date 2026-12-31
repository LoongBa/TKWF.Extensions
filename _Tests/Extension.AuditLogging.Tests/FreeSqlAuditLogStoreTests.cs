using TKWF.Ext.Testing.Shared;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interception.Auditing;

namespace TKWF.Ext.AuditLogging.Tests;

/// <summary>
/// AuditLogWriter 测试（v0.11.0 领域自治：接线型 Store 经普通 DI 解析，写入须处域 AOP 帧内——
/// 经 <see cref="TKW.Framework.Domain.Interception.StaticDomainInterceptor.CurrentContext"/> 取当前域用户
/// 并 <c>user.Use&lt;AuditLogEntityDataService&gt;()</c>；缺帧 fail-loud）。
/// </summary>
public class AuditLogWriterTests
{
    /// <summary>创建使用 SQLite 内存库的 IFreeSql 实例（每次调用新连接 = 独立内存库）。</summary>
    private static IFreeSql CreateInMemoryFreeSql()
    {
        return TestFreeSqlFactory.CreateSqlite("Data Source=:memory:", isDevelopment: true);
    }

    private static AuditLogEntry SampleEntry(string? correlationId = "corr-001") => new(
        UserName: "testuser",
        UserId: "u123",
        ServiceName: "OrderService",
        MethodName: "CreateOrder",
        ArgumentsJson: "{\"id\":1}",
        ExecutionTime: DateTimeOffset.Parse("2026-01-15T10:30:00+08:00"),
        DurationMs: 42,
        Success: true,
        Exception: null,
        CorrelationId: correlationId);

    /// <summary>BindScope + 帧内执行 action（Store 写入生产路径）。</summary>
    private static async Task RunInProductionFrameAsync(IServiceProvider sp, Func<Task> action)
    {
        DomainUser<TestUserInfo>.BindScope(sp);
        var user = AuditLoggingTestHost.CreateUser();
        await AuditLoggingTestHost.RunInFrameAsync(sp, user, action);
    }

    [Fact]
    public async Task SaveAsync_NormalInsert_PersistsToDatabase()
    {
        // Arrange
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<AuditLogEntity>();
        using var sp = AuditLoggingTestHost.BuildWriterProvider(fsql);
        var store = sp.GetRequiredService<IAuditLogStore>();
        Assert.IsType<AuditLogWriter>(store);
        var entry = SampleEntry();

        // Act — 生产路径：普通 DI 解析 Store，帧内调用 SaveAsync
        await RunInProductionFrameAsync(sp, () => store.SaveAsync(entry, TestContext.Current.CancellationToken));

        // Assert — 经 DataService 业务方法回查（红线：断言不经裸 fsql.Select）
        var dataService = AuditLoggingTestHost.CreateDataService(fsql);
        var saved = await dataService.EntityGetAsync(e => e.CorrelationId == "corr-001", CancellationToken.None);
        Assert.NotNull(saved);
        var entity = saved!;
        Assert.Equal("testuser", entity.UserName);
        Assert.Equal("u123", entity.UserId);
        Assert.Equal("OrderService", entity.ServiceName);
        Assert.Equal("CreateOrder", entity.MethodName);
        Assert.Equal("{\"id\":1}", entity.ArgumentsJson);
        // +08:00 偏移输入必须落 UTC 02:30（旧 .DateTime 写法在 UTC 主机上误存 10:30，差 8 小时）
        Assert.Equal(entry.ExecutionTime.UtcDateTime, entity.ExecutionTime);
        Assert.Equal(DateTimeKind.Utc, entity.ExecutionTime.Kind);
        Assert.Equal(42, entity.DurationMs);
        Assert.True(entity.Success);
        Assert.Null(entity.Exception);
        Assert.Equal("corr-001", entity.CorrelationId);
    }

    [Fact]
    public async Task SaveAsync_DefaultFailClosed_ThrowsAndInvokesHook()
    {
        // Arrange — 使用已 Dispose 的 FreeSql，Insert 必定抛异常；缺省 FailOpen=false → fail-closed 抛出
        var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<AuditLogEntity>();
        var hook = new RecordingFailureHook();
        using var sp = AuditLoggingTestHost.BuildWriterProvider(fsql, configure: s => s.AddSingleton<IAuditFailureHook>(hook));
        var diagnostics = sp.GetRequiredService<AuditDiagnostics>();
        var store = sp.GetRequiredService<IAuditLogStore>();

        // Dispose 后使用 → 抛 ObjectDisposedException
        fsql.Dispose();

        await Assert.ThrowsAnyAsync<Exception>(() =>
            RunInProductionFrameAsync(sp, () => store.SaveAsync(SampleEntry("corr-fail-closed"), TestContext.Current.CancellationToken)));

        var failure = Assert.Single(hook.Failures);
        Assert.Equal(AuditFacet.Invocation, failure.Facet);
        Assert.Equal("corr-fail-closed", failure.CorrelationId);
        Assert.Equal(1, diagnostics.Snapshot().WriteFailures);
    }

    [Fact]
    public async Task SaveAsync_ExplicitFailOpen_LogsWarningAndSwallows()
    {
        // Arrange — 显式 FailOpen=true：失败吞并 + 触发 hook/诊断 + Warning 日志
        var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<AuditLogEntity>();
        var hook = new RecordingFailureHook();
        var logger = new FakeLogger<AuditLogWriter>();
        using var sp = AuditLoggingTestHost.BuildWriterProvider(fsql, failOpen: true, configure: s =>
        {
            s.AddSingleton<IAuditFailureHook>(hook);
            s.AddSingleton<ILogger<AuditLogWriter>>(logger);
        });
        var diagnostics = sp.GetRequiredService<AuditDiagnostics>();
        var store = sp.GetRequiredService<IAuditLogStore>();

        // Dispose 后使用 → 抛 ObjectDisposedException
        fsql.Dispose();

        // Act — 显式 fail-open：不抛异常
        await RunInProductionFrameAsync(sp, () => store.SaveAsync(SampleEntry("corr-fail-open"), TestContext.Current.CancellationToken));

        // Assert — 静默语义保留 + 失败信号完整
        Assert.Single(hook.Failures);
        Assert.Equal(1, diagnostics.Snapshot().WriteFailures);
        Assert.NotEmpty(logger.Warnings);
    }

    [Fact]
    public async Task SaveAsync_OutsideDomainFrame_ThrowsFailLoud()
    {
        // 无域 AOP 帧（StaticDomainInterceptor.CurrentContext 为空）→ fail-loud InvalidOperationException
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<AuditLogEntity>();
        using var sp = AuditLoggingTestHost.BuildWriterProvider(fsql);
        var store = sp.GetRequiredService<IAuditLogStore>();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.SaveAsync(SampleEntry("corr-no-frame"), TestContext.Current.CancellationToken));
        Assert.Contains("域 AOP 帧", ex.Message);
    }

    [Fact]
    public async Task SaveAsync_NullEntry_DoesNotThrow()
    {
        // Arrange
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<AuditLogEntity>();
        using var sp = AuditLoggingTestHost.BuildWriterProvider(fsql);
        var store = sp.GetRequiredService<IAuditLogStore>();

        // Act — null entry should be silently skipped（早退，不触达帧解析）
        await store.SaveAsync(null!, ct: TestContext.Current.CancellationToken);

        // Assert — no records created
        var dataService = AuditLoggingTestHost.CreateDataService(fsql);
        var all = await dataService.EntitySelectAsync(predicate: null, ct: CancellationToken.None);
        Assert.Empty(all);
    }

    [Fact]
    public async Task SaveAsync_FieldAlignment_AllFieldsPreserved()
    {
        // Arrange
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<AuditLogEntity>();
        using var sp = AuditLoggingTestHost.BuildWriterProvider(fsql);
        var store = sp.GetRequiredService<IAuditLogStore>();

        var execTime = new DateTime(2026, 6, 1, 14, 0, 0, DateTimeKind.Utc);
        var entry = new AuditLogEntry(
            UserName: "alice",
            UserId: "a1",
            ServiceName: "PaymentService",
            MethodName: "ProcessPayment",
            ArgumentsJson: "{\"amount\":100}",
            ExecutionTime: execTime,
            DurationMs: 150,
            Success: false,
            Exception: "Insufficient funds",
            CorrelationId: "pay-999"
        );

        // Act
        await RunInProductionFrameAsync(sp, () => store.SaveAsync(entry, TestContext.Current.CancellationToken));

        // Assert — 经 DataService 业务方法回查（红线：断言不经裸 fsql.Select）
        var dataService = AuditLoggingTestHost.CreateDataService(fsql);
        var saved = await dataService.EntityGetAsync(e => e.CorrelationId == "pay-999", CancellationToken.None);
        Assert.NotNull(saved);
        var entity = saved!;
        Assert.Equal("alice", entity.UserName);
        Assert.Equal("a1", entity.UserId);
        Assert.Equal("PaymentService", entity.ServiceName);
        Assert.Equal("ProcessPayment", entity.MethodName);
        Assert.Equal("{\"amount\":100}", entity.ArgumentsJson);
        Assert.Equal(execTime, entity.ExecutionTime, TimeSpan.FromSeconds(1));
        Assert.Equal(150, entity.DurationMs);
        Assert.False(entity.Success);
        Assert.Equal("Insufficient funds", entity.Exception);
        Assert.Equal("pay-999", entity.CorrelationId);
        Assert.True(entity.CreateTime > DateTimeOffset.MinValue);
    }

    [Fact]
    public void Constructor_NullServiceProvider_Throws()
    {
        var logger = new FakeLogger<AuditLogWriter>();
        Assert.Throws<ArgumentNullException>(() => CreateWriter(null!, logger));
    }

    [Fact]
    public void Constructor_NullLogger_Throws()
    {
        var sp = new ServiceCollection().BuildServiceProvider();
        Assert.Throws<ArgumentNullException>(() => CreateWriter(sp, null!));
    }

    [Fact]
    public async Task SaveAsync_MultipleEntries_AllPersisted()
    {
        // Arrange
        using var fsql = CreateInMemoryFreeSql();
        fsql.CodeFirst.SyncStructure<AuditLogEntity>();
        using var sp = AuditLoggingTestHost.BuildWriterProvider(fsql);
        var store = sp.GetRequiredService<IAuditLogStore>();

        // Act
        await RunInProductionFrameAsync(sp, async () =>
        {
            for (int i = 0; i < 5; i++)
            {
                await store.SaveAsync(new AuditLogEntry(
                    UserName: $"user{i}",
                    UserId: $"u{i}",
                    ServiceName: $"Service{i}",
                    MethodName: $"Method{i}",
                    ArgumentsJson: null,
                    ExecutionTime: DateTimeOffset.Now,
                    DurationMs: i * 10,
                    Success: true,
                    Exception: null,
                    CorrelationId: null
                ), ct: TestContext.Current.CancellationToken);
            }
        });

        // Assert — 经 DataService 业务方法回查（红线：断言不经裸 fsql.Select）
        var dataService = AuditLoggingTestHost.CreateDataService(fsql);
        var all = await dataService.EntitySelectAsync(predicate: null, ct: CancellationToken.None);
        Assert.Equal(5, all.Count);
    }

    // ── Test helpers ──

    private static AuditLogWriter CreateWriter(IServiceProvider sp, ILogger<AuditLogWriter> logger)
        => new(
            sp,
            logger,
            new DefaultAuditMaskingPolicy(Array.Empty<string>()),
            new NullAuditFailureHook(),
            new AuditDiagnostics(),
            Options.Create(new AuditFailurePolicyOptions()),
            Options.Create(new AuditEventPublishingOptions()));

    private sealed class RecordingFailureHook : IAuditFailureHook
    {
        public List<AuditPersistFailure> Failures { get; } = new();

        public void OnPersistFailed(AuditPersistFailure failure) => Failures.Add(failure);
    }

    /// <summary>简化 ILogger 桩：捕获 Warning 日志。</summary>
    private sealed class FakeLogger<T> : ILogger<T>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Warnings.Add(formatter(state, exception));
        }
    }
}
