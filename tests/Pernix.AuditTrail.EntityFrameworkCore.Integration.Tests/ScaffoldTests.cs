using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class ScaffoldTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Package_loads_and_ef_core_connects()
    {
        Assert.Equal("Pernix.AuditTrail.EntityFrameworkCore", Assembly.Load("Pernix.AuditTrail.EntityFrameworkCore").GetName().Name);

        var options = new DbContextOptionsBuilder().UseNpgsql(postgres.ConnectionString).Options;
        await using var context = new DbContext(options);
        Assert.True(await context.Database.CanConnectAsync(TestContext.Current.CancellationToken));
    }
}
