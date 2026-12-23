namespace TKWF.Ext.Metrics.Tests;

/// <summary>
/// MetricResultFilter 单元测试——维度 JSON 子集匹配语义、数值/嵌套等价（JsonNode.DeepEquals 口径）、非法 filter 抛 ArgumentException。
/// </summary>
public class MetricResultFilterTests
{
    [Fact]
    public void Matches_SubsetMatch_IgnoresExtraDimensions()
    {
        var dims = """{"bucket":"2026-08","segment":"vip","channel":"app"}""";

        Assert.True(MetricResultFilter.Matches(dims, """{"bucket":"2026-08"}"""));
        Assert.True(MetricResultFilter.Matches(dims, """{"bucket":"2026-08","channel":"app"}"""));
        Assert.False(MetricResultFilter.Matches(dims, """{"bucket":"2026-09"}"""));
        Assert.False(MetricResultFilter.Matches(dims, """{"missing":"x"}"""));
    }

    [Fact]
    public void Matches_KeyOrderInsensitive()
    {
        var dims = """{"a":"x","b":"y"}""";

        Assert.True(MetricResultFilter.Matches(dims, """{"b":"y","a":"x"}"""));
    }

    [Fact]
    public void Matches_NumericEquivalence_OneEqualsOnePointZero()
    {
        // 对齐 JsonNode.DeepEquals：数值按数学值等价（SQL JSON 下推与内存过滤须同口径）
        Assert.True(MetricResultFilter.Matches("""{"n":1}""", """{"n":1.0}"""));
        Assert.True(MetricResultFilter.Matches("""{"n":1.00}""", """{"n":1e0}"""));
        Assert.False(MetricResultFilter.Matches("""{"n":1}""", """{"n":2}"""));
    }

    [Fact]
    public void Matches_BoolNullAndStringDistinction()
    {
        var dims = """{"flag":true,"text":"1","n":1,"nothing":null}""";

        Assert.True(MetricResultFilter.Matches(dims, """{"flag":true}"""));
        Assert.True(MetricResultFilter.Matches(dims, """{"nothing":null}"""));
        Assert.False(MetricResultFilter.Matches(dims, """{"text":1}"""));
        Assert.False(MetricResultFilter.Matches(dims, """{"flag":"true"}"""));
        // 缺失键不等于 null 值
        Assert.False(MetricResultFilter.Matches(dims, """{"absent":null}"""));
    }

    [Fact]
    public void Matches_NestedObjectDeepEquivalence()
    {
        var dims = """{"meta":{"a":1,"b":[1,2,{"c":true}]}}""";

        Assert.True(MetricResultFilter.Matches(dims, """{"meta":{"b":[1.0,2,{"c":true}],"a":1}}"""));
        Assert.False(MetricResultFilter.Matches(dims, """{"meta":{"b":[1,2,{"c":false}],"a":1}}"""));
    }

    [Fact]
    public void Matches_EmptyObject_MatchesAllRowsIncludingNullDimensions()
    {
        Assert.True(MetricResultFilter.Matches(null, "{}"));
        Assert.True(MetricResultFilter.Matches("", "{}"));
        Assert.True(MetricResultFilter.Matches("not-json", "{}"));
        Assert.True(MetricResultFilter.Matches("""{"a":"b"}""", "{}"));
    }

    [Fact]
    public void Matches_RowNullBlankInvalidOrNonObject_ReturnsFalse()
    {
        Assert.False(MetricResultFilter.Matches(null, """{"bucket":"2026-08"}"""));
        Assert.False(MetricResultFilter.Matches("", """{"bucket":"2026-08"}"""));
        Assert.False(MetricResultFilter.Matches("not-json", """{"bucket":"2026-08"}"""));
        Assert.False(MetricResultFilter.Matches("""["2026-08"]""", """{"bucket":"2026-08"}"""));
        Assert.False(MetricResultFilter.Matches("""null""", """{"bucket":"2026-08"}"""));
    }

    [Fact]
    public void Create_ParseOnce_ReusableAcrossRows()
    {
        var match = MetricResultFilter.Create("""{"bucket":"2026-08"}""");

        Assert.True(match("""{"bucket":"2026-08"}"""));
        Assert.True(match("""{"bucket":"2026-08","segment":"vip"}"""));
        Assert.False(match("""{"bucket":"2026-09"}"""));
        Assert.False(match(null));
    }

    [Theory]
    [InlineData("""{"a":1,"a":2}""")]
    [InlineData("""{"meta":{"x":1,"x":2}}""")]
    public void ValidateAndCreate_DuplicateKeys_ThrowsArgumentException(string filter)
    {
        Assert.Throws<ArgumentException>(() => MetricResultFilter.Validate(filter));
        Assert.Throws<ArgumentException>(() => MetricResultFilter.Create(filter));
        Assert.Throws<ArgumentException>(() => MetricResultFilter.Matches("""{"a":1}""", filter));
    }

    [Fact]
    public void Matches_RowWithDuplicateKeys_ReturnsFalseWithoutThrowing()
    {
        // 行维度脏数据（重复键）不得从匹配器泄漏 ArgumentException，按非法行返回 false
        var match = MetricResultFilter.Create("""{"a":1}""");

        Assert.False(match("""{"a":1,"a":2}"""));
        Assert.False(match("""{"a":1,"meta":{"x":1,"x":2}}"""));
        Assert.False(match("""{"b":1,"b":2}"""));
        Assert.False(MetricResultFilter.Matches("""{"a":1,"a":2}""", """{"a":1}"""));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-json")]
    [InlineData("[\"a\"]")]
    [InlineData("\"text\"")]
    [InlineData("123")]
    public void ValidateAndCreate_InvalidFilter_ThrowsArgumentException(string? filter)
    {
        Assert.Throws<ArgumentException>(() => MetricResultFilter.Validate(filter!));
        Assert.Throws<ArgumentException>(() => MetricResultFilter.Create(filter!));
        Assert.Throws<ArgumentException>(() => MetricResultFilter.Matches("""{"a":1}""", filter!));
    }
}
