using System;

namespace TKWF.Ext.FeatureManagement;

/// <summary>
/// Feature 定义声明非法（v0.5.0）——如 <see cref="FeatureDefinition.AllowedProviders"/> 为空列表/含空白项/含重复项。
/// <para>继承 <see cref="ArgumentException"/>；Initializer 收集循环对该类型**重抛**（不降级为 LogWarning），
/// 使声明错误在宿主启动期 fail-loud，而非吞掉定义后造成"未定义 Feature 全层可写"的 fail-open。</para>
/// </summary>
public sealed class FeatureDefinitionValidationException : ArgumentException
{
    public FeatureDefinitionValidationException(string message, string? paramName = null)
        : base(message, paramName)
    {
    }
}
