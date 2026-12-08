using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditDiffScalarTests
{
    [Theory]
    [InlineData("\"\\u0041\"", "\"A\"")]
    [InlineData("\"\\u00e9\"", "\"é\"")]
    [InlineData("\"a\\/b\"", "\"a/b\"")]
    [InlineData("\"\\ud83d\\ude00\"", "\"😀\"")]
    [InlineData("\"\\n\"", "\"\\u000a\"")]
    public void Strings_compare_unescaped_values(string before, string after) =>
        Assert.Empty(DiffHelper.Diff($"[{before}]", $"[ {after} ]"));

    [Theory]
    [InlineData("\"a\"", "\"b\"")]
    [InlineData("\"\\u0041\"", "\"a\"")]
    [InlineData("\"A\"", "\"\\u0041B\"")]
    [InlineData("\"\"", "\" \"")]
    public void Different_strings_are_changed(string before, string after) =>
        Assert.Equal([$"Changed /s {before} -> {after}"], DiffHelper.Describe($"{{\"s\":{before}}}", $"{{\"s\":{after}}}"));

    [Theory]
    [InlineData("1", "1.0")]
    [InlineData("1", "1e0")]
    [InlineData("1", "10e-1")]
    [InlineData("100", "1E2")]
    [InlineData("0", "-0")]
    [InlineData("0.0", "0e5")]
    [InlineData("-1.50", "-15e-1")]
    [InlineData("1e99999999999999999999", "1e99999999999999999999")]
    public void Numerically_equal_numbers_are_equal(string before, string after) =>
        Assert.Empty(DiffHelper.Diff($"{{\"n\":{before}}}", $"{{ \"n\":{after} }}"));

    [Theory]
    [InlineData("1", "2")]
    [InlineData("1", "-1")]
    [InlineData("1", "1.0000000000000000000001")]
    [InlineData("1e2", "1e3")]
    public void Different_numbers_are_changed(string before, string after) =>
        Assert.Equal([$"Changed /n {before} -> {after}"], DiffHelper.Describe($"{{\"n\":{before}}}", $"{{\"n\":{after}}}"));

    [Fact]
    public void Booleans_and_nulls_compare_by_token()
    {
        Assert.Empty(DiffHelper.Diff("[true,false,null]", "[ true, false, null ]"));
        Assert.Equal(["Changed /b false -> true"], DiffHelper.Describe("""{"b":false}""", """{"b":true}"""));
    }
}
