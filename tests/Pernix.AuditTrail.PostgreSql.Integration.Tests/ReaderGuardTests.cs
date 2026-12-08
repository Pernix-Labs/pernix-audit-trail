using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Npgsql;
using Xunit;
using static Pernix.AuditTrail.PostgreSql.Integration.Tests.ReaderSeed;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class ReaderGuardTests(PostgreSqlFixture postgres)
{
    private const string Completed = "The transaction is completed. Read inside an open transaction.";

    private static readonly DateTimeOffset ThisMonth = MidMonth();
    private static readonly AuditTimeWindow Window = new(ThisMonth.AddDays(-10), ThisMonth.AddDays(10));

    private static readonly Query Base = new("subject", new AuditSubject("order", "a"), "order", "a", ["s1"]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> ReadData() => ["subject", "subjectType", "prefix", "scopes"];

    public static TheoryData<string, string> BadFilterData() => new()
    {
        { "subject-nul", "subject" },
        { "subject-type-nul", "subject" },
        { "type-nul", "subjectType" },
        { "type-surrogate", "subjectType" },
        { "prefix-type-nul", "subjectType" },
        { "prefix-type-surrogate", "subjectType" },
        { "prefix-nul", "subjectIdPrefix" },
        { "prefix-surrogate", "subjectIdPrefix" },
        { "scope-nul", "scopes" },
        { "scope-surrogate", "scopes" },
    };

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Null_connection_throws_ArgumentNullException(string read)
    {
        var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse("audit_trail"));

        await Assert.ThrowsAsync<ArgumentNullException>("connection", () =>
            Read(reader, null!, null, Base with { Read = read }, Ct));
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Foreign_connection_throws_naming_its_type(string read)
    {
        var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse("audit_trail"));
        using var connection = new ForeignConnection();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Read(reader, connection, null, Base with { Read = read }, Ct));

        Assert.Equal(
            $"Connection type '{typeof(ForeignConnection).FullName}' is not supported. PostgreSqlAuditTrailReader requires an NpgsqlConnection.",
            exception.Message);
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Closed_connection_throws_naming_its_state(string read)
    {
        var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse("audit_trail"));
        await using var connection = new NpgsqlConnection(postgres.ConnectionString);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Read(reader, connection, null, Base with { Read = read }, Ct));

        Assert.Equal("The connection is Closed. Open it before reading.", exception.Message);
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Foreign_transaction_throws_naming_its_type(string read)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Read(reader, connection, new ForeignTransaction(), Base with { Read = read }, Ct));

        Assert.Equal(
            $"Transaction type '{typeof(ForeignTransaction).FullName}' is not supported. PostgreSqlAuditTrailReader requires an NpgsqlTransaction.",
            exception.Message);
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Committed_transaction_throws(string read)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await transaction.CommitAsync(Ct);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Read(reader, connection, transaction, Base with { Read = read }, Ct));

        Assert.Equal(Completed, exception.Message);
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Rolled_back_transaction_throws(string read)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await transaction.RollbackAsync(Ct);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Read(reader, connection, transaction, Base with { Read = read }, Ct));

        Assert.Equal(Completed, exception.Message);
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Transaction_from_another_connection_throws_and_sends_nothing(string read)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse($"{db.Schema}.missing"));
        await using var connection = await db.OpenAsync();
        await using var other = await db.OpenAsync();
        await using var transaction = await other.BeginTransactionAsync(Ct);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Read(reader, connection, transaction, Base with { Read = read }, Ct));

        Assert.Equal("The transaction belongs to another connection.", exception.Message);
        await AssertUsableAsync(other, transaction);
    }

    // The reader targets a missing table: any SQL sent would raise 42P01 and abort the transaction.
    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Cancelled_token_throws_and_sends_nothing(string read)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse($"{db.Schema}.missing"));
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Read(reader, connection, transaction, Base with { Read = read }, new CancellationToken(canceled: true)));

        await AssertUsableAsync(connection, transaction);
    }

    [Theory]
    [MemberData(nameof(BadFilterData))]
    public async Task Bad_filter_text_is_rejected_before_send(string fault, string paramName)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse($"{db.Schema}.missing"));
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);

        await Assert.ThrowsAsync<ArgumentException>(paramName, () =>
            Read(reader, connection, transaction, BadFilter(fault), Ct));

        await AssertUsableAsync(connection, transaction);
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Read_sees_uncommitted_rows_of_the_caller_transaction_and_never_commits(string read)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(ThisMonth));
        var query = Base with { Read = read };
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await writer.AppendAsync(transaction, [Entry("order", "a", "r0", scope: "s1"), Entry("order", "a", "r1", scope: "s1")], Ct);

        var page = await Read(reader, connection, transaction, query, Ct);

        Assert.Equal(["r0", "r1"], Tags(page.Records));
        Assert.Same(connection, transaction.Connection);
        await AssertUsableAsync(connection, transaction);
        await using (var outside = await db.OpenAsync())
        {
            Assert.Empty((await Read(reader, outside, null, query, Ct)).Records);
        }

        Assert.Equal(["r0", "r1"], Tags((await Read(reader, connection, transaction, query, Ct)).Records));
        await transaction.RollbackAsync(Ct);
        Assert.Empty((await Read(reader, connection, null, query, Ct)).Records);
    }

    [Fact]
    public void Subject_type_lone_surrogate_is_rejected_by_AuditSubject()
    {
        Assert.Throws<ArgumentException>("type", () => new AuditSubject("ord\uD800er", "a"));
        Assert.Throws<ArgumentException>("type", () => new AuditSubject("order\uDC00", "a"));
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Database_error_propagates_unwrapped(string read)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse($"{db.Schema}.missing"));
        await using var connection = await db.OpenAsync();

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            Read(reader, connection, null, Base with { Read = read }, Ct));

        Assert.Equal(PostgresErrorCodes.UndefinedTable, exception.SqlState);
    }

    private static Query BadFilter(string fault) => fault switch
    {
        "subject-nul" => Base with { Subject = new AuditSubject("order", "a\0b") },
        "subject-type-nul" => Base with { Subject = new AuditSubject("ord\0er", "a") },
        "type-nul" => Base with { Read = "subjectType", Type = "ord\0er" },
        "type-surrogate" => Base with { Read = "subjectType", Type = "ord\uD800er" },
        "prefix-type-nul" => Base with { Read = "prefix", Type = "ord\0er" },
        "prefix-type-surrogate" => Base with { Read = "prefix", Type = "ord\uDC00er" },
        "prefix-nul" => Base with { Read = "prefix", Prefix = "a\0b" },
        "prefix-surrogate" => Base with { Read = "prefix", Prefix = "a\uD800" },
        "scope-nul" => Base with { Read = "scopes", Scopes = ["s1", "s\0"] },
        "scope-surrogate" => Base with { Read = "scopes", Scopes = ["s1", "\uDC00s"] },
        _ => throw new ArgumentOutOfRangeException(nameof(fault)),
    };

    private static async Task AssertUsableAsync(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        await using var command = new NpgsqlCommand("SELECT 1", connection, transaction);
        Assert.Equal(1, await command.ExecuteScalarAsync(Ct));
    }

    private static Task<AuditPage> Read(
        PostgreSqlAuditTrailReader reader, DbConnection connection, DbTransaction? transaction, Query query, CancellationToken ct) =>
        query.Read switch
        {
            "subject" => reader.BySubjectAsync(
                connection, transaction, query.Subject, Window, AuditReadDirection.OldestFirst, 10, null, ct),
            "subjectType" => reader.BySubjectTypeAsync(
                connection, transaction, query.Type, Window, AuditReadDirection.OldestFirst, 10, null, ct),
            "prefix" => reader.BySubjectIdPrefixAsync(
                connection, transaction, query.Type, query.Prefix, '/', Window, AuditReadDirection.OldestFirst, 10, null, ct),
            "scopes" => reader.ByScopesAsync(
                connection, transaction, query.Scopes, false, Window, AuditReadDirection.OldestFirst, 10, null, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(query)),
        };

    private sealed record Query(string Read, AuditSubject Subject, string Type, string Prefix, string[] Scopes);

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

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();

        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
    }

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
