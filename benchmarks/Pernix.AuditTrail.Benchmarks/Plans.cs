using System.Text.RegularExpressions;
using Npgsql;
using Pernix.AuditTrail.Benchmarks.Infrastructure;
using Pernix.AuditTrail.Benchmarks.Suites;
using Pernix.AuditTrail.PostgreSql;

namespace Pernix.AuditTrail.Benchmarks;

// Reader SQL is internal, so plans come from auto_explain notices raised while the public reader runs.
internal static partial class Plans
{
    public const string SuperuserNeeded =
        "plans needs LOAD 'auto_explain', which needs a superuser connection: point AUDITTRAIL_BENCH_CONNECTION at a superuser or use Testcontainers.";

    private static readonly int[] Sizes = [100_000, 1_000_000];

    private delegate Task<AuditPage> Read(
        PostgreSqlAuditTrailReader reader, NpgsqlConnection connection, AuditTimeWindow window, string? cursor);

    private static readonly (string Name, bool NeedsCursor, Read Read)[] Cases =
    [
        (nameof(ReadBenchmarks.PrefixFirstPage), false, Prefix),
        (nameof(ReadBenchmarks.PrefixNextPage), true, Prefix),
        (nameof(ReadBenchmarks.UnscopedFirstPage), false, (r, c, w, _) => Scopes(r, c, w, includeUnscoped: true)),
        (nameof(ReadBenchmarks.ScopedFirstPage), false, (r, c, w, _) => Scopes(r, c, w, includeUnscoped: false)),
    ];

    public static async Task RunAsync(TextWriter output)
    {
        output.WriteLine("# Read plans (auto_explain, ANALYZE, BUFFERS)");
        foreach (var rows in Sizes)
        {
            var dataset = await ReadDataset.EnsureAsync(rows);
            var reader = new PostgreSqlAuditTrailReader(dataset.Table);
            await using var connection = new NpgsqlConnection(BenchPostgres.ConnectionString);
            await connection.OpenAsync();
            var notices = new List<string>();
            connection.Notice += (_, e) => notices.Add(e.Notice.MessageText);
            await LoadAutoExplainAsync(connection);

            foreach (var (name, needsCursor, read) in Cases)
            {
                var cursor = needsCursor ? (await Prefix(reader, connection, dataset.Window, null)).NextCursor : null;
                notices.Clear();
                var page = await read(reader, connection, dataset.Window, cursor);
                var plan = notices.LastOrDefault(n => n.Contains("Query Text:", StringComparison.Ordinal))
                    ?? throw new InvalidOperationException($"{name} at {rows} rows raised no auto_explain notice");
                Print(output, name, rows, page.Records.Count, plan);
            }
        }
    }

    private static async Task LoadAutoExplainAsync(NpgsqlConnection connection)
    {
        try
        {
            await using var command = new NpgsqlCommand("LOAD 'auto_explain'", connection);
            await command.ExecuteNonQueryAsync();
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            throw new InvalidOperationException(SuperuserNeeded, ex);
        }

        await using var settings = new NpgsqlCommand(
            """
            SET auto_explain.log_min_duration = 0;
            SET auto_explain.log_analyze = on;
            SET auto_explain.log_buffers = on;
            SET auto_explain.log_nested_statements = on;
            SET auto_explain.log_level = notice;
            SET client_min_messages = notice;
            """,
            connection);
        await settings.ExecuteNonQueryAsync();
    }

    private static void Print(TextWriter output, string name, int rows, int returned, string plan)
    {
        var removed = RowsRemoved().Matches(plan).Sum(m => long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        var buffers = SharedBuffers().Match(plan);
        output.WriteLine();
        output.WriteLine($"## {name}, {rows:N0} rows");
        output.WriteLine();
        output.WriteLine($"- Returned: {returned}");
        output.WriteLine($"- Rows removed by filter (all nodes): {removed:N0}");
        output.WriteLine($"- Shared buffers (top node): hit={Group(buffers, "hit")} read={Group(buffers, "read")}");
        output.WriteLine();
        output.WriteLine("```text");
        output.WriteLine(plan.TrimEnd());
        output.WriteLine("```");
    }

    private static string Group(Match match, string name) =>
        match.Success && match.Groups[name].Success ? match.Groups[name].Value : "0";

    private static Task<AuditPage> Prefix(
        PostgreSqlAuditTrailReader reader, NpgsqlConnection connection, AuditTimeWindow window, string? cursor) =>
        reader.BySubjectIdPrefixAsync(
            connection, null, ReadBenchmarks.SubjectType, ReadBenchmarks.Prefix, ReadBenchmarks.Separator, window,
            AuditReadDirection.NewestFirst, ReadBenchmarks.PageSize, cursor);

    private static Task<AuditPage> Scopes(
        PostgreSqlAuditTrailReader reader, NpgsqlConnection connection, AuditTimeWindow window, bool includeUnscoped) =>
        reader.ByScopesAsync(
            connection, null, ReadBenchmarks.Scopes, includeUnscoped, window, AuditReadDirection.NewestFirst,
            ReadBenchmarks.PageSize, null);

    [GeneratedRegex(@"Rows Removed by Filter: (\d+)")]
    private static partial Regex RowsRemoved();

    [GeneratedRegex(@"Buffers: shared(?: hit=(?<hit>\d+))?(?: read=(?<read>\d+))?")]
    private static partial Regex SharedBuffers();
}
