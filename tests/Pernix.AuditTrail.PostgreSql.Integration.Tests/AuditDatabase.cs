using System.Globalization;
using Npgsql;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

// A unique schema with the audit DDL applied only through AuditTrailSchema. Connections default search_path to it.
// Each schema has its own pool. Dispose clears it to keep the suite under the server max_connections.
// Redaction roles are cluster-wide: CreateAsync creates them, Dispose drops them.
internal sealed class AuditDatabase : IDisposable
{
    private readonly string connectionString;

    private AuditDatabase(
        string connectionString, string schema, AuditTable table, string prefix, (string App, string Definer, string Caller)? redaction)
    {
        this.connectionString = connectionString;
        Schema = schema;
        Table = table;
        Prefix = prefix;
        Redaction = redaction;
    }

    public (string App, string Definer, string Caller)? Redaction { get; }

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
        int? fixedMonths = 1,
        int? monthsAhead = null,
        bool immutability = false,
        string? appRole = null,
        (string App, string Definer, string Caller)? redaction = null)
    {
        var schema = "s_" + Guid.NewGuid().ToString("N")[..16];
        var builder = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { SearchPath = schema };
        var table = AuditTable.Parse(qualified ? $"{schema}.{tableName}" : tableName);
        var database = new AuditDatabase(builder.ConnectionString, schema, table, namePrefix ?? table.Name, redaction);

        await using var connection = await database.OpenAsync();
        await ExecuteAsync(connection, $"CREATE SCHEMA {schema}");
        foreach (var script in AuditTrailSchema.Scripts(table, namePrefix))
        {
            await ExecuteAsync(connection, script.Sql);
        }

        // Same name and bound form as <prefix>_create_partitions, for TestClock months instead of DB now().
        for (var month = 0; month <= fixedMonths; month++)
        {
            var start = TestClock.MonthStart(month);
            var end = TestClock.MonthStart(month + 1);
            await ExecuteAsync(
                connection,
                $"CREATE TABLE {schema}.{database.Prefix}_{start.ToString("yyyy_MM", CultureInfo.InvariantCulture)} PARTITION OF {table} FOR VALUES FROM ('{start:O}') TO ('{end:O}')");
        }

        if (immutability)
        {
            foreach (var script in AuditTrailSchema.ImmutabilityScripts(table, namePrefix))
            {
                await ExecuteAsync(connection, script.Sql);
            }
        }

        if (redaction is { } roles)
        {
            await ExecuteAsync(
                connection,
                $"CREATE ROLE {roles.App} NOLOGIN; CREATE ROLE {roles.Definer} NOLOGIN; CREATE ROLE {roles.Caller} NOLOGIN; GRANT {roles.Definer} TO current_user");
            appRole ??= roles.App;
        }

        if (appRole is not null)
        {
            await ExecuteAsync(connection, AuditTrailSchema.PrivilegesScript(table, appRole, namePrefix));
        }

        if (redaction is { } granted)
        {
            await ExecuteAsync(
                connection, AuditTrailSchema.RedactionPrivilegesScript(table, granted.App, granted.Definer, granted.Caller, namePrefix));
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

    // Unique role names for CreateAsync(redaction: ...).
    public static (string App, string Definer, string Caller) NewRedactionRoles()
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        return ($"ra_{id}", $"rd_{id}", $"rc_{id}");
    }

    public void Dispose()
    {
        using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
        if (Redaction is { } roles)
        {
            connection.Open();
            using var command = new NpgsqlCommand(
                $"DROP OWNED BY {roles.App}, {roles.Definer}, {roles.Caller}; DROP ROLE {roles.App}, {roles.Definer}, {roles.Caller}",
                connection);
            command.ExecuteNonQuery();
            connection.Close();
            NpgsqlConnection.ClearPool(connection);
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Xunit.TestContext.Current.CancellationToken);
    }
}
