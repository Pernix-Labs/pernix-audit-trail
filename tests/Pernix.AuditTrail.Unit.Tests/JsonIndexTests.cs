using System.Text;
using Pernix.AuditTrail.Diff;
using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class JsonIndexTests
{
    private static string Text(ReadOnlyMemory<byte> bytes) => Encoding.UTF8.GetString(bytes.Span);

    private static JsonIndex Build(string json) => JsonIndex.Build(Encoding.UTF8.GetBytes(json), "json");

    [Fact]
    public void Ranges_slice_exact_raw_text()
    {
        var index = Build(""" { "o" : { "x" : [ 1 , "s\n" ] } , "n" : -1.5e3 , "t":true,"f":false,"z":null } """);
        try
        {
            Assert.Equal(""" { "o" : { "x" : [ 1 , "s\n" ] } , "n" : -1.5e3 , "t":true,"f":false,"z":null } """.Trim(), Text(index.Raw(JsonIndex.Root)));
            var members = index.Members(JsonIndex.Root);
            Assert.Equal(["f", "n", "o", "t", "z"], members.ToArray().Select(m => Encoding.UTF8.GetString(index.MemberName(m))));
            Assert.Equal("false", Text(index.Raw(members[0])));
            Assert.Equal("-1.5e3", Text(index.Raw(members[1])));
            Assert.Equal("""{ "x" : [ 1 , "s\n" ] }""", Text(index.Raw(members[2])));
            Assert.Equal("true", Text(index.Raw(members[3])));
            Assert.Equal("null", Text(index.Raw(members[4])));

            var array = index.Members(members[2])[0];
            Assert.Equal(JsonIndex.NodeKind.Array, index.Kind(array));
            Assert.Equal("""[ 1 , "s\n" ]""", Text(index.Raw(array)));
            var elements = index.Elements(array);
            Assert.Equal("1", Text(index.Raw(elements[0])));
            Assert.Equal("\"s\\n\"", Text(index.Raw(elements[1])));
            Assert.True(index.IsEscaped(elements[1]));
            Assert.False(index.IsEscaped(elements[0]));
        }
        finally
        {
            index.Dispose();
        }
    }

    [Fact]
    public void Array_elements_keep_document_order()
    {
        var index = Build("[3,1,2,[],{}]");
        try
        {
            Assert.Equal(["3", "1", "2", "[]", "{}"], index.Elements(JsonIndex.Root).ToArray().Select(e => Text(index.Raw(e))));
        }
        finally
        {
            index.Dispose();
        }
    }

    [Fact]
    public void Duplicate_names_are_adjacent_with_ascending_node_index()
    {
        var index = Build("""{"b":1,"a":2,"b":3,"a":{"c":4}}""");
        try
        {
            var members = index.Members(JsonIndex.Root).ToArray();
            Assert.Equal(["a", "a", "b", "b"], members.Select(m => Encoding.UTF8.GetString(index.MemberName(m))));
            Assert.True(members[0] < members[1]);
            Assert.True(members[2] < members[3]);
            Assert.Equal("""{"c":4}""", Text(index.Raw(members[1])));
            Assert.Equal("3", Text(index.Raw(members[3])));
        }
        finally
        {
            index.Dispose();
        }
    }

    [Fact]
    public void Escaped_names_sort_by_unescaped_bytes()
    {
        var index = Build("""{"ac":1,"a\u0062":2,"aa":3}""");
        try
        {
            var members = index.Members(JsonIndex.Root).ToArray();
            Assert.Equal(["aa", "ab", "ac"], members.Select(m => Encoding.UTF8.GetString(index.MemberName(m))));
            Assert.Equal("2", Text(index.Raw(members[1])));
        }
        finally
        {
            index.Dispose();
        }
    }

    [Fact]
    public void Escaped_and_unescaped_duplicate_names_are_adjacent()
    {
        var index = Build("""{"ab":1,"b":2,"a\u0062":3,"aa":4}""");
        try
        {
            var members = index.Members(JsonIndex.Root).ToArray();
            Assert.Equal(["aa", "ab", "ab", "b"], members.Select(m => Encoding.UTF8.GetString(index.MemberName(m))));
            Assert.True(members[1] < members[2]);
            Assert.Equal("1", Text(index.Raw(members[1])));
            Assert.Equal("3", Text(index.Raw(members[2])));
        }
        finally
        {
            index.Dispose();
        }
    }

    [Fact]
    public void Lone_surrogate_escaped_name_throws_argument_exception()
    {
        var ex = Assert.Throws<ArgumentException>("json", () => Build("""{"a":1,"\ud800":2}"""));
        Assert.Null(ex.InnerException);
        Assert.Contains("at byte 7.", ex.Message);
    }

    [Fact]
    public void Large_object_members_are_sorted()
    {
        var names = Enumerable.Range(0, 200).Select(i => $"k{(i * 37) % 200:D3}").Append("k100").ToArray();
        var index = Build("{" + string.Join(",", names.Select((n, i) => $"\"{n}\":{i}")) + "}");
        try
        {
            var members = index.Members(JsonIndex.Root).ToArray();
            var sorted = members.Select(m => Encoding.UTF8.GetString(index.MemberName(m))).ToArray();
            Assert.Equal(names.Order(StringComparer.Ordinal), sorted);
            var dup = Array.IndexOf(sorted, "k100");
            Assert.True(members[dup] < members[dup + 1]);
        }
        finally
        {
            index.Dispose();
        }
    }

    [Fact]
    public void Depth_64_is_accepted()
    {
        var index = Build(new string('[', 64) + new string(']', 64));
        Assert.Equal(64, index.NodeCount);
        index.Dispose();
    }

    [Fact]
    public void Depth_65_throws_argument_exception()
    {
        var ex = Assert.Throws<ArgumentException>("json", () => Build(new string('[', 65) + new string(']', 65)));
        Assert.Null(ex.InnerException);
        Assert.Contains("at byte 64.", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[1,]")]
    [InlineData("1 2")]
    public void Malformed_json_throws_argument_exception(string json)
    {
        var ex = Assert.Throws<ArgumentException>("json", () => Build(json));
        Assert.Null(ex.InnerException);
        Assert.Contains("not well-formed JSON at byte", ex.Message);
    }

    [Fact]
    public void Invalid_utf8_throws_argument_exception()
    {
        var ex = Assert.Throws<ArgumentException>(
            "json", () => JsonIndex.Build(new byte[] { (byte)'"', 0xFF, (byte)'"' }, "json"));
        Assert.Contains("not valid UTF-8 at byte 1.", ex.Message);
    }

    [Fact]
    public void Rebuild_after_dispose_allocates_nothing_after_warm_up()
    {
        var sb = new StringBuilder("[");
        for (var i = 0; i < 2000; i++)
        {
            sb.Append(i == 0 ? "" : ",").Append("{\"k\\u0065y").Append(i % 7).Append("\":").Append(i).Append(",\"b\":\"x\"}");
        }

        var bytes = Encoding.UTF8.GetBytes(sb.Append(']').ToString());
        ReadOnlyMemory<byte> input = bytes;

        for (var i = 0; i < 3; i++)
        {
            JsonIndex.Build(input, "json").Dispose();
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        JsonIndex.Build(input, "json").Dispose();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated <= 256, $"Allocated {allocated} bytes.");
    }
}
