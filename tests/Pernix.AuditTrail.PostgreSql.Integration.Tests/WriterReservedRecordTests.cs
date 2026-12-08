using System.Transactions;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class WriterReservedRecordTests(PostgreSqlFixture postgres)
{
    private static readonly DateTimeOffset Now = new(DateTimeOffset.UtcNow.Year, DateTimeOffset.UtcNow.Month, 15, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AppendAsync_single_throws_before_send()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));

        await using (var connection = await db.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            var e = await Assert.ThrowsAsync<AuditReservedRecordException>("entry", () => writer.AppendAsync(transaction, Reserved("bad"), Ct));
            Assert.Equal(-1, e.Index);
            Assert.StartsWith("entry has no before and a top-level \"$redaction\" member in after.", e.Message, StringComparison.Ordinal);

            await writer.AppendAsync(transaction, Entry("after-guard"), Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(["after-guard"], await SubjectIdsAsync(db));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task AppendAsync_list_throws_with_index_and_inserts_no_row_of_the_list(int k)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        var entries = Enumerable.Range(0, 3).Select(i => i == k ? Reserved("bad") : Entry($"ok{i}")).ToArray();

        await using (var connection = await db.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            var e = await Assert.ThrowsAsync<AuditReservedRecordException>("entries", () => writer.AppendAsync(transaction, entries, Ct));
            Assert.Equal(k, e.Index);
            Assert.StartsWith($"entries[{k}] has no before", e.Message, StringComparison.Ordinal);

            await writer.AppendAsync(transaction, [Entry("after-guard")], Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(["after-guard"], await SubjectIdsAsync(db));
    }

    [Fact]
    public async Task AppendEnlistedAsync_single_throws_before_send()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));

        using (var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        await using (var connection = await db.OpenAsync())
        {
            var e = await Assert.ThrowsAsync<AuditReservedRecordException>("entry", () => writer.AppendEnlistedAsync(connection, Reserved("bad"), Ct));
            Assert.Equal(-1, e.Index);

            await writer.AppendEnlistedAsync(connection, Entry("after-guard"), Ct);
            scope.Complete();
        }

        Assert.Equal(["after-guard"], await SubjectIdsAsync(db));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task AppendEnlistedAsync_list_throws_with_index_and_inserts_no_row_of_the_list(int k)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        var entries = Enumerable.Range(0, 3).Select(i => i == k ? Reserved("bad") : Entry($"ok{i}")).ToArray();

        using (var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        await using (var connection = await db.OpenAsync())
        {
            var e = await Assert.ThrowsAsync<AuditReservedRecordException>("entries", () => writer.AppendEnlistedAsync(connection, entries, Ct));
            Assert.Equal(k, e.Index);

            await writer.AppendEnlistedAsync(connection, [Entry("after-guard")], Ct);
            scope.Complete();
        }

        Assert.Equal(["after-guard"], await SubjectIdsAsync(db));
    }

    [Fact]
    public async Task Escaped_member_name_is_rejected()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        var entry = With("bad", before: null, after: """{"\u0024redaction": 1}""");

        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await Assert.ThrowsAsync<AuditReservedRecordException>("entry", () => writer.AppendAsync(transaction, entry, Ct));
    }

    [Fact]
    public async Task Passing_shapes_insert()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        AuditEntry[] entries =
        [
            With("before-null", before: "null", after: """{"$redaction": 1}"""),
            With("before-present", before: """{"k": 1}""", after: """{"$redaction": 1}"""),
            With("array", before: null, after: """[{"$redaction": 1}]"""),
            With("string", before: null, after: "\"$redaction\""),
            With("nested", before: null, after: """{"a": {"$redaction": 1}}"""),
            With("absent-after", before: null, after: null),
        ];

        await using (var connection = await db.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await writer.AppendAsync(transaction, entries, Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(entries.Select(e => e.Subject.Id), await SubjectIdsAsync(db));
    }

    private static AuditEntry Entry(string subjectId) =>
        new(new AuditSubject("order", subjectId), "updated", new AuditActor("u1"), 1);

    private static AuditEntry Reserved(string subjectId) => With(subjectId, before: null, after: """{"$redaction": {"paths": ["/a"]}}""");

    private static AuditEntry With(string subjectId, string? before, string? after) =>
        new(new AuditSubject("order", subjectId), "updated", new AuditActor("u1"), 1, Snapshot(before), Snapshot(after));

    private static AuditSnapshot? Snapshot(string? json) =>
        json is null ? null : AuditSnapshot.FromUtf8(System.Text.Encoding.UTF8.GetBytes(json));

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
}
