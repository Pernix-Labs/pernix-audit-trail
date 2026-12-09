using Xunit;
using static Pernix.AuditTrail.PostgreSql.Integration.Tests.ReaderSeed;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class PrefixReadTests(PostgreSqlFixture postgres)
{
    private static readonly DateTimeOffset ThisMonth = MidMonth();
    private static readonly DateTimeOffset NextMonth = MidMonth(1);
    private static readonly AuditTimeWindow Window = new(ThisMonth.AddDays(-10), NextMonth.AddDays(10));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<AuditReadDirection> DirectionData => [.. Directions];

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Prefix_matches_the_id_and_its_children_across_two_partitions(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        var written = await WriteEachAsync(db,
        [
            (ThisMonth.AddHours(2), Entry("order", "order-1", "self")),
            (ThisMonth, Entry("order", "order-1/5", "child")),
            (ThisMonth, Entry("order", "order-10", "longer-id")),
            (ThisMonth, Entry("order", "order-1x", "letter-next")),
            (ThisMonth, Entry("order", "order-1.", "dot-next")),
            (ThisMonth, Entry("order", "order-1.5", "dot-child")),
            (ThisMonth, Entry("order", "order-", "shorter-id")),
            (ThisMonth, Entry("order", "order-2/1", "other-id")),
            (ThisMonth, Entry("invoice", "order-1/5", "other-type")),
            (ThisMonth, Entry("invoice", "order-1", "other-type-self")),
            (NextMonth, Entry("order", "order-1/6", "next-month-child")),
            (NextMonth.AddMinutes(-1), Entry("order", "order-1", "next-month-self")),
            (ThisMonth.AddDays(-12), Entry("order", "order-1/7", "before-window")),
        ]);
        var expected = Ordered(written.Where(w => w.Entry.Description is "self" or "child" or "next-month-child" or "next-month-self"), direction);

        var records = await ReadAsync(db, "order", "order-1", '/', direction, pageSize: 1);

        Assert.Equal(Tags(expected), Tags(records));
        Assert.Equal(expected.Select(w => w.CreatedAt), records.Select(r => r.CreatedAt));
        Assert.All(records, r => Assert.Equal("order", r.Subject.Type));
        Assert.Contains(records, r => r.CreatedAt.Month == ThisMonth.Month);
        Assert.Contains(records, r => r.CreatedAt.Month == NextMonth.Month);
    }

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Nested_levels_match_their_own_subtree(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        await WriteEachAsync(db,
        [
            (ThisMonth, Entry("node", "a", "a")),
            (ThisMonth.AddMinutes(1), Entry("node", "a/b", "a/b")),
            (ThisMonth.AddMinutes(2), Entry("node", "a/b/c", "a/b/c")),
            (ThisMonth.AddMinutes(3), Entry("node", "a/b/c/d", "a/b/c/d")),
            (ThisMonth.AddMinutes(4), Entry("node", "a/bc", "a/bc")),
            (ThisMonth.AddMinutes(5), Entry("node", "a/b/cd", "a/b/cd")),
            (ThisMonth.AddMinutes(6), Entry("node", "ab", "ab")),
        ]);

        Assert.Equal(
            InDirection(["a", "a/b", "a/b/c", "a/b/c/d", "a/bc", "a/b/cd"], direction),
            Tags(await ReadAsync(db, "node", "a", '/', direction, pageSize: 2)));
        Assert.Equal(
            InDirection(["a/b", "a/b/c", "a/b/c/d", "a/b/cd"], direction),
            Tags(await ReadAsync(db, "node", "a/b", '/', direction, pageSize: 2)));
        Assert.Equal(
            InDirection(["a/b/c", "a/b/c/d"], direction),
            Tags(await ReadAsync(db, "node", "a/b/c", '/', direction, pageSize: 2)));
    }

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Separator_excludes_ids_with_the_byte_below_or_above_it(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        await WriteEachAsync(db,
        [
            (ThisMonth, Entry("t", "tenant", "self")),
            (ThisMonth.AddMinutes(1), Entry("t", "tenant:1", "colon-child")),
            (ThisMonth.AddMinutes(2), Entry("t", "tenant:", "colon-last")),
            (ThisMonth.AddMinutes(3), Entry("t", "tenant;1", "semicolon")),
            (ThisMonth.AddMinutes(4), Entry("t", "tenant;", "semicolon-last")),
            (ThisMonth.AddMinutes(5), Entry("t", "tenant9", "nine")),
            (ThisMonth.AddMinutes(6), Entry("t", "tenant9:1", "nine-child")),
            (ThisMonth.AddMinutes(7), Entry("t", "tenant:\uFFFF", "colon-max-bmp")),
        ]);

        var records = await ReadAsync(db, "t", "tenant", ':', direction, pageSize: 2);

        Assert.Equal(InDirection(["self", "colon-child", "colon-last", "colon-max-bmp"], direction), Tags(records));
    }

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Multi_byte_separator_and_prefix_match_byte_wise(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        await WriteEachAsync(db,
        [
            (ThisMonth, Entry("t", "ü", "u-self")),
            (ThisMonth.AddMinutes(1), Entry("t", "ü·1", "u-middot-child")),
            (ThisMonth.AddMinutes(2), Entry("t", "ü¶1", "u-below")),
            (ThisMonth.AddMinutes(3), Entry("t", "ü¸1", "u-above")),
            (ThisMonth.AddMinutes(4), Entry("t", "u·1", "plain-u")),
            (ThisMonth.AddMinutes(5), Entry("t", "Ü·1", "upper-u")),
            (ThisMonth.AddMinutes(6), Entry("t", "🍕", "emoji-self")),
            (ThisMonth.AddMinutes(7), Entry("t", "🍕→x", "emoji-arrow-child")),
            (ThisMonth.AddMinutes(8), Entry("t", "🍕→🍕", "emoji-arrow-emoji")),
            (ThisMonth.AddMinutes(9), Entry("t", "🍕←x", "emoji-below")),
            (ThisMonth.AddMinutes(10), Entry("t", "🍕↓x", "emoji-above")),
            (ThisMonth.AddMinutes(11), Entry("t", "🍔→x", "other-emoji")),
            (ThisMonth.AddMinutes(12), Entry("t", "🍕x", "emoji-no-sep")),
        ]);

        Assert.Equal(
            InDirection(["u-self", "u-middot-child"], direction),
            Tags(await ReadAsync(db, "t", "ü", '·', direction, pageSize: 1)));
        Assert.Equal(
            InDirection(["emoji-self", "emoji-arrow-child", "emoji-arrow-emoji"], direction),
            Tags(await ReadAsync(db, "t", "🍕", '→', direction, pageSize: 1)));
    }

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Like_wildcards_and_backslash_match_literally(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        await WriteEachAsync(db,
        [
            (ThisMonth, Entry("t", "a%", "percent")),
            (ThisMonth.AddMinutes(1), Entry("t", "a%/1", "percent-child")),
            (ThisMonth.AddMinutes(2), Entry("t", "ab/1", "percent-as-wildcard")),
            (ThisMonth.AddMinutes(3), Entry("t", "a_", "underscore")),
            (ThisMonth.AddMinutes(4), Entry("t", "a_/1", "underscore-child")),
            (ThisMonth.AddMinutes(5), Entry("t", "ax", "underscore-as-wildcard")),
            (ThisMonth.AddMinutes(6), Entry("t", "ax/1", "underscore-as-wildcard-child")),
            (ThisMonth.AddMinutes(7), Entry("t", "a\\", "backslash")),
            (ThisMonth.AddMinutes(8), Entry("t", "a\\/1", "backslash-child")),
            (ThisMonth.AddMinutes(9), Entry("t", "a/1", "backslash-as-escape")),
            (ThisMonth.AddMinutes(10), Entry("t", "a\\\\/1", "double-backslash")),
        ]);

        Assert.Equal(
            InDirection(["percent", "percent-child"], direction),
            Tags(await ReadAsync(db, "t", "a%", '/', direction, pageSize: 1)));
        Assert.Equal(
            InDirection(["underscore", "underscore-child"], direction),
            Tags(await ReadAsync(db, "t", "a_", '/', direction, pageSize: 1)));
        Assert.Equal(
            InDirection(["backslash", "backslash-child"], direction),
            Tags(await ReadAsync(db, "t", "a\\", '/', direction, pageSize: 1)));
    }

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Separator_inside_the_prefix_matches_literally(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        await WriteEachAsync(db,
        [
            (ThisMonth, Entry("t", "x/y", "self")),
            (ThisMonth.AddMinutes(1), Entry("t", "x/y/z", "child")),
            (ThisMonth.AddMinutes(2), Entry("t", "x", "parent")),
            (ThisMonth.AddMinutes(3), Entry("t", "x/yz", "sibling")),
        ]);

        var records = await ReadAsync(db, "t", "x/y", '/', direction, pageSize: 1);

        Assert.Equal(InDirection(["self", "child"], direction), Tags(records));
    }

    [Theory]
    [InlineData("order-1/", '/')]
    [InlineData("a:", ':')]
    [InlineData("ü·", '·')]
    [InlineData("/", '/')]
    public async Task Prefix_ending_with_the_separator_throws_naming_prefix(string prefix, char separator)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();

        foreach (var direction in Directions)
        {
            await Assert.ThrowsAsync<ArgumentException>("subjectIdPrefix", () => reader.BySubjectIdPrefixAsync(
                connection, null, "order", prefix, separator, Window, direction, 10, null, Ct));
        }
    }

    private static IReadOnlyList<string?> InDirection(IReadOnlyList<string> oldestFirst, AuditReadDirection direction) =>
        [.. direction == AuditReadDirection.OldestFirst ? oldestFirst : oldestFirst.Reverse()];

    private static async Task<IReadOnlyList<AuditRecord>> ReadAsync(
        AuditDatabase db, string subjectType, string prefix, char separator, AuditReadDirection direction, int pageSize)
    {
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();
        return await ReadAllAsync(cursor => reader.BySubjectIdPrefixAsync(
            connection, null, subjectType, prefix, separator, Window, direction, pageSize, cursor, Ct));
    }
}
