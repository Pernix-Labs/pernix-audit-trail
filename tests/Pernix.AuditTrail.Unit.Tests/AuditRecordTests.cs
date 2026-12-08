using System.Text;
using Xunit;

namespace Pernix.AuditTrail.Unit.Tests;

public sealed class AuditRecordTests
{
    private static readonly AuditSubject Subject = new("order", "42");
    private static readonly AuditActor Actor = new("user-1", "user", "admin-1");

    private static AuditRecord Create(
        ReadOnlyMemory<byte>? before,
        ReadOnlyMemory<byte>? after,
        AuditSubject? subject = null,
        string action = "update",
        AuditActor? actor = null) =>
        new(7, DateTimeOffset.UnixEpoch, subject ?? Subject, action, actor ?? Actor, 1, null, null, null, null, null, before, after);

    [Fact]
    public void Default_subject_throws_naming_subject() =>
        Assert.Throws<ArgumentException>("subject", () => Create(null, null, subject: default(AuditSubject)));

    [Fact]
    public void Default_actor_throws_naming_actor() =>
        Assert.Throws<ArgumentException>("actor", () => Create(null, null, actor: default(AuditActor)));

    [Fact]
    public void Null_action_throws_naming_action() =>
        Assert.Throws<ArgumentNullException>("action", () => Create(null, null, action: null!));

    [Fact]
    public void Properties_round_trip()
    {
        var createdAt = new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.Zero);
        var before = DiffHelper.Utf8("""{"a":1}""");
        var after = DiffHelper.Utf8("""{"a":2}""");

        var record = new AuditRecord(
            long.MaxValue, createdAt, Subject, "update", Actor, 3, "tenant-a", "corr-1", "api", "desc", "note", before, after);

        Assert.Equal(long.MaxValue, record.Id);
        Assert.Equal(createdAt, record.CreatedAt);
        Assert.Equal(TimeSpan.Zero, record.CreatedAt.Offset);
        Assert.Equal(Subject, record.Subject);
        Assert.Equal("update", record.Action);
        Assert.Equal(Actor, record.Actor);
        Assert.Equal(3, record.StateSchema);
        Assert.Equal("tenant-a", record.Scope);
        Assert.Equal("corr-1", record.CorrelationId);
        Assert.Equal("api", record.Source);
        Assert.Equal("desc", record.Description);
        Assert.Equal("note", record.Comment);
        Assert.True(record.Before!.Value.Span.SequenceEqual(before!.Value.Span));
        Assert.True(record.After!.Value.Span.SequenceEqual(after!.Value.Span));
    }

    [Fact]
    public void Optional_text_and_slots_may_be_null()
    {
        var record = Create(null, null);

        Assert.Null(record.Scope);
        Assert.Null(record.CorrelationId);
        Assert.Null(record.Source);
        Assert.Null(record.Description);
        Assert.Null(record.Comment);
        Assert.Null(record.Before);
        Assert.Null(record.After);
    }

    [Fact]
    public void Changes_equals_compare_utf8()
    {
        var before = DiffHelper.Utf8("""{"a":1,"b":"x"}""");
        var after = DiffHelper.Utf8("""{"a":2,"c":true}""");

        var record = Create(before, after);

        Assert.Equal(DiffHelper.Describe(AuditDiff.CompareUtf8(before, after)), DiffHelper.Describe(record.Changes()));
    }

    [Fact]
    public void Changes_passes_options()
    {
        var options = AuditDiffOptions.CreateBuilder().KeyArray("/items", "id").Build();
        var before = DiffHelper.Utf8("""{"items":[{"id":1,"v":"a"},{"id":2,"v":"b"}]}""");
        var after = DiffHelper.Utf8("""{"items":[{"id":2,"v":"b"},{"id":1,"v":"z"}]}""");

        var record = Create(before, after);

        var expected = DiffHelper.Describe(AuditDiff.CompareUtf8(before, after, options));
        Assert.Equal(expected, DiffHelper.Describe(record.Changes(options)));
        Assert.NotEqual(expected, DiffHelper.Describe(record.Changes()));
    }

    [Fact]
    public void Absent_and_json_null_slots_are_distinct_in_changes()
    {
        var jsonNull = DiffHelper.Utf8("null");

        var absent = Create(null, jsonNull);
        var present = Create(jsonNull, jsonNull);

        Assert.Null(absent.Before);
        Assert.NotNull(present.Before);
        var added = Assert.Single(absent.Changes());
        Assert.Equal(AuditChangeKind.Added, added.Kind);
        Assert.Equal("null", DiffHelper.Text(added.After));
        Assert.Empty(present.Changes());
    }

    [Fact]
    public void Invalid_bytes_are_accepted_by_ctor_and_throw_on_changes()
    {
        var record = Create(DiffHelper.Utf8("{not json"), DiffHelper.Utf8("{}"));

        Assert.Throws<ArgumentException>(() => record.Changes());
    }

    [Fact]
    public void Changes_is_computed_per_call()
    {
        var record = Create(DiffHelper.Utf8("""{"a":1}"""), DiffHelper.Utf8("""{"a":2}"""));

        Assert.NotSame(record.Changes(), record.Changes());
    }
}
