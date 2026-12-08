using Npgsql;
using Pernix.AuditTrail.PostgreSql;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

// A unique schema with the audit DDL applied through AuditTrailSchema, one month of partitions and the items table.
// Connections default search_path to it. Each schema has its own pool. Dispose clears it to keep the suite under the
// server max_connections.
internal sealed class AuditDatabase : IDisposable
{
    private AuditDatabase(string connectionString, string schema, AuditTable table)
    {
        ConnectionString = connectionString;
        Schema = schema;
        AuditTable = table;
    }

    public string ConnectionString { get; }

    public string Schema { get; }

    public AuditTable AuditTable { get; }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    public static async Task<AuditDatabase> CreateAsync(PostgreSqlFixture postgres)
    {
        var schema = "s_" + Guid.NewGuid().ToString("N")[..16];
        var builder = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { SearchPath = schema };
        var table = AuditTable.Parse($"{schema}.audit_trail");
        var database = new AuditDatabase(builder.ConnectionString, schema, table);

        await using var connection = await database.OpenAsync();
        await ExecuteAsync(connection, $"CREATE SCHEMA {schema}");
        foreach (var script in AuditTrailSchema.Scripts(table))
        {
            await ExecuteAsync(connection, script.Sql);
        }

        await ExecuteAsync(connection, $"SELECT {schema}.{table.Name}_create_partitions(1)");
        await ExecuteAsync(connection, $"CREATE TABLE {schema}.items (id serial PRIMARY KEY, name text NOT NULL UNIQUE)");
        return database;
    }

    public PostgreSqlAuditTrailWriter Writer(TimeProvider? timeProvider = null) => new(AuditTable, timeProvider ?? TimeProvider.System);

    public async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    public Task<List<string>> AuditActionsAsync() => ReadAsync<string>($"SELECT action FROM {AuditTable} ORDER BY id");

    public Task<List<DateTimeOffset>> AuditCreatedAtAsync() => ReadAsync<DateTimeOffset>($"SELECT created_at FROM {AuditTable} ORDER BY id");

    public Task<List<string>> ItemNamesAsync() => ReadAsync<string>($"SELECT name FROM {Schema}.items ORDER BY id");

    public void Dispose()
    {
        using var connection = new NpgsqlConnection(ConnectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    private async Task<List<T>> ReadAsync<T>(string sql)
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var values = new List<T>();
        while (await reader.ReadAsync(Ct))
        {
            values.Add(reader.GetFieldValue<T>(0));
        }

        return values;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
