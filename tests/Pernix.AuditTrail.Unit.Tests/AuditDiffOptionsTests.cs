using System.Text;
using Pernix.AuditTrail.Diff;
using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditDiffOptionsTests
{
    private static bool Matches(KeyPattern pattern, params (string Token, bool IsArrayElement)[] segments)
    {
        if (segments.Length != pattern.Length)
        {
            return false;
        }

        for (var i = 0; i < segments.Length; i++)
        {
            if (!pattern.MatchesSegment(i, Encoding.UTF8.GetBytes(segments[i].Token), segments[i].IsArrayElement))
            {
                return false;
            }
        }

        return true;
    }

    private static KeyPattern Single(string arrayPath, string keyMember = "id") =>
        AuditDiffOptions.CreateBuilder().KeyArray(arrayPath, keyMember).Build().Patterns[0];

    private static ArgumentException BuildFails(AuditDiffOptions.Builder builder) =>
        Assert.ThrowsAny<ArgumentException>(builder.Build);

    [Fact]
    public void Ac1_registration_takes_array_path_and_key_member()
    {
        var options = AuditDiffOptions.CreateBuilder().KeyArray("/items", "sku").Build();

        var pattern = Assert.Single(options.Patterns.ToArray());
        Assert.Equal("sku"u8.ToArray(), pattern.KeyMember.ToArray());
        Assert.True(Matches(pattern, ("items", false)));
    }

    [Fact]
    public void Ac2_wildcard_targets_array_nested_in_array_element()
    {
        var options = AuditDiffOptions.CreateBuilder()
            .KeyArray("/items", "sku")
            .KeyArray("/items/*/settings", "name")
            .Build();

        var nested = options.Patterns[1];
        Assert.True(nested.IsWildcard(1));
        Assert.True(Matches(nested, ("items", false), ("A-1", true), ("settings", false)));
    }

    [Fact]
    public void Ac3_built_options_do_not_change_when_builder_is_reused()
    {
        var builder = AuditDiffOptions.CreateBuilder().KeyArray("/items", "sku");
        var first = builder.Build();

        var second = builder.KeyArray("/tags", "name").Build();

        Assert.NotSame(first, second);
        Assert.Equal(1, first.Patterns.Length);
        Assert.Equal(2, second.Patterns.Length);
    }

    [Fact]
    public void Ac3_options_are_readable_concurrently()
    {
        var options = AuditDiffOptions.CreateBuilder().KeyArray("/items", "sku").KeyArray("/items/*/tags", "id").Build();

        Parallel.For(0, 1000, _ =>
            Assert.True(Matches(options.Patterns[1], ("items", false), ("k", true), ("tags", false))));
    }

    [Fact]
    public void Ac4_malformed_path_throws_naming_array_path() =>
        Assert.Equal("arrayPath", BuildFails(AuditDiffOptions.CreateBuilder().KeyArray("items", "id")).ParamName);

    [Fact]
    public void Ac4_duplicate_path_throws_naming_array_path() =>
        Assert.Equal(
            "arrayPath",
            BuildFails(AuditDiffOptions.CreateBuilder().KeyArray("/items", "id").KeyArray("/items", "sku")).ParamName);

    [Fact]
    public void Ac5_none_has_no_patterns() =>
        Assert.Equal(0, AuditDiffOptions.None.Patterns.Length);

    [Fact]
    public void Empty_builder_has_no_patterns() =>
        Assert.Equal(0, AuditDiffOptions.CreateBuilder().Build().Patterns.Length);

    [Theory]
    [InlineData("items")]
    [InlineData("*")]
    [InlineData("/a~2b")]
    [InlineData("/a~")]
    [InlineData("/~/b")]
    public void Malformed_path_throws_with_index_not_text(string arrayPath)
    {
        var builder = AuditDiffOptions.CreateBuilder().KeyArray("/ok", "id").KeyArray(arrayPath, "id");

        var ex = BuildFails(builder);

        Assert.IsType<ArgumentException>(ex);
        Assert.Equal("arrayPath", ex.ParamName);
        Assert.Contains("1", ex.Message);
        Assert.DoesNotContain(arrayPath, ex.Message);
    }

    [Fact]
    public void Duplicate_after_unescape_throws()
    {
        var ex = BuildFails(AuditDiffOptions.CreateBuilder().KeyArray("/a~1b/~0c", "id").KeyArray("/a~1b/~0c", "sku"));

        Assert.Equal("arrayPath", ex.ParamName);
        Assert.DoesNotContain("a~1b", ex.Message);
    }

    [Fact]
    public void Root_registered_twice_throws() =>
        Assert.Equal("arrayPath", BuildFails(AuditDiffOptions.CreateBuilder().KeyArray("", "id").KeyArray("", "id")).ParamName);

    [Fact]
    public void Wildcard_without_registered_prefix_throws()
    {
        var ex = BuildFails(AuditDiffOptions.CreateBuilder().KeyArray("/items/*/settings", "name"));

        Assert.IsType<ArgumentException>(ex);
        Assert.Equal("arrayPath", ex.ParamName);
        Assert.DoesNotContain("settings", ex.Message);
    }

    [Fact]
    public void Second_wildcard_without_registered_prefix_throws() =>
        Assert.Equal(
            "arrayPath",
            BuildFails(AuditDiffOptions.CreateBuilder().KeyArray("/a", "id").KeyArray("/a/*/b/*/c", "id")).ParamName);

    [Fact]
    public void Wildcard_prefix_registered_after_pattern_is_accepted()
    {
        var options = AuditDiffOptions.CreateBuilder().KeyArray("/items/*/settings", "name").KeyArray("/items", "sku").Build();

        Assert.Equal(2, options.Patterns.Length);
    }

    [Fact]
    public void Root_wildcard_requires_root_registration()
    {
        Assert.Equal("arrayPath", BuildFails(AuditDiffOptions.CreateBuilder().KeyArray("/*/tags", "id")).ParamName);

        var options = AuditDiffOptions.CreateBuilder().KeyArray("", "id").KeyArray("/*/tags", "id").Build();
        Assert.Equal(2, options.Patterns.Length);
    }

    [Fact]
    public void Null_array_path_throws_argument_null()
    {
        var ex = Assert.Throws<ArgumentNullException>(AuditDiffOptions.CreateBuilder().KeyArray(null!, "id").Build);
        Assert.Equal("arrayPath", ex.ParamName);
    }

    [Fact]
    public void Null_key_member_throws_argument_null()
    {
        var ex = Assert.Throws<ArgumentNullException>(AuditDiffOptions.CreateBuilder().KeyArray("/items", null!).Build);
        Assert.Equal("keyMember", ex.ParamName);
    }

    [Fact]
    public void Empty_key_member_throws_naming_key_member()
    {
        var ex = BuildFails(AuditDiffOptions.CreateBuilder().KeyArray("/items", ""));

        Assert.IsType<ArgumentException>(ex);
        Assert.Equal("keyMember", ex.ParamName);
    }

    [Fact]
    public void Root_pattern_matches_empty_path()
    {
        var pattern = Single("");

        Assert.Equal(0, pattern.Length);
        Assert.True(Matches(pattern));
    }

    [Fact]
    public void Literal_pattern_matches_same_member_path()
    {
        var pattern = Single("/items");

        Assert.True(Matches(pattern, ("items", false)));
        Assert.False(Matches(pattern, ("other", false)));
        Assert.False(Matches(pattern, ("items", false), ("x", false)));
    }

    [Fact]
    public void Literal_token_does_not_match_array_element_segment() =>
        Assert.False(Matches(Single("/items"), ("items", true)));

    [Fact]
    public void Wildcard_does_not_match_member_segment()
    {
        var pattern = AuditDiffOptions.CreateBuilder().KeyArray("/items", "id").KeyArray("/items/*/settings", "id").Build().Patterns[1];

        Assert.False(Matches(pattern, ("items", false), ("*", false), ("settings", false)));
        Assert.False(Matches(pattern, ("items", false), ("k", false), ("settings", false)));
    }

    [Fact]
    public void Escaped_tokens_match_unescaped_segments()
    {
        var pattern = Single("/a~0b/c~1d");

        Assert.Equal("a~b"u8.ToArray(), pattern.Token(0).ToArray());
        Assert.Equal("c/d"u8.ToArray(), pattern.Token(1).ToArray());
        Assert.True(Matches(pattern, ("a~b", false), ("c/d", false)));
        Assert.False(Matches(pattern, ("a~0b", false), ("c~1d", false)));
    }

    [Fact]
    public void Escape_order_follows_rfc_6901()
    {
        var pattern = Single("/~01");

        Assert.True(Matches(pattern, ("~1", false)));
        Assert.False(Matches(pattern, ("/", false)));
    }

    [Fact]
    public void Non_ascii_token_matches_utf8_segment() =>
        Assert.True(Matches(Single("/é"), ("é", false)));
}
