using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditTimeWindowTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void To_before_from_throws_naming_to() =>
        Assert.Throws<ArgumentException>("to", () => new AuditTimeWindow(Start, Start.AddTicks(-1)));

    [Fact]
    public void To_equal_to_from_throws_naming_to() =>
        Assert.Throws<ArgumentException>("to", () => new AuditTimeWindow(Start, Start));

    [Fact]
    public void To_equal_instant_in_other_offset_throws_naming_to() =>
        Assert.Throws<ArgumentException>("to", () => new AuditTimeWindow(Start, Start.ToOffset(TimeSpan.FromHours(2))));

    [Fact]
    public void Bounds_keep_offsets_as_given()
    {
        var from = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.FromHours(2));
        var to = new DateTimeOffset(2026, 12, 8, 6, 0, 0, TimeSpan.FromHours(-5));

        var window = new AuditTimeWindow(from, to);

        Assert.Equal(TimeSpan.FromHours(2), window.From.Offset);
        Assert.Equal(TimeSpan.FromHours(-5), window.To.Offset);
        Assert.Equal(from.DateTime, window.From.DateTime);
        Assert.Equal(to.DateTime, window.To.DateTime);
    }

    [Fact]
    public void Same_instants_in_different_offsets_are_equal_with_same_hash()
    {
        var utc = new AuditTimeWindow(Start, Start.AddHours(1));
        var shifted = new AuditTimeWindow(Start.ToOffset(TimeSpan.FromHours(3)), Start.AddHours(1).ToOffset(TimeSpan.FromHours(-7)));

        Assert.Equal(utc, shifted);
        Assert.True(utc == shifted);
        Assert.False(utc != shifted);
        Assert.True(utc.Equals((object)shifted));
        Assert.Equal(utc.GetHashCode(), shifted.GetHashCode());
    }

    [Fact]
    public void Different_instants_are_not_equal()
    {
        var window = new AuditTimeWindow(Start, Start.AddHours(1));

        Assert.True(window != new AuditTimeWindow(Start, Start.AddHours(2)));
        Assert.True(window != new AuditTimeWindow(Start.AddTicks(1), Start.AddHours(1)));
        Assert.False(window.Equals((object)Start));
    }

    [Fact]
    public void Default_has_equal_bounds() =>
        Assert.Equal(default(AuditTimeWindow).From, default(AuditTimeWindow).To);
}
