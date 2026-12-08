using System.Text;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class SubjectIdRangeTests
{
    [Theory]
    [InlineData('/', "0")]
    [InlineData(':', ";")]
    [InlineData('·', "¸")]
    [InlineData('\u2192', "\u2193")]
    [InlineData('\uD7FF', "\uE000")]
    [InlineData('\uFFFF', "\U00010000")]
    public void Next_returns_following_code_point(char c, string expected)
    {
        Assert.Equal(expected, SubjectIdRange.Next(c));
    }

    [Theory]
    [InlineData("order-1", '/', "order-1/", "order-10")]
    [InlineData("tenant:a", ':', "tenant:a:", "tenant:a;")]
    [InlineData("ü", '·', "ü·", "ü¸")]
    [InlineData("\U0001F600", '→', "\U0001F600→", "\U0001F600\u2193")]
    [InlineData("%_\\", '/', "%_\\/", "%_\\0")]
    [InlineData("p", '\uD7FF', "p\uD7FF", "p\uE000")]
    [InlineData("p", '\uFFFF', "p\uFFFF", "p\U00010000")]
    public void For_returns_lower_and_upper(string prefix, char separator, string lower, string upper)
    {
        var (actualLower, actualUpper) = SubjectIdRange.For(prefix, separator);

        Assert.Equal(lower, actualLower);
        Assert.Equal(upper, actualUpper);
    }

    [Theory]
    [InlineData("order-1", '/')]
    [InlineData("tenant:a", ':')]
    [InlineData("ü", '·')]
    [InlineData("\U0001F600", '→')]
    [InlineData("p", '\uD7FF')]
    [InlineData("p", '\uFFFF')]
    [InlineData("p", '\u007F')]
    [InlineData("p", '߿')]
    public void Children_sort_inside_range_in_utf8_order(string prefix, char separator)
    {
        var (lower, upper) = SubjectIdRange.For(prefix, separator);

        foreach (var tail in new[] { "", "x", "\0", "\uFFFF", "\U0010FFFF", "\U0010FFFF\U0010FFFF" })
        {
            var child = prefix + separator + tail;
            Assert.True(Utf8Compare(lower, child) <= 0);
            Assert.True(Utf8Compare(child, upper) < 0);
        }

        Assert.True(Utf8Compare(lower, upper) < 0);
    }

    [Theory]
    [InlineData("order-10")]
    [InlineData("order-1x")]
    [InlineData("order-1.")]
    [InlineData("order-1")]
    [InlineData("order-2/1")]
    public void Non_children_sort_outside_range(string id)
    {
        var (lower, upper) = SubjectIdRange.For("order-1", '/');

        Assert.False(Utf8Compare(lower, id) <= 0 && Utf8Compare(id, upper) < 0);
    }

    private static int Utf8Compare(string a, string b) =>
        Encoding.UTF8.GetBytes(a).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(b));
}
