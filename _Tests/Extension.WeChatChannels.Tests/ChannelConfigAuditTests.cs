using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Events;
using TKWF.Ext.AuditLogging;
using TKWF.Ext.Federation;
using TKWF.Ext.Testing.Shared;
using TKWF.Ext.WeChatChannels;

namespace TKWF.Ext.WeChatChannels.Tests;

/// <summary>
/// V0.3.0 领域业务审计测试（故障注入 + 未装配/NoAudit 可选语义）——实现测试替身覆盖 <see cref="IBusinessAuditWriter"/>
/// 验证严格失败时按事务形态回滚（RecordingTransactionManager：Begin→Rollback 结构）且不发布事件；
/// 真实 AuditLogging 落库与脱敏断言见 <see cref="RealAuditLoggingTests"/>。
/// </summary>
public class ChannelConfigAuditTests : WeChatChannelsTestHost
{
    private sealed class TestAvailability : IBusinessAuditWriterAvailability { }

    private sealed class RecordingAuditWriter : IBusinessAuditWriter
    {
        public List<BusinessAuditEntry> Entries { get; } = new();
        public bool ThrowOnStrict { get; set; }

        public Task SaveAsync(BusinessAuditEntry entry, CancellationToken ct = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }

        public Task SaveBatchAsync(IReadOnlyList<BusinessAuditEntry> entries, CancellationToken ct = default)
        {
            Entries.AddRange(entries);
            return Task.CompletedTask;
        }

        public Task SaveStrictAsync(BusinessAuditEntry entry, CancellationToken ct = default)
        {
            if (ThrowOnStrict) throw new InvalidOperationException("audit-down");
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingEventBus : ILocalEventBus
    {
        public List<object> Events { get; } = new();

        public Task PublishAsync<TEvent>(TEvent eventData) where TEvent : class
        {
            Events.Add(eventData);
            return Task.CompletedTask;
        }

        public Task PostAsync<TEvent>(TEvent eventData) where TEvent : class
        {
            Events.Add(eventData);
            return Task.CompletedTask;
        }

        public Task PublishAsync(Type eventType, object eventData)
        {
            Events.Add(eventData);
            return Task.CompletedTask;
        }

        public Task<DispatchResult> DispatchForInboxAsync(Type eventType, object eventData, bool waitForDispatch, CancellationToken ct)
            => Task.FromResult(DispatchResult.Empty);

        public IDisposable Subscribe<TEvent>(ILocalEventHandler<TEvent> handler) where TEvent : class
            => new NoopDisposable();

        private sealed class NoopDisposable : IDisposable { public void Dispose() { } }
    }

    private readonly RecordingAuditWriter _writer = new();
    private readonly RecordingEventBus _eventBus = new();

    public ChannelConfigAuditTests()
    {
        ExtraServices = s =>
        {
            s.AddSingleton<IBusinessAuditWriter>(_writer);
            s.AddSingleton<IBusinessAuditWriterAvailability, TestAvailability>();
            s.AddSingleton<ILocalEventBus>(_eventBus);
        };
    }

    private static SaveChannelRequest Request(long? id, string channelId, string appId, string? appSecret = null, bool enabled = true) =>
        new(Id: id, ChannelId: channelId, AppId: appId, DisplayName: "审计测试", IsEnabled: enabled,
            ChannelType: "wechat_event", AppSecret: appSecret);

    [Fact]
    public async Task CreateUpdateDelete_WritesAudit_AndPublishesEvents_AfterCommit()
    {
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();

        var id = await service.SaveChannelAsync(Request(null, "ch-audit", "wx-audit", appSecret: "super-secret-value"), ct);
        Assert.Single(_writer.Entries);
        Assert.Single(_eventBus.Events);
        Assert.Equal(1, TransactionManager.BeginCount);
        Assert.Equal(1, TransactionManager.CommitCount);
        Assert.Equal(0, TransactionManager.RollbackCount);
        var created = _writer.Entries[0];
        Assert.Equal(AuditActionType.Created, created.ActionType);
        Assert.Equal("WeChatChannels.Channel", created.Target.TargetType);
        Assert.Equal("ch-audit", created.Target.TargetId);
        Assert.Equal("user-42", created.Actor.Id);
        Assert.Null(created.Before);
        Assert.NotNull(created.After);

        await service.SaveChannelAsync(Request(id, "ch-audit", "wx-audit", appSecret: "rotated-secret-value", enabled: false), ct);
        Assert.Equal(2, _writer.Entries.Count);
        Assert.Equal(2, _eventBus.Events.Count);
        Assert.Equal(2, TransactionManager.BeginCount);
        Assert.Equal(2, TransactionManager.CommitCount);
        var updated = _writer.Entries[1];
        Assert.Equal(AuditActionType.Updated, updated.ActionType);
        Assert.NotNull(updated.Before);
        Assert.NotNull(updated.After);
        Assert.Contains("credentialRotated=True", updated.Summary);
        Assert.Contains("appSecretRotated=True", updated.Summary);
        Assert.Contains("enabled=True->False", updated.Summary);

        Assert.True(await service.DeleteChannelAsync(id, ct));
        Assert.Equal(3, _writer.Entries.Count);
        Assert.Equal(3, _eventBus.Events.Count);
        Assert.Equal(3, TransactionManager.BeginCount);
        Assert.Equal(3, TransactionManager.CommitCount);
        var deleted = _writer.Entries[2];
        Assert.Equal(AuditActionType.Deleted, deleted.ActionType);
        Assert.NotNull(deleted.Before);
        Assert.Null(deleted.After);

        var json = JsonSerializer.Serialize(_writer.Entries);
        Assert.DoesNotContain("super-secret-value", json);
        Assert.DoesNotContain("rotated-secret-value", json);
        Assert.All(_eventBus.Events, e => Assert.IsType<ChannelConfigChanged>(e));
    }

    /// <summary>审计严格失败 → 事务按形态回滚（RecordingTransactionManager: Begin→Rollback，无 Commit）且不发布事件。
    /// 说明：按 docs/测试约定-SQLite物理事务与Noop限制.md §2.2，SQLite + Recording 仅验证结构调用；
    /// 物理原子性（异常后 DB 无部分成功）归属 PostgreSQL 环境验证边界（不在 SQLite 上断言）。</summary>
    [Fact]
    public async Task AuditStrictFailure_RollsBackTransaction_AndDoesNotPublishEvent()
    {
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();

        _writer.ThrowOnStrict = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveChannelAsync(Request(null, "ch-audit-fail", "wx-audit-fail", appSecret: "secret-x"), ct));
        Assert.Equal(1, TransactionManager.BeginCount);
        Assert.Equal(0, TransactionManager.CommitCount);
        Assert.Equal(1, TransactionManager.RollbackCount);
        Assert.Empty(_writer.Entries);
        Assert.Empty(_eventBus.Events);

        // 创建成功后可验证更新失败回滚结构（旧值保持不在 SQLite Recording 下断言——物理原子性归 PG）
        _writer.ThrowOnStrict = false;
        var id = await service.SaveChannelAsync(Request(null, "ch-audit-update", "wx-audit-update"), ct);
        _writer.ThrowOnStrict = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveChannelAsync(Request(id, "ch-audit-update", "wx-audit-update", enabled: false), ct));
        Assert.Equal(3, TransactionManager.BeginCount);
        Assert.Equal(1, TransactionManager.CommitCount);
        Assert.Equal(2, TransactionManager.RollbackCount);
        Assert.Single(_writer.Entries);
        Assert.Single(_eventBus.Events);

        // 删除路径审计失败 → Begin→Rollback，不发布删除事件
        _writer.ThrowOnStrict = false;
        Assert.True(await service.DeleteChannelAsync(id, ct));   // 正常删除（第 2 条审计/事件）
        Assert.Equal(2, _writer.Entries.Count);
        Assert.Equal(2, _eventBus.Events.Count);
        // 再建一个通道并让删除审计失败
        var id2 = await service.SaveChannelAsync(Request(null, "ch-audit-del-fail", "wx-audit-del-fail"), ct);
        var entriesBefore = _writer.Entries.Count;
        var eventsBefore = _eventBus.Events.Count;
        _writer.ThrowOnStrict = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteChannelAsync(id2, ct));
        Assert.Equal(entriesBefore, _writer.Entries.Count);
        Assert.Equal(eventsBefore, _eventBus.Events.Count);
        Assert.True(TransactionManager.RollbackCount >= 1);
    }

    [Fact]
    public async Task NoAuditActive_SkipsBusinessAudit_ButWritesChannel()
    {
        using var _ = this;
        var (provider, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();

        var id = await RunInFrameAsync(provider, user,
            () => service.SaveChannelAsync(Request(null, "ch-audit-noaudit", "wx-audit-noaudit"), ct),
            noAudit: true);

        Assert.True(id > 0);
        Assert.Empty(_writer.Entries);
        Assert.NotNull(await service.GetByChannelIdAsync("ch-audit-noaudit", ct));
    }
}

/// <summary>
/// 真实 AuditLogging 装配集成测试（P2-4）——真实 <see cref="AuditLoggingExtensionInitializer{TUserInfo}"/> +
/// 真实 <see cref="IBusinessAuditWriter"/> 守卫工厂 + 真实 <see cref="BusinessAuditEntityDataService"/> 落库；
/// 验证 Create/Update（含凭证轮换）/Delete 审计真实落表且脱敏不泄露凭证。
/// </summary>
public class RealAuditLoggingTests : WeChatChannelsTestHost
{
    public RealAuditLoggingTests()
    {
        ExtraServices = s => new AuditLoggingExtensionInitializer<TestUserInfo>().ConfigureServices(s);
    }

    private static SaveChannelRequest Request(long? id, string channelId, string appId, string? appSecret = null, bool enabled = true) =>
        new(Id: id, ChannelId: channelId, AppId: appId, DisplayName: "真实审计", IsEnabled: enabled,
            ChannelType: "wechat_event", AppSecret: appSecret);

    [Fact]
    public async Task RealAuditLogging_CreateUpdateDelete_PersistsMaskedRows_NoSecrets()
    {
        using var _ = this;
        var (provider, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();
        var fsql = provider.GetRequiredService<IFreeSql>();

        var id = await RunInFrameAsync(provider, user,
            () => service.SaveChannelAsync(Request(null, "ch-real-audit", "wx-real-audit", appSecret: "super-secret-real"), ct));
        await RunInFrameAsync(provider, user,
            () => service.SaveChannelAsync(Request(id, "ch-real-audit", "wx-real-audit", appSecret: "rotated-secret-real", enabled: false), ct));
        await RunInFrameAsync(provider, user, async () =>
        {
            await service.DeleteChannelAsync(id, ct);
            return true;
        });

        var rows = await fsql.Select<BusinessAuditEntity>()
            .Where(e => e.TargetId == "ch-real-audit")
            .OrderBy(e => e.Id)
            .ToListAsync(ct);

        Assert.Equal(3, rows.Count);
        Assert.Equal(AuditActionType.Created, rows[0].ActionType);
        Assert.Equal("WeChatChannels.Channel", rows[0].TargetType);
        Assert.Equal("user-42", rows[0].ActorId);
        Assert.Equal(AuditActionType.Updated, rows[1].ActionType);
        Assert.Contains("credentialRotated=True", rows[1].Summary);
        Assert.Contains("appSecretRotated=True", rows[1].Summary);
        Assert.Equal(AuditActionType.Deleted, rows[2].ActionType);

        var all = JsonSerializer.Serialize(rows);
        Assert.DoesNotContain("super-secret-real", all);
        Assert.DoesNotContain("rotated-secret-real", all);
    }
}

/// <summary>未装配 AuditLogging 时：写操作正常 + Warning 留痕（可选能力显式降级）。</summary>
public class OptionalAuditLoggingTests : WeChatChannelsTestHost
{
    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Entries);
        public void Dispose() { }

        private sealed class CapturingLogger : ILogger
        {
            private readonly List<(LogLevel, string)> _entries;
            public CapturingLogger(List<(LogLevel, string)> entries) => _entries = entries;
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => _entries.Add((logLevel, formatter(state, exception)));
        }
    }

    [Fact]
    public async Task WithoutAuditLogging_WriteSucceeds_AndLogsWarning()
    {
        var providerCapture = new CapturingLoggerProvider();
        ExtraServices = s => s.AddSingleton<ILoggerProvider>(providerCapture);
        using var _ = this;
        var (_, user) = BindScope();
        var ct = TestContext.Current.CancellationToken;
        var service = user.Use<IChannelConfigService>();

        var id = await service.SaveChannelAsync(new SaveChannelRequest(
            Id: null, ChannelId: "ch-no-audit", AppId: "wx-no-audit", DisplayName: "无审计", IsEnabled: true,
            ChannelType: "wechat_event"), ct);

        Assert.True(id > 0);
        Assert.Contains(providerCapture.Entries, e =>
            e.Level == LogLevel.Warning && e.Message.Contains("IBusinessAuditWriter", StringComparison.Ordinal));
    }
}
