using System.Text.RegularExpressions;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed partial class SchemaApplyTests(PostgreSqlFixture postgres)
{
    public static TheoryData<bool, string?> Forms => new()
    {
        { true, null },
        { true, "ap" },
        { false, "ap" },
        { false, null },
    };

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task Table_is_range_partitioned_on_created_at_with_pk_created_at_id(bool qualified, string? prefix)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, tableName: "events", qualified: qualified, namePrefix: prefix);
        await using var connection = await db.OpenAsync();

        Assert.Equal("RANGE (created_at)", await ScalarAsync<string>(connection, $"SELECT pg_get_partkeydef(to_regclass('{db.Table}'))"));
        Assert.Equal(
            (db.Prefix + "_pkey", "PRIMARY KEY (created_at, id)"),
            await RowAsync(connection, $"SELECT conname::text, pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = to_regclass('{db.Table}') AND contype = 'p'"));
        Assert.Equal(0L, await ScalarAsync<long>(connection, $"SELECT count(*) FROM pg_constraint WHERE conrelid = to_regclass('{db.Table}') AND contype = 'c'"));
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task Columns_have_the_declared_types_nullability_and_collation(bool qualified, string? prefix)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, tableName: "events", qualified: qualified, namePrefix: prefix);
        await using var connection = await db.OpenAsync();

        var columns = await RowsAsync(
            connection,
            $"""
            SELECT a.attname || ' ' || format_type(a.atttypid, a.atttypmod)
                || CASE WHEN a.attnotnull THEN ' NOT NULL' ELSE '' END
                || CASE WHEN co.collname = 'C' THEN ' COLLATE C' WHEN co.collname IS NULL OR co.collname = 'default' THEN '' ELSE ' COLLATE ' || co.collname END
            FROM pg_attribute a LEFT JOIN pg_collation co ON co.oid = a.attcollation
            WHERE a.attrelid = to_regclass('{db.Table}') AND a.attnum > 0 AND NOT a.attisdropped
            ORDER BY a.attnum
            """);

        Assert.Equal(
            [
                "id bigint NOT NULL",
                "created_at timestamp with time zone NOT NULL",
                "subject_type text NOT NULL COLLATE C",
                "subject_id text NOT NULL COLLATE C",
                "action text NOT NULL",
                "actor_id text NOT NULL",
                "actor_type text",
                "on_behalf_of text",
                "scope text",
                "correlation_id text",
                "source text",
                "state_schema integer NOT NULL",
                "description text",
                "comment text",
                "before jsonb",
                "after jsonb",
            ],
            columns);
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task Id_defaults_to_nextval_of_the_prefixed_sequence(bool qualified, string? prefix)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, tableName: "events", qualified: qualified, namePrefix: prefix);
        await using var connection = await db.OpenAsync();

        var sequence = $"{db.Schema}.{db.Prefix}_id_seq";
        Assert.Equal(sequence, await ScalarAsync<string>(connection, $"SELECT pg_get_serial_sequence('{db.Table}', 'id')"));
        Assert.Equal(
            $"nextval('{sequence}'::regclass)",
            await ScalarAsync<string>(
                connection,
                $"SET search_path TO pg_catalog; SELECT pg_get_expr(d.adbin, d.adrelid) FROM pg_attrdef d JOIN pg_attribute a ON a.attrelid = d.adrelid AND a.attnum = d.adnum WHERE d.adrelid = '{db.Schema}.events'::regclass AND a.attname = 'id'"));
        Assert.Equal("bigint", await ScalarAsync<string>(connection, $"SELECT format_type(seqtypid, NULL) FROM pg_sequence WHERE seqrelid = '{sequence}'::regclass"));
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task Three_read_indexes_have_the_exact_columns(bool qualified, string? prefix)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, tableName: "events", qualified: qualified, namePrefix: prefix);
        await using var connection = await db.OpenAsync();

        var indexes = await RowsAsync(
            connection,
            $"SELECT c.relname || ' ' || pg_get_indexdef(i.indexrelid) FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE i.indrelid = to_regclass('{db.Table}') AND NOT i.indisprimary ORDER BY c.relname");

        Assert.Equal(
            [
                $"{db.Prefix}_scope_idx (scope, created_at, id)",
                $"{db.Prefix}_subject_idx (subject_type, subject_id, created_at, id)",
                $"{db.Prefix}_subject_type_idx (subject_type, created_at, id)",
            ],
            indexes.Select(row => row[..row.IndexOf(' ')] + " " + IndexColumnsRegex().Match(row).Groups[1].Value));
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task Every_sequence_index_constraint_and_function_name_starts_with_the_prefix(bool qualified, string? prefix)
    {
        using var db = await AuditDatabase.CreateAsync(postgres, tableName: "events", qualified: qualified, namePrefix: prefix, immutability: true);
        await using var connection = await db.OpenAsync();

        var names = await RowsAsync(
            connection,
            $"""
            SELECT relname::text FROM pg_class WHERE relnamespace = '{db.Schema}'::regnamespace AND oid <> to_regclass('{db.Table}')
            UNION ALL SELECT conname::text FROM pg_constraint WHERE connamespace = '{db.Schema}'::regnamespace
            UNION ALL SELECT proname::text FROM pg_proc WHERE pronamespace = '{db.Schema}'::regnamespace
            UNION ALL SELECT tgname::text FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid WHERE c.relnamespace = '{db.Schema}'::regnamespace AND NOT t.tgisinternal
            """);

        Assert.Contains(db.Prefix + "_id_seq", names);
        Assert.Contains(db.Prefix + "_pkey", names);
        Assert.Contains(db.Prefix + "_create_partitions", names);
        Assert.Contains(db.Prefix + "_partition_headroom", names);
        Assert.Contains(db.Prefix + "_month_covered", names);
        Assert.Contains(db.Prefix + "_reject_change", names);
        Assert.Contains(db.Prefix + "_no_truncate", names);
        Assert.All(names, name => Assert.StartsWith(db.Prefix + "_", name, StringComparison.Ordinal));
        Assert.All(names, name => Assert.True(name.Length <= 63, name));
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static async Task<(string, string)> RowAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
        var row = (reader.GetString(0), reader.GetString(1));
        Assert.False(await reader.ReadAsync(TestContext.Current.CancellationToken));
        return row;
    }

    private static async Task<List<string>> RowsAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    [GeneratedRegex(@"USING btree (\(.*\))$", RegexOptions.CultureInvariant)]
    private static partial Regex IndexColumnsRegex();
}
