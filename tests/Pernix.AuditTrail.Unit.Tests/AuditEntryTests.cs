using System.Diagnostics;
using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditEntryTests
{
    private const string Secret = "s3cr3t";
    private static readonly AuditSubject Subject = new("order", "42");
    private static readonly AuditActor Actor = new("u-1", "user", "admin-7");

    [Fact]
    public void Ctor_carries_every_field()
    {
        var before = AuditSnapshot.FromUtf8("{\"a\":1}"u8.ToArray());
        var after = AuditSnapshot.FromUtf8("{\"a\":2}"u8.ToArray());

        var entry = new AuditEntry(
            Subject, "order.shipped", Actor, 3, before, after, "tenant-1", "corr-1", "api", "desc", "note");

        Assert.Equal(Subject, entry.Subject);
        Assert.Equal("order", entry.Subject.Type);
        Assert.Equal("42", entry.Subject.Id);
        Assert.Equal("order.shipped", entry.Action);
        Assert.Equal("u-1", entry.Actor.Id);
        Assert.Equal("user", entry.Actor.Type);
        Assert.Equal("admin-7", entry.Actor.OnBehalfOf);
        Assert.Equal(3, entry.StateSchema);
        Assert.Same(before, entry.Before);
        Assert.Same(after, entry.After);
        Assert.Equal("tenant-1", entry.Scope);
        Assert.Equal("corr-1", entry.CorrelationId);
        Assert.Equal("api", entry.Source);
        Assert.Equal("desc", entry.Description);
        Assert.Equal("note", entry.Comment);
    }

    [Fact]
    public void Entry_has_no_created_at_member() =>
        Assert.DoesNotContain(
            typeof(AuditEntry).GetProperties(),
            p => p.Name.Contains("Created", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Null_action_throws_naming_parameter() =>
        Assert.Throws<ArgumentNullException>("action", () => new AuditEntry(Subject, null!, Actor, 1));

    [Fact]
    public void Empty_action_throws_naming_parameter()
    {
        var ex = Assert.Throws<ArgumentException>("action", () => new AuditEntry(Subject, "", Actor, 1));
        Assert.IsType<ArgumentException>(ex);
    }

    [Fact]
    public void Default_subject_throws()
    {
        var ex = Assert.Throws<ArgumentException>("subject", () => new AuditEntry(default, "a", Actor, 1));
        Assert.StartsWith("Subject is default.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_actor_throws()
    {
        var ex = Assert.Throws<ArgumentException>("actor", () => new AuditEntry(Subject, "a", default, 1));
        Assert.StartsWith("Actor is default.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_subject_is_checked_before_default_actor() =>
        Assert.Throws<ArgumentException>("subject", () => new AuditEntry(default, null!, default, 0));

    [Fact]
    public void Omitted_optional_fields_are_null()
    {
        var entry = new AuditEntry(Subject, "a", new AuditActor("u-1"), 1);

        Assert.Null(entry.Actor.Type);
        Assert.Null(entry.Actor.OnBehalfOf);
        Assert.Null(entry.Scope);
        Assert.Null(entry.CorrelationId);
        Assert.Null(entry.Source);
        Assert.Null(entry.Description);
        Assert.Null(entry.Comment);
    }

    [Theory]
    [InlineData("action")]
    [InlineData("scope")]
    [InlineData("correlationId")]
    [InlineData("source")]
    [InlineData("description")]
    [InlineData("comment")]
    public void Lone_surrogate_throws_naming_parameter_without_value(string param)
    {
        var value = Secret + "\uD800";
        var ex = Assert.Throws<ArgumentException>(param, () => param switch
        {
            "action" => new AuditEntry(Subject, value, Actor, 1),
            "scope" => new AuditEntry(Subject, "a", Actor, 1, scope: value),
            "correlationId" => new AuditEntry(Subject, "a", Actor, 1, correlationId: value),
            "source" => new AuditEntry(Subject, "a", Actor, 1, source: value),
            "description" => new AuditEntry(Subject, "a", Actor, 1, description: value),
            _ => new AuditEntry(Subject, "a", Actor, 1, comment: value),
        });

        Assert.Contains(param, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Action_message_names_parameter(string? action)
    {
        var ex = Assert.ThrowsAny<ArgumentException>(() => new AuditEntry(Subject, action!, Actor, 1));
        Assert.Contains("action", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_fields_are_opaque()
    {
        var entry = new AuditEntry(
            new AuditSubject(" ORDER ", " 42 "), " Order.Shipped ", new AuditActor(" U ", " T ", " O "), 1,
            scope: " S ", correlationId: " not-a-guid ", source: " SRC ");

        Assert.Equal(" ORDER ", entry.Subject.Type);
        Assert.Equal(" 42 ", entry.Subject.Id);
        Assert.Equal(" Order.Shipped ", entry.Action);
        Assert.Equal(" U ", entry.Actor.Id);
        Assert.Equal(" S ", entry.Scope);
        Assert.Equal(" not-a-guid ", entry.CorrelationId);
        Assert.Equal(" SRC ", entry.Source);
    }

    [Fact]
    public void Long_text_has_no_length_limit()
    {
        var longText = new string('x', 100_000);
        Assert.Equal(longText, new AuditEntry(Subject, longText, Actor, 1).Action);
    }

    [Fact]
    public void Omitted_correlation_id_stays_null_with_activity_started()
    {
        using var activity = new Activity("audit-test").Start();
        Assert.NotNull(Activity.Current);

        var entry = new AuditEntry(Subject, "a", Actor, 1);

        Assert.Null(entry.CorrelationId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void State_schema_below_one_throws_without_value_in_message(int stateSchema)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            "stateSchema", () => new AuditEntry(Subject, "a", Actor, stateSchema));

        Assert.Null(ex.ActualValue);
        Assert.Contains("stateSchema", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Actual value", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void State_schema_one_is_accepted() =>
        Assert.Equal(1, new AuditEntry(Subject, "a", Actor, 1).StateSchema);

    [Fact]
    public void Entry_exposes_no_mutating_member()
    {
        foreach (var property in typeof(AuditEntry).GetProperties())
        {
            Assert.Null(property.SetMethod);
        }

        Assert.All(
            typeof(AuditEntry).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic),
            f => Assert.True(f.IsInitOnly, f.Name));
    }

    [Fact]
    public void Both_snapshots_absent_is_accepted()
    {
        var entry = new AuditEntry(Subject, "user.login", Actor, 1);

        Assert.Null(entry.Before);
        Assert.Null(entry.After);
    }
}
