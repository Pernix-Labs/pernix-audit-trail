using System.Text;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class RedactionClearTextTests(PostgreSqlFixture postgres)
{
    private const string NotRecord = "NOT coalesce(t.before IS NULL AND jsonb_typeof(t.after) = 'object' AND t.after ? '$redaction', false)";

    private const string Ng1Columns =
        "id, created_at, subject_type, subject_id, action, actor_id, actor_type, on_behalf_of, scope, correlation_id, source, state_schema";

    public static TheoryData<bool, bool> Setups => RedactionSql.Setups;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task True_nulls_description_and_comment_on_every_non_record_row(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await SeedAsync(db);
        var ng1 = await Ng1Async(db, connection);
        var records = await RecordsAsync(db, connection);

        Assert.Equal(4, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/email"], true, RedactionSql.At(1, 50)));

        Assert.Equal(
            [(null, null), (null, null), (null, null), (null, null)],
            await TextAsync(db, connection));
        Assert.Equal(
            [(null, """{"email": "$redacted:1"}"""), (null, null), ("""{"email": "$redacted:1"}""", """{"email": "$redacted:2"}"""), (null, """{"x": 1}""")],
            await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
        Assert.Equal(ng1, await Ng1Async(db, connection));
        Assert.Equal(records, (await RecordsAsync(db, connection)).Take(records.Count));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task False_leaves_description_and_comment(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await SeedAsync(db);
        var ng1 = await Ng1Async(db, connection);
        var text = await TextAsync(db, connection);

        Assert.Equal(2, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/email"], false, RedactionSql.At(1, 50)));

        Assert.Equal([("d1", "c1"), ("only text", null), (null, "c3"), ("d4", "c4")], text);
        Assert.Equal(text, await TextAsync(db, connection));
        Assert.Equal(ng1, await Ng1Async(db, connection));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Empty_paths_with_true_clears_text_only(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await SeedAsync(db);
        var ng1 = await Ng1Async(db, connection);
        var snapshots = await RedactionSql.SnapshotsAsync(db, connection, "person", "1");

        Assert.Equal(4, await RedactionSql.RedactAsync(db, connection, "person", "1", [], true, RedactionSql.At(1, 50)));

        Assert.Equal([(null, null), (null, null), (null, null), (null, null)], await TextAsync(db, connection));
        Assert.Equal(snapshots, await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
        Assert.Equal(ng1, await Ng1Async(db, connection));
    }

    public static TheoryData<bool, bool, string[]?> Nothing
    {
        get
        {
            var data = new TheoryData<bool, bool, string[]?>();
            foreach (var (immutability, qualified) in RedactionSql.Combinations)
            {
                data.Add(immutability, qualified, []);
                data.Add(immutability, qualified, null);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Nothing))]
    public async Task Empty_paths_with_false_raises_22023_and_changes_nothing(bool immutability, bool qualified, string[]? paths)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await SeedAsync(db);
        var rows = await RedactionSql.RowsAsync(db, connection, "person", "1");

        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => RedactionSql.RedactAsync(db, connection, "person", "1", paths, false, RedactionSql.At(1, 50)));

        Assert.Equal(PostgresErrorCodes.InvalidParameterValue, ex.SqlState);
        Assert.Equal(rows, await RedactionSql.RowsAsync(db, connection, "person", "1"));
    }

    // The earlier call leaves a record row whose comment must survive clear_text.
    private static async Task<NpgsqlConnection> SeedAsync(AuditDatabase db)
    {
        await ReaderSeed.WriteEachAsync(
            db,
            [
                (RedactionSql.At(0), Entry(null, """{"email": "a@example.test"}""", "d1", "c1")),
                (RedactionSql.At(0, 10), Entry(null, null, "only text", null)),
                (RedactionSql.At(1), Entry("""{"email": "a@example.test"}""", """{"email": "b@example.test"}""", null, "c3")),
                (RedactionSql.At(1, 10), Entry(null, """{"x": 1}""", "d4", "c4")),
                (RedactionSql.At(0), new AuditEntry(new AuditSubject("person", "2"), "updated", new AuditActor("u1"), 1, description: "other")),
            ]);
        var connection = await db.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"SELECT {db.Object("redact")}('person', '1', ARRAY['/none'], false, 'erased', 'op1', @at, comment => 'ticket 1')", connection);
        command.Parameters.AddWithValue("at", RedactionSql.At(0, 5));
        await command.ExecuteScalarAsync(Ct);
        return connection;
    }

    private static AuditEntry Entry(string? before, string? after, string? description, string? comment) =>
        new(
            new AuditSubject("person", "1"),
            "updated",
            new AuditActor("u1", "user", "dpo"),
            1,
            before is null ? null : AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(before)),
            after is null ? null : AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(after)),
            scope: "tenant1",
            correlationId: "corr1",
            source: "app",
            description: description,
            comment: comment);

    private static async Task<List<(string? Description, string? Comment)>> TextAsync(AuditDatabase db, NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT t.description, t.comment FROM {db.Table} t WHERE t.subject_type = 'person' AND t.subject_id = '1' AND {NotRecord} ORDER BY t.created_at, t.id",
            connection);
        var rows = new List<(string?, string?)>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        }

        return rows;
    }

    private static Task<List<string>> Ng1Async(AuditDatabase db, NpgsqlConnection connection) =>
        TextRowsAsync(connection, $"SELECT row_to_json(r)::text FROM (SELECT {Ng1Columns} FROM {db.Table} t WHERE {NotRecord}) r ORDER BY r.id");

    private static Task<List<string>> RecordsAsync(AuditDatabase db, NpgsqlConnection connection) =>
        TextRowsAsync(connection, $"SELECT row_to_json(t)::text FROM {db.Table} t WHERE NOT ({NotRecord}) ORDER BY t.created_at, t.id");

    private static async Task<List<string>> TextRowsAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
