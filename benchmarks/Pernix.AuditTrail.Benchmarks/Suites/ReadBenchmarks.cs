using BenchmarkDotNet.Attributes;
using Npgsql;
using Pernix.AuditTrail.Benchmarks.Infrastructure;
using Pernix.AuditTrail.PostgreSql;

namespace Pernix.AuditTrail.Benchmarks.Suites;

[MemoryDiagnoser]
public class ReadBenchmarks
{
    public const int PageSize = 50;
    public const string SubjectType = "order";
    public const string Prefix = "t7";
    public const char Separator = '/';
    public static readonly string[] Scopes = ["s1"];

    private NpgsqlConnection connection = null!;
    private PostgreSqlAuditTrailReader reader = null!;
    private AuditTimeWindow window;
    private string prefixCursor = null!;

    [Params(100_000, 1_000_000)]
    public int Rows { get; set; }

    [GlobalSetup]
    public async Task SetupAsync()
    {
        var dataset = await ReadDataset.EnsureAsync(Rows);
        window = dataset.Window;
        reader = new PostgreSqlAuditTrailReader(dataset.Table);
        connection = new NpgsqlConnection(BenchPostgres.ConnectionString);
        await connection.OpenAsync();
        var first = await PrefixFirstPage();
        prefixCursor = first.NextCursor ?? throw new InvalidOperationException("prefix read returned a single page");
    }

    [GlobalCleanup]
    public async Task CleanupAsync() => await connection.DisposeAsync();

    [Benchmark]
    public Task<AuditPage> PrefixFirstPage() => ReadPrefix(null);

    [Benchmark]
    public Task<AuditPage> PrefixNextPage() => ReadPrefix(prefixCursor);

    [Benchmark]
    public Task<AuditPage> UnscopedFirstPage() =>
        reader.ByScopesAsync(connection, null, Scopes, includeUnscoped: true, window, AuditReadDirection.NewestFirst, PageSize, null);

    [Benchmark]
    public Task<AuditPage> ScopedFirstPage() =>
        reader.ByScopesAsync(connection, null, Scopes, includeUnscoped: false, window, AuditReadDirection.NewestFirst, PageSize, null);

    private Task<AuditPage> ReadPrefix(string? cursor) =>
        reader.BySubjectIdPrefixAsync(
            connection, null, SubjectType, Prefix, Separator, window, AuditReadDirection.NewestFirst, PageSize, cursor);
}
