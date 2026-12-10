using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class SavepointTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Rollback_to_savepoint_drops_entries_enqueued_after_it_and_keeps_earlier_ones()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);

        await using (var context = CreateContext(db, db.Writer()))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            await EnqueueAndSaveAsync(context, "e1");
            await transaction.CreateSavepointAsync("a", Ct);
            await EnqueueAndSaveAsync(context, "e2");

            await transaction.RollbackToSavepointAsync("a", Ct);
            Assert.Equal(["e1"], Actions(context));

            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(["e1"], await db.ItemNamesAsync());
        Assert.Equal(["e1"], await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Nested_savepoints_rolled_back_innermost_first_truncate_in_LIFO_order()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);

        await using (var context = CreateContext(db, db.Writer()))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            await EnqueueAndSaveAsync(context, "e0");
            await transaction.CreateSavepointAsync("a", Ct);
            await transaction.CreateSavepointAsync("b", Ct);
            await EnqueueAndSaveAsync(context, "e1");

            await transaction.RollbackToSavepointAsync("b", Ct);
            Assert.Equal(["e0"], Actions(context));

            await EnqueueAndSaveAsync(context, "e2");
            await transaction.RollbackToSavepointAsync("a", Ct);
            Assert.Equal(["e0"], Actions(context));

            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(["e0"], await db.ItemNamesAsync());
        Assert.Equal(["e0"], await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Release_of_inner_savepoint_then_rollback_to_outer_truncates_to_outer()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);

        await using (var context = CreateContext(db, db.Writer()))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            await EnqueueAndSaveAsync(context, "e0");
            await transaction.CreateSavepointAsync("a", Ct);
            await EnqueueAndSaveAsync(context, "e1");
            await transaction.CreateSavepointAsync("b", Ct);
            await EnqueueAndSaveAsync(context, "e2");

            await transaction.ReleaseSavepointAsync("b", Ct);
            Assert.Equal(["e0", "e1", "e2"], Actions(context));

            await transaction.RollbackToSavepointAsync("a", Ct);
            Assert.Equal(["e0"], Actions(context));

            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(["e0"], await db.ItemNamesAsync());
        Assert.Equal(["e0"], await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Rollback_to_savepoint_keeps_it_for_a_second_rollback()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);

        await using (var context = CreateContext(db, db.Writer()))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            await EnqueueAndSaveAsync(context, "e0");
            await transaction.CreateSavepointAsync("a", Ct);
            await EnqueueAndSaveAsync(context, "e1");
            await transaction.RollbackToSavepointAsync("a", Ct);

            await EnqueueAndSaveAsync(context, "e2");
            await transaction.RollbackToSavepointAsync("a", Ct);
            Assert.Equal(["e0"], Actions(context));

            await EnqueueAndSaveAsync(context, "e3");
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(["e0", "e3"], await db.ItemNamesAsync());
        Assert.Equal(["e0", "e3"], await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Failed_save_rolled_back_to_EFs_own_savepoint_keeps_entries_enqueued_before_it()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = new RecordingWriter(db.Writer());

        await using (var context = CreateContext(db, writer))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            await EnqueueAndSaveAsync(context, "dup");

            context.EnqueueAudit(Entry("before-failed-save"));
            context.Items.Add(new Item { Name = "dup" });
            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(Ct));
            context.ChangeTracker.Clear();
            Assert.Equal(["dup", "before-failed-save"], Actions(context));

            await transaction.CommitAsync(Ct);
        }

        var call = Assert.Single(writer.Calls);
        Assert.Equal(2, call.Count);
        Assert.Equal(["dup"], await db.ItemNamesAsync());
        Assert.Equal(["dup", "before-failed-save"], await db.AuditActionsAsync());
    }

    // Design D4 limit: nameless savepoint events truncate to the most recent savepoint, keeping an extra row.
    [Fact]
    public async Task Rollback_to_an_older_savepoint_truncates_to_the_most_recent_one()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);

        await using (var context = CreateContext(db, db.Writer()))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            await transaction.CreateSavepointAsync("a", Ct);
            await EnqueueAndSaveAsync(context, "e1");
            await transaction.CreateSavepointAsync("b", Ct);
            await EnqueueAndSaveAsync(context, "e2");

            await transaction.RollbackToSavepointAsync("a", Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Empty(await db.ItemNamesAsync());
        Assert.Equal(["e1"], await db.AuditActionsAsync());
    }

    // ADR 0001, Amendment 2026-12-10: B stays live after its rollback, so rollback to A truncates to B and keeps e1.
    [Fact]
    public async Task Rollback_to_outer_after_rollback_to_inner_keeps_entries_between_the_savepoints()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);

        await using (var context = CreateContext(db, db.Writer()))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            await transaction.CreateSavepointAsync("a", Ct);
            await EnqueueAndSaveAsync(context, "e1");
            await transaction.CreateSavepointAsync("b", Ct);
            await EnqueueAndSaveAsync(context, "e2");

            await transaction.RollbackToSavepointAsync("b", Ct);
            Assert.Equal(["e1"], Actions(context));

            await transaction.RollbackToSavepointAsync("a", Ct);
            Assert.Equal(["e1"], Actions(context));

            await transaction.CommitAsync(Ct);
        }

        Assert.Empty(await db.ItemNamesAsync());
        Assert.Equal(["e1"], await db.AuditActionsAsync());
    }

    private static async Task EnqueueAndSaveAsync(ItemsDbContext context, string name)
    {
        context.EnqueueAudit(Entry(name));
        context.Items.Add(new Item { Name = name });
        await context.SaveChangesAsync(Ct);
        context.ChangeTracker.Clear();
    }

    private static List<string> Actions(DbContext context)
    {
        var actions = new List<string>();
        foreach (var entry in Assert.IsType<AuditQueue>(AuditQueue.Find(context)).Entries)
        {
            actions.Add(entry.Action);
        }

        return actions;
    }

    private static AuditEntry Entry(string action) => new(new AuditSubject("item", "1"), action, new AuditActor("u1"), 1);

    private static ItemsDbContext CreateContext(AuditDatabase db, IAuditTrailWriter writer) =>
        new(new DbContextOptionsBuilder<ItemsDbContext>()
            .UseNpgsql(db.ConnectionString)
            .UseAuditTrail(writer)
            .Options);
}
