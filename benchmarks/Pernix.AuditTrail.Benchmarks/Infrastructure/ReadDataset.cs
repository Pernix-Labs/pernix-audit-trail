using Npgsql;
using Pernix.AuditTrail.PostgreSql;

namespace Pernix.AuditTrail.Benchmarks.Infrastructure;

// Seeded read table bench_read_<rows>.audit_trail, kept across runs. Window = the 12 monthly partitions from the current UTC month.
internal sealed record ReadDataset(AuditTable Table, AuditTimeWindow Window)
{
    private const int Months = 12;

    public static async Task<ReadDataset> EnsureAsync(int rows, CancellationToken ct = default)
    {
        var schema = $"bench_read_{rows}";
        var table = AuditTable.Parse($"{schema}.audit_trail");
        await using var connection = new NpgsqlConnection(BenchPostgres.ConnectionString);
        await connection.OpenAsync(ct);
        await ExecuteAsync(connection, "SET TimeZone = 'UTC'", ct);

        var monthStart = await ScalarAsync<DateTime>(connection, "SELECT date_trunc('month', now())", ct);
        var window = new AuditTimeWindow(
            new DateTimeOffset(monthStart, TimeSpan.Zero), new DateTimeOffset(monthStart, TimeSpan.Zero).AddMonths(Months));

        if (await MatchesAsync(connection, table, rows, window, ct))
        {
            return new ReadDataset(table, window);
        }

        await ExecuteAsync(connection, $"DROP SCHEMA IF EXISTS {schema} CASCADE", ct);
        await ExecuteAsync(connection, $"CREATE SCHEMA {schema}", ct);
        foreach (var script in AuditTrailSchema.Scripts(table))
        {
            await ExecuteAsync(connection, script.Sql, ct);
        }

        await ExecuteAsync(connection, $"SELECT {schema}.{table.Name}_create_partitions({Months - 1})", ct);
        await ExecuteAsync(connection, $"""
            INSERT INTO {table} (created_at, subject_type, subject_id, action, actor_id, scope, state_schema, before, after)
            SELECT w.start + (w.stop - w.start) * ((g - 1)::float8 / {rows}),
                   CASE WHEN g % 10 = 0 THEN 'customer' ELSE 'order' END,
                   't' || g % 100 || '/o' || g,
                   'updated',
                   'bench',
                   CASE WHEN g % 10 = 0 THEN NULL ELSE 's' || g % 50 END,
                   1,
                   NULL,
                   jsonb_build_object('id', 'o' || g, 'status', 'shipped', 'data', repeat('x', 470))
            FROM generate_series(1, {rows}) AS g,
                 (SELECT date_trunc('month', now()) AS start, date_trunc('month', now()) + interval '{Months} months' AS stop) AS w
            """, ct);
        await ExecuteAsync(connection, $"ANALYZE {table}", ct);
        return new ReadDataset(table, window);
    }

    // Row count alone would keep a dataset seeded in an earlier month, whose rows no longer fill the window.
    private static async Task<bool> MatchesAsync(
        NpgsqlConnection connection, AuditTable table, int rows, AuditTimeWindow window, CancellationToken ct)
    {
        var exists = await ScalarAsync<bool>(connection, $"SELECT to_regclass('{table}') IS NOT NULL", ct);
        if (!exists)
        {
            return false;
        }

        await using var command = new NpgsqlCommand($"SELECT count(*), min(created_at) FROM {table}", connection);
        command.CommandTimeout = 0;
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return reader.GetInt64(0) == rows && !reader.IsDBNull(1) && reader.GetFieldValue<DateTime>(1) == window.From.UtcDateTime;
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(ct))!;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.CommandTimeout = 0;
        await command.ExecuteNonQueryAsync(ct);
    }
}
