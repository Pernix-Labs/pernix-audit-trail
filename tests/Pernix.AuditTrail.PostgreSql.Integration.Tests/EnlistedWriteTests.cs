using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Transactions;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class EnlistedWriteTests(PostgreSqlFixture postgres)
{
    private static readonly DateTimeOffset Now = MidMonth(DateTimeOffset.UtcNow);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Completed_scope_commits_audit_and_business_rows(bool list)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        await CreateOrdersAsync(db);
        var clock = new FixedTimeProvider(Now);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, clock);

        using (var scope = Scope())
        await using (var connection = await db.OpenAsync())
        {
            await ExecuteAsync(connection, $"INSERT INTO {db.Schema}.orders VALUES (1)");
            await (list
                ? writer.AppendEnlistedAsync(connection, [Entry("1"), Entry("2")], Ct)
                : writer.AppendEnlistedAsync(connection, Entry("1"), Ct));
            scope.Complete();
        }

        Assert.Equal(list ? ["1", "2"] : ["1"], await SubjectIdsAsync(db));
        Assert.Equal(1L, await CountOrdersAsync(db));
        Assert.Equal(1, clock.Reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scope_disposed_without_complete_rolls_back_audit_and_business_rows(bool list)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        await CreateOrdersAsync(db);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));

        using (Scope())
        await using (var connection = await db.OpenAsync())
        {
            await ExecuteAsync(connection, $"INSERT INTO {db.Schema}.orders VALUES (1)");
            await (list
                ? writer.AppendEnlistedAsync(connection, [Entry("1"), Entry("2")], Ct)
                : writer.AppendEnlistedAsync(connection, Entry("1"), Ct));
        }

        Assert.Empty(await SubjectIdsAsync(db));
        Assert.Equal(0L, await CountOrdersAsync(db));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_ambient_scope_throws_naming_the_transaction_overload(bool list)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var clock = new FixedTimeProvider(Now);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, clock);
        await using var connection = await db.OpenAsync();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => list
            ? writer.AppendEnlistedAsync(connection, [Entry("1")], Ct)
            : writer.AppendEnlistedAsync(connection, Entry("1"), Ct));

        Assert.Contains("AppendAsync(DbTransaction", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, clock.Reads);
        Assert.Empty(await SubjectIdsAsync(db));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closed_connection_throws_and_is_not_opened(bool list)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        await using var opened = await db.OpenAsync();
        await using var connection = new NpgsqlConnection(opened.ConnectionString);

        using (Scope())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => list
                ? writer.AppendEnlistedAsync(connection, [Entry("1")], Ct)
                : writer.AppendEnlistedAsync(connection, Entry("1"), Ct));
            Assert.Equal(ConnectionState.Closed, connection.State);
        }

        Assert.Empty(await SubjectIdsAsync(db));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Non_npgsql_connection_throws_naming_its_type(bool list)
    {
        var writer = new PostgreSqlAuditTrailWriter(AuditTable.Parse("audit_trail"), new FixedTimeProvider(Now));
        await using var connection = new ForeignConnection();

        using (Scope())
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => list
                ? writer.AppendEnlistedAsync(connection, [Entry("1")], Ct)
                : writer.AppendEnlistedAsync(connection, Entry("1"), Ct));
            Assert.Contains(typeof(ForeignConnection).FullName!, ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Null_arguments_throw_argument_null_naming_the_parameter()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));

        using var scope = Scope();
        await using var connection = await db.OpenAsync();

        await Assert.ThrowsAsync<ArgumentNullException>("connection", () => writer.AppendEnlistedAsync(null!, Entry("1"), Ct));
        await Assert.ThrowsAsync<ArgumentNullException>("connection", () => writer.AppendEnlistedAsync(null!, [Entry("1")], Ct));
        await Assert.ThrowsAsync<ArgumentNullException>("entry", () => writer.AppendEnlistedAsync(connection, (AuditEntry)null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>("entries", () => writer.AppendEnlistedAsync(connection, (IReadOnlyList<AuditEntry>)null!, Ct));
    }

    [Fact]
    public async Task Null_element_throws_naming_its_index_and_inserts_nothing()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));

        using (var scope = Scope())
        await using (var connection = await db.OpenAsync())
        {
            var ex = await Assert.ThrowsAsync<ArgumentException>("entries", () => writer.AppendEnlistedAsync(connection, [Entry("1"), null!, Entry("3")], Ct));
            Assert.Contains("entries[1]", ex.Message, StringComparison.Ordinal);
            scope.Complete();
        }

        Assert.Empty(await SubjectIdsAsync(db));
    }

    [Fact]
    public async Task Empty_list_returns_without_contacting_the_database()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var clock = new FixedTimeProvider(Now);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, clock);

        using var scope = Scope();
        await using var connection = await db.OpenAsync();

        // An aborted transaction fails every statement with 25P02, so a sent command would throw.
        await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, "SELECT 1/0"));
        await writer.AppendEnlistedAsync(connection, [], Ct);

        Assert.Equal(0, clock.Reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelled_token_throws_and_inserts_nothing(bool list)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        var cancelled = new CancellationToken(canceled: true);

        using (var scope = Scope())
        await using (var connection = await db.OpenAsync())
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => list
                ? writer.AppendEnlistedAsync(connection, [Entry("1")], cancelled)
                : writer.AppendEnlistedAsync(connection, Entry("1"), cancelled));
            scope.Complete();
        }

        Assert.Empty(await SubjectIdsAsync(db));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Other_provider_errors_propagate_unwrapped(bool list)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        await using (var setup = await db.OpenAsync())
        {
            await ExecuteAsync(setup, $"ALTER TABLE {db.Table} ADD CONSTRAINT adopter_action_check CHECK (action <> 'forbidden')");
        }

        var forbidden = new AuditEntry(new AuditSubject("order", "1"), "forbidden", new AuditActor("u1"), 1);

        using (Scope())
        await using (var connection = await db.OpenAsync())
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => list
                ? writer.AppendEnlistedAsync(connection, [Entry("ok"), forbidden], Ct)
                : writer.AppendEnlistedAsync(connection, forbidden, Ct));
            Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
            Assert.Equal("adopter_action_check", ex.ConstraintName);
        }

        Assert.Empty(await SubjectIdsAsync(db));
    }

    private static TransactionScope Scope() => new(TransactionScopeAsyncFlowOption.Enabled);

    private static DateTimeOffset MidMonth(DateTimeOffset now) =>
        new(now.Year, now.Month, 15, 10, 20, 30, TimeSpan.Zero);

    private static AuditEntry Entry(string subjectId) =>
        new(new AuditSubject("order", subjectId), "updated", new AuditActor("u1"), 1);

    private static async Task CreateOrdersAsync(AuditDatabase db)
    {
        await using var connection = await db.OpenAsync();
        await ExecuteAsync(connection, $"CREATE TABLE {db.Schema}.orders (id int)");
    }

    private static async Task<long> CountOrdersAsync(AuditDatabase db)
    {
        await using var connection = await db.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {db.Schema}.orders", connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<List<string>> SubjectIdsAsync(AuditDatabase db)
    {
        await using var connection = await db.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT subject_id FROM {db.Table} ORDER BY id", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var ids = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private sealed class ForeignConnection : DbConnection
    {
        [AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;

        public override string Database => string.Empty;

        public override string DataSource => string.Empty;

        public override string ServerVersion => string.Empty;

        public override ConnectionState State => ConnectionState.Open;

        public override void ChangeDatabase(string databaseName)
        {
        }

        public override void Close()
        {
        }

        public override void Open()
        {
        }

        protected override DbTransaction BeginDbTransaction(System.Data.IsolationLevel isolationLevel) => throw new NotSupportedException();

        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
    }
}
