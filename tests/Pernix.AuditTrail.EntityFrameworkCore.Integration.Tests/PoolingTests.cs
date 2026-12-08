using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class PoolingTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AddDbContextPool_lease_after_a_lease_returned_with_entries_starts_empty()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddDbContextPool<ItemsDbContext>(options => Configure(options, db, logs));
        await using var provider = services.BuildServiceProvider();

        ItemsDbContext leaseA;
        await using (var scope = provider.CreateAsyncScope())
        {
            leaseA = scope.ServiceProvider.GetRequiredService<ItemsDbContext>();
            leaseA.EnqueueAudit(Entry("lease-a"));
        }

        await using (var scope = provider.CreateAsyncScope())
        {
            var leaseB = scope.ServiceProvider.GetRequiredService<ItemsDbContext>();
            Assert.Same(leaseA, leaseB);
            await CommitOwnEntryAsync(leaseB);
        }

        await AssertOnlySecondLeaseWrittenAsync(db, logs);
    }

    [Fact]
    public async Task AddPooledDbContextFactory_lease_after_a_lease_returned_with_entries_starts_empty()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddPooledDbContextFactory<ItemsDbContext>(options => Configure(options, db, logs));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<ItemsDbContext>>();

        var leaseA = await factory.CreateDbContextAsync(Ct);
        leaseA.EnqueueAudit(Entry("lease-a"));
        await leaseA.DisposeAsync();

        await using (var leaseB = await factory.CreateDbContextAsync(Ct))
        {
            Assert.Same(leaseA, leaseB);
            await CommitOwnEntryAsync(leaseB);
        }

        await AssertOnlySecondLeaseWrittenAsync(db, logs);
    }

    private static async Task CommitOwnEntryAsync(ItemsDbContext lease)
    {
        Assert.Equal(0, Assert.IsType<AuditQueue>(AuditQueue.Find(lease)).Count);
        lease.EnqueueAudit(Entry("lease-b"));
        lease.Items.Add(new Item { Name = "lease-b" });
        await EfUnitOfWorkShape.CommitAsync(lease, Ct);
    }

    private static async Task AssertOnlySecondLeaseWrittenAsync(AuditDatabase db, CapturingLoggerProvider logs)
    {
        Assert.Equal(["lease-b"], await db.AuditActionsAsync());
        Assert.Equal(["lease-b"], await db.ItemNamesAsync());

        var warning = Assert.Single(logs.Entries, e => e.EventId.Name == "AuditEntriesDiscarded");
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal(1, warning.Value("Count"));
        Assert.Equal(nameof(ItemsDbContext), warning.Value("ContextType"));
    }

    private static AuditEntry Entry(string action) => new(new AuditSubject("item", "1"), action, new AuditActor("u1"), 1);

    private static void Configure(DbContextOptionsBuilder options, AuditDatabase db, CapturingLoggerProvider logs) =>
        options
            .UseNpgsql(db.ConnectionString)
            .UseAuditTrail(db.Writer())
            .UseLoggerFactory(LoggerFactory.Create(builder => builder.AddProvider(logs)));
}
