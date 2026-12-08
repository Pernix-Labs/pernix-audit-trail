using System.Globalization;
using System.Transactions;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class WriterPartitionTests(PostgreSqlFixture postgres) : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = MidMonth(DateTimeOffset.UtcNow);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AuditDatabase? database;

    // Each schema has its own pool. Clearing it keeps the suite under the server max_connections.
    public async ValueTask DisposeAsync()
    {
        if (database is not null)
        {
            await using var connection = await database.OpenAsync();
            NpgsqlConnection.ClearPool(connection);
        }
    }

    [Fact]
    public async Task Rows_land_in_the_partition_of_their_created_at_month()
    {
        var db = Track(await AuditDatabase.CreateAsync(postgres, monthsAhead: 1));
        var clock = new FixedTimeProvider(Now);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, clock);
        var next = Now.AddMonths(1);

        await using (var connection = await db.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await writer.AppendAsync(transaction, Entry("current"), Ct);
            clock.UtcNow = next;
            await writer.AppendAsync(transaction, [Entry("next-a"), Entry("next-b")], Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var check = await db.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"SELECT t.subject_id, c.relname FROM {db.Table} t JOIN pg_catalog.pg_class c ON c.oid = t.tableoid::regclass ORDER BY t.id",
            check);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<(string, string)>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        Assert.Equal(
            [("current", Partition(db, Now)), ("next-a", Partition(db, next)), ("next-b", Partition(db, next))],
            rows);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Uncovered_month_throws_named_error_and_rolls_back_the_business_write_in_a_transaction(bool list)
    {
        var db = Track(await AuditDatabase.CreateAsync(postgres, monthsAhead: 1));
        await CreateOrdersAsync(db);
        var uncovered = Now.AddMonths(6);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(uncovered));

        await using (var connection = await db.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await ExecuteAsync(connection, $"INSERT INTO {db.Schema}.orders VALUES (1)");
            var ex = await Assert.ThrowsAsync<AuditPartitionMissingException>(() => list
                ? writer.AppendAsync(transaction, [Entry("1"), Entry("2")], Ct)
                : writer.AppendAsync(transaction, Entry("1"), Ct));
            AssertMissingPartition(ex, db, uncovered);

            // PostgreSQL answers COMMIT of an aborted transaction with ROLLBACK.
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(0L, await CountAsync(db, $"{db.Schema}.orders"));
        Assert.Equal(0L, await CountAsync(db, db.Table.ToString()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Uncovered_month_throws_named_error_and_rolls_back_the_business_write_in_a_scope(bool list)
    {
        var db = Track(await AuditDatabase.CreateAsync(postgres, monthsAhead: 1));
        await CreateOrdersAsync(db);
        var uncovered = Now.AddMonths(6);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(uncovered));

        // Completing the scope after the failure still cannot commit the business write.
        var disposal = await Record.ExceptionAsync(async () =>
        {
            using var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
            await using var connection = await db.OpenAsync();
            await ExecuteAsync(connection, $"INSERT INTO {db.Schema}.orders VALUES (1)");
            var ex = await Assert.ThrowsAsync<AuditPartitionMissingException>(() => list
                ? writer.AppendEnlistedAsync(connection, [Entry("1"), Entry("2")], Ct)
                : writer.AppendEnlistedAsync(connection, Entry("1"), Ct));
            AssertMissingPartition(ex, db, uncovered);
            scope.Complete();
        });

        Assert.True(disposal is null or TransactionException, disposal?.ToString());
        Assert.Equal(0L, await CountAsync(db, $"{db.Schema}.orders"));
        Assert.Equal(0L, await CountAsync(db, db.Table.ToString()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Adopter_check_constraint_violation_propagates_as_raw_postgres_exception(bool list)
    {
        var db = Track(await AuditDatabase.CreateAsync(postgres, monthsAhead: 1));
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        await using var connection = await db.OpenAsync();
        await ExecuteAsync(connection, $"ALTER TABLE {db.Table} ADD CONSTRAINT adopter_action_check CHECK (action <> 'forbidden')");
        var forbidden = new AuditEntry(new AuditSubject("order", "1"), "forbidden", new AuditActor("u1"), 1);

        await using var transaction = await connection.BeginTransactionAsync(Ct);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => list
            ? writer.AppendAsync(transaction, [Entry("ok"), forbidden], Ct)
            : writer.AppendAsync(transaction, forbidden, Ct));

        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal("adopter_action_check", ex.ConstraintName);
    }

    private static void AssertMissingPartition(AuditPartitionMissingException ex, AuditDatabase db, DateTimeOffset createdAt)
    {
        var inner = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal(PostgresErrorCodes.CheckViolation, inner.SqlState);
        Assert.Equal(db.Table.ToString(), ex.Table.ToString());
        Assert.DoesNotContain(createdAt.ToString("yyyy-MM", CultureInfo.InvariantCulture), ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(createdAt.ToString("HH:mm", CultureInfo.InvariantCulture), ex.Message, StringComparison.Ordinal);
    }

    private static string Partition(AuditDatabase db, DateTimeOffset month) =>
        $"{db.Prefix}_{month.ToString("yyyy_MM", CultureInfo.InvariantCulture)}";

    private static DateTimeOffset MidMonth(DateTimeOffset now) =>
        new(now.Year, now.Month, 15, 10, 20, 30, TimeSpan.Zero);

    private AuditDatabase Track(AuditDatabase db) => database = db;

    private static AuditEntry Entry(string subjectId) =>
        new(new AuditSubject("order", subjectId), "updated", new AuditActor("u1"), 1);

    private static async Task CreateOrdersAsync(AuditDatabase db)
    {
        await using var connection = await db.OpenAsync();
        await ExecuteAsync(connection, $"CREATE TABLE {db.Schema}.orders (id int)");
    }

    private static async Task<long> CountAsync(AuditDatabase db, string table)
    {
        await using var connection = await db.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table}", connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
