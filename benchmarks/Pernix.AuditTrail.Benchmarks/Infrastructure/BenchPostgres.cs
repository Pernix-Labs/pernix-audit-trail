using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Pernix.AuditTrail.Benchmarks.Infrastructure;

// The host exports the connection string to BenchmarkDotNet child processes through ConnectionVariable.
internal sealed class BenchPostgres : IAsyncDisposable
{
    public const string ConnectionVariable = "AUDITTRAIL_BENCH_CONNECTION";
    public const string Image = "postgres:17.11";
    public const string Unavailable = $"PostgreSQL needed: set {ConnectionVariable} or start Docker for Testcontainers.";

    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(2);

    private readonly PostgreSqlContainer? container;

    private BenchPostgres(PostgreSqlContainer? container) => this.container = container;

    public static string ConnectionString =>
        Environment.GetEnvironmentVariable(ConnectionVariable) is { Length: > 0 } configured
            ? configured
            : throw new InvalidOperationException(Unavailable);

    public static async Task<BenchPostgres> StartAsync()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ConnectionVariable)))
        {
            return new BenchPostgres(null);
        }

        PostgreSqlContainer container;
        try
        {
            // As root the entrypoint re-execs through gosu, which intermittently spins at 100% CPU on Docker Desktop arm64.
            container = new PostgreSqlBuilder(Image)
                .WithCreateParameterModifier(p => p.User = "postgres")
                .WithLogger(NullLogger.Instance)
                .Build();
        }
        catch (DockerUnavailableException ex)
        {
            throw new InvalidOperationException(Unavailable, ex);
        }

        try
        {
            await StartBoundedAsync(container);
        }
        catch (Exception ex)
        {
            await container.DisposeAsync();
            throw ex is DockerUnavailableException ? new InvalidOperationException(Unavailable, ex) : ex;
        }

        Environment.SetEnvironmentVariable(ConnectionVariable, container.GetConnectionString());
        return new BenchPostgres(container);
    }

    public string Describe()
    {
        using var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand("SHOW server_version", connection);
        var version = (string)command.ExecuteScalar()!;
        return $"{version} ({(container is null ? ConnectionVariable : $"testcontainers {Image}")})";
    }

    public async ValueTask DisposeAsync()
    {
        if (container is not null)
        {
            Environment.SetEnvironmentVariable(ConnectionVariable, null);
            await container.DisposeAsync();
        }
    }

    private static async Task StartBoundedAsync(IContainer container)
    {
        using var timeout = new CancellationTokenSource(StartTimeout);
        try
        {
            await container.StartAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            var (stdout, stderr) = await container.GetLogsAsync(ct: CancellationToken.None);
            throw new TimeoutException(
                $"Container {container.Image.FullName} ({container.Id}) not ready within {StartTimeout}. stdout: {Tail(stdout)} stderr: {Tail(stderr)}");
        }
    }

    private static string Tail(string log) => log.Length <= 2000 ? log : log[^2000..];
}
