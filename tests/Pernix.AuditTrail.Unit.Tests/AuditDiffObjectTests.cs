using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

internal static class DiffHelper
{
    public static ReadOnlyMemory<byte>? Utf8(string? json) => json is null ? null : Encoding.UTF8.GetBytes(json);

    public static IReadOnlyList<AuditChange> Diff(string? before, string? after, AuditDiffOptions? options = null)
    {
        var b = Utf8(before);
        var a = Utf8(after);
        var changes = AuditDiff.CompareUtf8(b, a, options);
        Assert.Equal(changes.Count == 0, AuditDiff.AreSameUtf8(b, a, options));
        return changes;
    }

    public static string[] Describe(IReadOnlyList<AuditChange> changes)
    {
        var lines = new string[changes.Count];
        for (var i = 0; i < lines.Length; i++)
        {
            var c = changes[i];
            lines[i] = $"{c.Kind} {c.Path} {Text(c.Before)} -> {Text(c.After)}";
        }

        return lines;
    }

    public static string[] Describe(string? before, string? after, AuditDiffOptions? options = null) =>
        Describe(Diff(before, after, options));

    public static string Text(ReadOnlyMemory<byte>? value) =>
        value is null ? "_" : Encoding.UTF8.GetString(value.Value.Span);
}

public sealed class AuditDiffObjectTests
{
    [Fact]
    public void Change_carries_kind_path_values_and_segment_flags()
    {
        var change = Assert.Single(DiffHelper.Diff("""{"a":{"b":1}}""", """{"a":{"b":2}}"""));

        Assert.Equal(AuditChangeKind.Changed, change.Kind);
        Assert.Equal("/a/b", change.Path);
        Assert.Equal("1", DiffHelper.Text(change.Before));
        Assert.Equal("2", DiffHelper.Text(change.After));
        Assert.Equal(2, change.SegmentCount);
        Assert.False(change.IsKeyedSegment(0));
        Assert.False(change.IsKeyedSegment(1));
    }

    [Fact]
    public void Member_only_in_after_is_added_and_only_in_before_is_removed()
    {
        Assert.Equal(["Added /b _ -> 2"], DiffHelper.Describe("""{"a":1}""", """{"a":1,"b":2}"""));
        Assert.Equal(["Removed /b 2 -> _"], DiffHelper.Describe("""{"a":1,"b":2}""", """{"a":1}"""));
    }

    [Fact]
    public void Null_versus_absent_member_is_added_or_removed()
    {
        Assert.Equal(["Added /a _ -> null"], DiffHelper.Describe("{}", """{"a":null}"""));
        Assert.Equal(["Removed /a null -> _"], DiffHelper.Describe("""{"a":null}""", "{}"));
    }

    [Fact]
    public void Null_versus_value_is_changed()
    {
        Assert.Equal(["Changed /a null -> 1"], DiffHelper.Describe("""{"a":null}""", """{"a":1}"""));
        Assert.Equal(["Changed /a {} -> null"], DiffHelper.Describe("""{"a":{}}""", """{"a":null}"""));
    }

    [Fact]
    public void Objects_recurse_independent_of_member_order()
    {
        Assert.Empty(DiffHelper.Diff("""{"a":1,"b":{"x":1,"y":2}}""", """{ "b" : { "y":2, "x":1 }, "a":1 }"""));
        Assert.Equal(
            ["Changed /b/y 2 -> 3"],
            DiffHelper.Describe("""{"a":1,"b":{"x":1,"y":2}}""", """{"b":{"y":3,"x":1},"a":1}"""));
    }

    [Theory]
    [InlineData("{\"x\":1}", "[1]")]
    [InlineData("[1]", "\"s\"")]
    [InlineData("\"1\"", "1")]
    [InlineData("1", "true")]
    [InlineData("true", "null")]
    [InlineData("{}", "null")]
    [InlineData("true", "false")]
    public void Kind_difference_is_one_change_without_recursion(string before, string after) =>
        Assert.Equal(
            [$"Changed /v {before} -> {after}"],
            DiffHelper.Describe($"{{\"v\":{before}}}", $"{{\"v\":{after}}}"));

    [Fact]
    public void Member_names_escape_tilde_and_slash()
    {
        var change = Assert.Single(DiffHelper.Diff("""{"a/b~c":1}""", """{"a/b~c":2}"""));

        Assert.Equal("/a~1b~0c", change.Path);
    }

    [Fact]
    public void Root_value_path_is_empty_string()
    {
        var change = Assert.Single(DiffHelper.Diff("1", "2"));

        Assert.Equal(string.Empty, change.Path);
        Assert.Equal(0, change.SegmentCount);
    }

    [Fact]
    public void Duplicate_member_names_use_last_occurrence()
    {
        Assert.Empty(DiffHelper.Diff("""{"a":1,"a":2}""", """{"a":2}"""));
        Assert.Equal(["Changed /a 1 -> 2"], DiffHelper.Describe("""{"a":2,"a":1}""", """{"a":2}"""));
        Assert.Equal(["Removed /a 1 -> _"], DiffHelper.Describe("""{"a":2,"a":1,"b":0}""", """{"b":0}"""));
    }

    [Fact]
    public void Change_order_is_deterministic_and_ordinal_not_document_order()
    {
        const string before = """{"b":1,"a":{"y":1,"x":1},"B":1,"c":1}""";
        const string after = """{"c":2,"B":2,"a":{"x":2,"y":2},"b":2,"d":0}""";
        const string reordered = """{"d":0,"a":{"y":2,"x":2},"b":2,"c":2,"B":2}""";
        string[] expected =
        [
            "Changed /B 1 -> 2",
            "Changed /a/x 1 -> 2",
            "Changed /a/y 1 -> 2",
            "Changed /b 1 -> 2",
            "Changed /c 1 -> 2",
            "Added /d _ -> 0",
        ];

        Assert.Equal(expected, DiffHelper.Describe(before, after));
        Assert.Equal(expected, DiffHelper.Describe(before, after));
        Assert.Equal(expected, DiffHelper.Describe(before, reordered));
    }

    [Fact]
    public void Change_values_are_slices_of_the_input_without_copy()
    {
        var before = Encoding.UTF8.GetBytes("""{"a":{"k":[1, 2]}}""");
        var after = Encoding.UTF8.GetBytes("""{"a":{"k":"x"}}""");

        var change = Assert.Single(AuditDiff.CompareUtf8(before, after));

        Assert.True(MemoryMarshal.TryGetArray(change.Before!.Value, out var b));
        Assert.Same(before, b.Array);
        Assert.Equal(10, b.Offset);
        Assert.Equal("[1, 2]", DiffHelper.Text(change.Before));
        Assert.True(MemoryMarshal.TryGetArray(change.After!.Value, out var a));
        Assert.Same(after, a.Array);
        Assert.Equal("\"x\"", DiffHelper.Text(change.After));
    }

    [Fact]
    public void Engine_is_pure_and_thread_safe_with_shared_options()
    {
        var options = AuditDiffOptions.CreateBuilder().KeyArray("/items", "id").Build();
        var before = AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes("""{"items":[{"id":1,"q":1},{"id":2,"q":2}],"n":1}"""));
        var after = AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes("""{"items":[{"id":2,"q":3},{"id":3,"q":1}],"n":2}"""));
        var expected = DiffHelper.Describe(AuditDiff.Compare(before, after, options));

        var results = new string[64][];
        Parallel.For(0, results.Length, i => results[i] = DiffHelper.Describe(AuditDiff.Compare(before, after, options)));

        Assert.All(results, r => Assert.Equal(expected, r));
        Assert.Equal(4, expected.Length);
    }
}
