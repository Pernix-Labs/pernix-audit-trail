using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditDiffAbsentTests
{
    [Fact]
    public void Absent_before_is_one_added_at_root_with_whole_document()
    {
        var after = AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes("""{"a":1}"""));

        var change = Assert.Single(AuditDiff.Compare(null, after));

        Assert.Equal(AuditChangeKind.Added, change.Kind);
        Assert.Equal(string.Empty, change.Path);
        Assert.Null(change.Before);
        Assert.Equal("""{"a":1}""", DiffHelper.Text(change.After));
        Assert.Equal(0, change.SegmentCount);
        Assert.False(AuditDiff.AreSame(null, after));
    }

    [Fact]
    public void Absent_after_is_one_removed_at_root_with_whole_document()
    {
        var bytes = Encoding.UTF8.GetBytes("null");

        var change = Assert.Single(AuditDiff.CompareUtf8(bytes, null));

        Assert.Equal(AuditChangeKind.Removed, change.Kind);
        Assert.Equal(string.Empty, change.Path);
        Assert.Null(change.After);
        Assert.True(MemoryMarshal.TryGetArray(change.Before!.Value, out var segment));
        Assert.Same(bytes, segment.Array);
        Assert.False(AuditDiff.AreSameUtf8(bytes, null));
    }

    [Fact]
    public void Both_absent_is_no_change()
    {
        Assert.Empty(AuditDiff.Compare(null, null));
        Assert.Empty(AuditDiff.CompareUtf8(null, null));
        Assert.True(AuditDiff.AreSame(null, null));
        Assert.True(AuditDiff.AreSameUtf8(null, null));
    }

    public static TheoryData<string, long> Malformed() => new()
    {
        { """{"secret":}""", 10 },
        { "", 0 },
        { """{"secret":1} 2""", 13 },
        { new string('[', 65) + new string(']', 65), 64 },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void Malformed_before_throws_with_offset_and_without_content(string json, long offset)
    {
        AssertRejected("before", offset, () => AuditDiff.CompareUtf8(DiffHelper.Utf8(json), DiffHelper.Utf8("1")));
        AssertRejected("before", offset, () => AuditDiff.CompareUtf8(DiffHelper.Utf8(json), null));
        AssertRejected("before", offset, () => AuditDiff.AreSameUtf8(DiffHelper.Utf8(json), DiffHelper.Utf8("1")));
    }

    [Theory]
    [MemberData(nameof(Malformed))]
    public void Malformed_after_throws_with_offset_and_without_content(string json, long offset)
    {
        AssertRejected("after", offset, () => AuditDiff.CompareUtf8(DiffHelper.Utf8("1"), DiffHelper.Utf8(json)));
        AssertRejected("after", offset, () => AuditDiff.CompareUtf8(null, DiffHelper.Utf8(json)));
        AssertRejected("after", offset, () => AuditDiff.AreSameUtf8(DiffHelper.Utf8("1"), DiffHelper.Utf8(json)));
    }

    public static TheoryData<string, long> IdenticalMalformed() => new()
    {
        { "{secret", 1 },
        { new string('[', 70) + new string(']', 70), 64 },
    };

    [Theory]
    [MemberData(nameof(IdenticalMalformed))]
    public void Identical_malformed_sides_throw_on_before(string json, long offset)
    {
        AssertRejected("before", offset, () => AuditDiff.CompareUtf8(DiffHelper.Utf8(json), DiffHelper.Utf8(json)));
        AssertRejected("before", offset, () => AuditDiff.AreSameUtf8(DiffHelper.Utf8(json), DiffHelper.Utf8(json)));
    }

    [Fact]
    public void Invalid_utf8_throws_with_offset()
    {
        var bytes = new byte[] { (byte)'"', 0xC3, 0x28, (byte)'"' };

        AssertRejected("after", 1, () => AuditDiff.CompareUtf8(DiffHelper.Utf8("1"), bytes));
    }

    public static TheoryData<string, long> LoneSurrogates() => new()
    {
        { """{"secret\ud800":1}""", 1 },
        { """{"secret\udc00":1}""", 1 },
        { """{"secret\ud800\u0041":1}""", 1 },
        { """{"k":"secret\ud800"}""", 5 },
        { """{"k":"secret\udc00"}""", 5 },
        { """{"k":"secret\ud800\u0041"}""", 5 },
    };

    [Theory]
    [MemberData(nameof(LoneSurrogates))]
    public void Escaped_lone_surrogate_is_rejected_on_either_side(string json, long offset)
    {
        AssertSurrogate("before", offset, () => AuditDiff.CompareUtf8(DiffHelper.Utf8(json), DiffHelper.Utf8("{}")));
        AssertSurrogate("after", offset, () => AuditDiff.CompareUtf8(DiffHelper.Utf8("{}"), DiffHelper.Utf8(json)));
        AssertSurrogate("after", offset, () => AuditDiff.CompareUtf8(null, DiffHelper.Utf8(json)));
        AssertSurrogate("before", offset, () => AuditDiff.AreSameUtf8(DiffHelper.Utf8(json), DiffHelper.Utf8("{}")));
    }

    [Fact]
    public void Escaped_surrogate_pair_is_accepted() =>
        Assert.Empty(DiffHelper.Diff("""{"\ud83d\ude00":"\ud83d\ude00"}""", """{"😀":"😀"}"""));

    private static void AssertSurrogate(string param, long offset, Action action)
    {
        var ex = AssertRejected(param, offset, action);
        Assert.StartsWith("Snapshot contains an escaped lone surrogate at byte", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ud8", ex.Message, StringComparison.Ordinal);
    }

    private static ArgumentException AssertRejected(string param, long offset, Action action)
    {
        var ex = Assert.Throws<ArgumentException>(param, action);
        Assert.Contains($"at byte {offset}.", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
        Assert.Null(ex.InnerException);
        return ex;
    }
}
