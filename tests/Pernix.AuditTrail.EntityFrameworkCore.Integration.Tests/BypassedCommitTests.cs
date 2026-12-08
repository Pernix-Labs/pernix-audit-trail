using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

// The business rows of a bypassed commit commit without the queued entries: the residual gap of Req 4 AC8.
public sealed class BypassedCommitTests(PostgreSqlFixture postgres)
{
    private const string DiscardEvent = "AuditEntriesDiscarded";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Bypass
    {
        DbTransactionCommit,
        RawSqlCommit,
    }

    public enum Detection
    {
        SaveChangesAsync,
        EnqueueAudit,
        AppendAsync,
        CommitAsync,
        Commit,
    }

    public static TheoryData<Bypass, Detection> Cases()
    {
        var data = new TheoryData<Bypass, Detection>();
        foreach (var bypass in Enum.GetValues<Bypass>())
        {
            foreach (var detection in Enum.GetValues<Detection>())
            {
                data.Add(bypass, detection);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Next_ef_visible_use_throws_BypassedCommit_and_discards_the_queue(Bypass bypass, Detection detection)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var logs = new CapturingLoggerProvider();
        var writer = db.Writer();
        var counter = new CommandCountingInterceptor();

        await using (var context = CreateContext(db, writer, logs, counter))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.EnqueueAudit(Entry("lost-1"));
            context.EnqueueAudit(Entry("lost-2"));
            context.Items.Add(new Item { Name = "business" });
            await context.SaveChangesAsync(Ct);

            await BypassAsync(context, transaction, bypass);
            context.Items.Add(new Item { Name = "after-bypass" });
            var commands = counter.Commands;

            var thrown = await Assert.ThrowsAsync<AuditTrailQueueException>(() => DetectAsync(context, transaction, writer, detection));

            Assert.Equal(AuditTrailQueueReason.BypassedCommit, thrown.Reason);
            Assert.Equal(commands, counter.Commands);
            Assert.Equal(0, Queue(context).Count);
            AssertDiscarded(logs, 2);
        }

        AssertDiscarded(logs, 2);
        Assert.Equal(["business"], await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Dispose_after_bypass_logs_Warning_and_next_BeginTransactionAsync_does_not_throw()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var logs = new CapturingLoggerProvider();

        await using (var context = CreateContext(db, db.Writer(), logs))
        {
            await using (var transaction = await context.Database.BeginTransactionAsync(Ct))
            {
                context.EnqueueAudit(Entry("lost"));
                context.Items.Add(new Item { Name = "business" });
                await context.SaveChangesAsync(Ct);
                transaction.GetDbTransaction().Commit();
            }

            Assert.Empty(Discards(logs));

            await using (var next = await context.Database.BeginTransactionAsync(Ct))
            {
                AssertDiscarded(logs, 1);
                Assert.Equal(0, Queue(context).Count);
                context.EnqueueAudit(Entry("next"));
                await next.CommitAsync(Ct);
            }
        }

        AssertDiscarded(logs, 1);
        Assert.Equal(["business"], await db.ItemNamesAsync());
        Assert.Equal(["next"], await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Context_dispose_after_bypass_logs_Warning_without_throwing()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var logs = new CapturingLoggerProvider();

        var context = CreateContext(db, db.Writer(), logs);
        var transaction = await context.Database.BeginTransactionAsync(Ct);
        context.EnqueueAudit(Entry("lost"));
        context.Items.Add(new Item { Name = "business" });
        await context.SaveChangesAsync(Ct);
        transaction.GetDbTransaction().Commit();

        await context.DisposeAsync();

        AssertDiscarded(logs, 1);
        Assert.Equal(["business"], await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    [Fact]
    public async Task RollbackAsync_after_bypass_logs_Warning_and_surfaces_only_the_provider_error()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var logs = new CapturingLoggerProvider();

        await using (var context = CreateContext(db, db.Writer(), logs))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.EnqueueAudit(Entry("lost"));
            context.Items.Add(new Item { Name = "business" });
            await context.SaveChangesAsync(Ct);
            transaction.GetDbTransaction().Commit();

            // The package does not throw (D7). Npgsql then rejects the rollback of its completed transaction.
            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.RollbackAsync(Ct));

            Assert.Contains("has completed", thrown.Message, StringComparison.Ordinal);
            Assert.Equal(0, Queue(context).Count);
            AssertDiscarded(logs, 1);
        }

        AssertDiscarded(logs, 1);
        Assert.Equal(["business"], await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Without_a_queue_AppendAsync_after_bypass_surfaces_the_writer_error()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var writer = db.Writer();

        await using (var context = new ItemsDbContext(new DbContextOptionsBuilder<ItemsDbContext>().UseNpgsql(db.ConnectionString).Options))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.Items.Add(new Item { Name = "business" });
            await context.SaveChangesAsync(Ct);
            transaction.GetDbTransaction().Commit();

            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.AppendAsync(context, Entry("late"), Ct));
        }

        Assert.Equal(["business"], await db.ItemNamesAsync());
        Assert.Empty(await db.AuditActionsAsync());
    }

    [Fact]
    public async Task Same_connection_BeginTransactionAsync_after_raw_commit_throws_the_ef_error_and_keeps_the_queue()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var logs = new CapturingLoggerProvider();

        await using var context = CreateContext(db, db.Writer(), logs);
        await using var transaction = await context.Database.BeginTransactionAsync(Ct);
        context.EnqueueAudit(Entry("queued"));
        await context.Database.ExecuteSqlRawAsync("COMMIT", Ct);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => context.Database.BeginTransactionAsync(Ct));

        Assert.Contains("already in a transaction", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(1, Queue(context).Count);
        Assert.Empty(Discards(logs));
    }

    // Npgsql reuses the NpgsqlTransaction instance per connection, so the raw BeginTransaction returns EF's own
    // DbTransaction, live again. EF treats UseTransaction of it as a no-op, the bypass is no longer detectable, and
    // CommitAsync writes the queue in the new database transaction, not the one that committed the business rows.
    [Fact]
    public async Task Same_connection_UseTransactionAsync_after_raw_commit_is_silent_on_Npgsql()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var logs = new CapturingLoggerProvider();

        await using (var context = CreateContext(db, db.Writer(), logs))
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            context.EnqueueAudit(Entry("queued"));
            context.Items.Add(new Item { Name = "business" });
            await context.SaveChangesAsync(Ct);
            await context.Database.ExecuteSqlRawAsync("COMMIT", Ct);

            var raw = await context.Database.GetDbConnection().BeginTransactionAsync(Ct);
            Assert.Same(transaction.GetDbTransaction(), raw);

            var used = await context.Database.UseTransactionAsync(raw, Ct);
            Assert.Same(transaction, used);

            await transaction.CommitAsync(Ct);
            Assert.Equal(0, Queue(context).Count);
        }

        Assert.Empty(Discards(logs));
        Assert.Equal(["business"], await db.ItemNamesAsync());
        Assert.Equal(["queued"], await db.AuditActionsAsync());
    }

    private static async Task BypassAsync(ItemsDbContext context, IDbContextTransaction transaction, Bypass bypass)
    {
        if (bypass == Bypass.DbTransactionCommit)
        {
            transaction.GetDbTransaction().Commit();
        }
        else
        {
            await context.Database.ExecuteSqlRawAsync("COMMIT", Ct);
        }
    }

    private static async Task DetectAsync(ItemsDbContext context, IDbContextTransaction transaction, IAuditTrailWriter writer, Detection detection)
    {
        switch (detection)
        {
            case Detection.SaveChangesAsync:
                await context.SaveChangesAsync(Ct);
                break;
            case Detection.EnqueueAudit:
                context.EnqueueAudit(Entry("rejected"));
                break;
            case Detection.AppendAsync:
                await writer.AppendAsync(context, Entry("rejected"), Ct);
                break;
            case Detection.CommitAsync:
                await transaction.CommitAsync(Ct);
                break;
            case Detection.Commit:
                transaction.Commit();
                break;
        }
    }

    private static void AssertDiscarded(CapturingLoggerProvider logs, int count)
    {
        var warning = Assert.Single(Discards(logs));
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal(count, warning.Value("Count"));
        Assert.Equal(nameof(ItemsDbContext), warning.Value("ContextType"));
    }

    private static List<CapturedLogEntry> Discards(CapturingLoggerProvider logs) =>
        logs.Entries.Where(e => e.EventId.Name == DiscardEvent).ToList();

    private static AuditQueue Queue(DbContext context) => Assert.IsType<AuditQueue>(AuditQueue.Find(context));

    private static AuditEntry Entry(string action) => new(new AuditSubject("item", "1"), action, new AuditActor("u1"), 1);

    private static ItemsDbContext CreateContext(AuditDatabase db, IAuditTrailWriter writer, CapturingLoggerProvider logs, params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<ItemsDbContext>()
            .UseNpgsql(db.ConnectionString)
            .UseAuditTrail(writer)
            .UseLoggerFactory(LoggerFactory.Create(builder => builder.AddProvider(logs)))
            .AddInterceptors(interceptors)
            .Options);
}
