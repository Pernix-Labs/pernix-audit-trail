using System.Data;
using System.Text;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class RedactionConcurrencyTests(PostgreSqlFixture postgres)
{
    private const string V1 = """{"email": "a@example.test", "phone": "p1"}""";
    private const string V2 = """{"email": "b@example.test", "phone": "p2"}""";

    public static TheoryData<bool, bool> Setups => RedactionSql.Setups;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Read_committed_second_call_waits_and_both_redactions_survive(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await SeedAsync(db);
        await using var first = await db.OpenAsync();
        await using var second = await db.OpenAsync();
        await using var firstTx = await first.BeginTransactionAsync(IsolationLevel.ReadCommitted, Ct);
        Assert.Equal(2, await RedactionSql.RedactAsync(db, first, "person", "1", ["/email"], false, RedactionSql.At(1, 50)));

        var secondPid = second.ProcessID;
        var secondCall = Task.Run(async () =>
        {
            await using var tx = await second.BeginTransactionAsync(IsolationLevel.ReadCommitted, Ct);
            var rows = await RedactionSql.RedactAsync(db, second, "person", "1", ["/phone"], false, RedactionSql.At(1, 55));
            await tx.CommitAsync(Ct);
            return rows;
        }, Ct);
        await WaitForLockAsync(db, secondPid);
        await firstTx.CommitAsync(Ct);

        Assert.Equal(2, await secondCall);
        await using var check = await db.OpenAsync();
        Assert.Equal(
            [
                (null, """{"email": "$redacted:1", "phone": "$redacted:1"}"""),
                ("""{"email": "$redacted:1", "phone": "$redacted:1"}""", """{"email": "$redacted:2", "phone": "$redacted:2"}"""),
            ],
            await RedactionSql.SnapshotsAsync(db, check, "person", "1"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Repeatable_read_second_call_raises_40001(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await SeedAsync(db);
        await using var first = await db.OpenAsync();
        await using var second = await db.OpenAsync();
        await using var secondTx = await second.BeginTransactionAsync(IsolationLevel.RepeatableRead, Ct);
        await RedactionSql.ScalarAsync<int>(second, "SELECT 1");

        Assert.Equal(2, await RedactionSql.RedactAsync(db, first, "person", "1", ["/email"], false, RedactionSql.At(1, 50)));

        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => RedactionSql.RedactAsync(db, second, "person", "1", ["/phone"], false, RedactionSql.At(1, 55)));
        Assert.Equal(PostgresErrorCodes.SerializationFailure, ex.SqlState);
        await secondTx.RollbackAsync(Ct);

        await using var check = await db.OpenAsync();
        Assert.Equal(
            [
                (null, """{"email": "$redacted:1", "phone": "p1"}"""),
                ("""{"email": "$redacted:1", "phone": "p1"}""", """{"email": "$redacted:2", "phone": "p2"}"""),
            ],
            await RedactionSql.SnapshotsAsync(db, check, "person", "1"));
    }

    private static async Task SeedAsync(AuditDatabase db) =>
        await ReaderSeed.WriteEachAsync(
            db,
            [
                (RedactionSql.At(0), Entry(null, V1)),
                (RedactionSql.At(1), Entry(V1, V2)),
            ]);

    private static AuditEntry Entry(string? before, string after) =>
        new(
            new AuditSubject("person", "1"),
            "updated",
            new AuditActor("u1"),
            1,
            before is null ? null : AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(before)),
            AuditSnapshot.FromUtf8(Encoding.UTF8.GetBytes(after)));

    private static async Task WaitForLockAsync(AuditDatabase db, int pid)
    {
        await using var monitor = await db.OpenAsync();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await RedactionSql.ScalarAsync<long>(
            monitor, $"SELECT count(*) FROM pg_catalog.pg_stat_activity WHERE pid = {pid} AND wait_event_type = 'Lock'") == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "Second redaction never waited on the first one's row locks.");
            await Task.Delay(20, Ct);
        }
    }
}
