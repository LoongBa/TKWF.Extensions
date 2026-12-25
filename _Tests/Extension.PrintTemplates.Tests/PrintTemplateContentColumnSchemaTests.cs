using System;
using System.ComponentModel.DataAnnotations;
using System.Reflection;

namespace TKWF.Ext.PrintTemplates.Tests;

/// <summary>
/// PrintTemplates 内容列 schema 回归锁（2026-12-25 HK-A6 存量收口）：
/// PrintTemplateVersionEntity.Content 与 VEntity 投影 PrintTemplateVersionView.Content
/// 必须带 [MaxLength(-1)]（FreeSql 无界字符串约定，防 Pg 22001）；移除属性即红。
/// </summary>
public class PrintTemplateContentColumnSchemaTests
{
    [Theory]
    [InlineData(typeof(PrintTemplateVersionEntity), nameof(PrintTemplateVersionEntity.Content))]
    [InlineData(typeof(PrintTemplateVersionView), nameof(PrintTemplateVersionView.Content))]
    public void Content_HasUnboundedMaxLength_AndIsNonNullableString(Type entityType, string propertyName)
    {
        var property = entityType.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(property);
        Assert.Equal(typeof(string), property!.PropertyType);

        var attr = property.GetCustomAttribute<MaxLengthAttribute>();
        Assert.NotNull(attr);
        Assert.Equal(-1, attr!.Length);

        var nullability = new NullabilityInfoContext().Create(property);
        Assert.Equal(NullabilityState.NotNull, nullability.WriteState);
        Assert.Equal(NullabilityState.NotNull, nullability.ReadState);
    }
}
