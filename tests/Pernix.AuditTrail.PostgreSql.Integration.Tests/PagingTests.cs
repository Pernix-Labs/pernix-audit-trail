using Npgsql;
using Xunit;
using static Pernix.AuditTrail.PostgreSql.Integration.Tests.ReaderSeed;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class PagingTests(PostgreSqlFixture postgres)
{
    private static readonly DateTimeOffset ThisMonth = MidMonth();
    private static readonly DateTimeOffset NextMonth = MidMonth(1);
    private static readonly AuditTimeWindow Window = new(ThisMonth.AddDays(-10), NextMonth.AddDays(10));

    private static readonly string[] Reads = ["subject", "subjectType", "prefix", "scopes"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, AuditReadDirection> ReadData()
    {
        var data = new TheoryData<string, AuditReadDirection>();
        foreach (var read in Reads)
        {
            foreach (var direction in Directions)
            {
                data.Add(read, direction);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Every_page_size_returns_every_row_once_in_order(string read, AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        var expected = Ordered(await SeedAsync(db), direction);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();

        foreach (var pageSize in new[] { 1, 2, expected.Count - 1, expected.Count, expected.Count + 1, 1000 })
        {
            var pages = await PagesAsync(reader, connection, read, direction, _ => pageSize);

            var records = pages.SelectMany(p => p.Records).ToList();
            Assert.Equal(Tags(expected), Tags(records));
            Assert.Equal(expected.Select(w => w.CreatedAt), records.Select(r => r.CreatedAt));
            Assert.Equal(records.Count, records.Select(r => r.Id).Distinct().Count());
            AssertKeysetOrder(records, direction);
            Assert.Equal((expected.Count + pageSize - 1) / pageSize, pages.Count);
            Assert.All(pages.Take(pages.Count - 1), p => Assert.Equal(pageSize, p.Records.Count));
            Assert.All(pages.Take(pages.Count - 1), p => Assert.NotNull(p.NextCursor));
            Assert.Null(pages[^1].NextCursor);
        }
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task First_page_holding_exactly_page_size_rows_and_no_more_has_null_cursor(string read, AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        var written = await SeedAsync(db);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();

        var page = await Read(reader, connection, read, direction, written.Count, null);

        Assert.Equal(Tags(Ordered(written, direction)), Tags(page.Records));
        Assert.Null(page.NextCursor);
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Batch_rows_sharing_created_at_page_by_id(string read, AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        var before = await WriteAsync(db, ThisMonth.AddMinutes(-1), Match("before"));
        var batch = await WriteBatchAsync(db, ThisMonth, [.. Enumerable.Range(0, 5).Select(i => Match($"batch-{i}"))]);
        var after = await WriteAsync(db, ThisMonth.AddMinutes(1), Match("after"));
        var expected = Ordered([before, .. batch, after], direction);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();

        foreach (var pageSize in new[] { 1, 2, 3 })
        {
            var pages = await PagesAsync(reader, connection, read, direction, _ => pageSize);

            var records = pages.SelectMany(p => p.Records).ToList();
            Assert.Equal(Tags(expected), Tags(records));
            AssertKeysetOrder(records, direction);
            Assert.Equal(5, records.Count(r => r.CreatedAt == Stored(ThisMonth)));
        }
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Page_size_changed_mid_paging_continues_without_gap_or_duplicate(string read, AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        var expected = Ordered(await SeedAsync(db), direction);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();
        int[] sizes = [1, 3, 2, 1000];

        var pages = await PagesAsync(reader, connection, read, direction, turn => sizes[Math.Min(turn, sizes.Length - 1)]);

        Assert.Equal(Tags(expected), Tags(pages.SelectMany(p => p.Records)));
        Assert.Equal([1, 3, 2, expected.Count - 6], pages.Select(p => p.Records.Count));
        Assert.Null(pages[^1].NextCursor);
    }

    // Matching rows fit all four reads: subject order/a, prefix "a" with ':', scope s1. Noise fits none.
    private static async Task<IReadOnlyList<Written>> SeedAsync(AuditDatabase db)
    {
        var written = await WriteEachAsync(db,
        [
            (ThisMonth.AddMinutes(5), Match("m1")),
            (ThisMonth.AddMinutes(-5), Match("m0")),
            (ThisMonth.AddMinutes(5), Match("m1-tie")),
            (ThisMonth, Entry("invoice", "a", "other-type", scope: "s2")),
            (ThisMonth, Entry("invoice", "a:1", "other-type-unscoped")),
            (NextMonth, Match("n0")),
            (NextMonth.AddMinutes(-1), Match("n-1")),
            (NextMonth.AddDays(12), Match("after-window")),
        ]);
        var batch = await WriteBatchAsync(db, ThisMonth.AddMinutes(5), [Match("b0"), Match("b1"), Match("b2")]);
        return [.. written.Concat(batch).Where(w => w.Entry.Description is not ("other-type" or "other-type-unscoped" or "after-window"))];
    }

    private static AuditEntry Match(string tag) => Entry("order", "a", tag, scope: "s1");

    private static void AssertKeysetOrder(IReadOnlyList<AuditRecord> records, AuditReadDirection direction)
    {
        for (var i = 1; i < records.Count; i++)
        {
            var (previous, current) = (records[i - 1], records[i]);
            var order = previous.CreatedAt != current.CreatedAt
                ? previous.CreatedAt.CompareTo(current.CreatedAt)
                : previous.Id.CompareTo(current.Id);
            Assert.True(direction == AuditReadDirection.OldestFirst ? order < 0 : order > 0, $"Row {i} is out of keyset order.");
        }
    }

    private static async Task<List<AuditPage>> PagesAsync(
        PostgreSqlAuditTrailReader reader, NpgsqlConnection connection, string read, AuditReadDirection direction, Func<int, int> pageSize)
    {
        var pages = new List<AuditPage>();
        await ReadAllAsync(async c =>
        {
            var page = await Read(reader, connection, read, direction, pageSize(pages.Count), c);
            pages.Add(page);
            return page;
        });
        return pages;
    }

    private static Task<AuditPage> Read(
        PostgreSqlAuditTrailReader reader,
        NpgsqlConnection connection,
        string read,
        AuditReadDirection direction,
        int pageSize,
        string? cursor) => read switch
        {
            "subject" => reader.BySubjectAsync(connection, null, new AuditSubject("order", "a"), Window, direction, pageSize, cursor, Ct),
            "subjectType" => reader.BySubjectTypeAsync(connection, null, "order", Window, direction, pageSize, cursor, Ct),
            "prefix" => reader.BySubjectIdPrefixAsync(connection, null, "order", "a", ':', Window, direction, pageSize, cursor, Ct),
            "scopes" => reader.ByScopesAsync(connection, null, ["s1"], false, Window, direction, pageSize, cursor, Ct),
            _ => throw new ArgumentOutOfRangeException(nameof(read)),
        };
}
