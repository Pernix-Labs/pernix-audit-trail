using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class GuardTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum SaveMode
    {
        Async,
        Sync,
        TransactionScope,
    }

    [Fact]
    public async Task Enqueue_without_UseAuditTrail_throws_NoQueue()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var counter = new CommandCountingInterceptor();
        await using (var context = new ItemsDbContext(new DbContextOptionsBuilder<ItemsDbContext>()
            .UseNpgsql(db.ConnectionString)
            .AddInterceptors(counter)
            .Options))
        {
            var thrown = Assert.Throws<AuditTrailQueueException>(() => context.EnqueueAudit(Entry("no-queue")));

            Assert.Equal(AuditTrailQueueReason.NoQueue, thrown.Reason);
            Assert.Contains($"'{nameof(ItemsDbContext)}'", thrown.Message, StringComparison.Ordinal);
            Assert.Contains("UseAuditTrail", thrown.Message, StringComparison.Ordinal);
            Assert.Equal(0, counter.Commands);
            Assert.Null(AuditQueue.Find(context));
        }

        Assert.Empty(await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    [Theory]
    [InlineData(SaveMode.Async)]
    [InlineData(SaveMode.Sync)]
    [InlineData(SaveMode.TransactionScope)]
    public async Task Save_with_queue_and_no_EF_transaction_throws_NoTransactionAtSave_and_saves_nothing(SaveMode mode)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var counter = new CommandCountingInterceptor();

        using (mode == SaveMode.TransactionScope ? new TransactionScope(TransactionScopeAsyncFlowOption.Enabled) : null)
        {
            await using var context = CreateContext(db, db.Writer(), counter);
            var queued = Entry("queued");
            context.EnqueueAudit(queued);
            context.Items.Add(new Item { Name = "unsaved" });

            var thrown = mode == SaveMode.Sync
                ? Assert.Throws<AuditTrailQueueException>(() => context.SaveChanges())
                : await Assert.ThrowsAsync<AuditTrailQueueException>(() => context.SaveChangesAsync(Ct));

            Assert.Equal(AuditTrailQueueReason.NoTransactionAtSave, thrown.Reason);
            Assert.Equal(0, counter.Commands);
            Assert.Same(queued, Assert.Single(Queue(context).Entries));
        }

        Assert.Empty(await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Enqueue_under_a_UseTransaction_transaction_throws_UsedTransaction(bool async)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var counter = new CommandCountingInterceptor();
        await using var connection = await db.OpenAsync();
        await using var dbTransaction = await connection.BeginTransactionAsync(Ct);

        await using (var context = CreateContext(connection, db.Writer(), counter))
        {
            if (async)
            {
                await context.Database.UseTransactionAsync(dbTransaction, Ct);
            }
            else
            {
                context.Database.UseTransaction(dbTransaction);
            }

            var thrown = Assert.Throws<AuditTrailQueueException>(() => context.EnqueueAudit(Entry("used")));

            Assert.Equal(AuditTrailQueueReason.UsedTransaction, thrown.Reason);
            Assert.Contains("AppendAsync(DbContext, ...)", thrown.Message, StringComparison.Ordinal);
            Assert.Equal(0, counter.Commands);
            Assert.Equal(0, Queue(context).Count);

            context.Items.Add(new Item { Name = "used" });
            await context.SaveChangesAsync(Ct);
        }

        await dbTransaction.CommitAsync(Ct);

        Assert.Equal(["used"], await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UseTransaction_with_a_non_empty_queue_throws_UsedTransaction(bool async)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var counter = new CommandCountingInterceptor();
        await using var connection = await db.OpenAsync();
        await using var dbTransaction = await connection.BeginTransactionAsync(Ct);

        await using (var context = CreateContext(connection, db.Writer(), counter))
        {
            var queued = Entry("queued");
            context.EnqueueAudit(queued);

            var thrown = async
                ? await Assert.ThrowsAsync<AuditTrailQueueException>(() => context.Database.UseTransactionAsync(dbTransaction, Ct))
                : Assert.Throws<AuditTrailQueueException>(() => context.Database.UseTransaction(dbTransaction));

            Assert.Equal(AuditTrailQueueReason.UsedTransaction, thrown.Reason);
            Assert.Equal(0, counter.Commands);
            Assert.Null(context.Database.CurrentTransaction);
            Assert.Same(queued, Assert.Single(Queue(context).Entries));
        }

        await dbTransaction.CommitAsync(Ct);

        Assert.Empty(await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Sync_Commit_with_queue_throws_SyncCommit_and_does_not_commit()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var counter = new CommandCountingInterceptor();
        var recorder = new EventRecorder();

        await using (var context = CreateContext(db, db.Writer(), counter, recorder))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            var queued = Entry("queued");
            context.EnqueueAudit(queued);
            context.Items.Add(new Item { Name = "uncommitted" });
            await context.SaveChangesAsync(Ct);
            var commands = counter.Commands;

            var thrown = Assert.Throws<AuditTrailQueueException>(() => transaction.Commit());

            Assert.Equal(AuditTrailQueueReason.SyncCommit, thrown.Reason);
            Assert.Contains("CommitAsync", thrown.Message, StringComparison.Ordinal);
            Assert.Equal(commands, counter.Commands);
            Assert.Empty(recorder.Matching("TransactionCommitted"));
            Assert.Same(transaction, context.Database.CurrentTransaction);
            Assert.Same(queued, Assert.Single(Queue(context).Entries));
        }

        Assert.Empty(await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Sync_SaveChanges_inside_a_transaction_with_queue_proceeds()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);

        await using (var context = CreateContext(db, db.Writer()))
        {
            using var transaction = context.Database.BeginTransaction();
            var queued = Entry("queued");
            context.EnqueueAudit(queued);
            context.Items.Add(new Item { Name = "sync-save" });

            Assert.Equal(1, context.SaveChanges());
            Assert.Same(queued, Assert.Single(Queue(context).Entries));

            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(["sync-save"], await db.ItemNamesAsync());
        Assert.Equal(["queued"], await db.AuditActionsAsync());
    }

    [Fact]
    public async Task UseAuditTrail_twice_throws_UseAuditTrailTwice_and_keeps_one_interceptor()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var builder = new DbContextOptionsBuilder<ItemsDbContext>().UseNpgsql(db.ConnectionString).UseAuditTrail(db.Writer());

        var thrown = Assert.Throws<AuditTrailQueueException>(() => builder.UseAuditTrail(db.Writer()));

        Assert.Equal(AuditTrailQueueReason.UseAuditTrailTwice, thrown.Reason);
        var interceptors = builder.Options.FindExtension<CoreOptionsExtension>()!.Interceptors!;
        Assert.Single(interceptors.OfType<AuditTrailInterceptor>());
        Assert.Single(builder.Options.Extensions.OfType<AuditTrailOptionsExtension>());
    }

    private static AuditQueue Queue(DbContext context) => Assert.IsType<AuditQueue>(AuditQueue.Find(context));

    private static AuditEntry Entry(string action) => new(new AuditSubject("item", "1"), action, new AuditActor("u1"), 1);

    private static ItemsDbContext CreateContext(AuditDatabase db, IAuditTrailWriter writer, params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<ItemsDbContext>()
            .UseNpgsql(db.ConnectionString)
            .UseAuditTrail(writer)
            .AddInterceptors(interceptors)
            .Options);

    private static ItemsDbContext CreateContext(System.Data.Common.DbConnection connection, IAuditTrailWriter writer, params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<ItemsDbContext>()
            .UseNpgsql(connection)
            .UseAuditTrail(writer)
            .AddInterceptors(interceptors)
            .Options);
}
