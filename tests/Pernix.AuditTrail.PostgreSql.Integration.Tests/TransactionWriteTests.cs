using System.Data;
using System.Data.Common;
using System.Text;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class TransactionWriteTests(PostgreSqlFixture postgres)
{
    private static readonly DateTimeOffset Now = MidMonth(DateTimeOffset.UtcNow);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Ctor_rejects_default_table_and_null_clock()
    {
        Assert.Throws<ArgumentException>("table", () => new PostgreSqlAuditTrailWriter(default, TimeProvider.System));
        Assert.Throws<ArgumentNullException>("timeProvider", () => new PostgreSqlAuditTrailWriter(AuditTable.Parse("audit_trail"), null!));
    }

    [Fact]
    public async Task Single_entry_inserts_one_row_stamped_from_the_clock()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var clock = new FixedTimeProvider(Now);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, clock);

        await using (var connection = await db.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await writer.AppendAsync(transaction, Entry("1"), Ct);
            await transaction.CommitAsync(Ct);
        }

        var row = Assert.Single(await ReadRowsAsync(db));
        Assert.Equal("1", row.SubjectId);
        Assert.Equal(Now.UtcDateTime, row.CreatedAt);
        Assert.Equal(1, clock.Reads);
    }

    [Fact]
    public async Task List_inserts_rows_with_ids_in_list_order_and_one_created_at()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var clock = new FixedTimeProvider(Now);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, clock);
        var entries = Enumerable.Range(0, 20).Select(i => Entry($"k{20 - i:D2}")).ToArray();

        await using (var connection = await db.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await writer.AppendAsync(transaction, entries, Ct);
            await transaction.CommitAsync(Ct);
        }

        var rows = await ReadRowsAsync(db);
        Assert.Equal(entries.Select(e => e.Subject.Id), rows.Select(r => r.SubjectId));
        Assert.All(rows, r => Assert.Equal(Now.UtcDateTime, r.CreatedAt));
        Assert.Equal(1, clock.Reads);
    }

    [Fact]
    public async Task Empty_list_returns_without_contacting_the_database()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var clock = new FixedTimeProvider(Now);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, clock);
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);

        // An aborted transaction fails every statement with 25P02, so a sent command would throw.
        await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, "SELECT 1/0"));
        await writer.AppendAsync(transaction, [], Ct);

        Assert.Equal(0, clock.Reads);
    }

    [Fact]
    public async Task Null_arguments_throw_argument_null_naming_the_parameter()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);

        await Assert.ThrowsAsync<ArgumentNullException>("transaction", () => writer.AppendAsync(null!, Entry("1"), Ct));
        await Assert.ThrowsAsync<ArgumentNullException>("transaction", () => writer.AppendAsync(null!, [Entry("1")], Ct));
        await Assert.ThrowsAsync<ArgumentNullException>("entry", () => writer.AppendAsync(transaction, (AuditEntry)null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>("entries", () => writer.AppendAsync(transaction, (IReadOnlyList<AuditEntry>)null!, Ct));
    }

    [Fact]
    public async Task Null_element_throws_naming_its_index_and_inserts_nothing()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));

        await using (var connection = await db.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            var ex = await Assert.ThrowsAsync<ArgumentException>("entries", () => writer.AppendAsync(transaction, [Entry("1"), null!, Entry("3")], Ct));
            Assert.Contains("entries[1]", ex.Message, StringComparison.Ordinal);
            await transaction.CommitAsync(Ct);
        }

        Assert.Empty(await ReadRowsAsync(db));
    }

    [Fact]
    public async Task Non_npgsql_transaction_throws_naming_its_type()
    {
        var writer = new PostgreSqlAuditTrailWriter(AuditTable.Parse("audit_trail"), new FixedTimeProvider(Now));
        var transaction = new ForeignTransaction();

        var single = await Assert.ThrowsAsync<InvalidOperationException>(() => writer.AppendAsync(transaction, Entry("1"), Ct));
        var list = await Assert.ThrowsAsync<InvalidOperationException>(() => writer.AppendAsync(transaction, [Entry("1")], Ct));

        Assert.Contains(typeof(ForeignTransaction).FullName!, single.Message, StringComparison.Ordinal);
        Assert.Contains(typeof(ForeignTransaction).FullName!, list.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Completed_transaction_throws_and_inserts_nothing(bool commit, bool list)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        if (commit)
        {
            await transaction.CommitAsync(Ct);
        }
        else
        {
            await transaction.RollbackAsync(Ct);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => list
            ? writer.AppendAsync(transaction, [Entry("1")], Ct)
            : writer.AppendAsync(transaction, Entry("1"), Ct));

        Assert.Empty(await ReadRowsAsync(db));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelled_token_throws_and_inserts_nothing(bool list)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        var cancelled = new CancellationToken(canceled: true);

        await using (var connection = await db.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => list
                ? writer.AppendAsync(transaction, [Entry("1")], cancelled)
                : writer.AppendAsync(transaction, Entry("1"), cancelled));
            await transaction.CommitAsync(Ct);
        }

        Assert.Empty(await ReadRowsAsync(db));
    }

    [Fact]
    public async Task Every_column_round_trips_and_absent_and_null_snapshots_stay_distinct()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        const string json = """{"b": 1, "a": [true, null, "xé"]}""";
        var full = new AuditEntry(
            new AuditSubject("order", "o-1"),
            "updated",
            new AuditActor("u1", "user", "u2"),
            3,
            before: AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(json)),
            after: AuditSnapshot.FromUtf8("null"u8.ToArray()),
            scope: "tenant",
            correlationId: "c1",
            source: "api",
            description: "d",
            comment: "c");
        var sparse = new AuditEntry(new AuditSubject("order", "o-2"), "created", new AuditActor("u1"), 1);

        await using (var connection = await db.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await writer.AppendAsync(transaction, [full, sparse], Ct);
            await transaction.CommitAsync(Ct);
        }

        var rows = await ReadRowsAsync(db);
        Assert.Equal(
            new AuditRow(rows[0].Id, Now.UtcDateTime, "order", "o-1", "updated", "u1", "user", "u2", "tenant", "c1", "api", 3, "d", "c", rows[0].Before, "null"),
            rows[0]);
        Assert.Equal(
            new AuditRow(rows[1].Id, Now.UtcDateTime, "order", "o-2", "created", "u1", null, null, null, null, null, 1, null, null, null, null),
            rows[1]);

        await using var check = await db.OpenAsync();
        Assert.True(await ScalarAsync<bool>(check, $"SELECT before = '{json}'::jsonb FROM {db.Table} WHERE subject_id = 'o-1'"));
        Assert.Equal("null", await ScalarAsync<string>(check, $"SELECT jsonb_typeof(after) FROM {db.Table} WHERE subject_id = 'o-1'"));
        Assert.True(await ScalarAsync<bool>(check, $"SELECT before IS NULL AND after IS NULL FROM {db.Table} WHERE subject_id = 'o-2'"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_audit_insert_rolls_back_the_business_write(bool list)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: null);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        await using var connection = await db.OpenAsync();
        await ExecuteAsync(connection, $"CREATE TABLE {db.Schema}.orders (id int)");

        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await ExecuteAsync(connection, $"INSERT INTO {db.Schema}.orders VALUES (1)");
            var ex = await Assert.ThrowsAsync<AuditPartitionMissingException>(() => list
                ? writer.AppendAsync(transaction, [Entry("1"), Entry("2")], Ct)
                : writer.AppendAsync(transaction, Entry("1"), Ct));
            Assert.IsType<PostgresException>(ex.InnerException);
            Assert.Equal(db.Table.ToString(), ex.Table.ToString());
            Assert.False(ex.IsTransient);
            // PostgreSQL answers COMMIT of an aborted transaction with ROLLBACK.
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(0L, await ScalarAsync<long>(connection, $"SELECT count(*) FROM {db.Schema}.orders"));
        Assert.Empty(await ReadRowsAsync(db));
    }

    [Fact]
    public async Task Other_provider_errors_propagate_unwrapped()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        var missing = new PostgreSqlAuditTrailWriter(AuditTable.Parse($"{db.Schema}.no_such_table"), new FixedTimeProvider(Now));
        await using var connection = await db.OpenAsync();
        await ExecuteAsync(connection, $"ALTER TABLE {db.Table} ADD CONSTRAINT adopter_check CHECK (action <> 'forbidden')");

        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            var check = await Assert.ThrowsAsync<PostgresException>(() => writer.AppendAsync(
                transaction, new AuditEntry(new AuditSubject("order", "1"), "forbidden", new AuditActor("u1"), 1), Ct));
            Assert.Equal(PostgresErrorCodes.CheckViolation, check.SqlState);
        }

        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            var undefined = await Assert.ThrowsAsync<PostgresException>(() => missing.AppendAsync(transaction, [Entry("1")], Ct));
            Assert.Equal(PostgresErrorCodes.UndefinedTable, undefined.SqlState);
        }
    }

    [Fact]
    public async Task One_writer_serves_concurrent_transactions_without_crosstalk()
    {
        const int count = 8;
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        var connections = new NpgsqlConnection[count];
        var transactions = new NpgsqlTransaction[count];
        for (var i = 0; i < count; i++)
        {
            connections[i] = await db.OpenAsync();
            transactions[i] = await connections[i].BeginTransactionAsync(Ct);
        }

        try
        {
            // Every transaction is open before any append starts, so the appends overlap.
            await Task.WhenAll(Enumerable.Range(0, count).Select(i => Task.Run(async () =>
            {
                if (i % 2 == 0)
                {
                    await writer.AppendAsync(transactions[i], Entry($"t{i}-0", $"a{i}"), Ct);
                    await writer.AppendAsync(transactions[i], [Entry($"t{i}-1", $"a{i}"), Entry($"t{i}-2", $"a{i}")], Ct);
                }
                else
                {
                    await writer.AppendAsync(transactions[i], [Entry($"t{i}-0", $"a{i}"), Entry($"t{i}-1", $"a{i}")], Ct);
                    await writer.AppendAsync(transactions[i], Entry($"t{i}-2", $"a{i}"), Ct);
                }
            }, Ct)));

            for (var i = 0; i < count; i++)
            {
                if (i == count - 1)
                {
                    await transactions[i].RollbackAsync(Ct);
                }
                else
                {
                    await transactions[i].CommitAsync(Ct);
                }
            }
        }
        finally
        {
            for (var i = 0; i < count; i++)
            {
                await transactions[i].DisposeAsync();
                await connections[i].DisposeAsync();
            }
        }

        var rows = await ReadRowsAsync(db);
        Assert.All(rows, r => Assert.Equal(Now.UtcDateTime, r.CreatedAt));
        for (var i = 0; i < count; i++)
        {
            var action = $"a{i}";
            string[] expected = i == count - 1 ? [] : [$"t{i}-0", $"t{i}-1", $"t{i}-2"];
            Assert.Equal(expected, rows.Where(r => r.Action == action).Select(r => r.SubjectId));
            Assert.All(rows.Where(r => r.SubjectId.StartsWith($"t{i}-", StringComparison.Ordinal)), r => Assert.Equal(action, r.Action));
        }

        Assert.Equal((count - 1) * 3, rows.Count);
    }

    private static DateTimeOffset MidMonth(DateTimeOffset now) =>
        new DateTimeOffset(now.Year, now.Month, 15, 10, 20, 30, TimeSpan.Zero).AddTicks(1_234_560);

    private static AuditEntry Entry(string subjectId, string action = "updated") =>
        new(new AuditSubject("order", subjectId), action, new AuditActor("u1"), 1);

    private static async Task<List<AuditRow>> ReadRowsAsync(AuditDatabase db)
    {
        await using var connection = await db.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"""
            SELECT id, created_at, subject_type, subject_id, action, actor_id, actor_type, on_behalf_of, scope,
                   correlation_id, source, state_schema, description, comment, before::text, after::text
            FROM {db.Table} ORDER BY id
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<AuditRow>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new AuditRow(
                reader.GetInt64(0),
                reader.GetFieldValue<DateTime>(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                Nullable(reader, 6),
                Nullable(reader, 7),
                Nullable(reader, 8),
                Nullable(reader, 9),
                Nullable(reader, 10),
                reader.GetInt32(11),
                Nullable(reader, 12),
                Nullable(reader, 13),
                Nullable(reader, 14),
                Nullable(reader, 15)));
        }

        return rows;
    }

    private static string? Nullable(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private sealed record AuditRow(
        long Id,
        DateTime CreatedAt,
        string SubjectType,
        string SubjectId,
        string Action,
        string ActorId,
        string? ActorType,
        string? OnBehalfOf,
        string? Scope,
        string? CorrelationId,
        string? Source,
        int StateSchema,
        string? Description,
        string? Comment,
        string? Before,
        string? After);

    private sealed class ForeignTransaction : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

        protected override DbConnection? DbConnection => null;

        public override void Commit()
        {
        }

        public override void Rollback()
        {
        }
    }
}
