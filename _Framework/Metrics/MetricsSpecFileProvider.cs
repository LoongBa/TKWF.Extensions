using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using TKW.Framework.Utility.Analytics;
using TKW.Framework.Utility.Metrics;

namespace TKWF.Ext.Metrics
{
    /// <summary>
    /// 规格文件提供者——按 <c>{SpecRoot}/{Domain}/{specKey}/metric-definitions.json</c> 解析并加载指标定义。
    /// <para>结构校验由 <see cref="MetricDefinitionLoader"/> 完成；加载后校验同目录 D20 <c>manifest.json</c> 状态
    /// （状态字段复用框架 <see cref="AnalyticsSpecValidator.ValidateSpecStatus"/> 单一事实源——status 缺失/stale 抛
    /// <see cref="SpecStaleException"/>；manifest 缺失/损坏在本扩展与 Dashboard 统一映射为 <see cref="SpecStaleException"/>
    /// 〔Analytics 渲染路径对缺失/损坏抛 ChartSpecLoadException，仅状态校验同源〕；目录名即 specKey 权威，不做 manifest.specKey 一致性检查）。</para>
    /// </summary>
    public sealed class MetricsSpecFileProvider
    {
        private readonly MetricsOptions _options;

        // ---------- 命名校验（B 档 M-01，对齐 Analytics 扩展 AnalyticsSpecConstants 同型正则——防路径遍历） ----------

        /// <summary>
        /// specKey 命名规范：<c>{VEntityName}--{intent}</c>——PascalCase--kebab-case。
        /// 正则：PascalCase（大写字母开头 + 字母数字）+ 双连字符 + kebab-case（小写字母开头 + 小写/数字/连字符）。
        /// 白名单字符集天然拒绝 <c>..</c>/<c>/</c>/<c>\</c>/冒号等路径穿越字符。
        /// </summary>
        private static readonly Regex SpecKeyPattern = new(
            @"^[A-Z][a-zA-Z0-9]*--[a-z][a-z0-9-]*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// domain 命名规范：kebab-case 小写（目录名约定）。
        /// 正则：小写字母开头 + 小写/数字/连字符——同样拒绝路径分隔符/穿越段/冒号。
        /// </summary>
        private static readonly Regex DomainPattern = new(
            @"^[a-z][a-z0-9-]*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>构造规格文件提供者。</summary>
        public MetricsSpecFileProvider(IOptions<MetricsOptions> options)
        {
            if (options is null) throw new ArgumentNullException(nameof(options));
            _options = options.Value ?? throw new ArgumentNullException(nameof(options), "Options value is null");
        }

        /// <summary>
        /// 按域 + specKey 加载指标定义（domain/specKey 经命名正则校验；定义文件缺失/损坏 → <see cref="MetricDefinitionException"/>）。
        /// <para>定义结构校验通过后校验同目录 D20 <c>manifest.json</c> 状态：缺失 / IO 失败 / JSON 损坏 / 根非对象 → <see cref="SpecStaleException"/>；
        /// 合法 JSON 交框架 <see cref="AnalyticsSpecValidator.ValidateSpecStatus"/>（status 缺失/stale → <see cref="SpecStaleException"/>；
        /// active/deprecated 及未知值行为与框架同源，未知值是否收紧由框架组裁定）。</para>
        /// </summary>
        /// <param name="domain">业务域（kebab-case 小写，如 "merchant"）</param>
        /// <param name="specKey">规格 key（PascalCase--kebab-case，如 "PaymentLogStatView--daily-sales-trend"）</param>
        public IReadOnlyList<MetricDefinition> Load(string domain, string specKey)
        {
            if (string.IsNullOrWhiteSpace(domain) || !DomainPattern.IsMatch(domain))
                throw new MetricDefinitionException(specKey, null,
                    $"domain 命名非法：'{domain}'——必须为 kebab-case 小写（如 merchant；拒绝路径分隔符/穿越段/冒号等）");
            if (string.IsNullOrWhiteSpace(specKey) || !SpecKeyPattern.IsMatch(specKey))
                throw new MetricDefinitionException(specKey, null,
                    $"specKey 命名非法：'{specKey}'——必须匹配 {{PascalCase}}--{{kebab-case}}（如 PaymentLogStatView--daily-sales-trend）");

            var specDir = Path.Combine(_options.SpecRoot, domain, specKey);
            var path = Path.Combine(specDir, "metric-definitions.json");
            if (!File.Exists(path))
                throw new MetricDefinitionException(specKey, null,
                    $"规格文件不存在：{domain}/{specKey}/metric-definitions.json");   // 不回显绝对 SpecRoot（M-01 残留收敛）

            var definitions = MetricDefinitionLoader.Load(path);
            ValidateManifestStatus(specDir, specKey);
            return definitions;
        }

        /// <summary>
        /// D20 manifest 状态校验（单一事实源 = 框架 <see cref="AnalyticsSpecValidator"/>；不引用 Analytics 扩展主包）。
        /// <para>定义文件先校验（保持"规格文件不存在"既有异常语义）；manifest 缺失/IO 失败/JSON 损坏/根非对象同样抛
        /// <see cref="SpecStaleException"/>（spec 状态不可用，需重跑 tkwf-analytics-view）。</para>
        /// </summary>
        private static void ValidateManifestStatus(string specDir, string specKey)
        {
            var manifestPath = Path.Combine(specDir, AnalyticsSpecConstants.ManifestFileName);
            if (!File.Exists(manifestPath))
                throw new SpecStaleException(specKey,
                    "manifest.json 缺失——spec 状态不可用，需重跑 tkwf-analytics-view");

            string manifestJson;
            try
            {
                manifestJson = File.ReadAllText(manifestPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new SpecStaleException(specKey,
                    $"manifest.json 读取失败（需重跑 tkwf-analytics-view）：{ex.Message}");
            }

            JsonDocument manifest;
            try
            {
                manifest = JsonDocument.Parse(manifestJson);
            }
            catch (JsonException ex)
            {
                throw new SpecStaleException(specKey,
                    $"manifest.json 非法 JSON（需重跑 tkwf-analytics-view）：{ex.Message}");
            }

            using (manifest)
            {
                if (manifest.RootElement.ValueKind != JsonValueKind.Object)
                    throw new SpecStaleException(specKey,
                        "manifest.json 根必须为 JSON 对象（需重跑 tkwf-analytics-view）");
                // JsonElement 生命周期：必须在 using(manifest) 作用域内调用框架校验器
                AnalyticsSpecValidator.ValidateSpecStatus(manifest.RootElement, specKey);
            }
        }
    }
}
