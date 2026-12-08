using Npgsql;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

// A unique schema with the audit DDL applied only through AuditTrailSchema. Connections default search_path to it.
// Each schema has its own pool. Dispose clears it to keep the suite under the server max_connections.
internal sealed class AuditDatabase : IDisposable
{
    private readonly string connectionString;

    private AuditDatabase(string connectionString, string schema, AuditTable table, string prefix)
    {
        this.connectionString = connectionString;
        Schema = schema;
        Table = table;
        Prefix = prefix;
    }

    public string Schema { get; }

    public AuditTable Table { get; }

    public string Prefix { get; }

    // Schema-qualified name of a prefixed object, such as "create_partitions".
    public string Object(string suffix) => $"{Schema}.{Prefix}_{suffix}";

    public static async Task<AuditDatabase> CreateAsync(
        PostgreSqlFixture postgres,
        string tableName = "audit_trail",
        bool qualified = true,
        string? namePrefix = null,
        int? monthsAhead = 1,
        bool immutability = false,
        string? appRole = null)
    {
        var schema = "s_" + Guid.NewGuid().ToString("N")[..16];
        var builder = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { SearchPath = schema };
        var table = AuditTable.Parse(qualified ? $"{schema}.{tableName}" : tableName);
        var database = new AuditDatabase(builder.ConnectionString, schema, table, namePrefix ?? table.Name);

        await using var connection = await database.OpenAsync();
        await ExecuteAsync(connection, $"CREATE SCHEMA {schema}");
        foreach (var script in AuditTrailSchema.Scripts(table, namePrefix))
        {
            await ExecuteAsync(connection, script.Sql);
        }

        if (immutability)
        {
            foreach (var script in AuditTrailSchema.ImmutabilityScripts(table, namePrefix))
            {
                await ExecuteAsync(connection, script.Sql);
            }
        }

        if (appRole is not null)
        {
            await ExecuteAsync(connection, AuditTrailSchema.PrivilegesScript(table, appRole, namePrefix));
        }

        if (monthsAhead is { } n)
        {
            await ExecuteAsync(connection, $"SELECT {database.Object("create_partitions")}({n})");
        }

        return database;
    }

    public async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Xunit.TestContext.Current.CancellationToken);
        return connection;
    }

    public void Dispose()
    {
        using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Xunit.TestContext.Current.CancellationToken);
    }
}
