using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditSubjectTests
{
    private const string LoneHigh = "ab\uD800cd";

    [Fact]
    public void Ctor_keeps_values_as_given()
    {
        var subject = new AuditSubject(" Order ", " 42 ");

        Assert.Equal(" Order ", subject.Type);
        Assert.Equal(" 42 ", subject.Id);
    }

    [Theory]
    [InlineData("type")]
    [InlineData("id")]
    public void Null_value_throws_naming_parameter(string param) =>
        Assert.Throws<ArgumentNullException>(param, () => Create(param, null!));

    [Theory]
    [InlineData("type")]
    [InlineData("id")]
    public void Empty_value_throws_naming_parameter(string param)
    {
        var ex = Assert.Throws<ArgumentException>(param, () => Create(param, ""));
        Assert.IsType<ArgumentException>(ex);
    }

    [Theory]
    [InlineData("type")]
    [InlineData("id")]
    public void Lone_surrogate_throws_without_value_in_message(string param)
    {
        var ex = Assert.Throws<ArgumentException>(param, () => Create(param, LoneHigh));

        Assert.Contains(param, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ab", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\uD800", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Paired_surrogate_is_accepted() =>
        Assert.Equal("😀", new AuditSubject("😀", "1").Type);

    [Fact]
    public void Equality_is_ordinal()
    {
        Assert.Equal(new AuditSubject("order", "1"), new AuditSubject("order", "1"));
        Assert.True(new AuditSubject("order", "1") == new AuditSubject("order", "1"));
        Assert.True(new AuditSubject("order", "1") != new AuditSubject("Order", "1"));
        Assert.Equal(new AuditSubject("order", "1").GetHashCode(), new AuditSubject("order", "1").GetHashCode());
    }

    private static AuditSubject Create(string param, string value) =>
        param == "type" ? new AuditSubject(value, "1") : new AuditSubject("order", value);
}
