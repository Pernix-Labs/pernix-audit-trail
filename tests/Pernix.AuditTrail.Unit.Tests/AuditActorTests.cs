using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditActorTests
{
    [Fact]
    public void Optional_values_default_to_null()
    {
        var actor = new AuditActor("u-1");

        Assert.Equal("u-1", actor.Id);
        Assert.Null(actor.Type);
        Assert.Null(actor.OnBehalfOf);
    }

    [Fact]
    public void Optional_empty_values_are_kept()
    {
        var actor = new AuditActor("u-1", "", "");

        Assert.Equal("", actor.Type);
        Assert.Equal("", actor.OnBehalfOf);
    }

    [Fact]
    public void Values_are_opaque()
    {
        var actor = new AuditActor(" U-1 ", " User ", " Admin ");

        Assert.Equal(" U-1 ", actor.Id);
        Assert.Equal(" User ", actor.Type);
        Assert.Equal(" Admin ", actor.OnBehalfOf);
    }

    [Fact]
    public void Null_id_throws_naming_parameter() =>
        Assert.Throws<ArgumentNullException>("id", () => new AuditActor(null!));

    [Fact]
    public void Empty_id_throws_naming_parameter()
    {
        var ex = Assert.Throws<ArgumentException>("id", () => new AuditActor(""));
        Assert.IsType<ArgumentException>(ex);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("type")]
    [InlineData("onBehalfOf")]
    public void Lone_surrogate_throws_without_value_in_message(string param)
    {
        const string value = "xy\uDC00z";
        var ex = Assert.Throws<ArgumentException>(
            param,
            () => param switch
            {
                "id" => new AuditActor(value),
                "type" => new AuditActor("u-1", value),
                _ => new AuditActor("u-1", null, value),
            });

        Assert.Contains(param, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("xy", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\uDC00", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Equality_is_ordinal_over_all_values()
    {
        Assert.Equal(new AuditActor("u", "t", "o"), new AuditActor("u", "t", "o"));
        Assert.True(new AuditActor("u", "t") != new AuditActor("u", "T"));
        Assert.True(new AuditActor("u", null, "o") != new AuditActor("u"));
        Assert.Equal(new AuditActor("u", "t").GetHashCode(), new AuditActor("u", "t").GetHashCode());
    }
}
