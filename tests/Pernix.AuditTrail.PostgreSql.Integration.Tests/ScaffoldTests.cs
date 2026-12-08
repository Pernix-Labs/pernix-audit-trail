using System.Reflection;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class ScaffoldTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Package_loads_and_postgres_answers()
    {
        Assert.Equal("Pernix.AuditTrail.PostgreSql", Assembly.Load("Pernix.AuditTrail.PostgreSql").GetName().Name);

        var ct = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(postgres.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SELECT 1", connection);
        Assert.Equal(1, await command.ExecuteScalarAsync(ct));
    }
}
