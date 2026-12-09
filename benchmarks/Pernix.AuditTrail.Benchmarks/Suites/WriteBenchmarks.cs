using System.Text;
using BenchmarkDotNet.Attributes;
using Npgsql;
using Pernix.AuditTrail.Benchmarks.Infrastructure;
using Pernix.AuditTrail.PostgreSql;

namespace Pernix.AuditTrail.Benchmarks.Suites;

// Every iteration rolls back, so the table size stays constant.
[MemoryDiagnoser]
public class WriteBenchmarks
{
    private string schema = null!;
    private NpgsqlConnection? connection;
    private PostgreSqlAuditTrailWriter writer = null!;
    private AuditEntry[] entries = null!;

    [Params(256, 4096, 65536)]
    public int SnapshotBytes { get; set; }

    [Params(1, 10)]
    public int Entries { get; set; }

    [Params(true, false)]
    public bool ReserveTrigger { get; set; }

    // Update: before and after set. Create: before null, after an object, so the V003 WHEN clause evaluates
    // jsonb_typeof and the '$redaction' key lookup. Neither shape is the reserved redaction record.
    [Params(EntryShape.Update, EntryShape.Create)]
    public EntryShape Shape { get; set; }

    [GlobalSetup]
    public async Task SetupAsync()
    {
        schema = $"bench_{Guid.NewGuid():N}";
        var table = AuditTable.Parse($"{schema}.audit_trail");
        connection = new NpgsqlConnection(BenchPostgres.ConnectionString);
        await connection.OpenAsync();
        await ExecuteAsync($"CREATE SCHEMA {schema}");
        try
        {
            foreach (var script in AuditTrailSchema.Scripts(table))
            {
                await ExecuteAsync(script.Sql);
            }

            await ExecuteAsync($"SELECT {schema}.{table.Name}_create_partitions(1)");
            if (!ReserveTrigger)
            {
                // Bench-only DDL: isolates the cost of the V003 trigger.
                await ExecuteAsync($"DROP TRIGGER {table.Name}_reserve_record ON {table}");
            }

            writer = new PostgreSqlAuditTrailWriter(table, TimeProvider.System);
            var before = Shape == EntryShape.Update ? AuditSnapshot.FromUtf8(Document(SnapshotBytes, 1)) : null;
            var after = AuditSnapshot.FromUtf8(Document(SnapshotBytes, 2));
            var action = Shape == EntryShape.Update ? "updated" : "created";
            entries = new AuditEntry[Entries];
            for (var i = 0; i < entries.Length; i++)
            {
                entries[i] = new AuditEntry(
                    new AuditSubject("order", $"t1/o{i}"), action, new AuditActor("bench"), 1, before, after);
            }
        }
        catch
        {
            await ExecuteAsync($"DROP SCHEMA IF EXISTS {schema} CASCADE");
            throw;
        }
    }

    [GlobalCleanup]
    public async Task CleanupAsync()
    {
        if (connection is null)
        {
            return;
        }

        if (connection.State == System.Data.ConnectionState.Open)
        {
            await ExecuteAsync($"DROP SCHEMA IF EXISTS {schema} CASCADE");
        }

        await connection.DisposeAsync();
    }

    [Benchmark(Baseline = true)]
    public async Task EmptyTransaction()
    {
        await using var transaction = await connection!.BeginTransactionAsync();
        await transaction.RollbackAsync();
    }

    [Benchmark]
    public async Task Append()
    {
        await using var transaction = await connection!.BeginTransactionAsync();
        if (entries.Length == 1)
        {
            await writer.AppendAsync(transaction, entries[0]);
        }
        else
        {
            await writer.AppendAsync(transaction, entries);
        }

        await transaction.RollbackAsync();
    }

    // A JSON object of exactly `bytes` UTF-8 bytes. Documents differing only in `version` have the same size.
    private static byte[] Document(int bytes, int version)
    {
        const string Head = """{"id":"o1","version":""";
        const string Middle = ""","data":"x""";
        const string Tail = "\"}";
        var padding = bytes - Head.Length - 1 - Middle.Length - Tail.Length;
        var json = Head + version.ToString(System.Globalization.CultureInfo.InvariantCulture) + Middle + new string('x', padding) + Tail;
        var utf8 = Encoding.UTF8.GetBytes(json);
        return utf8.Length == bytes ? utf8 : throw new InvalidOperationException($"document is {utf8.Length} bytes, expected {bytes}");
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection!);
        await command.ExecuteNonQueryAsync();
    }
}

public enum EntryShape
{
    Update,
    Create,
}
