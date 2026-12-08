using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditDiffKeyedTests
{
    private static readonly AuditDiffOptions Items = AuditDiffOptions.CreateBuilder().KeyArray("/items", "id").Build();

    [Fact]
    public void Matched_elements_recurse_with_keyed_token()
    {
        var change = Assert.Single(DiffHelper.Diff(
            """{"items":[{"id":"A","q":1},{"id":"B","q":1}]}""",
            """{"items":[{"id":"A","q":2},{"id":"B","q":1}]}""",
            Items));

        Assert.Equal("/items/A/q", change.Path);
        Assert.Equal(3, change.SegmentCount);
        Assert.False(change.IsKeyedSegment(0));
        Assert.True(change.IsKeyedSegment(1));
        Assert.False(change.IsKeyedSegment(2));
    }

    [Fact]
    public void Reorder_is_not_a_change() =>
        Assert.Empty(DiffHelper.Diff(
            """{"items":[{"id":1,"q":1},{"id":2,"q":2}]}""",
            """{"items":[{"q":2,"id":2},{"id":1,"q":1}]}""",
            Items));

    [Fact]
    public void Unmatched_elements_are_added_or_removed_whole()
    {
        var changes = DiffHelper.Diff(
            """{"items":[{"id":"A"},{"id":"B"}]}""",
            """{"items":[{"id":"C"},{"id":"A"}]}""",
            Items);

        Assert.Equal(
            ["Removed /items/B {\"id\":\"B\"} -> _", "Added /items/C _ -> {\"id\":\"C\"}"],
            DiffHelper.Describe(changes));
        Assert.True(changes[0].IsKeyedSegment(1));
        Assert.True(changes[1].IsKeyedSegment(1));
    }

    [Fact]
    public void Key_token_escapes_tilde_and_slash() =>
        Assert.Equal(
            ["Changed /items/a~1b~0c/q 1 -> 2"],
            DiffHelper.Describe("""{"items":[{"id":"a/b~c","q":1}]}""", """{"items":[{"id":"a/b~c","q":2}]}""", Items));

    [Fact]
    public void Escaped_string_key_uses_unescaped_token() =>
        Assert.Equal(
            ["Changed /items/A/q 1 -> 2"],
            DiffHelper.Describe("""{"items":[{"id":"A","q":1}]}""", """{"items":[{"id":"A","q":2}]}""", Items));

    [Fact]
    public void Number_key_uses_canonical_text_so_equal_numbers_match()
    {
        Assert.Equal(
            ["Changed /items/1/q 1 -> 2"],
            DiffHelper.Describe("""{"items":[{"id":1,"q":1}]}""", """{"items":[{"id":1.0,"q":2}]}""", Items));
        Assert.Equal(
            ["Added /items/100 _ -> {\"id\":1e2}"],
            DiffHelper.Describe("""{"items":[]}""", """{"items":[{"id":1e2}]}""", Items));
    }

    [Fact]
    public void Key_member_uses_last_occurrence() =>
        Assert.Equal(
            ["Changed /items/B/q 1 -> 2"],
            DiffHelper.Describe("""{"items":[{"id":"A","id":"B","q":1}]}""", """{"items":[{"id":"B","q":2}]}""", Items));

    public static TheoryData<string> IrregularElements() => new()
    {
        "1",
        "[1]",
        """{"q":1}""",
        """{"id":true}""",
        """{"id":null}""",
        """{"id":{"x":1}}""",
        """{"id":[1]}""",
        """{"id":"A"}""",
        """{"id":"1"}""",
    };

    [Theory]
    [MemberData(nameof(IrregularElements))]
    public void Irregular_array_falls_back_to_whole_value(string extra)
    {
        var before = $$"""{"items":[{"id":"A","q":1},{"id":1,"q":1},{{extra}}]}""";
        var after = $$"""{"items":[{"id":1,"q":1},{"id":"A","q":2},{{extra}}]}""";

        var change = Assert.Single(DiffHelper.Diff(before, after, Items));

        Assert.Equal(AuditChangeKind.Changed, change.Kind);
        Assert.Equal("/items", change.Path);
    }

    [Fact]
    public void Irregular_array_fallback_is_positional_and_equal_when_identical() =>
        Assert.Empty(DiffHelper.Diff("""{"items":[1,{"id":1}]}""", """{ "items":[1, {"id":1.0}] }""", Items));

    [Fact]
    public void Nested_wildcard_pattern_keys_inner_arrays()
    {
        var options = AuditDiffOptions.CreateBuilder()
            .KeyArray("/items", "id")
            .KeyArray("/items/*/settings", "name")
            .Build();

        var change = Assert.Single(DiffHelper.Diff(
            """{"items":[{"id":1,"settings":[{"name":"a","v":1},{"name":"b","v":1}]}]}""",
            """{"items":[{"id":1,"settings":[{"name":"b","v":2},{"name":"a","v":1}]}]}""",
            options));

        Assert.Equal("/items/1/settings/b/v", change.Path);
        Assert.True(change.IsKeyedSegment(1));
        Assert.True(change.IsKeyedSegment(3));
        Assert.False(change.IsKeyedSegment(2));
    }

    [Fact]
    public void Root_pattern_keys_root_array()
    {
        var options = AuditDiffOptions.CreateBuilder().KeyArray("", "id").Build();

        Assert.Equal(
            ["Removed /2 {\"id\":2} -> _"],
            DiffHelper.Describe("""[{"id":2},{"id":1}]""", """[{"id":1}]""", options));
    }

    [Fact]
    public void Pattern_does_not_apply_to_other_paths() =>
        Assert.Single(DiffHelper.Diff(
            """{"other":[{"id":1},{"id":2}]}""",
            """{"other":[{"id":2},{"id":1}]}""",
            Items));
}
