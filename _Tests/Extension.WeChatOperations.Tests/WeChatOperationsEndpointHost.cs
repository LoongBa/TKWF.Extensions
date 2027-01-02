using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Hosting;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Domain.Web.Extensions;
using TKW.Framework.Domain.Web.Hosting;
using TKWF.Ext.Testing.Shared;
using TKWF.Ext.WeChatChannels;
using TKWF.Ext.WeChatOperations.DTOs;
using TKWF.Federation.WeChat;

namespace TKWF.Ext.WeChatOperations.Tests;

/// <summary>
/// T22 gate（2026-10-27 补，转达 DMP v0.9.21——SG2 门面聚合缺口）：<see cref="WeChatOperationsWebExtension"/>
/// 端点级黑盒冒烟宿主——DomainHost 进程内单例（"DomainHost 不能重复初始化"，全测试项目仅可建 1 个 Web 宿主）。
/// <para>装配链镜像 <c>AuthCenterEndpointHost</c>（V0.6.0 T4/T5 冒烟先例）：ConfigWebAppDomain + ConsumerHostInitializer
/// （白名单 WeChatOperations）+ RegisterServices 替换 8 门面为普通 Scoped Fake（守卫工厂替换——guest.Use 帧内解析，
/// 聚焦端点挂载/路由映射/门面绑定，不测领域逻辑——领域逻辑由门面单测锁定）+ UseWebSession + WeChatOperationsWebExtension
/// （DeclareEndpoints MapGenerated 挂载 39 端点）+ UseAspNetCoreRouting。</para>
/// <para>⚠️ 认证语义：39 生成端点全挂 <c>RequireAuthorization()</c>（ASP.NET 授权层），测试宿主 <c>HttpAuth.ExcludedPathPrefixes</c>
/// 排除 /api（HttpAuth 放行；v4.10.234 游客匿名 identity 后 ASP.NET 授权层仍需认证帧——BeforeRouting 注入测试
/// principal，401 fail-closed 归框架中间件测试域/AuthCenter JwtAuth 覆盖），本宿主聚焦<b>端点已挂载 + handler→门面绑定</b>
/// （断链 → 404 即测试红）。</para>
/// </summary>
internal static class WeChatOperationsEndpointHost
{
    private const string RestBasePath = "/api/wechat-ops";

    public static TestServer Server => _lazy.Value;
    private static readonly Lazy<TestServer> _lazy = new(CreateServer);

    // ─── Fake 门面（端点测试断言 Invoked/结果——守卫工厂替换，普通 Scoped） ───
    public static FakeChannelConfigService ChannelConfig { get; } = new();
    public static FakeMenuService Menu { get; } = new();
    public static FakeReplyRuleService ReplyRule { get; } = new();
    public static FakeMaterialService Material { get; } = new();
    public static FakeSubscriptionStatService SubscriptionStat { get; } = new();
    public static FakeLogQueryService LogQuery { get; } = new();
    public static FakeMessageGatewayService Gateway { get; } = new();
    public static FakeStatusService Status { get; } = new();
    public static FakeOperationsConfigService OpsConfig { get; } = new();
    public static FakeMessageBusinessService MessageBusiness { get; } = new();
    public static FakeChannelCatalogService Catalog { get; } = new();

    private static TestServer CreateServer()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Environment.EnvironmentName = "Development";   // ValidateScopes=true 回归哨兵
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TKWDomain:Name"] = "WeChatOperationsEndpointSmoke",
            // WeChatOperationsOptions 领域配置节（保底——Fake 不依赖，防 SG1 [Options] 绑定缺节）
            ["TKWF:WeChatOperations:IsProduction"] = "false",
        });

        var app = builder.ConfigWebAppDomain<TestUserInfo, ConsumerHostInitializer, DomainWebOptions>(configure: cfg =>
        {
            cfg.UseNoEntityDAC();                               // 冒烟无数据存取（门面 Fake）
            cfg.HttpAuth.ExcludedPathPrefixes.Add("/api");      // 端点挂载断言直达（见类注释认证语义）
        })
        .RegisterServices((svc, _) =>
        {
            // 8 门面守卫工厂替换 → 普通 Scoped Fake（对齐 AuthCenter B3a/B3b 冒烟替换语义——
            //   AddConstructibleService 守卫工厂被 Replace 覆盖，guest.Use 帧内解析 Fake）
            svc.Replace(ServiceDescriptor.Scoped<IChannelConfigService>(_ => ChannelConfig));
            svc.Replace(ServiceDescriptor.Scoped<IMenuService>(_ => Menu));
            svc.Replace(ServiceDescriptor.Scoped<IReplyRuleService>(_ => ReplyRule));
            svc.Replace(ServiceDescriptor.Scoped<IMaterialService>(_ => Material));
            svc.Replace(ServiceDescriptor.Scoped<ISubscriptionStatService>(_ => SubscriptionStat));
            svc.Replace(ServiceDescriptor.Scoped<ILogQueryService>(_ => LogQuery));
            svc.Replace(ServiceDescriptor.Scoped<IMessageGatewayService>(_ => Gateway));
            svc.Replace(ServiceDescriptor.Scoped<IWeChatOperationsStatusService>(_ => Status));
            svc.Replace(ServiceDescriptor.Scoped<IOperationsConfigService>(_ => OpsConfig));
            svc.Replace(ServiceDescriptor.Scoped<IMessageBusinessService>(_ => MessageBusiness));
            svc.Replace(ServiceDescriptor.Scoped<IWeChatChannelCatalogService>(_ => Catalog));
        })
        .UseWebSession()
        .UseWebExtensions<TestUserInfo>(e =>
        {
            e.Add<WeChatOperationsWebExtension>();
        })
        .BeforeRouting((app, _) =>
        {
            // v4.10.234 / A-07：游客 ToClaimsPrincipal 改匿名 identity（S1-03）——生成端点 RequireAuthorization()
            // 会由 ASP.NET 授权层前置 401；本宿主仅验证「端点已挂载 + handler→门面绑定」（类注释：401 语义归框架
            // 中间件测试域），故在路由前注入测试认证 principal（端点 handler 仍走游客帧 guest.Use<Fake>()）。
            app.Use(async (ctx, next) =>
            {
                if (ctx.User?.Identity?.IsAuthenticated != true)
                {
                    ctx.User = new System.Security.Claims.ClaimsPrincipal(
                        new System.Security.Claims.ClaimsIdentity(
                            new[] { new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, "endpoint-smoke") },
                            authenticationType: "TestEndpointSmoke"));
                }
                await next(ctx);
            });
        })
        .UseAspNetCoreRouting()
        .AfterRouting((_, _) => { })
        .Build();

        app.StartAsync().GetAwaiter().GetResult();
        return app.GetTestServer();
    }

    /// <summary>组装端点 URL（RestBasePath + Route）——集中常量防拼写漂移。</summary>
    public static string Url(string route) => RestBasePath + route;

    // ═══════════════════ Fake 门面 ═══════════════════

    /// <summary>公众号配置门面 Fake——Invoked/LastRequest 捕获 + 固定 DTO 列表。</summary>
    internal sealed class FakeChannelConfigService : IChannelConfigService
    {
        public bool ListInvoked { get; private set; }
        public bool SaveInvoked { get; private set; }
        public SaveChannelRequest? LastRequest { get; private set; }

        public Task<WeChatChannelConfigDto?> GetAsync(string appId, CancellationToken ct = default)
            => Task.FromResult<WeChatChannelConfigDto?>(null);

        public Task<WeChatChannelConfigDto?> GetByChannelIdAsync(string channelId, CancellationToken ct = default)
            => Task.FromResult<WeChatChannelConfigDto?>(null);

        public Task<IReadOnlyList<WeChatChannelConfigDto>> ListChannelsAsync(CancellationToken ct = default)
        {
            ListInvoked = true;
            return Task.FromResult<IReadOnlyList<WeChatChannelConfigDto>>(
            [
                new WeChatChannelConfigDto(1, "wechat-mp-main", "wx_main", "主公众号", null, true, "wechat_event", "main", true,
                    new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)),
            ]);
        }

        public Task<long> SaveChannelAsync(SaveChannelRequest request, CancellationToken ct = default)
        {
            SaveInvoked = true;
            LastRequest = request;
            return Task.FromResult(42L);
        }

        public Task<bool> DeleteChannelAsync(long id, CancellationToken ct = default)
            => Task.FromResult(true);

        public Task<ChannelUsageReport?> GetUsageAsync(long id, CancellationToken ct = default)
            => Task.FromResult<ChannelUsageReport?>(null);

        public Task<WeChatChannelConnectivityResult> TestConnectivityAsync(long id, CancellationToken ct = default)
            => Task.FromResult(new WeChatChannelConnectivityResult(true, null, "ok", null, 1, DateTime.UtcNow));
    }

    /// <summary>菜单门面 Fake——Invoked 捕获 + 固定返回（版本历史空列表/操作 null——零实体构造）。</summary>
    internal sealed class FakeMenuService : IMenuService
    {
        public bool GetCurrentInvoked { get; private set; }
        public bool PublishInvoked { get; private set; }
        public bool ListVersionsInvoked { get; private set; }
        public bool RollbackInvoked { get; private set; }

        public Task<WeChatSelfMenuInfoResult?> GetCurrentAsync(string channelId, CancellationToken ct = default)
        {
            GetCurrentInvoked = true;
            return Task.FromResult<WeChatSelfMenuInfoResult?>(null);
        }

        public Task<WeChatSelfMenuInfoResult?> PublishAsync(string channelId, PublishMenuRequest request, CancellationToken ct = default)
        {
            PublishInvoked = true;
            return Task.FromResult<WeChatSelfMenuInfoResult?>(null);
        }

        public Task<IReadOnlyList<MenuVersionEntity>> ListVersionsAsync(string channelId, CancellationToken ct = default)
        {
            ListVersionsInvoked = true;
            return Task.FromResult<IReadOnlyList<MenuVersionEntity>>(Array.Empty<MenuVersionEntity>());
        }

        public Task<WeChatSelfMenuInfoResult?> RollbackAsync(string channelId, RollbackMenuRequest request, CancellationToken ct = default)
        {
            RollbackInvoked = true;
            return Task.FromResult<WeChatSelfMenuInfoResult?>(null);
        }

        public Task<IReadOnlyList<string>> GetClickKeysAsync(string channelId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    /// <summary>回复规则门面 Fake——Invoked 捕获 + 空规则列表。</summary>
    internal sealed class FakeReplyRuleService : IReplyRuleService
    {
        public bool ListInvoked { get; private set; }
        public bool SaveInvoked { get; private set; }

        public Task<IReadOnlyList<ReplyRuleEntity>> ListReplyRulesAsync(string channelId, int? sceneType = null, CancellationToken ct = default)
        {
            ListInvoked = true;
            return Task.FromResult<IReadOnlyList<ReplyRuleEntity>>(Array.Empty<ReplyRuleEntity>());
        }

        public Task<long> SaveReplyRuleAsync(ReplyRuleEntity rule, CancellationToken ct = default)
        {
            SaveInvoked = true;
            return Task.FromResult(7L);
        }

        public bool DeleteInvoked { get; private set; }

        public Task<bool> DeleteReplyRuleAsync(long ruleId, CancellationToken ct = default)
        {
            DeleteInvoked = true;
            return Task.FromResult(true);
        }
    }

    /// <summary>素材门面 Fake——Invoked 捕获 + 空素材列表。</summary>
    internal sealed class FakeMaterialService : IMaterialService
    {
        public bool ListInvoked { get; private set; }
        public bool SaveInvoked { get; private set; }

        public Task<IReadOnlyList<MaterialEntity>> ListMaterialsAsync(int? kind = null, CancellationToken ct = default)
        {
            ListInvoked = true;
            return Task.FromResult<IReadOnlyList<MaterialEntity>>(Array.Empty<MaterialEntity>());
        }

        public Task<long> SaveMaterialAsync(MaterialEntity material, CancellationToken ct = default)
        {
            SaveInvoked = true;
            return Task.FromResult(9L);
        }

        public Task<bool> DeleteMaterialAsync(long materialId, CancellationToken ct = default)
            => Task.FromResult(true);

        public Task<IReadOnlyList<MaterialReferenceDto>> GetReferencesAsync(long materialId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<MaterialReferenceDto>>(Array.Empty<MaterialReferenceDto>());
    }

    /// <summary>订阅统计门面 Fake——Invoked 捕获 + 空趋势/零汇总。</summary>
    internal sealed class FakeSubscriptionStatService : ISubscriptionStatService
    {
        public bool TrendInvoked { get; private set; }
        public bool SummaryInvoked { get; private set; }

        public Task<IReadOnlyList<SubscriptionStatPointDto>> GetTrendAsync(string channelId, DateTime from, DateTime to, string? source = null, CancellationToken ct = default)
        {
            TrendInvoked = true;
            return Task.FromResult<IReadOnlyList<SubscriptionStatPointDto>>(Array.Empty<SubscriptionStatPointDto>());
        }

        public Task<SubscriptionStatSummaryDto> GetSummaryAsync(string channelId, DateTime from, DateTime to, string? source = null, CancellationToken ct = default)
        {
            SummaryInvoked = true;
            return Task.FromResult(new SubscriptionStatSummaryDto(0, 0, 0, 0, false, 0, 0, 0, null, true));
        }
    }

    /// <summary>消息业务总开关门面 Fake——Invoked 捕获 + 固定状态（V0.11.0 T40 端点挂载冒烟）。</summary>
    internal sealed class FakeMessageBusinessService : IMessageBusinessService
    {
        public bool GetInvoked { get; private set; }
        public bool SetInvoked { get; private set; }
        public bool? LastEnabled { get; private set; }

        public Task<MessageBusinessStateDto> GetMessageBusinessAsync(CancellationToken ct = default)
        {
            GetInvoked = true;
            return Task.FromResult(new MessageBusinessStateDto(true, true, null, false));
        }

        public Task<MessageBusinessStateDto> SetMessageBusinessEnabledAsync(
            SetMessageBusinessEnabledRequest request, CancellationToken ct = default)
        {
            SetInvoked = true;
            LastEnabled = request.Enabled;
            return Task.FromResult(new MessageBusinessStateDto(request.Enabled, true, request.Enabled, false));
        }
    }

    /// <summary>日志查询门面 Fake——Invoked 捕获 + 空日志列表。</summary>
    internal sealed class FakeLogQueryService : ILogQueryService
    {
        public bool InteractionsInvoked { get; private set; }
        public bool PublishesInvoked { get; private set; }

        public Task<IReadOnlyList<InteractionLogEntity>> ListInteractionsAsync(
            string channelId, string? openId = null, DateTime? from = null, DateTime? to = null,
            int? triggerType = null, string? msgId = null, CancellationToken ct = default)
        {
            InteractionsInvoked = true;
            return Task.FromResult<IReadOnlyList<InteractionLogEntity>>(Array.Empty<InteractionLogEntity>());
        }

        public Task<IReadOnlyList<MenuPublishLogEntity>> ListPublishLogsAsync(string channelId, CancellationToken ct = default)
        {
            PublishesInvoked = true;
            return Task.FromResult<IReadOnlyList<MenuPublishLogEntity>>(Array.Empty<MenuPublishLogEntity>());
        }
    }

    /// <summary>网关门面 Fake——Invoked 捕获 + 空列表/固定状态（管理面 9 方法；RouteAsync 编排入口
    /// 已撤出契约面（V0.10.0 IWeChatMessageRouter，端点冒烟不涉——类方法 [GenerateIgnore] 无默认暴露）。</summary>
    internal sealed class FakeMessageGatewayService : IMessageGatewayService
    {
        public bool ListRulesInvoked { get; private set; }
        public bool SaveRuleInvoked { get; private set; }
        public bool DeleteRuleInvoked { get; private set; }
        public bool ListEndpointsInvoked { get; private set; }
        public bool SaveEndpointInvoked { get; private set; }
        public bool DeleteEndpointInvoked { get; private set; }
        public bool StatusInvoked { get; private set; }
        public bool SetEnabledInvoked { get; private set; }
        public bool ForwardLogsInvoked { get; private set; }

        public Task<IReadOnlyList<MessageRouteRuleEntity>> ListRouteRulesAsync(string channelId, string? msgType = null, string? eventType = null, CancellationToken ct = default)
        {
            ListRulesInvoked = true;
            return Task.FromResult<IReadOnlyList<MessageRouteRuleEntity>>(Array.Empty<MessageRouteRuleEntity>());
        }

        public Task<long> SaveRouteRuleAsync(MessageRouteRuleEntity rule, CancellationToken ct = default)
        {
            SaveRuleInvoked = true;
            return Task.FromResult(11L);
        }

        public Task<bool> DeleteRouteRuleAsync(long ruleId, CancellationToken ct = default)
        {
            DeleteRuleInvoked = true;
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<DownstreamEndpointDto>> ListEndpointsAsync(string channelId, CancellationToken ct = default)
        {
            ListEndpointsInvoked = true;
            return Task.FromResult<IReadOnlyList<DownstreamEndpointDto>>(Array.Empty<DownstreamEndpointDto>());
        }

        public Task<long> SaveEndpointAsync(SaveEndpointRequest request, CancellationToken ct = default)
        {
            SaveEndpointInvoked = true;
            return Task.FromResult(13L);
        }

        public Task<bool> DeleteEndpointAsync(long id, CancellationToken ct = default)
        {
            DeleteEndpointInvoked = true;
            return Task.FromResult(true);
        }

        public Task<WeChatGatewayStatusDto> GetGatewayStatusAsync(CancellationToken ct = default)
        {
            StatusInvoked = true;
            return Task.FromResult(new WeChatGatewayStatusDto(true, 0, 0));
        }

        public Task SetGatewayEnabledAsync(SetGatewayEnabledRequest request, CancellationToken ct = default)
        {
            SetEnabledInvoked = true;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<MessageForwardLogEntity>> ListForwardLogsAsync(string channelId, DateTime? from = null, DateTime? to = null,
            string? msgId = null, long? forwardLogId = null, CancellationToken ct = default)
        {
            ForwardLogsInvoked = true;
            return Task.FromResult<IReadOnlyList<MessageForwardLogEntity>>(Array.Empty<MessageForwardLogEntity>());
        }
    }

    /// <summary>运营通道目录门面 Fake（E1）——Invoked 捕获 + 固定目录条目。</summary>
    internal sealed class FakeChannelCatalogService : IWeChatChannelCatalogService
    {
        public bool ListInvoked { get; private set; }

        public Task<IReadOnlyList<WeChatChannelCatalogItemDto>> ListChannelsAsync(CancellationToken ct = default)
        {
            ListInvoked = true;
            return Task.FromResult<IReadOnlyList<WeChatChannelCatalogItemDto>>(
            [
                new WeChatChannelCatalogItemDto("wechat-mp-main", "主公众号", "main", true, "mp_service", true, "Db"),
            ]);
        }
    }

    /// <summary>状态卡门面 Fake——Invoked 捕获 + 固定未连接状态（零凭证零数据依赖）。</summary>
    internal sealed class FakeStatusService : IWeChatOperationsStatusService
    {
        public bool Invoked { get; private set; }

        public Task<WeChatOperationsStatusDto> GetStatusSummaryAsync(string channelId, CancellationToken ct = default)
        {
            Invoked = true;
            return Task.FromResult(new WeChatOperationsStatusDto(false, "no channel config", 0, 0, 0));
        }
    }

    /// <summary>运营配置门面 Fake——WO-1 补 10 个 /ops-config/* 端点冒烟：Invoked/LastRequest 捕获 + null/版本号返回值。</summary>
    internal sealed class FakeOperationsConfigService : IOperationsConfigService
    {
        public bool GetArticleReplyInvoked { get; private set; }
        public bool SaveArticleReplyInvoked { get; private set; }
        public bool GetReplyTextInvoked { get; private set; }
        public bool SaveReplyTextInvoked { get; private set; }
        public bool GetDegradeInvoked { get; private set; }
        public bool SaveDegradeInvoked { get; private set; }
        public bool GetWeakIdentityInvoked { get; private set; }
        public bool SaveWeakIdentityInvoked { get; private set; }
        public bool GetTicketInvoked { get; private set; }
        public bool SaveTicketInvoked { get; private set; }

        public SaveOpsConfigReplyTextRequest? LastReplyTextRequest { get; private set; }

        public Task<ArticleReplyOpsConfigEntityDto?> GetArticleReplyAsync(CancellationToken ct = default)
        {
            GetArticleReplyInvoked = true;
            return Task.FromResult<ArticleReplyOpsConfigEntityDto?>(null);
        }

        public Task<long> SaveArticleReplyAsync(SaveOpsConfigArticleReplyRequest request, CancellationToken ct = default)
        {
            SaveArticleReplyInvoked = true;
            return Task.FromResult(1L);
        }

        public Task<ReplyTextOpsConfigEntityDto?> GetReplyTextAsync(CancellationToken ct = default)
        {
            GetReplyTextInvoked = true;
            return Task.FromResult<ReplyTextOpsConfigEntityDto?>(null);
        }

        public Task<long> SaveReplyTextAsync(SaveOpsConfigReplyTextRequest request, CancellationToken ct = default)
        {
            SaveReplyTextInvoked = true;
            LastReplyTextRequest = request;
            return Task.FromResult(2L);
        }

        public Task<DegradeOpsConfigEntityDto?> GetDegradeAsync(CancellationToken ct = default)
        {
            GetDegradeInvoked = true;
            return Task.FromResult<DegradeOpsConfigEntityDto?>(null);
        }

        public Task<long> SaveDegradeAsync(SaveOpsConfigDegradeRequest request, CancellationToken ct = default)
        {
            SaveDegradeInvoked = true;
            return Task.FromResult(3L);
        }

        public Task<WeakIdentityOpsConfigEntityDto?> GetWeakIdentityAsync(CancellationToken ct = default)
        {
            GetWeakIdentityInvoked = true;
            return Task.FromResult<WeakIdentityOpsConfigEntityDto?>(null);
        }

        public Task<long> SaveWeakIdentityAsync(SaveOpsConfigWeakIdentityRequest request, CancellationToken ct = default)
        {
            SaveWeakIdentityInvoked = true;
            return Task.FromResult(4L);
        }

        public Task<TicketOpsConfigEntityDto?> GetTicketAsync(CancellationToken ct = default)
        {
            GetTicketInvoked = true;
            return Task.FromResult<TicketOpsConfigEntityDto?>(null);
        }

        public Task<long> SaveTicketAsync(SaveOpsConfigTicketRequest request, CancellationToken ct = default)
        {
            SaveTicketInvoked = true;
            return Task.FromResult(5L);
        }
    }
}
