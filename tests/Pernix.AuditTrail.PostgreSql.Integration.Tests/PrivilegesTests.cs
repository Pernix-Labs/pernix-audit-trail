using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class PrivilegesTests(PostgreSqlFixture postgres)
{
    public static TheoryData<bool> Qualified => new() { true, false };

    public static TheoryData<bool, string, bool> Changes
    {
        get
        {
            var data = new TheoryData<bool, string, bool>();
            foreach (var qualified in new[] { true, false })
            {
                foreach (var statement in new[] { "UPDATE {0} SET comment = 'x'", "DELETE FROM {0}", "TRUNCATE {0}" })
                {
                    data.Add(qualified, statement, false);
                    data.Add(qualified, statement, true);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Qualified))]
    public async Task App_role_can_insert_and_select(bool qualified)
    {
        var (db, role) = await CreateAsync(qualified);
        using var cleanup = db;
        await using var connection = await db.OpenAsync();
        var month = await CurrentUtcMonthAsync(connection);
        await ExecuteAsync(connection, $"SET ROLE {role}");

        await InsertAsync(db, connection, month);

        Assert.Equal(1L, await CountAsync(db, connection));
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task App_role_change_on_parent_or_partition_is_denied_without_trigger(bool qualified, string statement, bool onPartition)
    {
        var (db, role) = await CreateAsync(qualified);
        using var cleanup = db;
        await using var connection = await db.OpenAsync();
        var month = await CurrentUtcMonthAsync(connection);
        await InsertAsync(db, connection, month);
        Assert.Equal(0L, await TriggerCountAsync(db, connection));
        await ExecuteAsync(connection, $"SET ROLE {role}");

        var target = onPartition ? $"{db.Schema}.{db.Prefix}_{month:yyyy_MM}" : db.Table.ToString();
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, string.Format(statement, target)));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        Assert.Equal(1L, await CountAsync(db, connection));
    }

    [Theory]
    [MemberData(nameof(Qualified))]
    public async Task Rerun_of_the_script_leaves_privileges_unchanged(bool qualified)
    {
        var (db, role) = await CreateAsync(qualified);
        using var cleanup = db;
        await using var connection = await db.OpenAsync();
        var before = await PrivilegesAsync(db, connection, role);

        await ExecuteAsync(connection, AuditTrailSchema.PrivilegesScript(db.Table, role));

        Assert.Equal("SELECT, INSERT | sequence USAGE | schema USAGE", before);
        Assert.Equal(before, await PrivilegesAsync(db, connection, role));
    }

    private async Task<(AuditDatabase Db, string Role)> CreateAsync(bool qualified)
    {
        var role = "r_" + Guid.NewGuid().ToString("N")[..16];
        await using (var connection = new NpgsqlConnection(postgres.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await ExecuteAsync(connection, $"CREATE ROLE {role}");
        }

        return (await AuditDatabase.CreateAsync(postgres, qualified: qualified, appRole: role), role);
    }

    private static Task<string> PrivilegesAsync(AuditDatabase db, NpgsqlConnection connection, string role) =>
        ScalarAsync<string>(
            connection,
            $"""
            SELECT (SELECT string_agg(p, ', ' ORDER BY o)
                    FROM unnest(ARRAY['SELECT', 'INSERT', 'UPDATE', 'DELETE', 'TRUNCATE', 'REFERENCES', 'TRIGGER']) WITH ORDINALITY AS u(p, o)
                    WHERE has_table_privilege('{role}', '{db.Schema}.audit_trail', p))
                || CASE WHEN has_sequence_privilege('{role}', '{db.Schema}.{db.Prefix}_id_seq', 'USAGE') THEN ' | sequence USAGE' ELSE ' | -' END
                || CASE WHEN has_schema_privilege('{role}', '{db.Schema}', 'USAGE') THEN ' | schema USAGE' ELSE ' | -' END
            """);

    private static async Task InsertAsync(AuditDatabase db, NpgsqlConnection connection, DateTime month)
    {
        await using var command = new NpgsqlCommand(
            $"INSERT INTO {db.Table} (created_at, subject_type, subject_id, action, actor_id, state_schema) VALUES (@created_at, 'order', '1', 'created', 'u1', 1)",
            connection);
        command.Parameters.AddWithValue("created_at", DateTime.SpecifyKind(month.AddDays(1), DateTimeKind.Utc));
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static Task<long> CountAsync(AuditDatabase db, NpgsqlConnection connection) =>
        ScalarAsync<long>(connection, $"SELECT count(*) FROM {db.Table}");

    private static Task<long> TriggerCountAsync(AuditDatabase db, NpgsqlConnection connection) =>
        ScalarAsync<long>(connection, $"SELECT count(*) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid WHERE c.relnamespace = '{db.Schema}'::regnamespace AND NOT t.tgisinternal AND t.tgname <> '{db.Prefix}_reserve_record'");

    private static Task<DateTime> CurrentUtcMonthAsync(NpgsqlConnection connection) =>
        ScalarAsync<DateTime>(connection, "SELECT date_trunc('month', now() AT TIME ZONE 'UTC')");

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
