using System;

namespace TKWF.Ext.Metrics
{
    /// <summary>
    /// 指标结果 Store 不支持 <see cref="MetricResultQuery.DimensionFilter"/> 时抛出的可识别异常。
    /// <para><b>动机（P7 fail-closed）</b>：传入维度过滤条件却返回未按维度过滤的结果属于静默错数；
    /// <see cref="IMetricResultStore"/> 实现方不支持维度过滤时 MUST 抛出本异常，禁止静默降级返回全量。</para>
    /// <para>继承 <see cref="NotSupportedException"/>（CLR 能力缺失惯例），调用方可按精确类型或基类捕获；
    /// Metrics 无 Web 端点/错误码体系，不继承 <c>DomainException</c>。</para>
    /// </summary>
    public sealed class MetricResultFilterNotSupportedException : NotSupportedException
    {
        /// <summary>查询条件中的规格键（可空，用于定位）。</summary>
        public string? SpecKey { get; }

        /// <summary>构造不支持维度过滤异常。</summary>
        /// <param name="specKey">查询规格键（可空）。</param>
        /// <param name="message">可操作说明。</param>
        public MetricResultFilterNotSupportedException(string? specKey, string message)
            : base(string.IsNullOrWhiteSpace(message)
                ? $"IMetricResultStore 未实现 DimensionFilter（specKey={specKey ?? "<null>"}）——须实现维度过滤或拒绝携带 DimensionFilter 的查询"
                : message)
        {
            SpecKey = specKey;
        }

        /// <summary>构造不支持维度过滤异常（默认可操作消息）。</summary>
        /// <param name="specKey">查询规格键（可空）。</param>
        public MetricResultFilterNotSupportedException(string? specKey)
            : this(specKey, string.Empty)
        {
        }
    }
}
