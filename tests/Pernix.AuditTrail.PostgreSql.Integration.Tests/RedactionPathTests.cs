using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class RedactionPathTests(PostgreSqlFixture postgres)
{
    public static TheoryData<bool, bool> Setups => RedactionSql.Setups;

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Nested_array_index_and_wildcard_paths_are_replaced(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(
            db, connection, RedactionSql.At(0), "person", "1", null,
            """{"a": {"b": "x", "c": "y"}, "arr": [{"p": "1"}, {"p": "2"}], "o": {"k1": "v", "k2": "w"}, "list": ["l0", "l1"]}""");

        var rows = await RedactionSql.RedactAsync(db, connection, "person", "1", ["/a/b", "/list/1", "/arr/*/p", "/o/*"], false);

        Assert.Equal(1, rows);
        Assert.Equal(
            [(null, await RedactionSql.JsonbAsync(connection, """{"a": {"b": "$redacted:1", "c": "y"}, "arr": [{"p": "$redacted:1"}, {"p": "$redacted:2"}], "o": {"k1": "$redacted:1", "k2": "$redacted:2"}, "list": ["l0", "$redacted:1"]}"""))],
            await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Empty_pointer_replaces_the_whole_snapshot(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", """{"x": 1}""", """{"x": 2}""");

        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", [""], false));

        Assert.Equal(
            [("\"$redacted:1\"", "\"$redacted:2\"")],
            await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Escaped_segments_target_members_with_slash_and_tilde(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(
            db, connection, RedactionSql.At(0), "person", "1", null, """{"a/b": "s", "m~n": "t", "a": {"b": "keep"}, "m": "keep"}""");

        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/a~1b", "/m~0n"], false));

        Assert.Equal(
            [(null, await RedactionSql.JsonbAsync(connection, """{"a/b": "$redacted:1", "m~n": "$redacted:1", "a": {"b": "keep"}, "m": "keep"}"""))],
            await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
    }

    public static TheoryData<bool, bool, string, string, string> EmptyMembers
    {
        get
        {
            var data = new TheoryData<bool, bool, string, string, string>();
            foreach (var (immutability, qualified) in RedactionSql.Combinations)
            {
                data.Add(immutability, qualified, "/", """{"": "s", "a": "keep"}""", """{"": "$redacted:1", "a": "keep"}""");
                data.Add(
                    immutability, qualified, "//", """{"": {"": "s", "b": "keep"}, "a": "keep"}""",
                    """{"": {"": "$redacted:1", "b": "keep"}, "a": "keep"}""");
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(EmptyMembers))]
    public async Task Empty_segments_target_the_empty_string_member(bool immutability, bool qualified, string path, string after, string expected)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, after);

        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", [path], false));

        Assert.Equal(
            [(null, await RedactionSql.JsonbAsync(connection, expected))],
            await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Wildcard_ordinals_follow_array_index_order(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        var values = Enumerable.Range(0, 12).Select(i => $"\"v{i}\"");
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, $$"""{"list": [{{string.Join(", ", values)}}]}""");

        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/list/*"], false));

        var markers = Enumerable.Range(1, 12).Select(n => $"\"$redacted:{n}\"");
        Assert.Equal(
            [(null, await RedactionSql.JsonbAsync(connection, $$"""{"list": [{{string.Join(", ", markers)}}]}"""))],
            await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Leading_zero_and_dash_never_match_an_array_element_but_match_an_object_member(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"list": ["l0", "l1"], "o": {"01": "x"}}""");

        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/list/01", "/list/-", "/list/2", "/o/01"], false));

        Assert.Equal(
            [(null, await RedactionSql.JsonbAsync(connection, """{"list": ["l0", "l1"], "o": {"01": "$redacted:1"}}"""))],
            await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Malformed_path_raises_22023_naming_its_index_and_changes_nothing(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"a": "secret-value"}""", "d", "c");
        var before = await RedactionSql.RowsAsync(db, connection, "person", "1");

        (string?[] Paths, int Index)[] cases =
        [
            (["/a", "a"], 2),
            (["/a~"], 1),
            (["/a~2"], 1),
            (["/a", "/b", null], 3),
        ];
        foreach (var (paths, index) in cases)
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => RedactionSql.RedactAsync(db, connection, "person", "1", paths, true));

            Assert.Equal(PostgresErrorCodes.InvalidParameterValue, ex.SqlState);
            Assert.Equal($"{db.Prefix}_redact: paths[{index}] is not a JSON Pointer", ex.MessageText);
        }

        Assert.Equal(before, await RedactionSql.RowsAsync(db, connection, "person", "1"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Absent_target_null_value_and_absent_snapshot_stay_as_they_are(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", """{"a": null}""", """{"b": 1}""");
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"b": null}""");

        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/a", "/b", "/c", "/a/x"], false));

        Assert.Equal(
            [("""{"a": null}""", """{"b": "$redacted:1"}"""), (null, """{"b": null}""")],
            await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
    }

    // Rows ordered by created_at across partitions, not by id: the next-month row is inserted first.
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Markers_are_numbered_per_path_across_rows_and_partitions_and_equal_numbers_share_n(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(1), "person", "1", """{"e": "x", "n": 1.0}""", """{"e": "y", "n": 2}""");
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"e": "x", "n": 1}""");

        Assert.Equal(2, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/e", "/n"], false));

        Assert.Equal(
            [
                (null, """{"e": "$redacted:1", "n": "$redacted:1"}"""),
                ("""{"e": "$redacted:1", "n": "$redacted:1"}""", """{"e": "$redacted:2", "n": "$redacted:2"}"""),
            ],
            await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Literal_marker_in_data_is_left_as_is_unless_targeted(bool immutability, bool qualified)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(db, connection, RedactionSql.At(0), "person", "1", null, """{"a": "$redacted:7", "b": "$redacted:9"}""");

        Assert.Equal(1, await RedactionSql.RedactAsync(db, connection, "person", "1", ["/b"], false));

        Assert.Equal(
            [(null, """{"a": "$redacted:7", "b": "$redacted:1"}""")],
            await RedactionSql.SnapshotsAsync(db, connection, "person", "1"));
    }

    public static TheoryData<bool, bool, string[]> Reruns
    {
        get
        {
            var data = new TheoryData<bool, bool, string[]>();
            foreach (var (immutability, qualified) in RedactionSql.Combinations)
            {
                data.Add(immutability, qualified, ["/e", "/list/*", "/o/*/p"]);
                data.Add(immutability, qualified, [""]);
                data.Add(immutability, qualified, ["/*"]);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Reruns))]
    public async Task Second_identical_call_changes_nothing_and_returns_0(bool immutability, bool qualified, string[] paths)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, qualified: qualified, immutability: immutability);
        await using var connection = await db.OpenAsync();
        await RedactionSql.InsertAsync(
            db, connection, RedactionSql.At(0), "person", "1", null,
            """{"e": "x", "list": ["a", "b", "a"], "o": {"k": {"p": 1}, "j": {"p": 1.0}}}""", "d", "c");
        await RedactionSql.InsertAsync(
            db, connection, RedactionSql.At(1), "person", "1",
            """{"e": "x", "list": ["a", "b", "a"], "o": {"k": {"p": 1}, "j": {"p": 1.0}}}""",
            """{"e": "y", "list": ["b", "c"], "o": {"k": {"p": 2}}}""", "d2", null);
        Assert.Equal(2, await RedactionSql.RedactAsync(db, connection, "person", "1", paths, true, RedactionSql.At(1, 30)));
        var first = await RedactionSql.RowsAsync(db, connection, "person", "1");

        Assert.Equal(0, await RedactionSql.RedactAsync(db, connection, "person", "1", paths, true, RedactionSql.At(1, 40)));

        var second = await RedactionSql.RowsAsync(db, connection, "person", "1");
        Assert.Equal(first, second.Take(first.Count));
        Assert.Equal(first.Count + 1, second.Count);
    }
}

internal static class RedactionSql
{
    public static (bool Immutability, bool Qualified)[] Combinations { get; } = [(false, true), (false, false), (true, true), (true, false)];

    public static TheoryData<bool, bool> Setups
    {
        get
        {
            var data = new TheoryData<bool, bool>();
            foreach (var (immutability, qualified) in Combinations)
            {
                data.Add(immutability, qualified);
            }

            return data;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Mid-month UTC, months after the TestClock base month. AuditDatabase creates fixed partitions for the base month and the next.
    public static DateTimeOffset At(int months, int minutes = 0) => ReaderSeed.MidMonth(months).AddMinutes(minutes);

    // Mid-month UTC, months after a DB month such as the one CreatePartitionsAsync returns.
    public static DateTimeOffset At(DateTimeOffset month, int months, int minutes = 0) =>
        month.AddMonths(months).AddDays(14).AddHours(12).AddMinutes(minutes);

    // Runs the partition helper and returns its UTC month, read from now() in the same statement (D9).
    public static async Task<DateTimeOffset> CreatePartitionsAsync(AuditDatabase db, NpgsqlConnection connection, int monthsAhead)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT {db.Object("create_partitions")}({monthsAhead}), date_trunc('month', now() AT TIME ZONE 'UTC')", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        await reader.ReadAsync(Ct);
        return new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc));
    }

    public static async Task<long> InsertAsync(
        AuditDatabase db,
        NpgsqlConnection connection,
        DateTimeOffset at,
        string subjectType,
        string subjectId,
        string? before,
        string? after,
        string? description = null,
        string? comment = null,
        string? into = null)
    {
        await using var command = new NpgsqlCommand(
            $"""
            INSERT INTO {into ?? db.Table.ToString()} (created_at, subject_type, subject_id, action, actor_id, state_schema, description, comment, before, after)
            VALUES (@at, @st, @sid, 'updated', 'u1', 1, @description, @comment, @before::jsonb, @after::jsonb)
            RETURNING id
            """,
            connection);
        command.Parameters.AddWithValue("at", at);
        command.Parameters.AddWithValue("st", subjectType);
        command.Parameters.AddWithValue("sid", subjectId);
        command.Parameters.Add(new NpgsqlParameter("description", NpgsqlDbType.Text) { Value = (object?)description ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("comment", NpgsqlDbType.Text) { Value = (object?)comment ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("before", NpgsqlDbType.Text) { Value = (object?)before ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("after", NpgsqlDbType.Text) { Value = (object?)after ?? DBNull.Value });
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    public static async Task<int> RedactAsync(
        AuditDatabase db,
        NpgsqlConnection connection,
        string? subjectType,
        string? subjectId,
        string?[]? paths,
        bool? clearText,
        DateTimeOffset? createdAt = null,
        string? action = "erased",
        string? actorId = "op1")
    {
        await using var command = new NpgsqlCommand(
            $"SELECT {db.Object("redact")}(@st, @sid, @paths, @clear, @action, @actor, @at)", connection);
        command.Parameters.Add(new NpgsqlParameter("st", NpgsqlDbType.Text) { Value = (object?)subjectType ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("sid", NpgsqlDbType.Text) { Value = (object?)subjectId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("paths", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (object?)paths ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("clear", NpgsqlDbType.Boolean) { Value = (object?)clearText ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Text) { Value = (object?)action ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("actor", NpgsqlDbType.Text) { Value = (object?)actorId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = createdAt ?? At(0, 30) });
        return (int)(await command.ExecuteScalarAsync(Ct))!;
    }

    public static async Task<List<string>> RowsAsync(AuditDatabase db, NpgsqlConnection connection, string subjectType, string subjectId)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT row_to_json(t)::text FROM {db.Table} t WHERE t.subject_type = @st AND t.subject_id = @sid ORDER BY t.created_at, t.id",
            connection);
        command.Parameters.AddWithValue("st", subjectType);
        command.Parameters.AddWithValue("sid", subjectId);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    public static async Task<List<(string? Before, string? After)>> SnapshotsAsync(
        AuditDatabase db, NpgsqlConnection connection, string subjectType, string subjectId)
    {
        await using var command = new NpgsqlCommand(
            $"""
            SELECT t.before::text, t.after::text FROM {db.Table} t
            WHERE t.subject_type = @st AND t.subject_id = @sid
              AND NOT coalesce(t.before IS NULL AND jsonb_typeof(t.after) = 'object' AND t.after ? '$redaction', false)
            ORDER BY t.created_at, t.id
            """,
            connection);
        command.Parameters.AddWithValue("st", subjectType);
        command.Parameters.AddWithValue("sid", subjectId);
        var rows = new List<(string?, string?)>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        }

        return rows;
    }

    public static async Task<string> JsonbAsync(NpgsqlConnection connection, string json)
    {
        await using var command = new NpgsqlCommand("SELECT @j::jsonb::text", connection);
        command.Parameters.AddWithValue("j", json);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    public static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    public static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
