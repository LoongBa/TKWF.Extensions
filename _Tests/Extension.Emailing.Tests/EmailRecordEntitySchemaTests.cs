using System;
using System.ComponentModel.DataAnnotations;
using System.Reflection;

namespace TKWF.Ext.Emailing.Tests;

/// <summary>
/// EmailRecordEntity 内容列 schema 回归锁（2026-12-25 HK-A6 存量收口）：
/// Body 必须带 [MaxLength(-1)]（FreeSql 无界字符串约定，防 Pg 22001）；属性被移除或退回有界即红。
/// </summary>
public class EmailRecordEntitySchemaTests
{
    [Fact]
    public void Body_HasUnboundedMaxLength_AndIsNullableString()
    {
        var property = typeof(EmailRecordEntity).GetProperty(
            nameof(EmailRecordEntity.Body), BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(property);
        Assert.Equal(typeof(string), property!.PropertyType);

        var attr = property.GetCustomAttribute<MaxLengthAttribute>();
        Assert.NotNull(attr);
        Assert.Equal(-1, attr!.Length);

        var nullability = new NullabilityInfoContext().Create(property);
        Assert.Equal(NullabilityState.Nullable, nullability.WriteState);
        Assert.Equal(NullabilityState.Nullable, nullability.ReadState);
    }
}
