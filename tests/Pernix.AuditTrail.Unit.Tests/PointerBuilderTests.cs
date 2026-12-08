using System.Text;
using Pernix.AuditTrail.Diff;
using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class PointerBuilderTests
{
    [Theory]
    [InlineData("a/b", "/a~1b")]
    [InlineData("m~n", "/m~0n")]
    [InlineData("~1", "/~01")]
    [InlineData("~/", "/~0~1")]
    [InlineData("plain", "/plain")]
    [InlineData("", "/")]
    public void Escapes_single_segment(string segment, string expected)
    {
        Assert.Equal(expected, Build((segment, false)));
    }

    [Fact]
    public void Root_is_empty_string()
    {
        var builder = new PointerBuilder();
        try
        {
            Assert.Same(string.Empty, builder.ToPath());
            Assert.Equal(0, builder.SegmentCount);
            Assert.Equal(0UL, builder.KeyedSegmentMask);
        }
        finally
        {
            builder.Dispose();
        }
    }

    [Fact]
    public void Joins_segments()
    {
        Assert.Equal("/items/42/name", Build(("items", false), ("42", true), ("name", false)));
    }

    [Theory]
    [InlineData("héllo")]
    [InlineData("日本語")]
    [InlineData("emoji😀/x")]
    public void Non_ascii_token_round_trips(string segment)
    {
        var path = Build((segment, false));

        Assert.Equal("/" + segment.Replace("~", "~0").Replace("/", "~1"), path);
        Assert.Equal(segment, path[1..].Replace("~1", "/").Replace("~0", "~"));
    }

    [Fact]
    public void Mask_sets_bit_per_keyed_segment()
    {
        var builder = new PointerBuilder();
        try
        {
            builder.Append("a"u8, keyed: false);
            builder.Append("1"u8, keyed: true);
            builder.Append("b"u8, keyed: false);
            builder.Append("2"u8, keyed: true);

            Assert.Equal(4, builder.SegmentCount);
            Assert.Equal(0b1010UL, builder.KeyedSegmentMask);
        }
        finally
        {
            builder.Dispose();
        }
    }

    [Fact]
    public void Sixty_four_segments_fill_mask_then_throw()
    {
        var builder = new PointerBuilder();
        try
        {
            for (var i = 0; i < PointerBuilder.MaxSegments; i++)
            {
                builder.Append("k"u8, keyed: true);
            }

            Assert.Equal(64, builder.SegmentCount);
            Assert.Equal(ulong.MaxValue, builder.KeyedSegmentMask);
            Assert.Equal(64 * 2, builder.ToPath().Length);

            var threw = false;
            try
            {
                builder.Append("k"u8, keyed: false);
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }

            Assert.True(threw);
        }
        finally
        {
            builder.Dispose();
        }
    }

    [Fact]
    public void Grows_past_initial_buffer()
    {
        var segment = new string('/', 1000);

        Assert.Equal("/" + string.Concat(Enumerable.Repeat("~1", 1000)) + "/x", Build((segment, false), ("x", false)));
    }

    [Fact]
    public void Reset_clears_state()
    {
        var builder = new PointerBuilder();
        try
        {
            builder.Append("a"u8, keyed: true);
            builder.Reset();
            builder.Append("b"u8, keyed: false);

            Assert.Equal("/b", builder.ToPath());
            Assert.Equal(1, builder.SegmentCount);
            Assert.Equal(0UL, builder.KeyedSegmentMask);
        }
        finally
        {
            builder.Dispose();
        }
    }

    private static string Build(params (string Segment, bool Keyed)[] segments)
    {
        var builder = new PointerBuilder();
        try
        {
            foreach (var (segment, keyed) in segments)
            {
                builder.Append(Encoding.UTF8.GetBytes(segment), keyed);
            }

            return builder.ToPath();
        }
        finally
        {
            builder.Dispose();
        }
    }
}
