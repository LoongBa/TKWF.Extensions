using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Exceptions;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Transactions;
using TKWF.Ext.Testing.Shared;
using TKWF.Ext.WeChatChannels;

namespace TKWF.Ext.TrustCenter.Tests;

/// <summary>
/// E8 跨扩展集成测试（TrustCenter 守卫 → WeChatChannels DeleteChannelAsync 真实枚举链）：
/// 真实 DI（WeChatChannels + TrustCenter 双扩展初始器 + FreeSql SQLite + BindScope）——
/// 建通道 → 写入过期授权码行 → 删除被 <see cref="AuthorizationCodeChannelUsageGuard"/> 拒绝（CHANNEL_IN_USE + Reason）→
/// 经 <see cref="IAuthorizationCodeService.CleanupExpiredAsync"/> 清理后删除成功。
/// </summary>
public sealed class E8GuardDeleteChannelIntegrationTests : TestHostBase
{
    protected override TestUserInfo CreateUser() => new("e8-tc-int-user", "E8 TrustCenter 集成测试用户");

    protected override void SyncStructure(IFreeSql fsql)
    {
        fsql.CodeFirst.SyncStructure<WeChatChannelConfigEntity>();
        fsql.CodeFirst.SyncStructure<AuthorizationCodeEntity>();
    }

    protected override void ConfigureHost(IServiceCollection services)
    {
        new WeChatChannelsExtensionInitializer<TestUserInfo>().ConfigureServices(services);
        new TrustCenterExtensionInitializer<TestUserInfo>().ConfigureServices(services);

        var user = new StubDomainUser();
        services.AddSingleton<IDomainUser>(sp => { user.ServiceProvider = sp; return user; });
        services.AddSingleton<IEntityDAC<WeChatChannelConfigEntity>>(sp =>
            new FreeSqlEntityDAC<WeChatChannelConfigEntity>(sp.GetRequiredService<UnitOfWorkManager>(), new DomainScopeConcurrencyGuard()));
        services.AddSingleton<IEntityDAC<AuthorizationCodeEntity>>(sp =>
            new FreeSqlEntityDAC<AuthorizationCodeEntity>(sp.GetRequiredService<UnitOfWorkManager>(), new DomainScopeConcurrencyGuard()));
        services.AddSingleton<WeChatChannelConfigEntityDataService>();
        services.AddSingleton<AuthorizationCodeEntityDataService>();
        services.AddOptions<WeChatChannelsOptions>().Configure(o => o.IsProduction = false);
        services.AddSingleton<ITransactionManager>(new RecordingTransactionManager());
    }

    [Fact]
    public async Task DeleteChannel_WithAuthorizationCode_RejectedThenSucceedsAfterCleanupExpired()
    {
        using var _ = this;
        var (_, user) = BindTestScope();
        var ct = TestContext.Current.CancellationToken;
        const string ch = "ch-e8-trustcenter";

        var channels = user.Use<IChannelConfigService>();
        var rowId = await channels.SaveChannelAsync(new SaveChannelRequest(
            Id: null, ChannelId: ch, AppId: "wx-e8-tc", DisplayName: "E8 授权码通道", IsEnabled: true,
            ChannelType: "wechat_oauth"), ct);

        // 写入过期且已消费授权码行（RetentionDays=7 时 CleanupExpired 可清理；守卫保守拦截任意行）
        await user.Use<AuthorizationCodeEntityDataService>().EntityCreateAsync(new AuthorizationCodeEntity
        {
            CodeHash = "hash-e8-tc-expired",
            ChannelId = ch,
            TargetAppId = "app-e8",
            UId = "u-e8",
            ExpiresAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
            Used = true,
            CreateTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
            UpdateTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
        }, ct);

        var rejected = await Assert.ThrowsAsync<DomainException>(() => channels.DeleteChannelAsync(rowId, ct));
        Assert.Equal("CHANNEL_IN_USE", rejected.ErrorCode);
        Assert.Contains("授权码", rejected.Message);
        Assert.NotNull(await channels.GetByChannelIdAsync(ch, ct));

        // 经既有清理入口清过期行 → 放行
        var cleaned = await user.Use<IAuthorizationCodeService>().CleanupExpiredAsync(7, ct);
        Assert.Equal(1, cleaned);

        Assert.True(await channels.DeleteChannelAsync(rowId, ct));
        Assert.Null(await channels.GetByChannelIdAsync(ch, ct));
    }
}
