using System.Security.Cryptography;
using Npgsql;
using Xunit;
using static Pernix.AuditTrail.PostgreSql.Integration.Tests.ReaderSeed;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class CursorRejectionTests(PostgreSqlFixture postgres)
{
    private const int PayloadLength = 33;
    private const int ChecksumOffset = 27;
    private const int ChecksumLength = 6;

    private static readonly DateTimeOffset ThisMonth = MidMonth();
    private static readonly AuditTimeWindow Window = new(ThisMonth.AddDays(-10), ThisMonth.AddDays(10));

    private static readonly Query Base = new("subject", new AuditSubject("order", "a"), "order", "a", ':', ["s1", "s2"], false, Window, AuditReadDirection.OldestFirst);

    private static readonly string[] Reads = ["subject", "subjectType", "prefix", "scopes"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, string> KindData()
    {
        var data = new TheoryData<string, string>();
        foreach (var from in Reads)
        {
            foreach (var to in Reads.Where(r => r != from))
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    public static TheoryData<string> MismatchData() =>
    [
        "subject-id", "subject-type", "type-filter", "prefix", "separator", "prefix-type", "scope-set", "include-unscoped",
        "window-from", "window-to", "direction",
    ];

    private static readonly string[] Tampers =
    [
        "flipped-byte", "flipped-checksum", "flipped-char", "truncated", "truncated-block", "extended", "extended-block",
        "wrong-version", "wrong-version-valid-checksum", "non-base64", "standard-base64", "padded", "empty",
    ];

    public static TheoryData<string> TamperData() => [.. Tampers];

    [Theory]
    [MemberData(nameof(KindData))]
    public async Task Cursor_from_another_read_kind_is_rejected(string from, string to)
    {
        using var db = await SeededAsync();
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();
        var cursor = await CursorAsync(reader, connection, Base with { Read = from });

        await AssertRejectedAsync(() => Read(reader, connection, null, Base with { Read = to }, cursor));
    }

    [Theory]
    [MemberData(nameof(MismatchData))]
    public async Task Cursor_from_another_filter_window_or_direction_is_rejected(string change)
    {
        using var db = await SeededAsync();
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();
        var (issued, used) = Mismatch(change);
        var cursor = await CursorAsync(reader, connection, issued);

        await AssertRejectedAsync(() => Read(reader, connection, null, used, cursor));
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Cursor_from_another_table_is_rejected(string read)
    {
        using var db = await SeededAsync();
        using var other = await SeededAsync();
        var query = Base with { Read = read };
        await using var connection = await db.OpenAsync();
        var cursor = await CursorAsync(new PostgreSqlAuditTrailReader(db.Table), connection, query);
        var otherReader = new PostgreSqlAuditTrailReader(other.Table);
        await using var otherConnection = await other.OpenAsync();

        Assert.NotNull((await Read(otherReader, otherConnection, null, query, null)).NextCursor);
        await AssertRejectedAsync(() => Read(otherReader, otherConnection, null, query, cursor));
    }

    [Fact]
    public async Task Cursor_from_unqualified_table_is_rejected_by_qualified_reader()
    {
        using var db = await SeededAsync(qualified: false);
        await using var connection = await db.OpenAsync();
        var cursor = await CursorAsync(new PostgreSqlAuditTrailReader(AuditTable.Parse(db.Table.Name)), connection, Base);
        var qualified = new PostgreSqlAuditTrailReader(AuditTable.Parse($"{db.Schema}.{db.Table.Name}"));

        Assert.NotNull((await Read(qualified, connection, null, Base, null)).NextCursor);
        await AssertRejectedAsync(() => Read(qualified, connection, null, Base, cursor));
    }

    [Theory]
    [MemberData(nameof(TamperData))]
    public async Task Tampered_cursor_is_rejected(string tamper)
    {
        using var db = await SeededAsync();
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();
        var cursor = await CursorAsync(reader, connection, Base);

        Assert.NotNull((await Read(reader, connection, null, Base, cursor)).Records);
        await AssertRejectedAsync(() => Read(reader, connection, null, Base, Tamper(cursor, tamper)));
    }

    public static TheoryData<string> ReadData() => [.. Reads];

    public static TheoryData<string> NoSqlData() => [.. Tampers, "table", "kind", "filter", "window", "direction"];

    // The reader targets a missing table: any SQL sent would raise 42P01 and abort the transaction.
    [Theory]
    [MemberData(nameof(NoSqlData))]
    public async Task Rejected_cursor_sends_no_sql(string fault)
    {
        using var db = await SeededAsync();
        var missing = AuditTable.Parse($"{db.Schema}.missing");
        var reader = new PostgreSqlAuditTrailReader(missing);
        await using var connection = await db.OpenAsync();
        var issued = await CursorAsync(new PostgreSqlAuditTrailReader(db.Table), connection, Base);
        var valid = Encode(missing, Base, ReadKind.Subject, Base.Direction);
        var cursor = fault switch
        {
            "table" => issued,
            "kind" => Encode(missing, Base, ReadKind.SubjectType, Base.Direction),
            "filter" => Encode(missing, Base with { Subject = new AuditSubject("order", "b") }, ReadKind.Subject, Base.Direction),
            "window" => Encode(missing, Base with { Window = new AuditTimeWindow(Window.From, Window.To.AddTicks(10)) }, ReadKind.Subject, Base.Direction),
            "direction" => Encode(missing, Base, ReadKind.Subject, AuditReadDirection.NewestFirst),
            _ => Tamper(valid, fault),
        };
        await using var transaction = await connection.BeginTransactionAsync(Ct);

        await AssertRejectedAsync(() => Read(reader, connection, transaction, Base, cursor));

        await using var command = new NpgsqlCommand("SELECT 1", connection, transaction);
        Assert.Equal(1, await command.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Valid_cursor_on_missing_table_sends_sql_and_aborts_the_transaction()
    {
        using var db = await AuditDatabase.CreateAsync(postgres, fixedMonths: 1);
        var missing = AuditTable.Parse($"{db.Schema}.missing");
        var reader = new PostgreSqlAuditTrailReader(missing);
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            Read(reader, connection, transaction, Base, Encode(missing, Base, ReadKind.Subject, Base.Direction)));

        Assert.Equal(PostgresErrorCodes.UndefinedTable, exception.SqlState);
        await using var command = new NpgsqlCommand("SELECT 1", connection, transaction);
        var aborted = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteScalarAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InFailedSqlTransaction, aborted.SqlState);
    }

    private static (Query Issued, Query Used) Mismatch(string change)
    {
        var subject = Base with { Read = "subject" };
        var type = Base with { Read = "subjectType" };
        var prefix = Base with { Read = "prefix" };
        var scopes = Base with { Read = "scopes" };
        var later = new AuditTimeWindow(Window.From.AddTicks(10), Window.To);
        var earlier = new AuditTimeWindow(Window.From, Window.To.AddTicks(-10));
        return change switch
        {
            "subject-id" => (subject, subject with { Subject = new AuditSubject("order", "b") }),
            "subject-type" => (subject, subject with { Subject = new AuditSubject("Order", "a") }),
            "type-filter" => (type, type with { Type = "invoice" }),
            "prefix" => (prefix, prefix with { Prefix = "a:1" }),
            "separator" => (prefix, prefix with { Separator = '/' }),
            "prefix-type" => (prefix, prefix with { Type = "invoice" }),
            "scope-set" => (scopes, scopes with { Scopes = ["s1"] }),
            "include-unscoped" => (scopes, scopes with { IncludeUnscoped = true }),
            "window-from" => (subject, subject with { Window = later }),
            "window-to" => (subject, subject with { Window = earlier }),
            "direction" => (subject, subject with { Direction = AuditReadDirection.NewestFirst }),
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
    }

    private static string Tamper(string cursor, string tamper)
    {
        var payload = Payload(cursor);
        switch (tamper)
        {
            case "flipped-byte":
                payload[12] ^= 0x01;
                return Text(payload);
            case "flipped-checksum":
                payload[^1] ^= 0x80;
                return Text(payload);
            case "flipped-char":
                return cursor[..5] + (cursor[5] == 'A' ? 'B' : 'A') + cursor[6..];
            case "truncated":
                return cursor[..^1];
            case "truncated-block":
                return cursor[..^4];
            case "extended":
                return cursor + "A";
            case "extended-block":
                return cursor + "AAAA";
            case "wrong-version":
                payload[0] = 2;
                return Text(payload);
            case "wrong-version-valid-checksum":
                payload[0] = 2;
                SHA256.HashData(payload.AsSpan(0, ChecksumOffset)).AsSpan(0, ChecksumLength).CopyTo(payload.AsSpan(ChecksumOffset));
                return Text(payload);
            case "non-base64":
                return cursor[..10] + "!" + cursor[11..];
            case "standard-base64":
                return cursor[..10] + "+" + cursor[11..];
            case "padded":
                return cursor[..^1] + "=";
            case "empty":
                return string.Empty;
            default:
                throw new ArgumentOutOfRangeException(nameof(tamper));
        }
    }

    private static byte[] Payload(string cursor)
    {
        var payload = Convert.FromBase64String(cursor.Replace('-', '+').Replace('_', '/'));
        Assert.Equal(PayloadLength, payload.Length);
        return payload;
    }

    private static string Text(byte[] payload) => Convert.ToBase64String(payload).Replace('+', '-').Replace('/', '_');

    private static string Encode(AuditTable table, Query query, ReadKind kind, AuditReadDirection direction) =>
        AuditCursor.Encode(kind, direction, ThisMonth.UtcDateTime, 1, AuditCursor.QueryHash(table.ToString(), query.Subject, query.Window));

    private static async Task AssertRejectedAsync(Func<Task<AuditPage>> read)
    {
        var exception = await Assert.ThrowsAsync<AuditInvalidCursorException>(read);
        Assert.Equal("cursor", exception.ParamName);
    }

    private async Task<AuditDatabase> SeededAsync(bool qualified = true)
    {
        var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, fixedMonths: 1);
        await WriteEachAsync(db,
        [
            (ThisMonth, Entry("order", "a", "r0", scope: "s1")),
            (ThisMonth.AddMinutes(1), Entry("order", "a", "r1", scope: "s2")),
            (ThisMonth.AddMinutes(2), Entry("order", "a", "r2", scope: "s1")),
        ]);
        return db;
    }

    private static async Task<string> CursorAsync(PostgreSqlAuditTrailReader reader, NpgsqlConnection connection, Query query)
    {
        var page = await Read(reader, connection, null, query, null);
        return Assert.IsType<string>(page.NextCursor);
    }

    private static Task<AuditPage> Read(
        PostgreSqlAuditTrailReader reader, NpgsqlConnection connection, NpgsqlTransaction? transaction, Query query, string? cursor) =>
        query.Read switch
        {
            "subject" => reader.BySubjectAsync(connection, transaction, query.Subject, query.Window, query.Direction, 1, cursor, Ct),
            "subjectType" => reader.BySubjectTypeAsync(connection, transaction, query.Type, query.Window, query.Direction, 1, cursor, Ct),
            "prefix" => reader.BySubjectIdPrefixAsync(
                connection, transaction, query.Type, query.Prefix, query.Separator, query.Window, query.Direction, 1, cursor, Ct),
            "scopes" => reader.ByScopesAsync(
                connection, transaction, query.Scopes, query.IncludeUnscoped, query.Window, query.Direction, 1, cursor, Ct),
            _ => throw new ArgumentOutOfRangeException(nameof(query)),
        };

    private sealed record Query(
        string Read,
        AuditSubject Subject,
        string Type,
        string Prefix,
        char Separator,
        string[] Scopes,
        bool IncludeUnscoped,
        AuditTimeWindow Window,
        AuditReadDirection Direction);
}
