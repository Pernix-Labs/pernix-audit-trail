using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class FilterTextTests
{
    private const string Secret = "secret-value";

    public static TheoryData<string> BadText() => new()
    {
        string.Empty,
        Secret + "\0",
        Secret + "\uD800",
        Secret + "\uDC00",
        "\uDC00\uD800" + Secret,
    };

    [Fact]
    public void Require_null_throws_naming_parameter()
    {
        var e = Assert.Throws<ArgumentNullException>(() => FilterText.Require(null, "subjectType"));

        Assert.Equal("subjectType", e.ParamName);
    }

    [Theory]
    [MemberData(nameof(BadText))]
    public void Require_bad_text_throws_naming_parameter_without_value(string value)
    {
        var e = Assert.Throws<ArgumentException>(() => FilterText.Require(value, "subjectType"));

        Assert.IsNotType<ArgumentNullException>(e);
        Assert.Equal("subjectType", e.ParamName);
        Assert.DoesNotContain(Secret, e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("order")]
    [InlineData("\U0001F600")]
    [InlineData("a\U0001F600b")]
    [InlineData("ü·→")]
    public void Require_valid_text_passes(string value)
    {
        FilterText.Require(value, "subjectType");
    }

    [Theory]
    [InlineData('\0')]
    [InlineData('\uD800')]
    [InlineData('\uDBFF')]
    [InlineData('\uDC00')]
    [InlineData('\uDFFF')]
    public void Separator_nul_or_surrogate_throws_naming_separator(char separator)
    {
        var e = Assert.Throws<ArgumentException>(() => FilterText.Separator(separator));

        Assert.Equal("separator", e.ParamName);
    }

    [Theory]
    [InlineData('/')]
    [InlineData(':')]
    [InlineData('\uD7FF')]
    [InlineData('\uE000')]
    [InlineData('\uFFFF')]
    public void Separator_valid_passes(char separator)
    {
        FilterText.Separator(separator);
    }

    [Fact]
    public void Prefix_null_throws_naming_prefix()
    {
        var e = Assert.Throws<ArgumentNullException>(() => FilterText.Prefix(null, '/'));

        Assert.Equal("subjectIdPrefix", e.ParamName);
    }

    [Theory]
    [MemberData(nameof(BadText))]
    public void Prefix_bad_text_throws_naming_prefix_without_value(string value)
    {
        var e = Assert.Throws<ArgumentException>(() => FilterText.Prefix(value, '/'));

        Assert.Equal("subjectIdPrefix", e.ParamName);
        Assert.DoesNotContain(Secret, e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Secret + "/", '/')]
    [InlineData("/", '/')]
    [InlineData(Secret + "·", '·')]
    public void Prefix_ending_with_separator_throws_naming_prefix(string prefix, char separator)
    {
        var e = Assert.Throws<ArgumentException>(() => FilterText.Prefix(prefix, separator));

        Assert.Equal("subjectIdPrefix", e.ParamName);
        Assert.DoesNotContain(Secret, e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tenant-1/orders", '/')]
    [InlineData("a/b", ':')]
    [InlineData("/a", '/')]
    public void Prefix_valid_passes(string prefix, char separator)
    {
        FilterText.Prefix(prefix, separator);
    }

    [Fact]
    public void Default_subject_throws_naming_subject()
    {
        var e = Assert.Throws<ArgumentException>(() => FilterText.Subject(default));

        Assert.Equal("subject", e.ParamName);
    }

    [Theory]
    [InlineData(Secret + "\0", "1")]
    [InlineData("order", Secret + "\0")]
    public void Subject_with_nul_throws_naming_subject_without_value(string type, string id)
    {
        var e = Assert.Throws<ArgumentException>(() => FilterText.Subject(new AuditSubject(type, id)));

        Assert.Equal("subject", e.ParamName);
        Assert.DoesNotContain(Secret, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Valid_subject_passes()
    {
        FilterText.Subject(new AuditSubject("order", "\U0001F600"));
    }

    [Fact]
    public void Null_scopes_throws_naming_scopes()
    {
        var e = Assert.Throws<ArgumentNullException>(() => FilterText.Scopes(null!));

        Assert.Equal("scopes", e.ParamName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Scope_count_out_of_range_throws_naming_scopes(int count)
    {
        var e = Assert.Throws<ArgumentException>(() => FilterText.Scopes(Numbered(count)));

        Assert.Equal("scopes", e.ParamName);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void Scope_count_in_range_passes(int count)
    {
        var result = FilterText.Scopes(Numbered(count));

        Assert.Equal(count, result.Length);
    }

    [Fact]
    public void Null_scope_element_throws_with_index()
    {
        var scopes = new[] { "a", "b", null!, "c" };

        var e = Assert.Throws<ArgumentException>(() => FilterText.Scopes(scopes));

        Assert.Equal("scopes", e.ParamName);
        Assert.Contains("scopes[2]", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(BadText))]
    public void Bad_scope_element_throws_with_index_without_value(string value)
    {
        var scopes = new[] { Secret, value };

        var e = Assert.Throws<ArgumentException>(() => FilterText.Scopes(scopes));

        Assert.Equal("scopes", e.ParamName);
        Assert.Contains("scopes[1]", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Scopes_sorted_ordinal_and_distinct()
    {
        var scopes = new[] { "b", "a", "B", "b", "\uE000", "\U0001F600", "a", "ä" };

        var result = FilterText.Scopes(scopes);

        Assert.Equal(new[] { "B", "a", "b", "ä", "\U0001F600", "\uE000" }, result);
    }

    [Fact]
    public void Scopes_returns_new_array_and_leaves_input_unchanged()
    {
        var scopes = new[] { "b", "a" };

        var result = FilterText.Scopes(scopes);

        Assert.NotSame(scopes, result);
        Assert.Equal(new[] { "b", "a" }, scopes);
        Assert.Equal(new[] { "a", "b" }, result);
    }

    [Fact]
    public void Reordered_and_duplicated_sets_normalise_equal()
    {
        Assert.Equal(FilterText.Scopes(["x", "y", "z"]), FilterText.Scopes(["z", "x", "y", "x"]));
    }

    private static string[] Numbered(int count)
    {
        var scopes = new string[count];
        for (var i = 0; i < count; i++)
        {
            scopes[i] = "s" + i;
        }

        return scopes;
    }
}
