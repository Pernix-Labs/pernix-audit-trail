using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class RollbackTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum End
    {
        Rollback,
        RollbackAsync,
        Dispose,
    }

    [Theory]
    [InlineData(End.Rollback)]
    [InlineData(End.RollbackAsync)]
    [InlineData(End.Dispose)]
    public async Task Ending_without_commit_clears_the_queue_and_the_next_transaction_writes_only_its_own_entries(End end)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var logs = new CapturingLoggerProvider();

        await using (var context = CreateContext(db, db.Writer(), logs))
        {
            var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.EnqueueAudit(Entry("rolled-back"));
            context.Items.Add(new Item { Name = "rolled-back" });
            await context.SaveChangesAsync(Ct);

            await EndAsync(transaction, end);
            if (end != End.Dispose)
            {
                Assert.Equal(0, Queue(context).Count);
                await transaction.DisposeAsync();
            }

            context.ChangeTracker.Clear();
            await using (var next = await context.Database.BeginTransactionAsync(Ct))
            {
                Assert.Equal(0, Queue(context).Count);
                context.EnqueueAudit(Entry("next"));
                context.Items.Add(new Item { Name = "next" });
                await context.SaveChangesAsync(Ct);
                await next.CommitAsync(Ct);
            }
        }

        // Dispose raises no EF rollback event, so the queue drops the entry at the next BeginTransaction with the Warning.
        Assert.Equal(end == End.Dispose ? 1 : 0, Discards(logs).Count);
        Assert.Equal(["next"], await db.ItemNamesAsync());
        Assert.Equal(["next"], await db.AuditActionsAsync());
    }

    [Theory]
    [InlineData(End.Rollback)]
    [InlineData(End.RollbackAsync)]
    [InlineData(End.Dispose)]
    public async Task Rollback_after_a_failed_queue_write_clears_the_poison(End end)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new FailOnceWriter(db.Writer());

        await using (var context = CreateContext(db, writer, new CapturingLoggerProvider()))
        {
            var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.EnqueueAudit(Entry("failed"));
            context.Items.Add(new Item { Name = "failed" });
            await context.SaveChangesAsync(Ct);

            await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.CommitAsync(Ct));
            var poisoned = await Assert.ThrowsAsync<AuditTrailQueueException>(() => transaction.CommitAsync(Ct));
            Assert.Equal(AuditTrailQueueReason.PoisonedTransaction, poisoned.Reason);

            await EndAsync(transaction, end);
            await transaction.DisposeAsync();

            context.ChangeTracker.Clear();
            await using (var next = await context.Database.BeginTransactionAsync(Ct))
            {
                Assert.Equal(0, Queue(context).Count);
                Assert.False(Queue(context).IsPoisoned(next.TransactionId));
                context.EnqueueAudit(Entry("next"));
                context.Items.Add(new Item { Name = "next" });
                await context.SaveChangesAsync(Ct);
                await next.CommitAsync(Ct);
            }
        }

        Assert.Equal(["next"], await db.ItemNamesAsync());
        Assert.Equal(["next"], await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Commit_after_a_failed_rollback_throws_poisoned_and_commits_nothing()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);

        await using (var context = new ItemsDbContext(new DbContextOptionsBuilder<ItemsDbContext>()
            .UseNpgsql(db.ConnectionString)
            .UseAuditTrail(db.Writer())
            .AddInterceptors(new FailingRollbackInterceptor())
            .Options))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.EnqueueAudit(Entry("lost"));
            context.Items.Add(new Item { Name = "lost" });
            await context.SaveChangesAsync(Ct);

            await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.RollbackAsync(Ct));
            Assert.Same(transaction, context.Database.CurrentTransaction);

            var poisoned = await Assert.ThrowsAsync<AuditTrailQueueException>(() => transaction.CommitAsync(Ct));
            Assert.Equal(AuditTrailQueueReason.PoisonedTransaction, poisoned.Reason);
        }

        Assert.Empty(await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    private static async Task EndAsync(IDbContextTransaction transaction, End end)
    {
        switch (end)
        {
            case End.Rollback:
                transaction.Rollback();
                break;
            case End.RollbackAsync:
                await transaction.RollbackAsync(Ct);
                break;
            case End.Dispose:
                await transaction.DisposeAsync();
                break;
        }
    }

    private static List<CapturedLogEntry> Discards(CapturingLoggerProvider logs) =>
        logs.Entries.Where(e => e.EventId.Name == "AuditEntriesDiscarded").ToList();

    private static AuditQueue Queue(DbContext context) => Assert.IsType<AuditQueue>(AuditQueue.Find(context));

    private static AuditEntry Entry(string action) => new(new AuditSubject("item", "1"), action, new AuditActor("u1"), 1);

    private static ItemsDbContext CreateContext(AuditDatabase db, IAuditTrailWriter writer, CapturingLoggerProvider logs) =>
        new(new DbContextOptionsBuilder<ItemsDbContext>()
            .UseNpgsql(db.ConnectionString)
            .UseAuditTrail(writer)
            .UseLoggerFactory(LoggerFactory.Create(builder => builder.AddProvider(logs)))
            .Options);

    private sealed class FailingRollbackInterceptor : DbTransactionInterceptor
    {
        public override InterceptionResult TransactionRollingBack(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result) =>
            throw new InvalidOperationException("rollback failure");

        public override ValueTask<InterceptionResult> TransactionRollingBackAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("rollback failure");
    }

    private sealed class FailOnceWriter(IAuditTrailWriter inner) : IAuditTrailWriter
    {
        private bool failed;

        public Task AppendAsync(DbTransaction transaction, AuditEntry entry, CancellationToken ct = default) =>
            Fail() ?? inner.AppendAsync(transaction, entry, ct);

        public Task AppendAsync(DbTransaction transaction, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default) =>
            Fail() ?? inner.AppendAsync(transaction, entries, ct);

        public Task AppendEnlistedAsync(DbConnection connection, AuditEntry entry, CancellationToken ct = default) =>
            inner.AppendEnlistedAsync(connection, entry, ct);

        public Task AppendEnlistedAsync(DbConnection connection, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default) =>
            inner.AppendEnlistedAsync(connection, entries, ct);

        private Task? Fail()
        {
            if (failed)
            {
                return null;
            }

            failed = true;
            return Task.FromException(new InvalidOperationException("writer failure"));
        }
    }
}
