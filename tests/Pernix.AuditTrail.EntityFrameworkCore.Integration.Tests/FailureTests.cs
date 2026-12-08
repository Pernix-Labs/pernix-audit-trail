using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pernix.AuditTrail.PostgreSql;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class FailureTests(PostgreSqlFixture postgres)
{
    private static readonly DateTimeOffset UnpartitionedMonth = new(2100, 1, 15, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Missing_partition_at_CommitAsync_throws_and_commits_nothing()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var recorder = new EventRecorder();

        await using (var context = CreateContext(db, db.Writer(new FixedTimeProvider(UnpartitionedMonth)), recorder))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.EnqueueAudit(Entry("unpartitioned"));
            context.Items.Add(new Item { Name = "business" });
            await context.SaveChangesAsync(Ct);

            await Assert.ThrowsAsync<AuditPartitionMissingException>(() => transaction.CommitAsync(Ct));

            Assert.Empty(recorder.Matching("TransactionCommitted"));
            Assert.Equal(0, Queue(context).Count);
        }

        Assert.Empty(await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Writer_failure_propagates_unchanged_and_poisons_the_transaction()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var failure = new InvalidOperationException("writer failure");
        var counter = new CommandCountingInterceptor();
        var recorder = new EventRecorder();

        await using (var context = CreateContext(db, new ThrowingWriter(failure), counter, recorder))
        {
            await using (var transaction = await context.Database.BeginTransactionAsync(Ct))
            {
                context.EnqueueAudit(Entry("failing"));
                context.Items.Add(new Item { Name = "rolled-back" });
                await context.SaveChangesAsync(Ct);

                var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.CommitAsync(Ct));

                Assert.Same(failure, thrown);
                Assert.Equal(0, Queue(context).Count);
                var commands = counter.Commands;

                var again = await Assert.ThrowsAsync<AuditTrailQueueException>(() => transaction.CommitAsync(Ct));
                var sync = Assert.Throws<AuditTrailQueueException>(() => transaction.Commit());

                Assert.Equal(AuditTrailQueueReason.PoisonedTransaction, again.Reason);
                Assert.Equal(AuditTrailQueueReason.PoisonedTransaction, sync.Reason);
                Assert.Equal(commands, counter.Commands);
                Assert.Empty(recorder.Matching("TransactionCommitted"));

                await transaction.RollbackAsync(Ct);
            }

            await using (var fresh = await context.Database.BeginTransactionAsync(Ct))
            {
                context.Items.Add(new Item { Name = "fresh" });
                await context.SaveChangesAsync(Ct);
                await fresh.CommitAsync(Ct);
            }
        }

        Assert.Equal(["fresh"], await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    private static AuditQueue Queue(DbContext context) => Assert.IsType<AuditQueue>(AuditQueue.Find(context));

    private static AuditEntry Entry(string action) => new(new AuditSubject("item", "1"), action, new AuditActor("u1"), 1);

    private static ItemsDbContext CreateContext(AuditDatabase db, IAuditTrailWriter writer, params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<ItemsDbContext>()
            .UseNpgsql(db.ConnectionString)
            .UseAuditTrail(writer)
            .AddInterceptors(interceptors)
            .Options);
}
