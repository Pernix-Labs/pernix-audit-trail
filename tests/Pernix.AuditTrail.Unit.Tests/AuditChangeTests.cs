using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditChangeTests
{
    [Fact]
    public void Kind_has_no_zero_member()
    {
        Assert.False(Enum.IsDefined(typeof(AuditChangeKind), (byte)0));
        Assert.Equal(1, (byte)AuditChangeKind.Added);
        Assert.Equal(2, (byte)AuditChangeKind.Removed);
        Assert.Equal(3, (byte)AuditChangeKind.Changed);
    }

    [Fact]
    public void Exposes_constructor_values()
    {
        ReadOnlyMemory<byte> before = "1"u8.ToArray();
        ReadOnlyMemory<byte> after = "2"u8.ToArray();
        var change = new AuditChange(AuditChangeKind.Changed, "/a/1", before, after, 2, 0b10);

        Assert.Equal(AuditChangeKind.Changed, change.Kind);
        Assert.Equal("/a/1", change.Path);
        Assert.True(change.Before!.Value.Span.SequenceEqual("1"u8));
        Assert.True(change.After!.Value.Span.SequenceEqual("2"u8));
        Assert.Equal(2, change.SegmentCount);
    }

    [Fact]
    public void Added_and_removed_carry_null_side()
    {
        var added = new AuditChange(AuditChangeKind.Added, "/a", null, "1"u8.ToArray(), 1, 0);
        var removed = new AuditChange(AuditChangeKind.Removed, "/a", "1"u8.ToArray(), null, 1, 0);

        Assert.Null(added.Before);
        Assert.NotNull(added.After);
        Assert.NotNull(removed.Before);
        Assert.Null(removed.After);
    }

    [Fact]
    public void IsKeyedSegment_reads_mask_bits()
    {
        var change = new AuditChange(AuditChangeKind.Changed, "/a/1/b/2", null, null, 4, 0b1010);

        Assert.False(change.IsKeyedSegment(0));
        Assert.True(change.IsKeyedSegment(1));
        Assert.False(change.IsKeyedSegment(2));
        Assert.True(change.IsKeyedSegment(3));
    }

    [Fact]
    public void IsKeyedSegment_reads_bit_63()
    {
        var change = new AuditChange(AuditChangeKind.Changed, "/x", null, null, 64, 1UL << 63);

        Assert.True(change.IsKeyedSegment(63));
        Assert.False(change.IsKeyedSegment(62));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void IsKeyedSegment_rejects_out_of_range(int index)
    {
        var change = new AuditChange(AuditChangeKind.Changed, "/a/b", null, null, 2, 0b11);

        Assert.Throws<ArgumentOutOfRangeException>(() => change.IsKeyedSegment(index));
    }

    [Fact]
    public void Root_change_has_no_segments()
    {
        var change = new AuditChange(AuditChangeKind.Changed, string.Empty, null, null, 0, 0);

        Assert.Equal(0, change.SegmentCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => change.IsKeyedSegment(0));
    }

    [Fact]
    public void Default_is_detectably_invalid()
    {
        Assert.False(Enum.IsDefined(default(AuditChange).Kind));
    }
}
