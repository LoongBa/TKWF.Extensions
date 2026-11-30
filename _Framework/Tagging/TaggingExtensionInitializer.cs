using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TKW.Framework.Domain;
using TKW.Framework.Domain.Interfaces;
using TKW.Framework.Utility.Tags;
using TKW.Framework.Utility.Tags.Matchers;
using TKW.Framework.Utility.Tags.Processors;

namespace TKWF.Ext.Tagging;

/// <summary>
/// ADR52 (V4.9.91)：标签存储扩展初始化器——标签算法已回归 <c>TKWF.Utility</c>（<c>TKW.Framework.Utility.Tags</c>），
/// 本扩展瘦身为<b>标签存储扩展</b>：DI 接线（注册 Utility 算法服务）+ 规则/命中持久化（V0.3.0 实施）。
/// 经 [TKWFExtension] 被 SG1 编译期发现，三钩子接线：
/// <list type="bullet">
/// <item><see cref="ConfigureServices"/>——DI 构建前：注册来自 Utility 的分词器 + 匹配器家族 + 批量匹配器（AC 自动机 V0.4.0）+ 后置处理器 + 流水线 + 业务门面 <see cref="ITagService"/> + Options（V0.4.0）</item>
/// <item><see cref="ConfigureFilters"/>——Tagging 无全局过滤器（空实现）</item>
/// <item><see cref="InitializeAsync"/>——系统就绪后：Options 消费（V0.4.0）——配置节默认规则 + 持久化规则自动加载</item>
/// </list>
/// <para>命名空间 <c>TKWF.Ext.Tagging</c>（D17 §5.1 设计 + 包名约定 §4.6；算法类型见 Utility）。</para>
/// <para>V0.4.0：Options 消费（配置节默认规则 + Store 自动加载）经 <c>InitializeAsync(IServiceProvider sp)</c>
/// 参数获 DI 容器（V4.10.25 ADR78——替代原 IServiceProviderAware setter 注入，对齐 Permissions 先例）。</para>
/// </summary>
[TKWFExtension("Tagging")]
public class TaggingExtensionInitializer<TUserInfo> : ExtensionInitializer<TUserInfo>
    where TUserInfo : class, IUserInfo, new()
{
    /// <summary>扩展名称（对齐 [TKWFExtension] Name）。</summary>
    public override string Name => "Tagging";

    /// <summary>扩展描述。</summary>
    public override string Description => "标签存储扩展——标签算法来自 TKWF.Utility.Tags，持久化 V0.3.0 实施，AC 自动机 + Options V0.4.0 实施";

    public override void ConfigureServices(IServiceCollection services)
    {
        // 0. Options（V0.4.0 模式 A 双通道：显式 BindConfiguration + [Options] 特性 SG 自动绑定，对齐 SecurityLog 先例）
        services.AddOptions<TaggingOptions>().BindConfiguration("TKWF:Tagging");

        // 1. 默认分词器（TagExtractionPipeline 依赖；TryAdd* 幂等——消费方可自定义 ITokenizer 覆盖）
        services.TryAddSingleton<ITokenizer, DefaultTokenizer>();
        // 2. 内置基础匹配器家族（TryAddEnumerable 幂等）
        services.TryAddEnumerable([
            ServiceDescriptor.Singleton<ITagMatcher, TokenExactMatcher>(),
            ServiceDescriptor.Singleton<ITagMatcher, ContainsMatcher>(),
            ServiceDescriptor.Singleton<ITagMatcher, RegexMatcher>(),
            ServiceDescriptor.Singleton<ITagMatcher, StartsWithMatcher>(),
            ServiceDescriptor.Singleton<ITagMatcher, EndsWithMatcher>(),
            ServiceDescriptor.Singleton<ITagMatcher, FullMatchMatcher>()   // V0.4.0 P2-5：补齐 FullMatch 既存缺口
        ]);
        // 2.5 批量匹配器（V0.4.0：AC 自动机 DictMatch——TryAddEnumerable 幂等，消费方可覆盖）
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITagBatchMatcher, AcAutomataBatchMatcher>());
        // 3. 默认后置处理器
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<ITagPipelinePostProcessor, ExclusionGroupProcessor>());
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<ITagPipelinePostProcessor, DefaultTagProcessor>());
        // 4. 引擎流水线
        services.TryAddSingleton<TagExtractionPipeline>();
        // 5. 业务门面 ITagService（消费方经 Use<ITagService>() 调用；实现类 TagService 可从 DI 解析）
        services.TryAddSingleton<ITagService, TagService>();
        // 6. V0.3.0 持久化：分析门面经 AddConstructibleService 注册；规则/命中不再走手写 Store
        //    （V0.5.0 Store 红线清理）——映射与领域模型签名业务方法迁入 SG1 DataService 手写分部，
        //    消费方/初始化器直接经 User.Use<TagRuleEntityDataService>() 组合（TagHit 同上）。
        // V4.10.53（领域自治根治）：分析门面注册形态由 TryAddScoped 改 AddConstructibleService（接口守卫工厂）。
        services.AddConstructibleService<ITagAnalysisService, TagAnalysisService>();
    }

    /// <summary>Tagging 无全局过滤器。</summary>
    public override void ConfigureFilters(FilterBuilder<TUserInfo> builder) { /* Tagging 无全局过滤器 */ }

    /// <summary>
    /// 系统就绪后初始化（V0.4.0）：Options 消费——配置节默认规则 + 持久化规则自动加载。
    /// 配置优先级：持久化规则 &gt; 配置节 DefaultRules &gt; 无（消费方显式 LoadRules）。
    /// V4.10.25 (ADR78)：sp 经参数传入（替代 IServiceProviderAware setter 注入）。
    /// </summary>
    public override async Task InitializeAsync(IServiceProvider sp)
    {
        using var scope = sp.CreateScope();
        var sp2 = scope.ServiceProvider;

        var options = sp2.GetService<IOptions<TaggingOptions>>()?.Value;
        var tagService = sp2.GetService<ITagService>();
        if (options is null || tagService is null) return;

        // 1. 配置节默认规则（静态场景）
        if (options.DefaultRules is { Length: > 0 })
            tagService.LoadRules(options.DefaultRules);

        // 2. 规则自动加载（动态场景，覆盖配置默认——持久化规则权威）
        // V4.10.53（领域自治根治）：经 System 作用域 + scope.System.Use<TagRuleEntityDataService>()（Use<T>
        // 具体类走 NoAop 直建，内设 CurrentAopUser=SystemUser——对齐 Authentication V0.3.1 / Permissions V4.10.53 方案 A'）
        // V0.4.6（同 AuthCenter V0.5.4 defect 复制链修复）：BeginSystemScopeAsync(sp) 传 root 不建子 scope，
        // ValidateScopes（Development）下 Scoped 解析崩——改不传参（框架内部 CreateScope）
        if (options.AutoLoadRulesFromStore)
        {
            try
            {
                var host = sp.GetRequiredService<DomainHost<TUserInfo>>();
                await using var sysScope = await host.BeginSystemScopeAsync();
                var ruleDataService = sysScope.System.Use<TagRuleEntityDataService>();
                await LoadRulesFromStoreAsync(tagService, ruleDataService);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Store 红线清理（WP2 复审 P2）：具体类 DataService 经 System 作用域直建会急切解析 IEntityDAC<TagRuleEntity>；
                // 消费方未接线持久化时不再中断启动，退化为配置默认规则（与原 Store 路径静默降级语义一致）。
                sp2.GetService<ILogger<TaggingExtensionInitializer<TUserInfo>>>()
                    ?.LogWarning(ex, "Tagging 持久化规则自动加载失败（DB 未接线或查询失败）——退化为配置默认规则/空规则集");
            }
        }

        // 3. 软校验（Oracle P1-3）：两条自动加载路径均未配置 → Warning 提示（非结构校验，不阻断启动）
        if (!options.AutoLoadRulesFromStore && options.DefaultRules is not { Length: > 0 })
            sp2.GetService<ILogger<TaggingExtensionInitializer<TUserInfo>>>()
                ?.LogWarning("Tagging 未配置 DefaultRules 且未启用 AutoLoadRulesFromStore——规则需消费方显式 LoadRules。");
    }

    /// <summary>
    /// 规则自动加载核心（供 InitializeAsync 经 System 作用域解析 <see cref="TagRuleEntityDataService"/> 后调用；测试直测本方法，免宿主）。
    /// 加载启用规则进 <see cref="ITagService"/>（覆盖配置默认——持久化规则权威）。
    /// </summary>
    internal static async Task LoadRulesFromStoreAsync(ITagService tagService, TagRuleEntityDataService ruleDataService)
    {
        var rules = await ruleDataService.GetEnabledRulesAsync();
        if (rules.Count > 0) tagService.LoadRules(rules);
    }
}
