using Xunit;
using static Pernix.AuditTrail.PostgreSql.Integration.Tests.ReaderSeed;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class SubjectTypeReadTests(PostgreSqlFixture postgres)
{
    private static readonly DateTimeOffset ThisMonth = MidMonth();
    private static readonly DateTimeOffset NextMonth = MidMonth(1);
    private static readonly AuditTimeWindow Window = new(ThisMonth.AddDays(-10), NextMonth.AddDays(10));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<AuditReadDirection> DirectionData => [.. Directions];

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Returns_exactly_the_type_rows_across_two_partitions_in_direction(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var written = await WriteEachAsync(db,
        [
            (ThisMonth.AddHours(3), Entry("order", "order-1", "a")),
            (ThisMonth, Entry("order", "order-2", "b")),
            (ThisMonth, Entry("invoice", "order-1", "other-type")),
            (ThisMonth, Entry("Order", "order-1", "type-case")),
            (ThisMonth, Entry("orders", "order-1", "longer-type")),
            (ThisMonth, Entry("orde", "order-1", "shorter-type")),
            (NextMonth, Entry("order", "order-3", "c")),
            (NextMonth.AddMinutes(-5), Entry("order", "order-1", "d")),
            (NextMonth.AddDays(12), Entry("order", "order-1", "after-window")),
        ]);
        var batch = await WriteBatchAsync(db, ThisMonth.AddHours(1), [Entry("order", "order-9", "e1"), Entry("invoice", "i", "e-other"), Entry("order", "order-8", "e2")]);
        var expected = Ordered(written.Concat(batch).Where(w => w.Entry.Description is "a" or "b" or "c" or "d" or "e1" or "e2"), direction);

        var records = await ReadAsync(db, "order", direction, pageSize: 2);

        Assert.Equal(Tags(expected), Tags(records));
        Assert.Equal(expected.Select(w => w.CreatedAt), records.Select(r => r.CreatedAt));
        Assert.All(records, r => Assert.Equal("order", r.Subject.Type));
        Assert.Contains(records, r => r.CreatedAt.Month == ThisMonth.Month);
        Assert.Contains(records, r => r.CreatedAt.Month == NextMonth.Month);
    }

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task One_page_holds_every_row_when_page_size_exceeds_the_count(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var written = await WriteEachAsync(db,
        [
            (ThisMonth, Entry("order", "1", "a")),
            (NextMonth, Entry("order", "2", "b")),
            (ThisMonth, Entry("invoice", "1", "other")),
        ]);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();

        var page = await reader.BySubjectTypeAsync(connection, null, "order", Window, direction, 1000, null, Ct);

        Assert.Equal(Tags(Ordered(written.Take(2), direction)), Tags(page.Records));
        Assert.Null(page.NextCursor);
    }

    [Theory]
    [InlineData("straße")]
    [InlineData("strasse")]
    [InlineData("STRASSE")]
    [InlineData("Straße")]
    public async Task Type_matches_byte_wise(string type)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        string[] types = ["straße", "strasse", "STRASSE", "Straße"];
        await WriteEachAsync(db, [.. types.Select(t => (ThisMonth, Entry(t, "1", t)))]);

        foreach (var direction in Directions)
        {
            var records = await ReadAsync(db, type, direction, pageSize: 10);

            Assert.Equal([type], Tags(records));
        }
    }

    [Fact]
    public async Task Null_type_throws_ArgumentNullException_naming_subjectType()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();

        await Assert.ThrowsAsync<ArgumentNullException>("subjectType", () => reader.BySubjectTypeAsync(
            connection, null, null!, Window, AuditReadDirection.OldestFirst, 10, null, Ct));
    }

    [Fact]
    public async Task Empty_type_throws_ArgumentException_naming_subjectType()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();

        var exception = await Assert.ThrowsAsync<ArgumentException>("subjectType", () => reader.BySubjectTypeAsync(
            connection, null, string.Empty, Window, AuditReadDirection.OldestFirst, 10, null, Ct));

        Assert.IsNotType<ArgumentNullException>(exception);
    }

    private static async Task<IReadOnlyList<AuditRecord>> ReadAsync(AuditDatabase db, string type, AuditReadDirection direction, int pageSize)
    {
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();
        return await ReadAllAsync(cursor => reader.BySubjectTypeAsync(connection, null, type, Window, direction, pageSize, cursor, Ct));
    }
}
