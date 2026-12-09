using System.Text;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class RedactionDiffTests(PostgreSqlFixture postgres)
{
    public static TheoryData<bool, bool> Setups => RedactionSql.Setups;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Diff_pairs_are_equal_before_and_after_redaction_and_paths_inside_a_redacted_value_collapse(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        const string v1 = """{"email": "a@example.test", "address": {"city": "A", "zip": "1"}, "tags": ["t1", "t2"], "name": "n"}""";
        const string v2 = """{"email": "b@example.test", "address": {"city": "B", "zip": "1"}, "tags": ["t2", "t1"], "name": "n2"}""";
        const string v3 = """{"email": "b@example.test", "address": {"city": "B", "zip": "1", "line": "L"}, "tags": ["t2", "t1"], "name": null, "phone": "p1"}""";
        await SeedAsync(
            db,
            (RedactionSql.At(1, 10), null, v3),
            (RedactionSql.At(0), null, v1),
            (RedactionSql.At(1), v1, v2),
            (RedactionSql.At(1, 5), v2, v3),
            (RedactionSql.At(1, 20), """{"email": null, "x": 1}""", """{"email": "c@example.test", "x": 1}"""),
            (RedactionSql.At(1, 30), """{"x": 1}""", """{"x": 1, "email": "c@example.test"}"""),
            (RedactionSql.At(1, 40), """{"email": "a@example.test"}""", null),
            (RedactionSql.At(1, 45), """{"email": "a@example.test", "x": 1}""", """{"x": 2}"""));

        await AssertDiffPreservedAsync(db, ["/email", "/address", "/tags/*", "/phone"], options: null, collapsed: ["/address"], expectedRows: 8);
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Keyed_array_diff_pairs_survive_wildcard_redaction_with_reordered_elements(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        const string v1 = """
            {"contacts": [
                {"id": "c1", "phone": "p1", "email": "e1", "addresses": [{"kind": "home", "line": "h1"}, {"kind": "work", "line": "w1"}]},
                {"id": "c2", "phone": "p2", "addresses": []}]}
            """;
        const string v2 = """
            {"contacts": [
                {"id": "c2", "phone": "p2", "addresses": []},
                {"id": "c1", "phone": "p9", "email": "e1", "addresses": [{"kind": "work", "line": "w1"}, {"kind": "home", "line": "h2"}, {"kind": "other"}]},
                {"id": "c3", "phone": "p1", "addresses": [{"kind": "home", "line": "h1"}]}]}
            """;
        const string v3 = """
            {"contacts": [
                {"id": "c3", "phone": "p1", "addresses": [{"kind": "home", "line": "h1"}]},
                {"id": "c1", "phone": "p9", "addresses": [{"kind": "home", "line": "h2"}, {"kind": "other", "line": "o1"}]}]}
            """;
        await SeedAsync(
            db,
            (RedactionSql.At(0), null, v1),
            (RedactionSql.At(1), v1, v2),
            (RedactionSql.At(1, 5), v2, v3));
        var options = AuditDiffOptions.CreateBuilder()
            .KeyArray("/contacts", "id")
            .KeyArray("/contacts/*/addresses", "kind")
            .Build();

        await AssertDiffPreservedAsync(
            db, ["/contacts/*/phone", "/contacts/*/email", "/contacts/*/addresses/*/line"], options, collapsed: [], expectedRows: 3);
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Redacted_object_absent_on_one_side_reports_added_or_removed_at_its_path(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await SeedAsync(
            db,
            (RedactionSql.At(0), """{"x": 1}""", """{"x": 1, "address": {"city": "A", "zip": "1"}}"""),
            (RedactionSql.At(0, 5), """{"x": 1, "address": {"city": "A", "zip": "1"}}""", """{"x": 1}"""));
        await using var connection = await db.OpenAsync();

        Assert.Equal(2, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/address"], false));

        var redacted = await StoredAsync(db, connection);
        Assert.Equal([(AuditChangeKind.Added, "/address")], Pairs(redacted[0], options: null, []));
        Assert.Equal([(AuditChangeKind.Removed, "/address")], Pairs(redacted[1], options: null, []));
    }

    private static async Task SeedAsync(AuditDatabase db, params (DateTimeOffset At, string? Before, string? After)[] rows) =>
        await ReaderSeed.WriteEachAsync(
            db,
            [.. rows.Select(r => (r.At, new AuditEntry(
                new AuditSubject("person", "1"), "updated", new AuditActor("u1"), 1, Snapshot(r.Before), Snapshot(r.After))))]);

    private static AuditSnapshot? Snapshot(string? json) => json is null ? null : AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(json));

    private static async Task AssertDiffPreservedAsync(
        AuditDatabase db, string[] paths, AuditDiffOptions? options, string[] collapsed, int expectedRows)
    {
        await using var connection = await db.OpenAsync();
        var original = await StoredAsync(db, connection);

        Assert.Equal(expectedRows, await RedactionSql.RedactAsync(db, connection, "person", "1", paths, false, RedactionSql.At(1, 50)));

        var redacted = await StoredAsync(db, connection);
        Assert.Equal(original.Select(r => r.Id), redacted.Select(r => r.Id));
        Assert.Equal(original.Count, expectedRows);
        for (var i = 0; i < original.Count; i++)
        {
            Assert.NotEqual((original[i].Before, original[i].After), (redacted[i].Before, redacted[i].After));
            var expected = Pairs(original[i], options, collapsed);
            Assert.NotEmpty(expected);
            Assert.Equal(expected, Pairs(redacted[i], options, []));
        }
    }

    private static List<(AuditChangeKind Kind, string Path)> Pairs(Stored row, AuditDiffOptions? options, string[] collapsed) =>
        [.. AuditDiff.CompareUtf8(Utf8(row.Before), Utf8(row.After), options)
            .Select(c => collapsed.FirstOrDefault(p => c.Path.StartsWith(p + "/", StringComparison.Ordinal)) is { } point
                ? (AuditChangeKind.Changed, point)
                : (c.Kind, c.Path))
            .Distinct()
            .Order()];

    private static ReadOnlyMemory<byte>? Utf8(string? json) => json is null ? default(ReadOnlyMemory<byte>?) : Encoding.UTF8.GetBytes(json);

    private static async Task<List<Stored>> StoredAsync(AuditDatabase db, NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand(
            $"""
            SELECT t.id, t.before::text, t.after::text FROM {db.Table} t
            WHERE t.subject_type = 'person' AND t.subject_id = '1'
              AND NOT coalesce(t.before IS NULL AND jsonb_typeof(t.after) = 'object' AND t.after ? '$redaction', false)
            ORDER BY t.created_at, t.id
            """,
            connection);
        var rows = new List<Stored>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new Stored(reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return rows;
    }

    private sealed record Stored(long Id, string? Before, string? After);
}
