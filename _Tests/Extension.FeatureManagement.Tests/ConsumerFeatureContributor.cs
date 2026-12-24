using TKWF.Ext.FeatureManagement;

namespace TKWF.Ext.FeatureManagement.Tests;

/// <summary>
/// 消费方 Feature 贡献者——模拟真实消费方在业务模块声明自己的功能开关定义。
/// <para>V4.10.31 (A+ 阶段 3)：删 <c>[FeatureContributor]</c> 特性——实现 <c>IFeatureDefinitionContributor</c>
/// 即被 SG1 接口判定自动发现（统一贡献者清单 <c>Contributors["Feature"]</c>），
/// 扩展 <see cref="FeatureManagementExtensionInitializer{TUserInfo}.ConfigureServices"/> 运行时读取并实例化。</para>
/// <para>声明六种 ValueType 的测试 Feature（覆盖 Boolean/String/Int/Decimal/DateTime/Json——v0.3.0）：
/// <list type="bullet">
/// <item><c>Order.NewCheckout</c>——Boolean，默认 <c>false</c>（关闭）</item>
/// <item><c>App.Theme</c>——String，默认 <c>light</c></item>
/// <item><c>App.MaxItems</c>——Int，默认 <c>10</c></item>
/// <item><c>App.Rate</c>——Decimal，默认 <c>1.5</c>（v0.3.0）</item>
/// <item><c>App.MaintenanceWindow</c>——DateTime，默认 <c>2026-10-01T00:00:00Z</c>（v0.3.0，ISO8601）</item>
/// <item><c>App.GrayConfig</c>——Json，默认 <c>{"percent":20}</c>（v0.3.0，合法 JSON）</item>
/// <item><c>Test.RestrictedGlobalOnly</c> / <c>Test.MultiProvider</c>——AllowedProviders 声明用例（v0.5.0）</item>
/// </list></para>
/// </summary>
public class ConsumerFeatureContributor : IFeatureDefinitionContributor
{
    /// <summary>Boolean 测试 Feature 名（默认 false）。</summary>
    public const string BooleanFeature = "Order.NewCheckout";

    /// <summary>String 测试 Feature 名（默认 light）。</summary>
    public const string StringFeature = "App.Theme";

    /// <summary>Int 测试 Feature 名（默认 10）。</summary>
    public const string IntFeature = "App.MaxItems";

    /// <summary>Decimal 测试 Feature 名（默认 1.5——v0.3.0）。</summary>
    public const string DecimalFeature = "App.Rate";

    /// <summary>DateTime 测试 Feature 名（默认 2026-10-01T00:00:00Z——v0.3.0，ISO8601 UTC 契约）。</summary>
    public const string DateTimeFeature = "App.MaintenanceWindow";

    /// <summary>Json 测试 Feature 名（默认 {"percent":20}——v0.3.0，合法 JSON）。</summary>
    public const string JsonFeature = "App.GrayConfig";

    /// <summary>v0.5.0 声明用例：仅 Global 层可写（AllowedProviders=[Global]）。</summary>
    public const string RestrictedGlobalOnlyFeature = "Test.RestrictedGlobalOnly";

    /// <summary>v0.5.0 声明用例：多 Provider 白名单（AllowedProviders=[Global, Tenant, Edition]——Edition 为自定义 Provider）。</summary>
    public const string MultiProviderFeature = "Test.MultiProvider";

    public void Define(FeatureDefinitionContext context)
    {
        context.Add(new FeatureDefinition
        {
            Name = BooleanFeature,
            DisplayName = "新结算流程",
            Description = "启用新的结算流程（Boolean 示例）",
            Group = "Order",
            ValueType = FeatureValueType.Boolean,
            DefaultValue = "false"
        });
        context.Add(new FeatureDefinition
        {
            Name = StringFeature,
            DisplayName = "界面主题",
            Group = "App",
            ValueType = FeatureValueType.String,
            DefaultValue = "light"
        });
        context.Add(new FeatureDefinition
        {
            Name = IntFeature,
            DisplayName = "每页最大条数",
            Group = "App",
            ValueType = FeatureValueType.Int,
            DefaultValue = "10"
        });
        context.Add(new FeatureDefinition
        {
            Name = DecimalFeature,
            DisplayName = "费率（每笔）",
            Description = "单笔费率/阈值（Decimal 示例——v0.3.0）",
            Group = "App",
            ValueType = FeatureValueType.Decimal,
            DefaultValue = "1.5"
        });
        context.Add(new FeatureDefinition
        {
            Name = DateTimeFeature,
            DisplayName = "计划维护窗口",
            Description = "计划切换/维护生效时间（DateTime 示例——v0.3.0，ISO8601）",
            Group = "App",
            ValueType = FeatureValueType.DateTime,
            DefaultValue = "2026-10-01T00:00:00Z"
        });
        context.Add(new FeatureDefinition
        {
            Name = JsonFeature,
            DisplayName = "灰度发布配置",
            Description = "灰度发布参数（Json 示例——v0.3.0，对象/数组）",
            Group = "App",
            ValueType = FeatureValueType.Json,
            DefaultValue = """{"percent":20}"""
        });
        context.Add(new FeatureDefinition
        {
            Name = RestrictedGlobalOnlyFeature,
            DisplayName = "仅全局层可写（v0.5.0 声明用例）",
            Group = "Test",
            ValueType = FeatureValueType.Boolean,
            DefaultValue = "false",
            AllowedProviders = [FeatureProviders.Global]
        });
        context.Add(new FeatureDefinition
        {
            Name = MultiProviderFeature,
            DisplayName = "多 Provider 白名单（v0.5.0 声明用例）",
            Group = "Test",
            ValueType = FeatureValueType.Boolean,
            DefaultValue = "false",
            AllowedProviders = [FeatureProviders.Global, FeatureProviders.Tenant, "Edition"]
        });
    }
}
