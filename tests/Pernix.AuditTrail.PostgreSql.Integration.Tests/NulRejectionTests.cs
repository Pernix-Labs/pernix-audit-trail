using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class NulRejectionTests(PostgreSqlFixture postgres) : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(DateTimeOffset.UtcNow.Year, DateTimeOffset.UtcNow.Month, 15, 10, 0, 0, TimeSpan.Zero);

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

    [Theory]
    [InlineData(0, "before")]
    [InlineData(2, "before")]
    [InlineData(2, "after")]
    [InlineData(0, "subject_id")]
    [InlineData(2, "comment")]
    public async Task Nul_in_entry_k_throws_with_index_k_inserts_nothing_and_leaves_the_transaction_usable(int k, string column)
    {
        var db = Track(await AuditDatabase.CreateAsync(postgres));
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        var entries = Enumerable.Range(0, 3).Select(i => i == k ? WithNul(column) : Entry($"ok{i}")).ToArray();

        await using (var connection = await db.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            var ex = await Assert.ThrowsAsync<AuditNulCharacterException>("entries", () => writer.AppendAsync(transaction, entries, Ct));
            Assert.Equal(k, ex.Index);
            Assert.Equal(column, ex.Column);

            await writer.AppendAsync(transaction, [Entry("after-guard")], Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(["after-guard"], await SubjectIdsAsync(db));
    }

    [Fact]
    public async Task Escaped_backslash_before_u0000_inserts()
    {
        var db = Track(await AuditDatabase.CreateAsync(postgres));
        var writer = new PostgreSqlAuditTrailWriter(db.Table, new FixedTimeProvider(Now));
        var entry = new AuditEntry(
            new AuditSubject("order", "1"),
            "updated",
            new AuditActor("u1"),
            1,
            before: AuditSnapshot.FromUtf8("""{"a": "\\u0000"}"""u8.ToArray()));

        await using (var connection = await db.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await writer.AppendAsync(transaction, [entry], Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var check = await db.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT before ->> 'a' FROM {db.Table}", check);
        Assert.Equal("\\u0000", (string)(await command.ExecuteScalarAsync(Ct))!);
    }

    private AuditDatabase Track(AuditDatabase db) => database = db;

    private static AuditEntry Entry(string subjectId) =>
        new(new AuditSubject("order", subjectId), "updated", new AuditActor("u1"), 1);

    private static AuditEntry WithNul(string column) => column switch
    {
        "before" => new AuditEntry(new AuditSubject("order", "bad"), "updated", new AuditActor("u1"), 1, before: Nul()),
        "after" => new AuditEntry(new AuditSubject("order", "bad"), "updated", new AuditActor("u1"), 1, after: Nul()),
        "subject_id" => Entry("b\0ad"),
        "comment" => new AuditEntry(new AuditSubject("order", "bad"), "updated", new AuditActor("u1"), 1, comment: "c\0"),
        _ => throw new ArgumentOutOfRangeException(nameof(column)),
    };

    private static AuditSnapshot Nul() => AuditSnapshot.FromUtf8("""{"a": "x\u0000"}"""u8.ToArray());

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
