using System.Globalization;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class PartitionFunctionTests(PostgreSqlFixture postgres)
{
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Helper_creates_current_utc_month_plus_n_with_exact_bounds(int monthsAhead)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, namePrefix: "ap", fixedMonths: null);
        await using var connection = await db.OpenAsync();

        var (created, month) = await CreatePartitionsInMonthAsync(db, connection, monthsAhead);

        Assert.Equal(monthsAhead + 1, created);
        Assert.Equal(Expected(month, db.Prefix, monthsAhead + 1), (await PartitionsAsync(db)).Select(p => (p.Name, p.Bound)));
    }

    [Fact]
    public async Task Rerun_with_same_or_smaller_n_creates_nothing_and_leaves_partitions_unchanged()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: null, monthsAhead: 3);
        await using var connection = await db.OpenAsync();
        var before = await PartitionsAsync(db);

        Assert.Equal(0, await CreatePartitionsAsync(db, connection, 3));
        Assert.Equal(0, await CreatePartitionsAsync(db, connection, 1));
        Assert.Equal(0, await CreatePartitionsAsync(db, connection, 0));

        Assert.Equal(4, before.Count);
        Assert.Equal(before, await PartitionsAsync(db));
    }

    [Fact]
    public async Task Adopter_partition_spanning_several_months_counts_as_covered()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: null);
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var month = await CurrentUtcMonthAsync(connection);
        await ExecuteAsync(
            connection,
            $"CREATE TABLE {db.Schema}.adopter PARTITION OF {db.Table} FOR VALUES FROM ('{month:yyyy-MM-dd}T00:00:00Z') TO ('{month.AddMonths(3):yyyy-MM-dd}T00:00:00Z')");
        var adopter = await PartitionsAsync(db, connection);

        Assert.Equal(2, await HeadroomAsync(db, connection));
        Assert.Equal(1, await CreatePartitionsAsync(db, connection, 3));

        var after = await PartitionsAsync(db, connection);
        Assert.Equal(adopter[0], after.Single(p => p.Name == "adopter"));
        Assert.Equal(
            new[] { "adopter", $"{db.Prefix}_{month.AddMonths(3):yyyy_MM}" }.Order(StringComparer.Ordinal),
            after.Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(3, await HeadroomAsync(db, connection));
        await transaction.CommitAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Headroom_stops_at_1200_for_a_partition_to_infinity()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: null);
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var month = await CurrentUtcMonthAsync(connection);
        await ExecuteAsync(
            connection,
            $"CREATE TABLE {db.Schema}.adopter PARTITION OF {db.Table} FOR VALUES FROM ('{month.AddMonths(1):yyyy-MM-dd}T00:00:00Z') TO ('infinity')");

        Assert.Equal(1200, await HeadroomAsync(db, connection));
        await transaction.CommitAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Headroom_is_0_before_the_helper_and_n_after()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: null);
        await using var connection = await db.OpenAsync();

        Assert.Equal(0, await HeadroomAsync(db, connection));
        await CreatePartitionsAsync(db, connection, 0);
        Assert.Equal(0, await HeadroomAsync(db, connection));
        await CreatePartitionsAsync(db, connection, 4);
        Assert.Equal(4, await HeadroomAsync(db, connection));
    }

    [Fact]
    public async Task Headroom_changes_nothing_and_runs_in_a_read_only_transaction()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: null, monthsAhead: 2);
        await using var connection = await db.OpenAsync();
        var before = await PartitionsAsync(db);

        await using (var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken))
        {
            await ExecuteAsync(connection, "SET TRANSACTION READ ONLY");
            Assert.Equal(2, await HeadroomAsync(db, connection));
            await transaction.CommitAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(before, await PartitionsAsync(db));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("121")]
    [InlineData("NULL")]
    public async Task Months_ahead_outside_0_to_120_throws_invalid_parameter_value(string monthsAhead)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: null);
        await using var connection = await db.OpenAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, $"SELECT {db.Object("create_partitions")}({monthsAhead})"));

        Assert.Equal(PostgresErrorCodes.InvalidParameterValue, ex.SqlState);
        Assert.Empty(await PartitionsAsync(db));
    }

    [Theory]
    [InlineData("Pacific/Kiritimati")]
    [InlineData("Pacific/Pago_Pago")]
    public async Task Non_utc_session_time_zone_creates_utc_months(string timeZone)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: null);
        await using var connection = await db.OpenAsync();

        await ExecuteAsync(connection, $"SET TimeZone = '{timeZone}'");
        var (created, month) = await CreatePartitionsInMonthAsync(db, connection, 1);
        Assert.Equal(2, created);
        Assert.Equal(1, await HeadroomAsync(db, connection));

        Assert.Equal(Expected(month, db.Prefix, 2), (await PartitionsAsync(db)).Select(p => (p.Name, p.Bound)));
    }

    [Fact]
    public async Task No_default_partition_exists()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: null, monthsAhead: 2);
        await using var connection = await db.OpenAsync();

        Assert.Equal(0u, await ScalarAsync<uint>(connection, $"SELECT partdefid FROM pg_partitioned_table WHERE partrelid = to_regclass('{db.Table}')"));
        Assert.DoesNotContain(await PartitionsAsync(db), p => p.Bound == "DEFAULT");
    }

    private static IEnumerable<(string Name, string Bound)> Expected(DateTime month, string prefix, int count) =>
        Enumerable.Range(0, count).Select(k =>
        {
            var from = month.AddMonths(k);
            return (
                $"{prefix}_{from.ToString("yyyy_MM", CultureInfo.InvariantCulture)}",
                $"FOR VALUES FROM ('{from:yyyy-MM-dd} 00:00:00+00') TO ('{from.AddMonths(1):yyyy-MM-dd} 00:00:00+00')");
        });

    private static Task<int> CreatePartitionsAsync(AuditDatabase db, NpgsqlConnection connection, int monthsAhead) =>
        ScalarAsync<int>(connection, $"SELECT {db.Object("create_partitions")}({monthsAhead})");

    private static Task<int> HeadroomAsync(AuditDatabase db, NpgsqlConnection connection) =>
        ScalarAsync<int>(connection, $"SELECT {db.Object("partition_headroom")}()");

    // Callers run in one transaction, so this month matches every later statement's now().
    private static Task<DateTime> CurrentUtcMonthAsync(NpgsqlConnection connection) =>
        ScalarAsync<DateTime>(connection, "SELECT date_trunc('month', now() AT TIME ZONE 'UTC')");

    // Helper call and month read share one statement, so they share one now().
    private static async Task<(int Created, DateTime Month)> CreatePartitionsInMonthAsync(
        AuditDatabase db, NpgsqlConnection connection, int monthsAhead)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT {db.Object("create_partitions")}({monthsAhead}), date_trunc('month', now() AT TIME ZONE 'UTC')", connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        await reader.ReadAsync(TestContext.Current.CancellationToken);
        return (reader.GetInt32(0), reader.GetDateTime(1));
    }

    // Own connection in UTC: bounds text does not depend on the test session.
    private static async Task<List<(long Oid, string Name, string Bound)>> PartitionsAsync(AuditDatabase db)
    {
        await using var connection = await db.OpenAsync();
        await ExecuteAsync(connection, "SET TimeZone = 'UTC'");
        return await PartitionsAsync(db, connection);
    }

    private static async Task<List<(long Oid, string Name, string Bound)>> PartitionsAsync(AuditDatabase db, NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand(
            $"""
            SELECT c.oid::bigint, c.relname::text, pg_get_expr(c.relpartbound, c.oid)
            FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
            WHERE i.inhparent = to_regclass('{db.Table}')
            ORDER BY c.relname
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var partitions = new List<(long, string, string)>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            partitions.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2)));
        }

        return partitions;
    }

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
