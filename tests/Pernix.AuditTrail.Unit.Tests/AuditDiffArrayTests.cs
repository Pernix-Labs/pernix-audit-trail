using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditDiffArrayTests
{
    [Fact]
    public void Unkeyed_array_reorder_is_one_change_at_array_path() =>
        Assert.Equal(["Changed /a [1,2] -> [2,1]"], DiffHelper.Describe("""{"a":[1,2]}""", """{"a":[2,1]}"""));

    [Fact]
    public void Unkeyed_array_element_edit_is_one_change_at_array_path() =>
        Assert.Equal(
            ["Changed /a [{\"x\":1},{\"x\":2}] -> [{\"x\":1},{\"x\":3}]"],
            DiffHelper.Describe("""{"a":[{"x":1},{"x":2}]}""", """{"a":[{"x":1},{"x":3}]}"""));

    [Fact]
    public void Unkeyed_array_length_change_is_one_change() =>
        Assert.Equal(["Changed /a [1] -> [1,2]"], DiffHelper.Describe("""{"a":[1]}""", """{"a":[1,2]}"""));

    [Fact]
    public void Nested_array_difference_reports_outer_array_only() =>
        Assert.Equal(["Changed /a [[1],[2]] -> [[1],[3]]"], DiffHelper.Describe("""{"a":[[1],[2]]}""", """{"a":[[1],[3]]}"""));

    [Fact]
    public void Objects_inside_unkeyed_arrays_compare_member_order_independent() =>
        Assert.Empty(DiffHelper.Diff("""{"a":[{"x":1,"y":[1.0,"A"]}]}""", """{"a":[{"y":[1,"A"],"x":1}]}"""));

    [Fact]
    public void Duplicate_members_inside_unkeyed_arrays_use_last_occurrence()
    {
        Assert.Empty(DiffHelper.Diff("""[{"x":1,"x":2}]""", """[{"x":2}]"""));
        Assert.Single(DiffHelper.Diff("""[{"x":2,"x":1}]""", """[{"x":2}]"""));
        Assert.Single(DiffHelper.Diff("""[{"x":1}]""", """[{"x":1,"y":1}]"""));
    }

    [Fact]
    public void Root_array_change_is_at_empty_path() =>
        Assert.Equal(["Changed  [1] -> []"], DiffHelper.Describe("[1]", "[]"));

    [Fact]
    public void Options_none_keeps_arrays_whole_value() =>
        Assert.Single(DiffHelper.Diff("""{"a":[{"id":1},{"id":2}]}""", """{"a":[{"id":2},{"id":1}]}""", AuditDiffOptions.None));
}
