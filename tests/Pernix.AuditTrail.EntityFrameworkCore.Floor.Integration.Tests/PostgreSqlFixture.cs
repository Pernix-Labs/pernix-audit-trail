using Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;
using Testcontainers.PostgreSql;
using Xunit;

[assembly: AssemblyFixture(typeof(PostgreSqlFixture))]

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class PostgreSqlFixture : IAsyncLifetime
{
    public const string Image = "postgres:13.23";

    private readonly PostgreSqlContainer container = TestContainer.PostgreSql(Image).Build();

    public string ConnectionString => container.GetConnectionString();

    public async ValueTask InitializeAsync() => await container.StartBoundedAsync();

    public async ValueTask DisposeAsync() => await container.DisposeAsync();
}
