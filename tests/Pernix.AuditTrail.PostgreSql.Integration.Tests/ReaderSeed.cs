using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

internal static class ReaderSeed
{
    private const int MaxPages = 10_000;

    public static IReadOnlyList<AuditReadDirection> Directions { get; } =
        [AuditReadDirection.OldestFirst, AuditReadDirection.NewestFirst];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // AuditDatabase creates partitions for the current UTC month onward.
    public static DateTimeOffset MidMonth(int monthsAhead = 0)
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.Year, now.Month, 15, 12, 0, 0, TimeSpan.Zero).AddMonths(monthsAhead);
    }

    public static AuditEntry Entry(string subjectType, string subjectId, string tag, string? scope = null) =>
        new(new AuditSubject(subjectType, subjectId), "updated", new AuditActor("u1"), 1, scope: scope, description: tag);

    public static async Task<Written> WriteAsync(AuditDatabase db, DateTimeOffset at, AuditEntry entry) =>
        (await WriteEachAsync(db, [(at, entry)]))[0];

    public static async Task<IReadOnlyList<Written>> WriteBatchAsync(AuditDatabase db, DateTimeOffset at, IReadOnlyList<AuditEntry> entries)
    {
        var clock = new FixedTimeProvider(at);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, clock);
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await writer.AppendAsync(transaction, entries, Ct);
        await transaction.CommitAsync(Ct);
        return [.. entries.Select(e => new Written(e, Stored(at)))];
    }

    public static async Task<IReadOnlyList<Written>> WriteEachAsync(AuditDatabase db, IReadOnlyList<(DateTimeOffset At, AuditEntry Entry)> rows)
    {
        var clock = new FixedTimeProvider(default);
        var writer = new PostgreSqlAuditTrailWriter(db.Table, clock);
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        var written = new List<Written>(rows.Count);
        foreach (var (at, entry) in rows)
        {
            clock.UtcNow = at;
            await writer.AppendAsync(transaction, entry, Ct);
            written.Add(new Written(entry, Stored(at)));
        }

        await transaction.CommitAsync(Ct);
        return written;
    }

    public static IReadOnlyList<Written> Ordered(IEnumerable<Written> writeOrder, AuditReadDirection direction)
    {
        var oldestFirst = writeOrder.Select((w, i) => (w, i)).OrderBy(x => x.w.CreatedAt).ThenBy(x => x.i).Select(x => x.w);
        return [.. direction == AuditReadDirection.OldestFirst ? oldestFirst : oldestFirst.Reverse()];
    }

    public static async Task<IReadOnlyList<AuditRecord>> ReadAllAsync(Func<string?, Task<AuditPage>> read)
    {
        var records = new List<AuditRecord>();
        string? cursor = null;
        for (var pages = 0; pages < MaxPages; pages++)
        {
            var page = await read(cursor);
            records.AddRange(page.Records);
            cursor = page.NextCursor;
            if (cursor is null)
            {
                return records;
            }
        }

        throw new InvalidOperationException($"Paging did not end within {MaxPages} pages.");
    }

    public static IReadOnlyList<string?> Tags(IEnumerable<Written> written) => [.. written.Select(w => w.Entry.Description)];

    public static IReadOnlyList<string?> Tags(IEnumerable<AuditRecord> records) => [.. records.Select(r => r.Description)];

    // Npgsql sends timestamptz truncated to the microsecond.
    public static DateTimeOffset Stored(DateTimeOffset at)
    {
        var utc = at.ToUniversalTime();
        return utc.AddTicks(-(utc.Ticks % 10));
    }

    internal sealed record Written(AuditEntry Entry, DateTimeOffset CreatedAt);
}
