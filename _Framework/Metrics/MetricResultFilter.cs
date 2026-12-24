using System;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TKWF.Ext.Metrics
{
    /// <summary>
    /// 指标结果维度过滤辅助（<see cref="MetricResultQuery.DimensionFilter"/> 的标准内存实现）。
    /// <para><b>契约顺序（P7 fail-closed）</b>：Store 进入过滤路径时须先校验 filter 合法性
    /// （<see cref="Validate"/>/<see cref="Create"/> 抛 <see cref="ArgumentException"/>），再判定能力
    /// （不支持 → <see cref="MetricResultFilterNotSupportedException"/>）；即使查询结果为空/无行也必须先校验 —
    /// 禁止提前 return 让非法 filter 静默通过。Query 与 Count 一致。</para>
    /// <para><b>匹配语义</b>：<c>dimensionFilter</c> 必须为合法 JSON 对象（<c>{}</c> 合法并匹配任意行；
    /// null/空白/非法 JSON/非对象/重复键 → <see cref="ArgumentException"/>）；按<b>子集</b>匹配行
    /// <c>DimensionsJson</c>——filter 中每个属性都能在行维度对象找到同名属性（Ordinal 区分大小写）且值等价；
    /// 值等价语义对齐 <see cref="JsonNode.DeepEquals"/>（数值按数学值等价如 <c>1 == 1.0</c>、对象深度等价且键序无关、
    /// 数组逐项、字符串/布尔/null 严格）。<c>{}</c> 匹配任意行（含 null 维度）；行
    /// <c>DimensionsJson</c> 为 null/空白/非对象/非法 JSON/含重复键时不匹配返回 false（不抛）。</para>
    /// <para><b>两层 null 语义</b>：查询层 <see cref="MetricResultQuery.DimensionFilter"/> == null 表示"不过滤"
    /// （不进入过滤路径，既有调用零回归）；辅助层方法的 <c>dimensionFilter</c> 参数为 null/空白/非法 →
    /// <see cref="ArgumentException"/>（不视同"不过滤"）；行 <c>dimensionsJson</c> 参数为 null/空白/非法 →
    /// 匹配器返回 false（不抛；但 filter 为 <c>{}</c> 时恒 true）。</para>
    /// </summary>
    public static class MetricResultFilter
    {
        /// <summary>
        /// 校验维度过滤字符串合法性（不依赖数据行；空结果集时同样应先调用）。
        /// </summary>
        /// <param name="dimensionFilter">维度过滤 JSON 对象字符串（<c>{}</c> 合法；null/空白/非法 JSON/非对象/重复键非法）。</param>
        /// <exception cref="ArgumentException">为 null/空白/非法 JSON/非 JSON 对象/含重复键。</exception>
        public static void Validate(string dimensionFilter)
        {
            _ = ParseFilter(dimensionFilter);
        }

        /// <summary>
        /// 解析一次 filter 并返回行匹配器（parse-once；大表/多行循环推荐，避免逐行重复解析）。
        /// </summary>
        /// <param name="dimensionFilter">维度过滤 JSON 对象字符串。</param>
        /// <returns>匹配器：入参为 <see cref="MetricResultRow.DimensionsJson"/>（null/空白/非法 JSON/重复键 → 返回 false，不抛）。</returns>
        /// <exception cref="ArgumentException">filter 为 null/空白/非法 JSON/非 JSON 对象/含重复键。</exception>
        public static Func<string?, bool> Create(string dimensionFilter)
        {
            var filter = ParseFilter(dimensionFilter);
            if (filter.Count == 0)
                return static _ => true;

            return dimensionsJson =>
            {
                if (string.IsNullOrWhiteSpace(dimensionsJson))
                    return false;
                try
                {
                    var node = JsonNode.Parse(dimensionsJson);
                    if (node is not JsonObject dimensions)
                        return false;
                    // 递归物化全部层级：顶层/嵌套重复键在 JsonObject 物化时抛 ArgumentException → 行不匹配返回 false
                    EnsureMaterialized(dimensions);
                    foreach (var pair in filter)
                    {
                        if (!dimensions.TryGetPropertyValue(pair.Key, out var actual))
                            return false;
                        if (!JsonNode.DeepEquals(pair.Value, actual))
                            return false;
                    }
                    return true;
                }
                catch (JsonException)
                {
                    return false;
                }
                catch (ArgumentException)
                {
                    return false;
                }
            };
        }

        /// <summary>
        /// 单行匹配便利重载（每次重新解析 filter；循环场景请用 <see cref="Create"/> 复用匹配器）。
        /// </summary>
        /// <param name="dimensionsJson">行的 <see cref="MetricResultRow.DimensionsJson"/>（null/非法 → false）。</param>
        /// <param name="dimensionFilter">维度过滤 JSON 对象字符串。</param>
        /// <exception cref="ArgumentException">filter 为 null/空白/非法 JSON/非 JSON 对象。</exception>
        public static bool Matches(string? dimensionsJson, string dimensionFilter)
            => Create(dimensionFilter)(dimensionsJson);

        private static JsonObject ParseFilter(string dimensionFilter)
        {
            if (string.IsNullOrWhiteSpace(dimensionFilter))
                throw new ArgumentException(
                    "DimensionFilter 必须为合法 JSON 对象字符串（如 {\"bucket\":\"2026-08\"}；{} 合法）；查询层 null 表示不过滤、不进入过滤路径",
                    nameof(dimensionFilter));
            try
            {
                var node = JsonNode.Parse(dimensionFilter);
                if (node is not JsonObject obj)
                    throw new ArgumentException(
                        "DimensionFilter 必须为 JSON 对象（如 {\"bucket\":\"2026-08\"}）", nameof(dimensionFilter));
                // 强制物化全部层级，使重复键（JsonObject 物化时抛 ArgumentException）在 Validate/Create 同口径暴露
                EnsureMaterialized(obj);
                return obj;
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"DimensionFilter 非法 JSON：{ex.Message}", nameof(dimensionFilter), ex);
            }
            catch (ArgumentException ex) when (ex.ParamName != nameof(dimensionFilter))
            {
                throw new ArgumentException($"DimensionFilter 非法 JSON（重复键或非法对象）：{ex.Message}", nameof(dimensionFilter), ex);
            }
        }

        private static void EnsureMaterialized(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    _ = obj.Count;
                    foreach (var pair in obj)
                        EnsureMaterialized(pair.Value);
                    break;
                case JsonArray arr:
                    _ = arr.Count;
                    foreach (var item in arr)
                        EnsureMaterialized(item);
                    break;
            }
        }
    }
}
