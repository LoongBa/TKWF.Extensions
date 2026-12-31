using TKWF.Ext.Testing.Shared;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;

namespace TKWF.Ext.Emailing.Tests;

/// <summary>
/// SmtpEmailSender 测试（A5 Store-debt cleanup 后；v0.5.0 领域自治整改）——记录写入经真实
/// <see cref="EmailRecordEntityDataService"/>（域帧内经 ambient user <c>User.Use</c> 解析）+ SQLite 内存库。
/// </summary>
public class SmtpEmailSenderTests
{
    private static (SmtpEmailSender Sender, IFreeSql Fsql, FakeLogger<SmtpEmailSender> Logger, IServiceProvider Provider) CreateSender(
        bool isEnabled = true,
        string smtpHost = "localhost",
        int smtpPort = 25)
    {
        var logger = new FakeLogger<SmtpEmailSender>();
        var options = Options.Create(new EmailingOptions
        {
            SmtpHost = smtpHost,
            SmtpPort = smtpPort,
            SmtpUser = "user",
            SmtpPassword = "pass",
            DefaultFrom = "default@example.com",
            IsEnabled = isEnabled
        });

        var fsql = TestFreeSqlFactory.CreateSqlite("Data Source=:memory:", isDevelopment: true);
        fsql.CodeFirst.SyncStructure<EmailRecordEntity>();

        var services = new ServiceCollection();
        services.AddSingleton<IFreeSql>(fsql);
        services.AddSingleton<UnitOfWorkManager>();
        services.AddSingleton<DomainScopeConcurrencyGuard>();
        services.AddSingleton<IEntityDAC<EmailRecordEntity>, FreeSqlEntityDAC<EmailRecordEntity>>();
        var provider = services.BuildServiceProvider();
        var sender = new SmtpEmailSender(options, logger);
        return (sender, fsql, logger, provider);
    }

    private static List<EmailRecordEntity> SavedRecords(IFreeSql fsql)
        => fsql.Select<EmailRecordEntity>().ToList();

    [Fact]
    public async Task SendAsync_NullMessage_LogsWarningAndDoesNotThrow()
    {
        var (sender, fsql, logger, _) = CreateSender();

        await sender.SendAsync(null!, ct: TestContext.Current.CancellationToken);

        Assert.Empty(SavedRecords(fsql));
        Assert.Single(logger.Warnings);
        Assert.Contains("message 为 null", logger.Warnings[0]);
    }

    [Fact]
    public async Task SendAsync_Disabled_LogsWarningAndDoesNotThrow()
    {
        var (sender, fsql, logger, _) = CreateSender(isEnabled: false);
        var message = new EmailMessage { To = "test@example.com", Subject = "Hello" };

        await sender.SendAsync(message, ct: TestContext.Current.CancellationToken);

        Assert.Empty(SavedRecords(fsql));
        Assert.Single(logger.Warnings);
        Assert.Contains("已禁用", logger.Warnings[0]);
    }

    [Fact]
    public async Task SendAsync_SmtpConnectionFails_LogsWarningAndRecordsFailure()
    {
        var (sender, fsql, logger, provider) = CreateSender(smtpHost: "127.0.0.1", smtpPort: 19999);
        var message = new EmailMessage
        {
            To = "test@example.com",
            Subject = "Test",
            Body = "Hello"
        };

        await EmailingTestFrame.RunInFrameAsync(provider, () => sender.SendAsync(message, TestContext.Current.CancellationToken));

        var records = SavedRecords(fsql);
        Assert.Single(records);
        Assert.Equal("Failed", records[0].Status);
        Assert.NotNull(records[0].ErrorMessage);
        Assert.Contains(logger.Warnings, w => w.Contains("邮件发送失败"));
    }

    [Fact]
    public async Task SendAsync_UsesDefaultFrom_WhenMessageFromIsNull()
    {
        var (sender, fsql, _, provider) = CreateSender();
        var message = new EmailMessage
        {
            To = "test@example.com",
            From = null,
            Subject = "Test From Default"
        };

        await EmailingTestFrame.RunInFrameAsync(provider, () => sender.SendAsync(message, TestContext.Current.CancellationToken));

        var records = SavedRecords(fsql);
        Assert.Single(records);
        Assert.Equal("default@example.com", records[0].From);
    }

    [Fact]
    public void Constructor_NullOptionsOrLogger_Throws()
    {
        var logger = new FakeLogger<SmtpEmailSender>();
        var options = Options.Create(new EmailingOptions());
        Assert.Throws<ArgumentNullException>(() => new SmtpEmailSender(null!, logger));
        Assert.Throws<ArgumentNullException>(() => new SmtpEmailSender(options, null!));
    }

    [Fact]
    public async Task SendAsync_OutsideDomainFrame_RecordsSkippedWithWarning_NoThrow()
    {
        var (sender, fsql, logger, _) = CreateSender(smtpHost: "127.0.0.1", smtpPort: 19999);
        var message = new EmailMessage { To = "test@example.com", Subject = "Test", Body = "Hello" };

        await sender.SendAsync(message, TestContext.Current.CancellationToken);

        Assert.Empty(SavedRecords(fsql));
        Assert.Contains(logger.Warnings, w => w.Contains("域 AOP 帧"));
        Assert.Contains(logger.Warnings, w => w.Contains("邮件发送失败"));
    }

    private sealed class FakeLogger<T> : ILogger<T>
    {
        public List<string> Warnings { get; } = [];
        public List<string> Informations { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = formatter(state, exception);
            if (logLevel == LogLevel.Warning) Warnings.Add(text);
            else if (logLevel == LogLevel.Information) Informations.Add(text);
        }
    }
}
