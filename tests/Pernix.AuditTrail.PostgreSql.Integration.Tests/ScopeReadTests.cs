using Xunit;
using static Pernix.AuditTrail.PostgreSql.Integration.Tests.ReaderSeed;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class ScopeReadTests(PostgreSqlFixture postgres)
{
    private static readonly DateTimeOffset ThisMonth = MidMonth();
    private static readonly DateTimeOffset NextMonth = MidMonth(1);
    private static readonly AuditTimeWindow Window = new(ThisMonth.AddDays(-10), NextMonth.AddDays(10));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<AuditReadDirection> DirectionData => [.. Directions];

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Returns_only_matching_scopes_across_two_partitions(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var written = await WriteEachAsync(db,
        [
            (ThisMonth.AddHours(2), Entry("order", "1", "a", scope: "tenant-1")),
            (ThisMonth, Entry("order", "2", "b", scope: "tenant-2")),
            (ThisMonth, Entry("order", "3", "other-scope", scope: "tenant-3")),
            (ThisMonth, Entry("order", "4", "case", scope: "Tenant-1")),
            (ThisMonth, Entry("order", "5", "longer", scope: "tenant-10")),
            (ThisMonth, Entry("order", "6", "unscoped")),
            (NextMonth, Entry("invoice", "7", "c", scope: "tenant-1")),
            (NextMonth.AddMinutes(-1), Entry("order", "8", "d", scope: "tenant-2")),
            (NextMonth.AddDays(12), Entry("order", "9", "after-window", scope: "tenant-1")),
        ]);
        var batch = await WriteBatchAsync(db, ThisMonth.AddHours(1),
            [Entry("order", "10", "e1", scope: "tenant-2"), Entry("order", "11", "e-other", scope: "tenant-3"), Entry("order", "12", "e2", scope: "tenant-1")]);
        var expected = Ordered(written.Concat(batch).Where(w => w.Entry.Description is "a" or "b" or "c" or "d" or "e1" or "e2"), direction);

        var records = await ReadAsync(db, ["tenant-1", "tenant-2"], includeUnscoped: false, direction, pageSize: 2);

        Assert.Equal(Tags(expected), Tags(records));
        Assert.Equal(expected.Select(w => w.CreatedAt), records.Select(r => r.CreatedAt));
        Assert.All(records, r => Assert.Contains(r.Scope, new[] { "tenant-1", "tenant-2" }));
        Assert.Contains(records, r => r.CreatedAt.Month == ThisMonth.Month);
        Assert.Contains(records, r => r.CreatedAt.Month == NextMonth.Month);
    }

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Duplicate_scopes_return_each_row_once(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var written = await WriteEachAsync(db,
        [
            (ThisMonth, Entry("order", "1", "a", scope: "s1")),
            (ThisMonth.AddMinutes(1), Entry("order", "2", "b", scope: "s2")),
            (ThisMonth.AddMinutes(2), Entry("order", "3", "c", scope: "s1")),
        ]);

        foreach (var pageSize in new[] { 1, 2, 10 })
        {
            var records = await ReadAsync(db, ["s1", "s2", "s1", "s1", "s2"], includeUnscoped: false, direction, pageSize);

            Assert.Equal(Tags(Ordered(written, direction)), Tags(records));
        }
    }

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Null_scope_is_excluded_unless_opted_in_and_then_returned_once(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var written = await WriteEachAsync(db,
        [
            (ThisMonth, Entry("order", "1", "scoped-a", scope: "s1")),
            (ThisMonth.AddMinutes(1), Entry("order", "2", "unscoped-1")),
            (ThisMonth.AddMinutes(2), Entry("order", "3", "other", scope: "s2")),
            (NextMonth, Entry("order", "4", "unscoped-2")),
            (NextMonth.AddMinutes(1), Entry("order", "5", "scoped-b", scope: "s1")),
        ]);

        var excluded = await ReadAsync(db, ["s1"], includeUnscoped: false, direction, pageSize: 1);
        var included = await ReadAsync(db, ["s1", "s1"], includeUnscoped: true, direction, pageSize: 1);

        Assert.Equal(Tags(Ordered(written.Where(w => w.Entry.Scope == "s1"), direction)), Tags(excluded));
        Assert.Equal(Tags(Ordered(written.Where(w => w.Entry.Scope is null or "s1"), direction)), Tags(included));
        Assert.Equal(2, included.Count(r => r.Scope is null));
    }

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Unscoped_and_scoped_rows_sharing_created_at_page_once_in_keyset_order(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var before = await WriteAsync(db, ThisMonth, Entry("order", "1", "before", scope: "s1"));
        var tie = await WriteBatchAsync(db, ThisMonth.AddMinutes(1),
        [
            Entry("order", "2", "tie-unscoped-1"),
            Entry("order", "3", "tie-s1-1", scope: "s1"),
            Entry("order", "4", "tie-other", scope: "s2"),
            Entry("order", "5", "tie-unscoped-2"),
            Entry("order", "6", "tie-s1-2", scope: "s1"),
            Entry("order", "7", "tie-unscoped-3"),
        ]);
        var after = await WriteAsync(db, ThisMonth.AddMinutes(2), Entry("order", "8", "after"));
        var expected = Ordered(new[] { before }.Concat(tie).Append(after).Where(w => w.Entry.Scope is null or "s1"), direction);

        foreach (var pageSize in new[] { 1, 2 })
        {
            var records = await ReadAsync(db, ["s1"], includeUnscoped: true, direction, pageSize);

            Assert.Equal(Tags(expected), Tags(records));
            Assert.Equal(records.Count, records.Select(r => r.Id).Distinct().Count());
            var keys = records.Select(r => (r.CreatedAt, r.Id)).ToList();
            var sorted = keys.OrderBy(k => k.CreatedAt).ThenBy(k => k.Id).ToList();
            Assert.Equal(direction == AuditReadDirection.OldestFirst ? sorted : Enumerable.Reverse(sorted).ToList(), keys);
        }
    }

    [Fact]
    public async Task Set_of_100_is_accepted_and_101_rejected()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var scopes = Enumerable.Range(0, 101).Select(i => $"s{i}").ToArray();
        var written = await WriteEachAsync(db,
        [
            (ThisMonth, Entry("order", "1", "first", scope: "s0")),
            (ThisMonth.AddMinutes(1), Entry("order", "2", "last", scope: "s99")),
            (ThisMonth.AddMinutes(2), Entry("order", "3", "outside", scope: "s100")),
        ]);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();

        foreach (var direction in Directions)
        {
            var records = await ReadAllAsync(cursor => reader.ByScopesAsync(
                connection, null, scopes[..100], false, Window, direction, 1, cursor, Ct));

            Assert.Equal(Tags(Ordered(written.Take(2), direction)), Tags(records));
            await Assert.ThrowsAsync<ArgumentException>("scopes", () => reader.ByScopesAsync(
                connection, null, scopes, false, Window, direction, 10, null, Ct));
        }
    }

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Reordered_set_continues_paging_with_the_same_cursor(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var written = await WriteEachAsync(db,
        [
            (ThisMonth, Entry("order", "1", "a", scope: "s1")),
            (ThisMonth.AddMinutes(1), Entry("order", "2", "b", scope: "s2")),
            (ThisMonth.AddMinutes(2), Entry("order", "3", "c", scope: "s3")),
            (NextMonth, Entry("order", "4", "d", scope: "s2")),
            (NextMonth.AddMinutes(1), Entry("order", "5", "e")),
        ]);
        string[][] orders = [["s1", "s2", "s3"], ["s3", "s1", "s2"], ["s2", "s3", "s1", "s3"]];
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();

        foreach (var includeUnscoped in new[] { false, true })
        {
            var turn = 0;
            var records = await ReadAllAsync(cursor => reader.ByScopesAsync(
                connection, null, orders[turn++ % orders.Length], includeUnscoped, Window, direction, 1, cursor, Ct));

            var expected = Ordered(written.Where(w => includeUnscoped || w.Entry.Scope is not null), direction);
            Assert.Equal(Tags(expected), Tags(records));
            Assert.Equal(expected.Count, turn);
        }
    }

    private static async Task<IReadOnlyList<AuditRecord>> ReadAsync(
        AuditDatabase db, string[] scopes, bool includeUnscoped, AuditReadDirection direction, int pageSize)
    {
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();
        return await ReadAllAsync(cursor => reader.ByScopesAsync(
            connection, null, scopes, includeUnscoped, Window, direction, pageSize, cursor, Ct));
    }
}
