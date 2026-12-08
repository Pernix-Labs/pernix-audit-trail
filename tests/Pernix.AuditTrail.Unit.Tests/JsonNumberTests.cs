using System.Text;
using Pernix.AuditTrail.Diff;
using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class JsonNumberTests
{
    private const string HugeExponent = "1e1234567890123456789";

    [Theory]
    [InlineData("1", "1")]
    [InlineData("1", "1.0")]
    [InlineData("1", "1e0")]
    [InlineData("1", "10e-1")]
    [InlineData("1", "0.1e1")]
    [InlineData("1.0", "0.1e1")]
    [InlineData("-0", "0")]
    [InlineData("0.000", "-0e5")]
    [InlineData("100", "1e2")]
    [InlineData("100", "1E+2")]
    [InlineData("0.01", "1e-2")]
    [InlineData("-1.50", "-15e-1")]
    [InlineData("123.456", "123456e-3")]
    [InlineData("1e007", "1e7")]
    [InlineData(HugeExponent, HugeExponent)]
    public void Equal_numbers(string a, string b)
    {
        Assert.True(JsonNumber.Equals(Utf8(a), Utf8(b)));
        Assert.True(JsonNumber.Equals(Utf8(b), Utf8(a)));
    }

    [Theory]
    [InlineData("1", "-1")]
    [InlineData("1", "1.0000001")]
    [InlineData("1", "10")]
    [InlineData("1", "0")]
    [InlineData("12", "21")]
    [InlineData("1.2", "12")]
    [InlineData("101", "11")]
    [InlineData(HugeExponent, "1e1234567890123456788")]
    [InlineData(HugeExponent, "10e1234567890123456788")]
    public void Unequal_numbers(string a, string b)
    {
        Assert.False(JsonNumber.Equals(Utf8(a), Utf8(b)));
        Assert.False(JsonNumber.Equals(Utf8(b), Utf8(a)));
    }

    [Theory]
    [InlineData("1", "1")]
    [InlineData("1.0", "1")]
    [InlineData("1.50", "1.5")]
    [InlineData("1e2", "100")]
    [InlineData("1e-2", "0.01")]
    [InlineData("-0", "0")]
    [InlineData("-0.0e10", "0")]
    [InlineData("0", "0")]
    [InlineData("-12.340", "-12.34")]
    [InlineData("0012.5", "12.5")]
    [InlineData("12345e-2", "123.45")]
    [InlineData("1.5e1", "15")]
    [InlineData("-0.5", "-0.5")]
    [InlineData("1e39", "1000000000000000000000000000000000000000")]
    [InlineData("1e40", "1E+40")]
    [InlineData("-1e39", "-1E+39")]
    [InlineData("1.25e-36", "0.00000000000000000000000000000000000125")]
    [InlineData("1.25e-37", "1.25E-37")]
    [InlineData("123456789012345678901234567890123456789012", "1.23456789012345678901234567890123456789012E+41")]
    [InlineData(HugeExponent, HugeExponent)]
    public void Canonical_text(string input, string expected)
    {
        var number = Utf8(input);
        var destination = new byte[JsonNumber.MaxCanonicalLength(number.Length)];

        var written = JsonNumber.WriteCanonical(number, destination);

        Assert.Equal(expected, Encoding.UTF8.GetString(destination, 0, written));
    }

    [Fact]
    public void Canonical_text_rejects_small_destination() =>
        Assert.Throws<ArgumentException>("destination", () => JsonNumber.WriteCanonical("1e2"u8, new byte[2]));

    [Fact]
    public void Equals_does_not_allocate()
    {
        var pairs = new[]
        {
            (Utf8("1"), Utf8("1.0")),
            (Utf8("10e-1"), Utf8("0.1e1")),
            (Utf8("-0"), Utf8("0")),
            (Utf8("1"), Utf8("1.0000001")),
            (Utf8(HugeExponent), Utf8(HugeExponent)),
        };

        var result = Run(pairs);
        var before = GC.GetAllocatedBytesForCurrentThread();
        result ^= Run(pairs);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.False(result);

        static bool Run((byte[] A, byte[] B)[] pairs)
        {
            var any = false;
            foreach (var (a, b) in pairs)
            {
                any ^= JsonNumber.Equals(a, b);
            }

            return any;
        }
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
