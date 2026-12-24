using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.DataPort;

namespace TKWF.Ext.DataPort.Tests;

/// <summary>
/// V0.2.0 测试——反射临时路径收口 + CreatedBy 链路写入：
/// <list type="bullet">
/// <item>匿名帧经生产宿主（<see cref="DataPortTestHost"/>）验证 CreatedBy == null；</item>
/// <item>认证帧 / System 帧经分层 stub IDomainUser 直接构造门面（已有 IVT；DataImportTaskService 直调路径）；</item>
/// <item>超长 CreatedBy fail-loud（ArgumentException + 记录不落库）、128 边界可写、局部空白 trim、未认证带 UserId 仍 null；</item>
/// <item>PartiallySucceeded 重放保留首次创建人；</item>
/// <item>反射移除元数据断言：DataImportTaskService 无 TryBuildImportDefinition 方法；既有 T1–T11 行为回归保留。</item>
/// </list>
/// </summary>
public class DataImportTaskServiceV020Tests
{
    private const int MaxCreatedByLength = 128;

    private static DataImportTaskService CreateService(DataPortTestHost host, IDomainUser user)
        => new(
            user,
            host.GetRequiredService<IImportService>(),
            Options.Create(new DataPortOptions()),
            NullLogger<DataImportTaskService>.Instance);

    private static FrameDomainUser Frame(
        DataPortTestHost host, bool isAuthenticated, bool isSystemActor = false, string? userId = null)
        => new(host.ServiceProvider)
        {
            IsAuthenticated = isAuthenticated,
            IsSystemActor = isSystemActor,
            UserId = userId,
        };

    // ── 匿名帧（生产宿主路径） ──

    [Fact]
    public async Task ImportAsync_AnonymousFrame_CreatedByIsNull()
    {
        using var host = DataPortTestHost.Create();
        var filePath = await ImportServiceTestData.CreateTempDataFileAsync(3);

        try
        {
            var result = await host.TaskService.ImportAsync(
                filePath, new DataImportTaskServiceTests.CountingBatchAdapter(),
                new ImportBatchOptions(BatchSize: 2, StopOnBatchFailure: false),
                ct: TestContext.Current.CancellationToken);

            var record = await host.TaskService.GetRecordByBatchNoAsync(result.BatchNo, TestContext.Current.CancellationToken);
            Assert.NotNull(record);
            Assert.Null(record!.CreatedBy);
        }
        finally
        {
            System.IO.File.Delete(filePath);
        }
    }

    // ── 认证帧（分层 stub 直接构造门面） ──

    [Fact]
    public async Task ImportAsync_AuthenticatedFrame_WritesTrimmedUserId()
    {
        using var host = DataPortTestHost.Create();
        var filePath = await ImportServiceTestData.CreateTempDataFileAsync(3);

        try
        {
            var service = CreateService(host, Frame(host, isAuthenticated: true, userId: "  user-42  "));
            var result = await service.ImportAsync(
                filePath, new DataImportTaskServiceTests.CountingBatchAdapter(),
                new ImportBatchOptions(BatchSize: 2, StopOnBatchFailure: false),
                ct: TestContext.Current.CancellationToken);

            var record = await service.GetRecordByBatchNoAsync(result.BatchNo, TestContext.Current.CancellationToken);
            Assert.NotNull(record);
            Assert.Equal("user-42", record!.CreatedBy);
        }
        finally
        {
            System.IO.File.Delete(filePath);
        }
    }

    [Fact]
    public async Task ImportAsync_UnauthenticatedFrameWithUserId_CreatedByIsNull()
    {
        using var host = DataPortTestHost.Create();
        var filePath = await ImportServiceTestData.CreateTempDataFileAsync(3);

        try
        {
            // CreatedBy 单源 = IsAuthenticated ? UserId.Trim() : null——未认证帧即便携带 UserId 也不写入
            var service = CreateService(host, Frame(host, isAuthenticated: false, userId: "user-42"));
            var result = await service.ImportAsync(
                filePath, new DataImportTaskServiceTests.CountingBatchAdapter(),
                new ImportBatchOptions(BatchSize: 2, StopOnBatchFailure: false),
                ct: TestContext.Current.CancellationToken);

            var record = await service.GetRecordByBatchNoAsync(result.BatchNo, TestContext.Current.CancellationToken);
            Assert.NotNull(record);
            Assert.Null(record!.CreatedBy);
        }
        finally
        {
            System.IO.File.Delete(filePath);
        }
    }

    // ── System 帧：默认 "system" / 自定义系统身份如实记录 ──

    [Theory]
    [InlineData("system")]
    [InlineData("job-billing")]
    public async Task ImportAsync_SystemFrame_RecordsSystemIdentity(string systemIdentity)
    {
        using var host = DataPortTestHost.Create();
        var filePath = await ImportServiceTestData.CreateTempDataFileAsync(3);

        try
        {
            var service = CreateService(host,
                Frame(host, isAuthenticated: true, isSystemActor: true, userId: systemIdentity));
            var result = await service.ImportAsync(
                filePath, new DataImportTaskServiceTests.CountingBatchAdapter(),
                new ImportBatchOptions(BatchSize: 2, StopOnBatchFailure: false),
                ct: TestContext.Current.CancellationToken);

            var record = await service.GetRecordByBatchNoAsync(result.BatchNo, TestContext.Current.CancellationToken);
            Assert.NotNull(record);
            Assert.Equal(systemIdentity, record!.CreatedBy);
        }
        finally
        {
            System.IO.File.Delete(filePath);
        }
    }

    // ── 超长 fail-loud / 128 边界 ──

    [Fact]
    public async Task ImportAsync_OverlongCreatedBy_ThrowsArgumentException_NoRecordPersisted()
    {
        using var host = DataPortTestHost.Create();
        var filePath = await ImportServiceTestData.CreateTempDataFileAsync(3);

        try
        {
            var service = CreateService(host, Frame(host, isAuthenticated: true,
                userId: new string('u', MaxCreatedByLength + 1)));

            var ex = await Assert.ThrowsAsync<ArgumentException>(() => service.ImportAsync(
                filePath, new DataImportTaskServiceTests.CountingBatchAdapter(),
                new ImportBatchOptions(BatchSize: 2, StopOnBatchFailure: false),
                ct: TestContext.Current.CancellationToken));

            Assert.Contains("CreatedBy", ex.Message);
            Assert.Empty(await host.DataService.EntitySelectAsync(predicate: null, ct: TestContext.Current.CancellationToken));
        }
        finally
        {
            System.IO.File.Delete(filePath);
        }
    }

    [Fact]
    public async Task ImportAsync_MaxLengthCreatedBy_IsAcceptedVerbatim()
    {
        using var host = DataPortTestHost.Create();
        var filePath = await ImportServiceTestData.CreateTempDataFileAsync(3);
        var uid = new string('u', MaxCreatedByLength);

        try
        {
            var service = CreateService(host, Frame(host, isAuthenticated: true, userId: uid));
            var result = await service.ImportAsync(
                filePath, new DataImportTaskServiceTests.CountingBatchAdapter(),
                new ImportBatchOptions(BatchSize: 2, StopOnBatchFailure: false),
                ct: TestContext.Current.CancellationToken);

            var record = await service.GetRecordByBatchNoAsync(result.BatchNo, TestContext.Current.CancellationToken);
            Assert.NotNull(record);
            Assert.Equal(uid, record!.CreatedBy);
        }
        finally
        {
            System.IO.File.Delete(filePath);
        }
    }

    // ── 重放保留首次创建人 ──

    [Fact]
    public async Task Replay_PartiallySucceeded_PreservesFirstCreator()
    {
        using var host = DataPortTestHost.Create();
        var filePath = await ImportServiceTestData.CreateTempDataFileAsync(3);

        try
        {
            var firstService = CreateService(host, Frame(host, isAuthenticated: true, userId: "creator-1"));
            var first = await firstService.ImportAsync(
                filePath, new DataImportTaskServiceTests.CountingBatchAdapter(0),
                new ImportBatchOptions(BatchSize: 2, StopOnBatchFailure: false),
                ct: TestContext.Current.CancellationToken);

            var firstRecord = await firstService.GetRecordByBatchNoAsync(first.BatchNo, TestContext.Current.CancellationToken);
            Assert.Equal("PartiallySucceeded", firstRecord!.Status);
            Assert.Equal("creator-1", firstRecord.CreatedBy);

            // 第二操作人触发失败批次重放 → 复用同记录，CreatedBy 保留首次创建人
            var secondService = CreateService(host, Frame(host, isAuthenticated: true, userId: "creator-2"));
            var second = await secondService.ImportAsync(
                filePath, new DataImportTaskServiceTests.CountingBatchAdapter(),
                new ImportBatchOptions(BatchSize: 2, StopOnBatchFailure: false),
                ct: TestContext.Current.CancellationToken);

            Assert.Equal(first.BatchNo, second.BatchNo);
            var final = await secondService.GetRecordByBatchNoAsync(first.BatchNo, TestContext.Current.CancellationToken);
            Assert.Equal("Succeeded", final!.Status);
            Assert.Equal("creator-1", final.CreatedBy);
        }
        finally
        {
            System.IO.File.Delete(filePath);
        }
    }

    [Fact]
    public async Task Replay_FailedRecord_ResetToProcessing_PreservesFirstCreator()
    {
        using var host = DataPortTestHost.Create();
        var filePath = await ImportServiceTestData.CreateTempDataFileAsync(3);

        try
        {
            var firstService = CreateService(host, Frame(host, isAuthenticated: true, userId: "creator-1"));
            var first = await firstService.ImportAsync(
                filePath, new DataImportTaskServiceTests.CountingBatchAdapter(),
                new ImportBatchOptions(BatchSize: 2, StopOnBatchFailure: false),
                ct: TestContext.Current.CancellationToken);

            // 模拟首跑记录失败态（Failed → 重导走 ResetToProcessingAsync 分支）
            var record = await host.DataService.EntitySelectAsync(
                predicate: r => r.BatchNo == first.BatchNo, ct: TestContext.Current.CancellationToken);
            var row = Assert.Single(record);
            row.Status = "Failed";
            await host.DataService.EntityUpdateAsync(row, TestContext.Current.CancellationToken);

            var secondService = CreateService(host, Frame(host, isAuthenticated: true, userId: "creator-2"));
            var second = await secondService.ImportAsync(
                filePath, new DataImportTaskServiceTests.CountingBatchAdapter(),
                new ImportBatchOptions(BatchSize: 2, StopOnBatchFailure: false),
                ct: TestContext.Current.CancellationToken);

            Assert.Equal(first.BatchNo, second.BatchNo);
            var final = await secondService.GetRecordByBatchNoAsync(first.BatchNo, TestContext.Current.CancellationToken);
            Assert.Equal("Succeeded", final!.Status);
            Assert.Equal("creator-1", final.CreatedBy);
        }
        finally
        {
            System.IO.File.Delete(filePath);
        }
    }

    // ── 反射收口：TryBuildImportDefinition 方法不存在（元数据断言） ──

    [Fact]
    public void ReflectionRemoved_TryBuildImportDefinitionMethodAbsent()
    {
        var method = typeof(DataImportTaskService).GetMethod(
            "TryBuildImportDefinition",
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        Assert.Null(method);
    }

    /// <summary>
    /// 分层 stub IDomainUser——认证/System 帧测试直接构造门面用（对齐 FeatureManagement TestDomainUser）。
    /// DataService 解析走 NoAop 等价：ActivatorUtilities 显式传本 stub 作 IDomainUser，IEntityDAC 从宿主 DI 解析。
    /// </summary>
    private sealed class FrameDomainUser : IDomainUser
    {
        private readonly IServiceProvider _provider;
        private readonly Dictionary<Type, object> _cache = new();

        public FrameDomainUser(IServiceProvider provider) => _provider = provider;

        public bool IsAuthenticated { get; init; }
        public bool IsSystemActor { get; init; }
        public string? UserId { get; init; }
        public string? UserName => UserId;
        public string SessionKey => "test-frame-session";
        public IUserInfo? UserInfo => null;
        public long? TenantId => null;
        public bool IsNoAuditActive => false;
        public bool IsInRole(string role) => false;

        public T Use<T>() where T : IDomainService
        {
            if (_cache.TryGetValue(typeof(T), out var cached) && cached is T existing) return existing;
            var instance = (T)ActivatorUtilities.CreateInstance(_provider, typeof(T), this);
            _cache[typeof(T)] = instance;
            return instance;
        }

        public T GetService<T>() where T : notnull => _provider.GetRequiredService<T>();
        public T GetOptionalService<T>() where T : class => _provider.GetService<T>()!;
        public IEnumerable<T> GetServices<T>() where T : notnull => _provider.GetServices<T>();
    }
}
