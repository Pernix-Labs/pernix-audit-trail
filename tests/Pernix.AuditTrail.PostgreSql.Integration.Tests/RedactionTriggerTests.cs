using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class RedactionTriggerTests(PostgreSqlFixture postgres)
{
    private const string Record = "before IS NULL AND after ? '$redaction'";

    public static TheoryData<bool> Qualified => new() { true, false };

    public static TheoryData<bool, string, bool> Outside
    {
        get
        {
            var data = new TheoryData<bool, string, bool>();
            foreach (var qualified in new[] { true, false })
            {
                data.Add(qualified, "UPDATE {0} SET comment = 'x'", true);
                data.Add(qualified, "UPDATE {0} SET after = '{{\"x\": \"w\"}}'", true);
                data.Add(qualified, $"UPDATE {{0}} SET comment = 'x' WHERE {Record}", true);
                data.Add(qualified, $"UPDATE {{0}} SET comment = 'x' WHERE {Record}", false);
                data.Add(qualified, "DELETE FROM {0}", false);
                data.Add(qualified, "TRUNCATE {0}", false);
            }

            return data;
        }
    }

    public static TheoryData<bool, string> Inside
    {
        get
        {
            var data = new TheoryData<bool, string>();
            foreach (var qualified in new[] { true, false })
            {
                data.Add(qualified, "UPDATE {0} SET action = 'x'");
                data.Add(qualified, $"UPDATE {{0}} SET action = 'x', comment = 'x' WHERE NOT ({Record})");
                data.Add(qualified, $"UPDATE {{0}} SET comment = 'x' WHERE {Record}");
                data.Add(qualified, $"UPDATE {{0}} SET after = '{{{{\"$redaction\": 1}}}}' WHERE before IS NULL AND NOT ({Record})");
                data.Add(qualified, "DELETE FROM {0}");
                data.Add(qualified, "TRUNCATE {0}");
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Outside))]
    public async Task Change_outside_redaction_is_rejected_23001(bool qualified, string statement, bool asDefiner)
    {
        using var db = await CreateAsync(qualified);
        await using var connection = await db.OpenAsync();
        await SeedAsync(db, connection);
        var rows = await RedactionSql.RowsAsync(db, connection, "person", "1");
        if (asDefiner)
        {
            await RedactionSql.ExecuteAsync(connection, $"SET ROLE {db.Redaction!.Value.Definer}");
        }

        await AssertRejectedAsync(connection, string.Format(statement, Table(db)));

        await RedactionSql.ExecuteAsync(connection, "RESET ROLE");
        Assert.Equal(rows, await RedactionSql.RowsAsync(db, connection, "person", "1"));
    }

    // The definer gets every table privilege here, so the trigger is the only guard left.
    [Theory]
    [MemberData(nameof(Inside))]
    public async Task Change_inside_redaction_other_than_the_admitted_columns_is_rejected_23001(bool qualified, string statement)
    {
        using var db = await CreateAsync(qualified);
        await using var connection = await db.OpenAsync();
        await SeedAsync(db, connection);
        await ReplaceRedactAsync(db, connection);
        await GrantAllAsync(db, connection, db.Redaction!.Value.Definer);
        var rows = await RedactionSql.RowsAsync(db, connection, "person", "1");
        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {db.Redaction.Value.Caller}");

        var ex = await Assert.ThrowsAsync<PostgresException>(() => CallReplacementAsync(db, connection, string.Format(statement, Table(db))));

        Assert.Equal(PostgresErrorCodes.RestrictViolation, ex.SqlState);
        Assert.StartsWith("audit rows are append-only", ex.MessageText, StringComparison.Ordinal);
        await RedactionSql.ExecuteAsync(connection, "RESET ROLE");
        Assert.Equal(rows, await RedactionSql.RowsAsync(db, connection, "person", "1"));
    }

    [Theory]
    [MemberData(nameof(Qualified))]
    public async Task Replacement_owned_by_definer_changing_only_admitted_columns_is_admitted(bool qualified)
    {
        using var db = await CreateAsync(qualified);
        await using var connection = await db.OpenAsync();
        await SeedAsync(db, connection);
        await ReplaceRedactAsync(db, connection);
        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {db.Redaction!.Value.Caller}");

        await CallReplacementAsync(
            db, connection, $"UPDATE {Table(db)} SET comment = 'x', description = NULL, after = '{{}}' WHERE NOT ({Record})");

        await RedactionSql.ExecuteAsync(connection, "RESET ROLE");
        Assert.Equal(
            db.Redaction.Value.Definer,
            await RedactionSql.ScalarAsync<string>(connection, $"SELECT pg_get_userbyid(proowner)::text FROM pg_proc WHERE oid = '{Signature(db)}'::regprocedure"));
        Assert.Equal(1L, await RedactionSql.ScalarAsync<long>(connection, $"SELECT count(*) FROM {db.Table} WHERE comment = 'x' AND after = '{{}}'"));
    }

    [Theory]
    [MemberData(nameof(Qualified))]
    public async Task Immutability_V001_without_V002_fails_redaction_closed(bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(
            postgres, qualified: qualified, redaction: AuditDatabase.NewRedactionRoles());
        await using var connection = await db.OpenAsync();
        await RedactionSql.ExecuteAsync(connection, AuditTrailSchema.ImmutabilityScripts(db.Table).Single(s => s.Version == 1).Sql);
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"x": "v"}""", "d", "c");
        var rows = await RedactionSql.RowsAsync(db, connection, "person", "1");
        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {db.Redaction!.Value.Caller}");

        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => RedactionSql.RedactAsync(db, connection, "person", "1", ["/x"], true));

        Assert.Equal(PostgresErrorCodes.RestrictViolation, ex.SqlState);
        await RedactionSql.ExecuteAsync(connection, "RESET ROLE");
        Assert.Equal(rows, await RedactionSql.RowsAsync(db, connection, "person", "1"));
    }

    [Theory]
    [MemberData(nameof(Qualified))]
    public async Task Immutability_V002_before_immutability_V001_raises_55000(bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified);
        await using var connection = await db.OpenAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => RedactionSql.ExecuteAsync(connection, AuditTrailSchema.ImmutabilityScripts(db.Table).Single(s => s.Version == 2).Sql));

        Assert.Equal(PostgresErrorCodes.ObjectNotInPrerequisiteState, ex.SqlState);
        Assert.EndsWith("apply immutability V001 first", ex.MessageText, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Qualified))]
    public async Task Immutability_V002_before_mandatory_V003_raises_55000(bool qualified)
    {
        var schema = "s_" + Guid.NewGuid().ToString("N")[..16];
        var builder = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { SearchPath = schema };
        var table = AuditTable.Parse(qualified ? $"{schema}.audit_trail" : "audit_trail");
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        try
        {
            await RedactionSql.ExecuteAsync(connection, $"CREATE SCHEMA {schema}");
            foreach (var script in AuditTrailSchema.Scripts(table).Where(s => s.Version < 3))
            {
                await RedactionSql.ExecuteAsync(connection, script.Sql);
            }

            var immutability = AuditTrailSchema.ImmutabilityScripts(table);
            await RedactionSql.ExecuteAsync(connection, immutability.Single(s => s.Version == 1).Sql);

            var ex = await Assert.ThrowsAsync<PostgresException>(
                () => RedactionSql.ExecuteAsync(connection, immutability.Single(s => s.Version == 2).Sql));

            Assert.Equal(PostgresErrorCodes.ObjectNotInPrerequisiteState, ex.SqlState);
            Assert.EndsWith("apply mandatory V003 first", ex.MessageText, StringComparison.Ordinal);
        }
        finally
        {
            await RedactionSql.ExecuteAsync(connection, $"DROP SCHEMA {schema} CASCADE");
            NpgsqlConnection.ClearPool(connection);
        }
    }

    private Task<AuditDatabase> CreateAsync(bool qualified) =>
        AuditDatabase.CreateAsync(
            postgres, qualified: qualified, immutability: true, redaction: AuditDatabase.NewRedactionRoles());

    private static async Task SeedAsync(AuditDatabase db, NpgsqlConnection connection)
    {
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"x": "v"}""", "d", "c");
        await RedactionSql.RedactAsync(db, connection, "person", "1", ["/y"], false);
    }

    private static string Table(AuditDatabase db) => $"{db.Schema}.{db.Table.Name}";

    private static string Signature(AuditDatabase db) =>
        $"{db.Object("redact")}(text, text, text[], boolean, text, text, timestamptz, text, text, text, text, text, text)";

    // Same signature and owner as the shipped function. Runs the statement passed as comment with the setting on.
    private static Task ReplaceRedactAsync(AuditDatabase db, NpgsqlConnection connection) =>
        RedactionSql.ExecuteAsync(
            connection,
            $"""
            CREATE OR REPLACE FUNCTION {db.Object("redact")}(
                subject_type text, subject_id text, paths text[], clear_text boolean, action text, actor_id text,
                created_at timestamptz, actor_type text DEFAULT NULL, on_behalf_of text DEFAULT NULL, scope text DEFAULT NULL,
                correlation_id text DEFAULT NULL, source text DEFAULT NULL, comment text DEFAULT NULL)
            RETURNS integer LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog, pg_temp
            AS $body$
            BEGIN
                PERFORM set_config('pernix_audit.{db.Prefix}_redact', '1', true);
                EXECUTE $13;
                PERFORM set_config('pernix_audit.{db.Prefix}_redact', '', true);
                RETURN 0;
            END
            $body$
            """);

    private static async Task CallReplacementAsync(AuditDatabase db, NpgsqlConnection connection, string statement)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT {db.Object("redact")}('person', '1', '{{}}', false, 'erased', 'op1', now(), comment => @statement)", connection);
        command.Parameters.AddWithValue("statement", statement);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static Task GrantAllAsync(AuditDatabase db, NpgsqlConnection connection, string role) =>
        RedactionSql.ExecuteAsync(
            connection,
            $"""
            DO $do$
            DECLARE
                r regclass;
            BEGIN
                FOR r IN SELECT '{Table(db)}'::regclass UNION ALL SELECT inhrelid::regclass FROM pg_inherits WHERE inhparent = '{Table(db)}'::regclass
                LOOP
                    EXECUTE format('GRANT SELECT, UPDATE, DELETE, TRUNCATE ON %s TO {role}', r);
                END LOOP;
            END
            $do$
            """);

    private static async Task AssertRejectedAsync(NpgsqlConnection connection, string sql)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(() => RedactionSql.ExecuteAsync(connection, sql));
        Assert.Equal(PostgresErrorCodes.RestrictViolation, ex.SqlState);
        Assert.StartsWith("audit rows are append-only", ex.MessageText, StringComparison.Ordinal);
    }
}
