using Xunit;
using static Pernix.AuditTrail.PostgreSql.Integration.Tests.ReaderSeed;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class ExactSubjectReadTests(PostgreSqlFixture postgres)
{
    private static readonly DateTimeOffset ThisMonth = MidMonth();
    private static readonly DateTimeOffset NextMonth = MidMonth(1);
    private static readonly AuditTimeWindow Window = new(ThisMonth.AddDays(-10), NextMonth.AddDays(10));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<AuditReadDirection> DirectionData => [.. Directions];

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Returns_exactly_the_subject_rows_across_two_partitions_in_direction(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        var written = await WriteEachAsync(db,
        [
            (ThisMonth.AddHours(2), Entry("order", "order-1", "a")),
            (ThisMonth, Entry("order", "order-2", "other-id")),
            (ThisMonth, Entry("order", "order-1", "b")),
            (ThisMonth, Entry("invoice", "order-1", "other-type")),
            (ThisMonth, Entry("Order", "order-1", "type-case")),
            (ThisMonth, Entry("order", "ORDER-1", "id-case")),
            (ThisMonth, Entry("order", "order-10", "longer-id")),
            (NextMonth, Entry("order", "order-1", "c")),
            (NextMonth.AddMinutes(-1), Entry("order", "order-1", "d")),
            (ThisMonth.AddDays(-12), Entry("order", "order-1", "before-window")),
        ]);
        var batch = await WriteBatchAsync(db, NextMonth.AddHours(1), [Entry("order", "order-1", "e1"), Entry("order", "order-x", "e-other"), Entry("order", "order-1", "e2")]);
        var expected = Ordered(written.Concat(batch).Where(w => w.Entry.Description is "a" or "b" or "c" or "d" or "e1" or "e2"), direction);

        var records = await ReadAsync(db, new AuditSubject("order", "order-1"), direction, pageSize: 2);

        Assert.Equal(Tags(expected), Tags(records));
        Assert.Equal(expected.Select(w => w.CreatedAt), records.Select(r => r.CreatedAt));
        Assert.All(records, r => Assert.Equal(new AuditSubject("order", "order-1"), r.Subject));
        Assert.Contains(records, r => r.CreatedAt.Month == ThisMonth.Month);
        Assert.Contains(records, r => r.CreatedAt.Month == NextMonth.Month);
    }

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task One_page_holds_every_row_when_page_size_exceeds_the_count(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        var written = await WriteEachAsync(db,
        [
            (ThisMonth, Entry("order", "order-1", "a")),
            (NextMonth, Entry("order", "order-1", "b")),
            (ThisMonth, Entry("order", "order-2", "other")),
        ]);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();

        var page = await reader.BySubjectAsync(connection, null, new AuditSubject("order", "order-1"), Window, direction, 1000, null, Ct);

        Assert.Equal(Tags(Ordered(written.Take(2), direction)), Tags(page.Records));
        Assert.Null(page.NextCursor);
    }

    [Theory]
    [InlineData("straße")]
    [InlineData("strasse")]
    [InlineData("STRASSE")]
    [InlineData("Straße")]
    public async Task Type_and_id_match_byte_wise(string id)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        string[] ids = ["straße", "strasse", "STRASSE", "Straße"];
        await WriteEachAsync(db, [.. ids.Select(i => (ThisMonth, Entry("order", i, i))), (ThisMonth, Entry("ORDER", id, "type-case"))]);

        foreach (var direction in Directions)
        {
            var records = await ReadAsync(db, new AuditSubject("order", id), direction, pageSize: 10);

            Assert.Equal([id], Tags(records));
        }
    }

    [Fact]
    public async Task Default_subject_throws_naming_subject()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();

        await Assert.ThrowsAsync<ArgumentException>("subject", () => reader.BySubjectAsync(
            connection, null, default, Window, AuditReadDirection.OldestFirst, 10, null, Ct));
    }

    private static async Task<IReadOnlyList<AuditRecord>> ReadAsync(AuditDatabase db, AuditSubject subject, AuditReadDirection direction, int pageSize)
    {
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();
        return await ReadAllAsync(cursor => reader.BySubjectAsync(connection, null, subject, Window, direction, pageSize, cursor, Ct));
    }
}
