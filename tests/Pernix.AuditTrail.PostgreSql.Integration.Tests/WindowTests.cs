using Npgsql;
using Xunit;
using static Pernix.AuditTrail.PostgreSql.Integration.Tests.ReaderSeed;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class WindowTests(PostgreSqlFixture postgres)
{
    private static readonly DateTimeOffset T = MidMonth();
    private static readonly AuditTimeWindow Valid = new(T.AddDays(-1), T.AddDays(1));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<AuditReadDirection> DirectionData => [.. Directions];

    public static TheoryData<string> ReadData => ["subject", "subjectType", "prefix", "scopes"];

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Row_at_from_is_included_and_row_at_to_is_excluded(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var written = await WriteEachAsync(db,
        [
            (T.AddTicks(-10), Entry("order", "1", "before-from")),
            (T, Entry("order", "1", "at-from")),
            (T.AddMinutes(1), Entry("order", "1", "inside")),
            (T.AddMinutes(2).AddTicks(-10), Entry("order", "1", "last-inside")),
            (T.AddMinutes(2), Entry("order", "1", "at-to")),
        ]);

        foreach (var read in ReadData)
        {
            var records = await ReadAllAsync(db, read, new AuditTimeWindow(T, T.AddMinutes(2)), direction);

            Assert.Equal(Tags(Ordered(written.Skip(1).Take(3), direction)), Tags(records));
        }
    }

    [Theory]
    [MemberData(nameof(DirectionData))]
    public async Task Non_utc_offsets_are_compared_as_instants(AuditReadDirection direction)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var written = await WriteEachAsync(db,
        [
            (T.AddHours(-1), Entry("order", "1", "before")),
            (T, Entry("order", "1", "at-from")),
            (T.AddHours(1), Entry("order", "1", "inside")),
            (T.AddHours(2), Entry("order", "1", "at-to")),
        ]);
        var window = new AuditTimeWindow(T.ToOffset(TimeSpan.FromHours(5)), T.AddHours(2).ToOffset(TimeSpan.FromHours(-3.5)));

        foreach (var read in ReadData)
        {
            var records = await ReadAllAsync(db, read, window, direction);

            Assert.Equal(Tags(Ordered(written.Skip(1).Take(2), direction)), Tags(records));
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(9, true)]
    [InlineData(10, false)]
    public async Task Sub_microsecond_from_is_truncated_to_the_microsecond(int ticks, bool included)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        await WriteAsync(db, T, Entry("order", "1", "row"));

        foreach (var read in ReadData)
        {
            var records = await ReadAllAsync(db, read, new AuditTimeWindow(T.AddTicks(ticks), T.AddHours(1)), AuditReadDirection.OldestFirst);

            Assert.Equal(included ? ["row"] : [], Tags(records));
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(9, false)]
    [InlineData(10, true)]
    public async Task Sub_microsecond_to_is_truncated_to_the_microsecond(int ticks, bool included)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        await WriteAsync(db, T, Entry("order", "1", "row"));

        foreach (var read in ReadData)
        {
            var records = await ReadAllAsync(db, read, new AuditTimeWindow(T.AddHours(-1), T.AddTicks(ticks)), AuditReadDirection.OldestFirst);

            Assert.Equal(included ? ["row"] : [], Tags(records));
        }
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Default_window_throws_naming_window_and_sends_nothing(string read)
    {
        var exception = await RejectedAsync<ArgumentException>(read, default, AuditReadDirection.OldestFirst, 10);

        Assert.Equal("window", exception.ParamName);
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Page_size_zero_throws_naming_pageSize_and_sends_nothing(string read)
    {
        var exception = await RejectedAsync<ArgumentOutOfRangeException>(read, Valid, AuditReadDirection.OldestFirst, 0);

        Assert.Equal("pageSize", exception.ParamName);
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Page_size_1001_throws_naming_pageSize_and_sends_nothing(string read)
    {
        var exception = await RejectedAsync<ArgumentOutOfRangeException>(read, Valid, AuditReadDirection.OldestFirst, 1001);

        Assert.Equal("pageSize", exception.ParamName);
    }

    [Theory]
    [MemberData(nameof(ReadData))]
    public async Task Undefined_direction_throws_naming_direction_and_sends_nothing(string read)
    {
        var exception = await RejectedAsync<ArgumentOutOfRangeException>(read, Valid, (AuditReadDirection)7, 10);

        Assert.Equal("direction", exception.ParamName);
    }

    // The reader targets a missing table: any SQL sent would raise 42P01 and abort the transaction.
    private async Task<TException> RejectedAsync<TException>(string read, AuditTimeWindow window, AuditReadDirection direction, int pageSize)
        where TException : Exception
    {
        using var db = await AuditDatabase.CreateAsync(postgres, monthsAhead: 1);
        var reader = new PostgreSqlAuditTrailReader(AuditTable.Parse($"{db.Schema}.missing"));
        await using var connection = await db.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);

        var exception = await Assert.ThrowsAsync<TException>(() => Read(reader, connection, transaction, read, window, direction, pageSize, null));

        await using var command = new NpgsqlCommand("SELECT 1", connection, transaction);
        Assert.Equal(1, await command.ExecuteScalarAsync(Ct));
        return exception;
    }

    private static async Task<IReadOnlyList<AuditRecord>> ReadAllAsync(AuditDatabase db, string read, AuditTimeWindow window, AuditReadDirection direction)
    {
        var reader = new PostgreSqlAuditTrailReader(db.Table);
        await using var connection = await db.OpenAsync();
        return await ReaderSeed.ReadAllAsync(cursor => Read(reader, connection, null, read, window, direction, 1, cursor));
    }

    private static Task<AuditPage> Read(
        PostgreSqlAuditTrailReader reader,
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string read,
        AuditTimeWindow window,
        AuditReadDirection direction,
        int pageSize,
        string? cursor) => read switch
        {
            "subject" => reader.BySubjectAsync(connection, transaction, new AuditSubject("order", "1"), window, direction, pageSize, cursor, Ct),
            "subjectType" => reader.BySubjectTypeAsync(connection, transaction, "order", window, direction, pageSize, cursor, Ct),
            "prefix" => reader.BySubjectIdPrefixAsync(connection, transaction, "order", "1", '/', window, direction, pageSize, cursor, Ct),
            "scopes" => reader.ByScopesAsync(connection, transaction, ["s"], true, window, direction, pageSize, cursor, Ct),
            _ => throw new ArgumentOutOfRangeException(nameof(read)),
        };
}
