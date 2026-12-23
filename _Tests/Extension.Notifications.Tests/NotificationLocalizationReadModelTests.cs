using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.CodeGeneration;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Localization;
using TKWF.Ext.Notifications;

namespace TKWF.Ext.Notifications.Tests;

/// <summary>
/// V0.8.0 D5 定案测试：存储 key+args 快照 + 读时按读者 culture 经 IFrameworkLocalizer 解析 + 发布快照兜底。
/// 串行 collection（CultureSwitcher 修改线程全局 CultureInfo——防并行用例污染）。
/// </summary>
[Collection("NotificationsCultureSwitch")]
public class NotificationLocalizationReadModelTests
{
    private const string Key = "Notifications/Definition_OrderPacked";

    private static (IFreeSql Fsql, NotificationTestHost Host) BuildHost(
        IFrameworkLocalizer? localizer = null, long userId = 1)
    {
        var fsql = NotificationTestHost.CreateInMemoryFreeSql();
        NotificationTestHost.SyncStructure(fsql);
        var host = NotificationTestHost.Build(fsql, s =>
        {
            if (localizer is not null)
                s.AddSingleton<IFrameworkLocalizer>(localizer);
            s.AddSingleton<INotificationDefinitionProvider, PackedDefinitions>();
            s.AddScoped<IDomainUser>(sp =>
            {
                var u = new AuthenticatedStubUser(userId.ToString());
                u.ServiceProvider = sp;
                return u;
            });
        });
        return (fsql, host);
    }

    [Fact]
    public async Task Publish_StoresKeyAndArgsSnapshot_ReadResolvesPerReaderCulture()
    {
        var localizer = new CultureLocalizer();
        var (fsql, host) = BuildHost(localizer);
        using var _ = host;

        // 发布上下文 zh-CN → 快照为中文（兜底文本） + key/args 落库
        using (new CultureSwitcher("zh-CN"))
        {
            await host.Publisher.PublishAsync("OrderPacked", userIds: new long[] { 1 }, ct: TestContext.Current.CancellationToken);
        }

        var entity = await fsql.Select<NotificationEntity>().FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal("订单 A1 已打包", entity.DisplayName);
        Assert.Equal(Key, entity.DisplayNameKey);
        Assert.Equal("[\"A1\"]", entity.DisplayNameArgsJson);

        var svc = host.GetRequiredService<UserNotificationViewQueryService>();

        // 读者 en-US → 英文译文（读时按读者 culture 解析）
        using (new CultureSwitcher("en-US"))
        {
            var inbox = await svc.GetMyInboxAsync(1, 10, ct: TestContext.Current.CancellationToken);
            Assert.Equal("Order A1 packed", Assert.Single(inbox).DisplayName);
        }
        // 读者 zh-CN → 中文译文
        using (new CultureSwitcher("zh-CN"))
        {
            var inbox = await svc.GetMyInboxAsync(1, 10, ct: TestContext.Current.CancellationToken);
            Assert.Equal("订单 A1 已打包", Assert.Single(inbox).DisplayName);
        }
    }

    [Fact]
    public async Task BackgroundJobPublish_DefaultCultureSnapshot_ReaderCultureResolves()
    {
        var localizer = new CultureLocalizer();
        var (fsql, host) = BuildHost(localizer);
        using var _ = host;

        // 后台任务（非 HTTP）= 默认 culture（InvariantCulture）发布
        using (new CultureSwitcher(""))
        {
            await host.Publisher.PublishAsync("OrderPacked", userIds: new long[] { 1 }, ct: TestContext.Current.CancellationToken);
        }

        var entity = await fsql.Select<NotificationEntity>().FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Order A1 packed (default)", entity.DisplayName);   // 快照落默认语言（兜底）
        Assert.Equal(Key, entity.DisplayNameKey);

        var svc = host.GetRequiredService<UserNotificationViewQueryService>();
        using (new CultureSwitcher("zh-CN"))
        {
            var inbox = await svc.GetMyInboxAsync(1, 10, ct: TestContext.Current.CancellationToken);
            Assert.Equal("订单 A1 已打包", Assert.Single(inbox).DisplayName);
        }
    }

    [Fact]
    public async Task Read_LocalizerMissingOrMissOrEmpty_FallsBackToSnapshot()
    {
        // localizer 未注册 → 发布快照=原文；读回退快照
        var (_, hostNo) = BuildHost(localizer: null);
        using (hostNo)
        {
            await hostNo.Publisher.PublishAsync("OrderPacked", userIds: new long[] { 1 }, ct: TestContext.Current.CancellationToken);
            var svc = hostNo.GetRequiredService<UserNotificationViewQueryService>();
            using (new CultureSwitcher("en-US"))
            {
                var inbox = await svc.GetMyInboxAsync(1, 10, ct: TestContext.Current.CancellationToken);
                Assert.Equal("订单已打包", Assert.Single(inbox).DisplayName);
            }
        }

        // localizer 未命中（返回 key）/ 空串 → 发布与读均回退快照原文，key/空串不落库
        var (_, hostMiss) = BuildHost(new ConstantLocalizer(""));
        using (hostMiss)
        {
            await hostMiss.Publisher.PublishAsync("OrderPacked", userIds: new long[] { 1 }, ct: TestContext.Current.CancellationToken);
            var svc = hostMiss.GetRequiredService<UserNotificationViewQueryService>();
            Assert.Equal("订单已打包", Assert.Single(await svc.GetMyInboxAsync(1, 10, ct: TestContext.Current.CancellationToken)).DisplayName);
        }
    }

    [Fact]
    public async Task Read_NoKey_ZeroChange_ColumnsNullAndSnapshotUsed()
    {
        var (fsql, host) = BuildHost(new CultureLocalizer());
        using (host)
        {
            await host.Publisher.PublishAsync(TestNotificationDefinitions.OrderShipped,
                userIds: new long[] { 1 }, ct: TestContext.Current.CancellationToken);
            var entity = await fsql.Select<NotificationEntity>().FirstAsync(TestContext.Current.CancellationToken);
            Assert.Equal("订单已发货", entity.DisplayName);
            Assert.Null(entity.DisplayNameKey);
            Assert.Null(entity.DisplayNameArgsJson);
        }
    }

    [Fact]
    public async Task Read_MissReturnsKey_FallsBackToSnapshot_AndNoKeyValuePersisted()
    {
        var miss = new KeyEchoLocalizer();
        var (fsql, host) = BuildHost(miss);
        using (host)
        {
            using (new CultureSwitcher("zh-CN"))
            {
                await host.Publisher.PublishAsync("OrderPacked", userIds: new long[] { 1 }, ct: TestContext.Current.CancellationToken);
            }
            var entity = await fsql.Select<NotificationEntity>().FirstAsync(TestContext.Current.CancellationToken);
            Assert.Equal("订单已打包", entity.DisplayName);   // 未命中回退原文，key 不落 DisplayName
            Assert.Equal(Key, entity.DisplayNameKey);

            var svc = host.GetRequiredService<UserNotificationViewQueryService>();
            using (new CultureSwitcher("en-US"))
            {
                var inbox = await svc.GetMyInboxAsync(1, 10, ct: TestContext.Current.CancellationToken);
                Assert.Equal("订单已打包", Assert.Single(inbox).DisplayName);
            }
        }
    }

    [Fact]
    public async Task Read_TemplateWithPlaceholder_ButArgsMissing_FallsBackToSnapshot()
    {
        var localizer = new CultureLocalizer();
        var (fsql, host) = BuildHost(localizer);
        using var _ = host;
        using (new CultureSwitcher("zh-CN"))
        {
            await host.Publisher.PublishAsync("OrderPacked", userIds: new long[] { 1 }, ct: TestContext.Current.CancellationToken);
        }
        // 模拟旧行：key 存在但 args NULL → 模板 "订单 {0} 已打包" 不可原样展示，回退快照
        await fsql.Update<NotificationEntity>()
            .Set(n => n.DisplayNameArgsJson, null)
            .Where(n => n.Name == "OrderPacked")
            .ExecuteAffrowsAsync(TestContext.Current.CancellationToken);

        var svc = host.GetRequiredService<UserNotificationViewQueryService>();
        using (new CultureSwitcher("zh-CN"))
        {
            var inbox = await svc.GetMyInboxAsync(1, 10, ct: TestContext.Current.CancellationToken);
            Assert.Equal("订单 A1 已打包", Assert.Single(inbox).DisplayName);
        }
    }

    [Fact]
    public async Task Read_CorruptArgsJson_FallsBackToSnapshot()
    {
        var localizer = new CultureLocalizer();
        var (fsql, host) = BuildHost(localizer);
        using var _ = host;
        using (new CultureSwitcher("zh-CN"))
        {
            await host.Publisher.PublishAsync("OrderPacked", userIds: new long[] { 1 }, ct: TestContext.Current.CancellationToken);
        }

        // 损坏 args JSON（数据缺陷）→ 回退发布快照，不抛
        await fsql.Update<NotificationEntity>()
            .Set(n => n.DisplayNameArgsJson, "{bad-json")
            .Where(n => n.Name == "OrderPacked")
            .ExecuteAffrowsAsync(TestContext.Current.CancellationToken);

        var svc = host.GetRequiredService<UserNotificationViewQueryService>();
        using (new CultureSwitcher("en-US"))
        {
            var inbox = await svc.GetMyInboxAsync(1, 10, ct: TestContext.Current.CancellationToken);
            Assert.Equal("订单 A1 已打包", Assert.Single(inbox).DisplayName);
        }
    }

    [Fact]
    public async Task Publish_AndRead_MalformedTemplateFormatException_FallsBackToSnapshot()
    {
        var localizer = new MalformedFormatLocalizer();
        var (_, host) = BuildHost(localizer);
        using (host)
        {
            using (new CultureSwitcher("zh-CN"))
            {
                await host.Publisher.PublishAsync("OrderPacked", userIds: new long[] { 1 }, ct: TestContext.Current.CancellationToken);
            }
            var svc = host.GetRequiredService<UserNotificationViewQueryService>();
            using (new CultureSwitcher("zh-CN"))
            {
                var inbox = await svc.GetMyInboxAsync(1, 10, ct: TestContext.Current.CancellationToken);
                Assert.Equal("订单已打包", Assert.Single(inbox).DisplayName);
            }
        }
    }

    [Fact]
    public void UserNotificationView_ExposeGraphqlQuery_IsExplicitlyFalse()
    {
        var attr = typeof(UserNotificationView).GetCustomAttributes(typeof(DomainGenerateCodeAttribute), false)
            .Cast<DomainGenerateCodeAttribute>().Single();
        Assert.False(attr.ExposeGraphqlQuery);
        Assert.True(attr.IsView);
    }

    // ── Fakes/Helpers ──

    private sealed class PackedDefinitions : INotificationDefinitionProvider
    {
        public void Define(INotificationDefinitionContext context)
        {
            context.Add(new NotificationDefinition("OrderPacked", "订单已打包", Key)
                .WithDisplayNameArgs("A1"));
        }
    }

    private sealed class CultureLocalizer : IFrameworkLocalizer
    {
        public CultureInfo Culture => CultureInfo.CurrentUICulture;

        public string this[string key]
        {
            get
            {
                if (key != Key) return key;
                return Culture.Name switch
                {
                    "zh-CN" => "订单 {0} 已打包",
                    "en-US" => "Order {0} packed",
                    _ => "Order {0} packed (default)",
                };
            }
        }

        public string this[string key, params object[] args] => string.Format(this[key], args);
    }

    private sealed class ConstantLocalizer(string value) : IFrameworkLocalizer
    {
        public CultureInfo Culture => CultureInfo.CurrentUICulture;
        public string this[string key] => value;
        public string this[string key, params object[] args] => value;
    }

    private sealed class KeyEchoLocalizer : IFrameworkLocalizer
    {
        public CultureInfo Culture => CultureInfo.CurrentUICulture;
        public string this[string key] => key;   // 未命中契约：返回 key 本身
        public string this[string key, params object[] args] => key;
    }

    private sealed class MalformedFormatLocalizer : IFrameworkLocalizer
    {
        public CultureInfo Culture => CultureInfo.CurrentUICulture;
        public string this[string key] => "{0 未闭合";
        public string this[string key, params object[] args] => string.Format(this[key], args);
    }

    private sealed class CultureSwitcher : IDisposable
    {
        // 注：测试类已归入禁并行 collection（CollectionDefinition 见文件末尾）
        private readonly CultureInfo _prevUi;
        private readonly CultureInfo _prevCulture;

        public CultureSwitcher(string cultureName)
        {
            _prevUi = CultureInfo.CurrentUICulture;
            _prevCulture = CultureInfo.CurrentCulture;
            var culture = string.IsNullOrEmpty(cultureName) ? CultureInfo.InvariantCulture : new CultureInfo(cultureName);
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;
        }

        public void Dispose()
        {
            CultureInfo.CurrentUICulture = _prevUi;
            CultureInfo.CurrentCulture = _prevCulture;
        }
    }
}

[CollectionDefinition("NotificationsCultureSwitch", DisableParallelization = true)]
public class NotificationsCultureSwitchCollection { }
