using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class RedactionPartitionTests(PostgreSqlFixture postgres)
{
    private static readonly string[] Statements = ["UPDATE {0} SET comment = 'x'", "DELETE FROM {0}", "TRUNCATE {0}"];

    public static TheoryData<bool, bool> Setups => RedactionSql.Setups;

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Subject_rows_across_months_are_all_redacted_in_one_call(bool immutability, bool qualified)
    {
        using var db = await CreateAsync(immutability, qualified, fixedMonths: null);
        await using var connection = await db.OpenAsync();
        var current = await RedactionSql.CreatePartitionsAsync(db, connection, 3);
        for (var month = 0; month < 4; month++)
        {
            await RedactionSql.InsertAsync(
                db, connection, RedactionSql.At(current, month), "person", "1", null, $$"""{"x": "v{{month}}"}""");
        }

        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {db.Redaction!.Value.Caller}");

        Assert.Equal(4, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/x"], false, RedactionSql.At(current, 0, 30)));

        await RedactionSql.ExecuteAsync(connection, "RESET ROLE");
        Assert.Equal(
            [
                (null, """{"x": "$redacted:1"}"""),
                (null, """{"x": "$redacted:2"}"""),
                (null, """{"x": "$redacted:3"}"""),
                (null, """{"x": "$redacted:4"}"""),
            ],
            await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
        Assert.Equal(
            4L,
            await RedactionSql.ScalarAsync<long>(
                connection, $"SELECT count(DISTINCT tableoid) FROM {db.Table} WHERE NOT (before IS NULL AND after ? '$redaction')"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Partition_created_by_helper_after_install_accepts_redaction_and_rejects_direct_changes(bool immutability, bool qualified)
    {
        using var db = await CreateAsync(immutability, qualified, fixedMonths: null);
        var (app, definer, caller) = db.Redaction!.Value;
        await using var connection = await db.OpenAsync();
        Assert.Equal(
            0L, await RedactionSql.ScalarAsync<long>(connection, $"SELECT count(*) FROM pg_inherits WHERE inhparent = to_regclass('{db.Table}')"));
        var current = await RedactionSql.CreatePartitionsAsync(db, connection, 3);
        var at = RedactionSql.At(current, 3);
        var partition = Partition(db, at);
        await RedactionSql.InsertAsync(db, connection, at, "person", "1", null, """{"x": "v"}""", "d", "c");

        foreach (var role in new[] { app, definer, caller })
        {
            await RedactionSql.ExecuteAsync(connection, $"SET ROLE {role}");
            foreach (var statement in Statements)
            {
                await AssertRejectedAsync(connection, string.Format(statement, partition), PostgresErrorCodes.InsufficientPrivilege);
            }

            await RedactionSql.ExecuteAsync(connection, "RESET ROLE");
        }

        if (immutability)
        {
            foreach (var statement in Statements)
            {
                await AssertRejectedAsync(connection, string.Format(statement, partition), PostgresErrorCodes.RestrictViolation);
            }
        }

        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {caller}");
        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/x"], true, RedactionSql.At(current, 3, 5)));
        await RedactionSql.ExecuteAsync(connection, "RESET ROLE");

        Assert.Equal([(null, """{"x": "$redacted:1"}""")], await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
        Assert.Equal(
            2L,
            await RedactionSql.ScalarAsync<long>(
                connection, $"SELECT count(*) FROM {partition} WHERE description IS NULL AND comment IS NULL"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Definer_direct_partition_update_is_rejected_42501(bool immutability, bool qualified)
    {
        using var db = await CreateAsync(immutability, qualified);
        await using var connection = await db.OpenAsync();
        var at = RedactionSql.At(0);
        await RedactionSql.InsertAsync(db, connection, at, "person", "1", null, """{"x": "v"}""", "d", "c");
        var rows = await RedactionSql.RowsAsync(db, connection, "person", "1");
        await RedactionSql.ExecuteAsync(connection, $"SET ROLE {db.Redaction!.Value.Definer}");

        await AssertRejectedAsync(
            connection, $"UPDATE {Partition(db, at)} SET comment = 'x', after = '{{}}'", PostgresErrorCodes.InsufficientPrivilege);

        await RedactionSql.ExecuteAsync(connection, "RESET ROLE");
        Assert.Equal(rows, await RedactionSql.RowsAsync(db, connection, "person", "1"));
    }

    private Task<AuditDatabase> CreateAsync(bool immutability, bool qualified, int? fixedMonths = 1) =>
        AuditDatabase.CreateAsync(
            postgres,
            qualified: qualified,
            fixedMonths: fixedMonths,
            immutability: immutability,
            redaction: AuditDatabase.NewRedactionRoles());

    private static string Partition(AuditDatabase db, DateTimeOffset at) => $"{db.Schema}.{db.Prefix}_{at:yyyy_MM}";

    private static async Task AssertRejectedAsync(NpgsqlConnection connection, string sql, string sqlState)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(() => RedactionSql.ExecuteAsync(connection, sql));
        Assert.Equal(sqlState, ex.SqlState);
    }
}
