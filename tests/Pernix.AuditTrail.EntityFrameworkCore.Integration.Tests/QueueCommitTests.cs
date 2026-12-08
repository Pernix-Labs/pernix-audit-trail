using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class QueueCommitTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum EnqueuePath
    {
        Facade,
        Enqueue,
    }

    [Fact]
    public async Task Enqueue_save_and_CommitAsync_write_entries_and_business_rows()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        await using (var context = CreateContext(db, db.Writer()))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.EnqueueAudit(Entry("before-save"));
            context.Items.Add(new Item { Name = "item" });
            await context.SaveChangesAsync(Ct);
            context.EnqueueAudit(Entry("after-save"));

            Assert.Empty(await db.AuditActionsAsync());
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(["item"], await db.ItemNamesAsync());
        Assert.Equal(["before-save", "after-save"], await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Entries_only_commit_writes_the_entries()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        await using (var context = CreateContext(db, db.Writer()))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.EnqueueAudit(Entry("entries-only"));
            await transaction.CommitAsync(Ct);
        }

        Assert.Empty(await db.ItemNamesAsync());
        Assert.Equal(["entries-only"], await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Several_saves_flush_once_at_commit_in_enqueue_order()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new RecordingWriter(db.Writer());
        await using (var context = CreateContext(db, writer))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);

            context.EnqueueAudit(Entry("save-1"));
            context.Items.Add(new Item { Name = "a" });
            await context.SaveChangesAsync(Ct);

            context.EnqueueAudit(Entry("save-2"));
            context.Items.Add(new Item { Name = "b" });
            await context.SaveChangesAsync(Ct);

            context.EnqueueAudit(Entry("after-saves"));
            Assert.Empty(writer.Calls);

            await transaction.CommitAsync(Ct);

            var call = Assert.Single(writer.Calls);
            Assert.Equal("AppendAsync(entries)", call.Overload);
            Assert.Equal(3, call.Count);
            Assert.Same(transaction.GetDbTransaction(), call.Transaction);
        }

        Assert.Equal(["a", "b"], await db.ItemNamesAsync());
        Assert.Equal(["save-1", "save-2", "after-saves"], await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Rows_of_one_commit_share_created_at()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var time = new FixedTimeProvider(now);
        await using (var context = CreateContext(db, db.Writer(time)))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.EnqueueAudit(Entry("t-1"));
            context.EnqueueAudit(Entry("t-2"));
            context.EnqueueAudit(Entry("t-3"));
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(1, time.Reads);
        Assert.Equal([now, now, now], await db.AuditCreatedAtAsync());
    }

    [Fact]
    public async Task Entries_enqueued_before_BeginTransactionAsync_are_written()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var counter = new CommandCountingInterceptor();
        await using (var context = CreateContext(db, db.Writer(), counter))
        {
            context.EnqueueAudit(Entry("before-begin"));
            Assert.Equal(0, counter.Commands);
            Assert.Equal(0, counter.ConnectionOpens);

            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.Items.Add(new Item { Name = "item" });
            await context.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(["item"], await db.ItemNamesAsync());
        Assert.Equal(["before-begin"], await db.AuditActionsAsync());
    }

    [Theory]
    [InlineData(EnqueuePath.Facade)]
    [InlineData(EnqueuePath.Enqueue)]
    public async Task Unit_of_work_shape_commits_business_and_audit_rows(EnqueuePath path)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var services = new ServiceCollection();
        var writer = db.Writer();
        services.AddDbContext<ItemsDbContext>(options => options.UseNpgsql(db.ConnectionString).UseAuditTrail(writer));
        services.AddAuditTrailQueue<ItemsDbContext>();

        await using (var provider = services.BuildServiceProvider())
        await using (var scope = provider.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ItemsDbContext>();
            Action<AuditEntry> enqueue = path == EnqueuePath.Facade
                ? scope.ServiceProvider.GetRequiredService<IAuditTrailQueue<ItemsDbContext>>().Enqueue
                : context.EnqueueAudit;

            enqueue(Entry("uow-1"));
            context.Items.Add(new Item { Name = "uow" });
            enqueue(Entry("uow-2"));
            Assert.Equal(2, Assert.IsType<AuditQueue>(AuditQueue.Find(context)).Count);

            await EfUnitOfWorkShape.CommitAsync(context, Ct);
        }

        Assert.Equal(["uow"], await db.ItemNamesAsync());
        Assert.Equal(["uow-1", "uow-2"], await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Empty_queue_commit_does_not_call_the_writer()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new RecordingWriter(db.Writer());
        await using (var context = CreateContext(db, writer))
        {
            context.Items.Add(new Item { Name = "empty-queue" });
            await EfUnitOfWorkShape.CommitAsync(context, Ct);
        }

        Assert.Empty(writer.Calls);
        Assert.Equal(["empty-queue"], await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    private static AuditEntry Entry(string action) => new(new AuditSubject("item", "1"), action, new AuditActor("u1"), 1);

    private static ItemsDbContext CreateContext(AuditDatabase db, IAuditTrailWriter writer, params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<ItemsDbContext>()
            .UseNpgsql(db.ConnectionString)
            .UseAuditTrail(writer)
            .AddInterceptors(interceptors)
            .Options);
}
