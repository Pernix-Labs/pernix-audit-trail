using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class QueryHashTests
{
    private const string Table = "audit.audit_log";

    private static readonly AuditTimeWindow Window = new(
        new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero));

    private static readonly AuditSubject Subject = new("order", "order-1");

    [Fact]
    public void Hash_is_stable_across_calls()
    {
        Assert.Equal(AuditCursor.QueryHash(Table, Subject, Window), AuditCursor.QueryHash(Table, Subject, Window));
        Assert.Equal(AuditCursor.QueryHash(Table, "order", Window), AuditCursor.QueryHash(Table, "order", Window));
        Assert.Equal(
            AuditCursor.QueryHash(Table, "order", "order-1", '/', Window),
            AuditCursor.QueryHash(Table, "order", "order-1", '/', Window));
        Assert.Equal(
            AuditCursor.QueryHash(Table, new[] { "a", "b" }, true, Window),
            AuditCursor.QueryHash(Table, new[] { "a", "b" }, true, Window));
    }

    [Fact]
    public void Hash_changes_with_table()
    {
        Assert.NotEqual(AuditCursor.QueryHash(Table, Subject, Window), AuditCursor.QueryHash("audit.other_log", Subject, Window));
        Assert.NotEqual(AuditCursor.QueryHash(Table, "order", Window), AuditCursor.QueryHash("audit.other_log", "order", Window));
        Assert.NotEqual(
            AuditCursor.QueryHash(Table, "order", "order-1", '/', Window),
            AuditCursor.QueryHash("audit.other_log", "order", "order-1", '/', Window));
        Assert.NotEqual(
            AuditCursor.QueryHash(Table, new[] { "a" }, false, Window),
            AuditCursor.QueryHash("audit.other_log", new[] { "a" }, false, Window));
    }

    [Fact]
    public void Hash_changes_with_kind()
    {
        var hashes = new HashSet<ulong>
        {
            AuditCursor.QueryHash(Table, new AuditSubject("order", "order"), Window),
            AuditCursor.QueryHash(Table, "order", Window),
            AuditCursor.QueryHash(Table, "order", "order", '/', Window),
            AuditCursor.QueryHash(Table, new[] { "order" }, false, Window),
        };

        Assert.Equal(4, hashes.Count);
    }

    [Fact]
    public void Hash_changes_with_each_filter_field()
    {
        var subject = AuditCursor.QueryHash(Table, Subject, Window);
        Assert.NotEqual(subject, AuditCursor.QueryHash(Table, new AuditSubject("invoice", "order-1"), Window));
        Assert.NotEqual(subject, AuditCursor.QueryHash(Table, new AuditSubject("order", "order-2"), Window));
        Assert.NotEqual(
            AuditCursor.QueryHash(Table, new AuditSubject("ab", "c"), Window),
            AuditCursor.QueryHash(Table, new AuditSubject("a", "bc"), Window));

        Assert.NotEqual(AuditCursor.QueryHash(Table, "order", Window), AuditCursor.QueryHash(Table, "invoice", Window));

        var prefix = AuditCursor.QueryHash(Table, "order", "order-1", '/', Window);
        Assert.NotEqual(prefix, AuditCursor.QueryHash(Table, "invoice", "order-1", '/', Window));
        Assert.NotEqual(prefix, AuditCursor.QueryHash(Table, "order", "order-2", '/', Window));
        Assert.NotEqual(prefix, AuditCursor.QueryHash(Table, "order", "order-1", ':', Window));

        var scopes = AuditCursor.QueryHash(Table, new[] { "a", "b" }, false, Window);
        Assert.NotEqual(scopes, AuditCursor.QueryHash(Table, new[] { "a", "c" }, false, Window));
        Assert.NotEqual(scopes, AuditCursor.QueryHash(Table, new[] { "a" }, false, Window));
        Assert.NotEqual(scopes, AuditCursor.QueryHash(Table, new[] { "ab" }, false, Window));
        Assert.NotEqual(scopes, AuditCursor.QueryHash(Table, new[] { "a", "b" }, true, Window));
    }

    [Fact]
    public void Hash_changes_with_window_bounds()
    {
        var later = new AuditTimeWindow(Window.From.AddTicks(10), Window.To);
        var longer = new AuditTimeWindow(Window.From, Window.To.AddTicks(10));

        Assert.NotEqual(AuditCursor.QueryHash(Table, Subject, Window), AuditCursor.QueryHash(Table, Subject, later));
        Assert.NotEqual(AuditCursor.QueryHash(Table, Subject, Window), AuditCursor.QueryHash(Table, Subject, longer));
        Assert.NotEqual(AuditCursor.QueryHash(Table, "order", Window), AuditCursor.QueryHash(Table, "order", later));
        Assert.NotEqual(
            AuditCursor.QueryHash(Table, "order", "order-1", '/', Window),
            AuditCursor.QueryHash(Table, "order", "order-1", '/', longer));
        Assert.NotEqual(
            AuditCursor.QueryHash(Table, new[] { "a" }, false, Window),
            AuditCursor.QueryHash(Table, new[] { "a" }, false, later));
    }

    [Fact]
    public void Offset_shifted_window_with_same_instants_gives_same_hash()
    {
        var offset = TimeSpan.FromHours(5.5);
        var shifted = new AuditTimeWindow(Window.From.ToOffset(offset), Window.To.ToOffset(-offset));

        Assert.Equal(AuditCursor.QueryHash(Table, Subject, Window), AuditCursor.QueryHash(Table, Subject, shifted));
        Assert.Equal(AuditCursor.QueryHash(Table, "order", Window), AuditCursor.QueryHash(Table, "order", shifted));
        Assert.Equal(
            AuditCursor.QueryHash(Table, "order", "order-1", '/', Window),
            AuditCursor.QueryHash(Table, "order", "order-1", '/', shifted));
        Assert.Equal(
            AuditCursor.QueryHash(Table, new[] { "a" }, true, Window),
            AuditCursor.QueryHash(Table, new[] { "a" }, true, shifted));
    }

    [Fact]
    public void Reordered_or_duplicated_scopes_give_same_hash_after_normalisation()
    {
        var expected = AuditCursor.QueryHash(Table, FilterText.Scopes(new[] { "a", "b", "c" }), false, Window);

        Assert.Equal(expected, AuditCursor.QueryHash(Table, FilterText.Scopes(new[] { "c", "a", "b" }), false, Window));
        Assert.Equal(expected, AuditCursor.QueryHash(Table, FilterText.Scopes(new[] { "b", "a", "c", "a", "b" }), false, Window));
    }

    [Fact]
    public void Long_filter_text_beyond_stack_buffer_hashes()
    {
        var longId = new string('x', 2000);

        Assert.Equal(
            AuditCursor.QueryHash(Table, new AuditSubject("order", longId), Window),
            AuditCursor.QueryHash(Table, new AuditSubject("order", longId), Window));
        Assert.NotEqual(
            AuditCursor.QueryHash(Table, new AuditSubject("order", longId), Window),
            AuditCursor.QueryHash(Table, new AuditSubject("order", longId + "y"), Window));
    }
}
