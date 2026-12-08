using System.Text;
using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditSameStateTests
{
    private static readonly AuditDiffOptions Keyed = AuditDiffOptions.CreateBuilder()
        .KeyArray("/items", "id")
        .KeyArray("/items/*/subs", "k")
        .Build();

    public static TheoryData<string, string> Corpus() => new()
    {
        { "1", "1" },
        { "1", "1.0" },
        { "1", "2" },
        { "null", "null" },
        { "null", "{}" },
        { "true", "false" },
        { "\"A\"", "\"\\u0041\"" },
        { "\"A\"", "\"a\"" },
        { """{"a":1,"b":2}""", """{"b":2,"a":1}""" },
        { """{"a":1}""", """{"a":1,"b":null}""" },
        { """{"a":null}""", "{}" },
        { """{"a":1,"a":2}""", """{"a":2}""" },
        { """{"a":2,"a":1}""", """{"a":2}""" },
        { "[1,2]", "[2,1]" },
        { "[1,2]", "[1,2]" },
        { """{"items":[{"id":1},{"id":2}]}""", """{"items":[{"id":2},{"id":1}]}""" },
        { """{"items":[{"id":1,"q":1}]}""", """{"items":[{"id":1,"q":2}]}""" },
        { """{"items":[{"id":1}]}""", """{"items":[{"id":1},{"id":2}]}""" },
        { """{"items":[{"id":1},{"id":1}]}""", """{"items":[{"id":1},{"id":1}]}""" },
        { """{"items":[{"id":"1"},{"id":1}]}""", """{"items":[{"id":1},{"id":"1"}]}""" },
        { """{"items":[{"id":1,"subs":[{"k":"a"},{"k":"b"}]}]}""", """{"items":[{"id":1,"subs":[{"k":"b"},{"k":"a"}]}]}""" },
        { """{"items":[{"id":1,"subs":[{"k":"a","v":1}]}]}""", """{"items":[{"id":1,"subs":[{"k":"a","v":2}]}]}""" },
        { """{"items":[1,2]}""", """{"items":[2,1]}""" },
        { """{"x":{"y":[{"z":1.0}]}}""", """{ "x" : { "y" : [ { "z" : 1 } ] } }""" },
    };

    [Theory]
    [MemberData(nameof(Corpus))]
    public void AreSame_matches_empty_compare_with_and_without_options(string before, string after)
    {
        var b = DiffHelper.Utf8(before);
        var a = DiffHelper.Utf8(after);
        foreach (var options in new[] { null, AuditDiffOptions.None, Keyed })
        {
            Assert.Equal(AuditDiff.CompareUtf8(b, a, options).Count == 0, AuditDiff.AreSameUtf8(b, a, options));
            Assert.Equal(AuditDiff.CompareUtf8(a, b, options).Count == 0, AuditDiff.AreSameUtf8(a, b, options));
        }
    }

    [Fact]
    public void Snapshot_overloads_match_utf8_overloads()
    {
        var before = AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes("""{"items":[{"id":1},{"id":2}]}"""));
        var after = AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes("""{"items":[{"id":2},{"id":1}]}"""));

        Assert.True(AuditDiff.AreSame(before, after, Keyed));
        Assert.Empty(AuditDiff.Compare(before, after, Keyed));
        Assert.False(AuditDiff.AreSame(before, after));
        Assert.Single(AuditDiff.Compare(before, after));
    }

    [Fact]
    public void Absent_slots()
    {
        var snapshot = AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes("null"));

        Assert.True(AuditDiff.AreSame(null, null));
        Assert.False(AuditDiff.AreSame(null, snapshot));
        Assert.False(AuditDiff.AreSame(snapshot, null));
    }

    [Theory]
    [InlineData("""{"a":1,"b":{"c":[1,{"d":2,"e":3}]}}""", """{"b":{"c":[1,{"e":3,"d":2}]},"a":1}""")]
    [InlineData("""{"a":1,"b":[1,2]}""", " {\n\t\"a\" : 1 ,\r\n \"b\" : [ 1 , 2 ] }\n")]
    [InlineData("""{"name":"Zoë","s":"a/b"}""", """{"\u006eame":"Zo\u00eb","s":"a\/b"}""")]
    public void Member_order_whitespace_and_escape_form_are_same(string before, string after) =>
        Assert.True(AuditDiff.AreSameUtf8(DiffHelper.Utf8(before), DiffHelper.Utf8(after)));

    [Fact]
    public void Stops_at_first_difference_without_building_changes()
    {
        var before = Members(2000, 1);
        var after = Members(2000, 2);
        Assert.Equal(2000, AuditDiff.CompareUtf8(before, after).Count);

        for (var i = 0; i < 3; i++)
        {
            AuditDiff.AreSameUtf8(before, after);
            AuditDiff.CompareUtf8(before, after);
        }

        var start = GC.GetAllocatedBytesForCurrentThread();
        var same = AuditDiff.AreSameUtf8(before, after);
        var sameBytes = GC.GetAllocatedBytesForCurrentThread() - start;

        start = GC.GetAllocatedBytesForCurrentThread();
        AuditDiff.CompareUtf8(before, after);
        var compareBytes = GC.GetAllocatedBytesForCurrentThread() - start;

        Assert.False(same);
        Assert.True(sameBytes <= 1024, $"AreSame allocated {sameBytes} bytes.");
        Assert.True(compareBytes > 100 * 1024, $"Compare allocated {compareBytes} bytes.");
    }

    private static ReadOnlyMemory<byte>? Members(int count, int value)
    {
        var builder = new StringBuilder("{");
        for (var i = 0; i < count; i++)
        {
            builder.Append(i == 0 ? "" : ",").Append("\"m").Append(i).Append("\":").Append(value);
        }

        return DiffHelper.Utf8(builder.Append('}').ToString());
    }
}
