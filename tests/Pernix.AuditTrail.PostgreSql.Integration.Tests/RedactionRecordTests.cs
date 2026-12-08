using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class RedactionRecordTests(PostgreSqlFixture postgres)
{
    public static TheoryData<bool, bool> Setups => RedactionSql.Setups;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Record_row_holds_the_call_arguments_and_the_count_of_changed_rows(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"email": "a@example.test"}""");
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(1), "person", "1", """{"email": "a@example.test"}""", """{"email": "b@example.test"}""");
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, null, "only text");
        var at = RedactionSql.At(1, 5);

        await using var command = new NpgsqlCommand(
            $"""
            SELECT {db.Object("redact")}(
                subject_type => 'person', subject_id => '1', paths => ARRAY['/email', '/*/x'], clear_text => true,
                action => 'erased', actor_id => 'op1', created_at => @at, actor_type => 'operator', on_behalf_of => 'dpo',
                scope => 'tenant1', correlation_id => 'corr1', source => 'erasure-job', comment => 'ticket 42')
            """,
            connection);
        command.Parameters.AddWithValue("at", at);
        Assert.Equal(3, (int)(await command.ExecuteScalarAsync(Ct))!);

        await using var query = new NpgsqlCommand(
            $"""
            SELECT row_to_json(r)::text FROM (
                SELECT created_at = @at AS at_ok, subject_type, subject_id, action, actor_id, actor_type, on_behalf_of,
                       scope, correlation_id, source, state_schema, description, comment, before, after
                FROM {db.Table} WHERE before IS NULL AND after ? '$redaction') r
            """,
            connection);
        query.Parameters.AddWithValue("at", at);
        var record = (string)(await query.ExecuteScalarAsync(Ct))!;
        Assert.Equal(
            """{"at_ok":true,"subject_type":"person","subject_id":"1","action":"erased","actor_id":"op1","actor_type":"operator","on_behalf_of":"dpo","scope":"tenant1","correlation_id":"corr1","source":"erasure-job","state_schema":1,"description":null,"comment":"ticket 42","before":null,"after":{"$redaction": {"rows": 3, "paths": ["/email", "/*/x"], "clear_text": true}}}""",
            record);
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Record_rows_are_never_redacted_counted_or_numbered(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.RedactAsync(db, connection, "person", "1", ["/x"], true, RedactionSql.At(0, -60));
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"x": "v"}""", "d", "c");

        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/*"], true, RedactionSql.At(0, 10)));
        var records = await RecordRowsAsync(db, connection);
        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", [""], true, RedactionSql.At(0, 20)));
        Assert.Equal(0, await RedactionSql.RedactAsync(db, connection, "person", "1", [""], true, RedactionSql.At(0, 30)));

        var after = await RecordRowsAsync(db, connection);
        Assert.Equal(records, after.Take(records.Count));
        Assert.Equal(4, after.Count);
        Assert.Contains("\"rows\": 0, \"paths\": [\"/x\"]", after[0], StringComparison.Ordinal);
        Assert.Equal(
            [(null, """{"$redacted": 1}""")],
            await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Subject_with_only_record_rows_changes_nothing_records_and_returns_0(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();

        Assert.Equal(0, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/x"], true));
        Assert.Equal(0, await RedactionSql.RedactAsync(db, connection, "person", "1", [], true));

        Assert.Equal(2, (await RecordRowsAsync(db, connection)).Count);
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Caller_rollback_discards_redaction_and_record_of_every_subject(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"x": "v"}""");
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "2", null, """{"x": "w"}""");
        var rows1 = await RedactionSql.RowsAsync(db, connection, "person", "1");
        var rows2 = await RedactionSql.RowsAsync(db, connection, "person", "2");

        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/x"], false));
            Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "2", ["/x"], false));
            await transaction.RollbackAsync(Ct);
        }

        Assert.Equal(rows1, await RedactionSql.RowsAsync(db, connection, "person", "1"));
        Assert.Equal(rows2, await RedactionSql.RowsAsync(db, connection, "person", "2"));

        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await RedactionSql.RedactAsync(db, connection, "person", "1", ["/x"], false);
            await RedactionSql.RedactAsync(db, connection, "person", "2", ["/x"], false);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal([(null, """{"x": {"$redacted": 1}}""")], await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
        Assert.Equal([(null, """{"x": {"$redacted": 1}}""")], await RedactionSql.SnapshotsAsync(db, connection, "person", "2"));
        Assert.Equal(2, (await RecordRowsAsync(db, connection)).Count);
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Missing_partition_for_record_created_at_raises_and_changes_nothing(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"x": "v"}""", "d", "c");
        var rows = await RedactionSql.RowsAsync(db, connection, "person", "1");

        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => RedactionSql.RedactAsync(db, connection, "person", "1", ["/x"], true, RedactionSql.At(24)));

        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal(rows, await RedactionSql.RowsAsync(db, connection, "person", "1"));
    }

    public static TheoryData<bool, bool, string, string> NullArguments
    {
        get
        {
            var data = new TheoryData<bool, bool, string, string>();
            foreach (var (immutability, qualified) in RedactionSql.Combinations)
            {
                data.Add(immutability, qualified, "NULL, '1', ARRAY['/x'], true, 'erased', 'op1', now()", "subject_type is null or empty");
                data.Add(immutability, qualified, "'', '1', ARRAY['/x'], true, 'erased', 'op1', now()", "subject_type is null or empty");
                data.Add(immutability, qualified, "'person', NULL, ARRAY['/x'], true, 'erased', 'op1', now()", "subject_id is null or empty");
                data.Add(immutability, qualified, "'person', '', ARRAY['/x'], true, 'erased', 'op1', now()", "subject_id is null or empty");
                data.Add(immutability, qualified, "'person', '1', ARRAY['/x'], NULL, 'erased', 'op1', now()", "clear_text is null");
                data.Add(immutability, qualified, "'person', '1', ARRAY['/x'], true, NULL, 'op1', now()", "action is null or empty");
                data.Add(immutability, qualified, "'person', '1', ARRAY['/x'], true, '', 'op1', now()", "action is null or empty");
                data.Add(immutability, qualified, "'person', '1', ARRAY['/x'], true, 'erased', NULL, now()", "actor_id is null or empty");
                data.Add(immutability, qualified, "'person', '1', ARRAY['/x'], true, 'erased', '', now()", "actor_id is null or empty");
                data.Add(immutability, qualified, "'person', '1', ARRAY['/x'], true, 'erased', 'op1', NULL", "created_at is null");
                data.Add(immutability, qualified, "'person', '1', NULL, false, 'erased', 'op1', now()", "paths is empty and clear_text is false, nothing to redact");
                data.Add(immutability, qualified, "'person', '1', '{}', false, 'erased', 'op1', now()", "paths is empty and clear_text is false, nothing to redact");
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(NullArguments))]
    public async Task Required_argument_null_or_empty_raises_22023_and_changes_nothing(
        bool immutability, bool qualified, string arguments, string message)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"x": "v"}""", "d", "c");
        var rows = await RedactionSql.RowsAsync(db, connection, "person", "1");

        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => RedactionSql.ExecuteAsync(connection, $"SELECT {db.Object("redact")}({arguments})"));

        Assert.Equal(PostgresErrorCodes.InvalidParameterValue, ex.SqlState);
        Assert.Equal($"{db.Prefix}_redact: {message}", ex.MessageText);
        Assert.Equal(rows, await RedactionSql.RowsAsync(db, connection, "person", "1"));
    }

    private static async Task<List<string>> RecordRowsAsync(AuditDatabase db, NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT row_to_json(t)::text FROM {db.Table} t WHERE t.before IS NULL AND t.after ? '$redaction' ORDER BY t.created_at, t.id",
            connection);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
