using System.Text;
using Xunit;
using static Pernix.AuditTrail.PostgreSql.Integration.Tests.ReaderSeed;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class SnapshotReadTests(PostgreSqlFixture postgres)
{
    private static readonly DateTimeOffset T = MidMonth();
    private static readonly AuditTimeWindow Window = new(T.AddDays(-1), T.AddDays(1));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Absent_and_json_null_slots_read_back_distinct()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        await WriteEachAsync(db,
        [
            (T, Snapshots("absent-null", null, "null")),
            (T, Snapshots("null-absent", "null", null)),
            (T, Snapshots("absent-absent", null, null)),
            (T, Snapshots("null-null", "null", "null")),
        ]);

        var records = await ReadAsync(db);

        Assert.Equal(["absent-null", "null-absent", "absent-absent", "null-null"], Tags(records));
        AssertSlots(records[0], null, "null");
        AssertSlots(records[1], "null", null);
        AssertSlots(records[2], null, null);
        AssertSlots(records[3], "null", "null");
        Assert.Equal(AuditChangeKind.Added, Assert.Single(records[0].Changes()).Kind);
        Assert.Equal(AuditChangeKind.Removed, Assert.Single(records[1].Changes()).Kind);
        Assert.Empty(records[2].Changes());
        Assert.Empty(records[3].Changes());
    }

    [Fact]
    public async Task Changes_equal_AuditDiff_Compare_on_the_written_snapshots_despite_jsonb_normalisation()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        (string Tag, string? Before, string? After)[] cases =
        [
            ("reordered", """{ "b": 1,  "a": { "y": 2, "x": 3 }, "z": [1, 2] }""", """{"z":[1,2],"a":{"x":3,"y":2},"b":1}"""),
            ("changed", """{ "name": "old", "tags": ["a"], "nested": { "k": true, "gone": 1 } }""", """{"nested":{"added":{"q":  null},"k":false},"tags":["a","b"],"name":"new"}"""),
            ("created", null, """{ "id": 7,   "items": [ { "n": 1 } ] }"""),
            ("deleted", """{ "id": 7 }""", null),
            ("root-type", """[1, 2, 3]""", """{"a": 1}"""),
        ];
        await WriteEachAsync(db, [.. cases.Select(c => (T, Snapshots(c.Tag, c.Before, c.After)))]);

        var records = await ReadAsync(db);

        Assert.Equal(cases.Select(c => c.Tag), Tags(records));
        for (var i = 0; i < cases.Length; i++)
        {
            var expected = AuditDiff.Compare(Snapshot(cases[i].Before), Snapshot(cases[i].After));
            AssertSameChanges(expected, records[i].Changes());
        }

        Assert.Empty(records[0].Changes());
        Assert.NotEqual(cases[0].Before, Encoding.UTF8.GetString(records[0].Before!.Value.Span));
        Assert.NotEqual(cases[1].After, Encoding.UTF8.GetString(records[1].After!.Value.Span));
    }

    [Fact]
    public async Task Every_column_round_trips()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var at = T.AddTicks(1_234_567).ToOffset(TimeSpan.FromHours(3));
        var full = new AuditEntry(
            new AuditSubject("order", "order-ü-1"),
            "approved",
            new AuditActor("user-1", "user", "admin-9"),
            3,
            Snapshot("""{"status":"pending"}"""),
            Snapshot("""{"status":"approved"}"""),
            "tenant-1",
            "corr-1",
            "orders-api",
            "Order approved",
            "Looks fine");
        var sparse = new AuditEntry(new AuditSubject("order", "order-2"), "created", new AuditActor("svc"), 1);
        var written = await WriteEachAsync(db, [(at, full), (at.AddTicks(13), sparse)]);

        var records = await ReadAsync(db);

        Assert.Equal(2, records.Count);
        for (var i = 0; i < records.Count; i++)
        {
            var entry = written[i].Entry;
            var record = records[i];
            Assert.True(record.Id > 0);
            Assert.Equal(written[i].CreatedAt, record.CreatedAt);
            Assert.Equal(TimeSpan.Zero, record.CreatedAt.Offset);
            Assert.Equal(entry.Subject, record.Subject);
            Assert.Equal(entry.Action, record.Action);
            Assert.Equal(entry.Actor, record.Actor);
            Assert.Equal(entry.StateSchema, record.StateSchema);
            Assert.Equal(entry.Scope, record.Scope);
            Assert.Equal(entry.CorrelationId, record.CorrelationId);
            Assert.Equal(entry.Source, record.Source);
            Assert.Equal(entry.Description, record.Description);
            Assert.Equal(entry.Comment, record.Comment);
            AssertSlots(record, Text(entry.Before?.Utf8Json), Text(entry.After?.Utf8Json));
        }

        Assert.True(records[0].Id < records[1].Id);
        Assert.Equal(at.UtcTicks - 7, records[0].CreatedAt.UtcTicks);
    }

    private static AuditEntry Snapshots(string tag, string? before, string? after) =>
        new(new AuditSubject("order", "1"), "updated", new AuditActor("u1"), 1, Snapshot(before), Snapshot(after), description: tag);

    private static AuditSnapshot? Snapshot(string? json) => json is null ? null : AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(json));

    private static string? Text(ReadOnlyMemory<byte>? bytes) => bytes is { } b ? Encoding.UTF8.GetString(b.Span) : null;

    private static void AssertSlots(AuditRecord record, string? before, string? after)
    {
        Assert.Equal(before is null, record.Before is null);
        Assert.Equal(after is null, record.After is null);
        Assert.True(AuditDiff.AreSameUtf8(Bytes(before), record.Before));
        Assert.True(AuditDiff.AreSameUtf8(Bytes(after), record.After));
    }

    private static ReadOnlyMemory<byte>? Bytes(string? json)
    {
        if (json is null)
        {
            return null;
        }

        return Encoding.UTF8.GetBytes(json);
    }

    private static void AssertSameChanges(IReadOnlyList<AuditChange> expected, IReadOnlyList<AuditChange> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Kind, actual[i].Kind);
            Assert.Equal(expected[i].Path, actual[i].Path);
            Assert.Equal(expected[i].SegmentCount, actual[i].SegmentCount);
            Assert.Equal(expected[i].Before is null, actual[i].Before is null);
            Assert.Equal(expected[i].After is null, actual[i].After is null);
            Assert.True(AuditDiff.AreSameUtf8(expected[i].Before, actual[i].Before));
            Assert.True(AuditDiff.AreSameUtf8(expected[i].After, actual[i].After));
        }
    }

    private static async Task<IReadOnlyList<AuditRecord>> ReadAsync(AuditDatabase db)
    {
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();
        return await ReadAllAsync(cursor => reader.BySubjectTypeAsync(
            connection, null, "order", Window, AuditReadDirection.OldestFirst, 2, cursor, Ct));
    }
}
