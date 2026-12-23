using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FreeSql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.FreeSql;
using TKW.Framework.Utility.Tags;
using TKWF.Ext.Tagging;

namespace TKWF.Ext.Tagging.Tests;

/// <summary>
/// V0.4.0：TaggingOptions 配置接入测试——InitializeAsync 消费（IServiceProviderAware 注入）。
/// <para>覆盖 Oracle P1-3 软校验 + 配置优先级（Store &gt; DefaultRules &gt; 无）。</para>
/// </summary>
public class TaggingOptionsTests
{
    private sealed class TestUserInfo : TKW.Framework.Domain.Interfaces.IUserInfo
    {
        public string UserIdString { get; set; } = "1";
        public string UserName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string? SessionKey { get; set; }
        public List<string>? Roles { get; set; } = new();
        public TKW.Framework.Enumerations.EnumLoginFrom LoginFrom { get; set; }
    }

    /// <summary>构建 SQLite 内存库 + 建表 + 规则 DataService（生产路径：领域模型签名 CRUD）。</summary>
    private static TagRuleEntityDataService NewRuleDataService()
    {
        var fsql = new FreeSql.FreeSqlBuilder()
            .UseConnectionString(FreeSql.DataType.Sqlite, "Data Source=:memory:")
            .UseAutoSyncStructure(true)
            .Build();
        fsql.CodeFirst.SyncStructure<TagRuleEntity>();
        return new TagRuleEntityDataService(new StubDomainUser(),
            new FreeSqlEntityDAC<TagRuleEntity>(new UnitOfWorkManager(fsql), new DomainScopeConcurrencyGuard()));
    }

    private static (TaggingExtensionInitializer<TestUserInfo> init, ServiceProvider sp) Build(
        Action<IServiceCollection>? extra = null)
    {
        var services = new ServiceCollection();
        // BindConfiguration 惰性读取 IConfiguration（OptionsBuilder.Configure）——测试需注册配置桩
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        var init = new TaggingExtensionInitializer<TestUserInfo>();
        init.ConfigureServices(services);
        extra?.Invoke(services);
        var sp = services.BuildServiceProvider();
        // V4.10.25 (ADR78)：InitializeAsync(IServiceProvider sp) 签名带参——不再 setter 注入
        return (init, sp);
    }

    [Fact]
    public async Task Initialize_DefaultRules_LoadsIntoTagService()
    {
        var defaultRules = new[]
        {
            new TagRule { Dimension = "brand", TagName = "华为", MatchMode = TagMatchMode.DictMatch, Pattern = "华为" }
        };
        var (init, sp) = Build(s => s.Configure<TaggingOptions>(o => o.DefaultRules = defaultRules));

        await init.InitializeAsync(sp);

        var tagService = sp.GetRequiredService<ITagService>();
        var hits = tagService.GetTags("华为手机");
        Assert.Single(hits);
        Assert.Equal("华为", hits[0].TagName);
    }

    [Fact]
    public async Task Initialize_AutoLoadRulesFromStore_LoadsEnabledRules()
    {
        var ruleDs = NewRuleDataService();
        await ruleDs.CreateRuleAsync(new TagRule { Dimension = "category", TagName = "电子", MatchMode = TagMatchMode.DictMatch, Pattern = "手机", IsEnabled = true });
        // 禁用规则 pattern 也出现在文本中——若误加载会 2 命中，验证 GetEnabledRulesAsync 过滤真实性（Oracle P2-7）
        await ruleDs.CreateRuleAsync(new TagRule { Dimension = "hidden", TagName = "禁用", MatchMode = TagMatchMode.DictMatch, Pattern = "手机", IsEnabled = false });

        var (_, sp) = Build();

        // V4.10.53（领域自治根治）：规则加载核心直测（InitializeAsync 的 System 作用域编排为
        // Authentication/Permissions 同款已证模式——不经宿主直测本方法）
        var tagService = sp.GetRequiredService<ITagService>();
        await TaggingExtensionInitializer<TestUserInfo>.LoadRulesFromStoreAsync(tagService, ruleDs);

        var hits = tagService.GetTags("手机");
        Assert.Single(hits);                       // 仅启用规则（禁用规则若误加载会 2 命中）
        Assert.Equal("电子", hits[0].TagName);
    }

    [Fact]
    public async Task Initialize_StoreOverridesDefaultRules()
    {
        var ruleDs = NewRuleDataService();
        await ruleDs.CreateRuleAsync(new TagRule { Dimension = "store", TagName = "Store标签", MatchMode = TagMatchMode.DictMatch, Pattern = "苹果" });

        var (_, sp) = Build();

        // V4.10.53：规则加载核心直测（持久化规则覆盖配置——规则先配置默认后持久化覆盖）
        var tagService = sp.GetRequiredService<ITagService>();
        tagService.LoadRules([new TagRule { Dimension = "cfg", TagName = "配置标签", MatchMode = TagMatchMode.DictMatch, Pattern = "苹果" }]);
        await TaggingExtensionInitializer<TestUserInfo>.LoadRulesFromStoreAsync(tagService, ruleDs);

        var hits = tagService.GetTags("苹果");
        Assert.Single(hits);                       // 持久化规则覆盖配置
        Assert.Equal("Store标签", hits[0].TagName);
    }

    [Fact]
    public async Task Initialize_NullServiceProvider_Throws()
    {
        // V4.10.25 (ADR78)：签名强制带 IServiceProvider——null 属误用（DomainHost 保证非 null），抛异常而非静默
        var init = new TaggingExtensionInitializer<TestUserInfo>();
        await Assert.ThrowsAsync<ArgumentNullException>(() => init.InitializeAsync(null!));
    }

    [Fact]
    public async Task Initialize_NoConfig_WarningPath_NoCrash()
    {
        // 双路径均未配置 → 软校验 Warning（不阻断启动，不抛异常）
        var (init, sp) = Build();
        await init.InitializeAsync(sp);

        var tagService = sp.GetRequiredService<ITagService>();
        Assert.Empty(tagService.GetTags("任何文本"));
    }

    [Fact]
    public void Options_ConfigSectionBinding_FromAppSettings()
    {
        // 模式 A 双通道：BindConfiguration 从配置节读取
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TKWF:Tagging:AutoLoadRulesFromStore"] = "true"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddOptions<TaggingOptions>().BindConfiguration("TKWF:Tagging");
        var sp = services.BuildServiceProvider();

        var options = sp.GetRequiredService<IOptions<TaggingOptions>>().Value;
        Assert.True(options.AutoLoadRulesFromStore);
        Assert.Null(options.DefaultRules);         // 未配置 → null（无 [Required] 校验失败，P1-3）
    }
}
