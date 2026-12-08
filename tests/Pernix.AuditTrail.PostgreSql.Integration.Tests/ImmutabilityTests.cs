using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class ImmutabilityTests(PostgreSqlFixture postgres)
{
    public static TheoryData<string, bool> Changes => new()
    {
        { "UPDATE {0} SET comment = 'x'", false },
        { "UPDATE {0} SET comment = 'x'", true },
        { "DELETE FROM {0}", false },
        { "DELETE FROM {0}", true },
        { "TRUNCATE {0}", false },
        { "TRUNCATE {0}", true },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task Change_on_parent_or_helper_partition_created_after_install_is_rejected(string statement, bool onPartition)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, immutability: true);
        await using var connection = await db.OpenAsync();
        var month = await CurrentUtcMonthAsync(connection);
        await InsertAsync(db, connection, month);

        var target = onPartition ? Partition(db, month) : db.Table.ToString();
        await AssertRejectedAsync(connection, string.Format(statement, target));

        Assert.Equal(1L, await CountAsync(db, connection));
    }

    [Theory]
    [InlineData("UPDATE {0} SET comment = 'x'")]
    [InlineData("DELETE FROM {0}")]
    [InlineData("TRUNCATE {0}")]
    public async Task Partitions_existing_before_install_are_protected(string statement)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        await using var connection = await db.OpenAsync();
        var month = await CurrentUtcMonthAsync(connection);
        var adopter = $"{db.Schema}.adopter";
        await ExecuteAsync(
            connection,
            $"CREATE TABLE {adopter} PARTITION OF {db.Table} FOR VALUES FROM ('{month.AddMonths(2):yyyy-MM-dd}T00:00:00Z') TO ('{month.AddMonths(3):yyyy-MM-dd}T00:00:00Z')");
        await InsertAsync(db, connection, month);
        await InsertAsync(db, connection, month.AddMonths(2));

        foreach (var script in AuditTrailSchema.ImmutabilityScripts(db.Table))
        {
            await ExecuteAsync(connection, script.Sql);
        }

        await AssertRejectedAsync(connection, string.Format(statement, Partition(db, month)));
        await AssertRejectedAsync(connection, string.Format(statement, adopter));
        Assert.Equal(2L, await CountAsync(db, connection));
    }

    [Fact]
    public async Task Insert_succeeds_with_triggers_installed()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, immutability: true);
        await using var connection = await db.OpenAsync();
        var month = await CurrentUtcMonthAsync(connection);

        await InsertAsync(db, connection, month);
        await InsertAsync(db, connection, month.AddMonths(1));

        Assert.Equal(2L, await CountAsync(db, connection));
    }

    [Fact]
    public async Task Detach_then_drop_of_a_partition_succeeds_with_triggers_installed()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, immutability: true);
        await using var connection = await db.OpenAsync();
        var month = await CurrentUtcMonthAsync(connection);
        await InsertAsync(db, connection, month);
        await InsertAsync(db, connection, month.AddMonths(1));
        var partition = Partition(db, month);

        await ExecuteAsync(connection, $"ALTER TABLE {db.Table} DETACH PARTITION {partition}");
        await ExecuteAsync(connection, $"DROP TABLE {partition}");

        Assert.Equal(1L, await CountAsync(db, connection));
        Assert.True(await ScalarAsync<bool>(connection, $"SELECT to_regclass('{partition}') IS NULL"));
    }

    private static async Task AssertRejectedAsync(NpgsqlConnection connection, string sql)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, sql));
        Assert.Equal(PostgresErrorCodes.RestrictViolation, ex.SqlState);
        Assert.StartsWith("audit rows are append-only", ex.MessageText, StringComparison.Ordinal);
    }

    private static string Partition(AuditDatabase db, DateTime month) => $"{db.Schema}.{db.Prefix}_{month:yyyy_MM}";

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
