using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed class ExecutionStrategyTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Fault
    {
        BeforeBegin,
        BusinessCommand,
        Flush,
        AfterFlush,
    }

    [Theory]
    [InlineData(Fault.BeforeBegin)]
    [InlineData(Fault.BusinessCommand)]
    [InlineData(Fault.Flush)]
    [InlineData(Fault.AfterFlush)]
    public async Task Failed_attempt_entries_are_dropped_with_a_Warning_and_the_retry_writes_only_its_own(Fault fault)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var logs = new CapturingLoggerProvider();
        var writer = new FailOnceWriter(db.Writer(), fail: fault == Fault.Flush);
        var faultOnOpen = new FaultOnFirstOpenInterceptor();
        var faultOnInsert = new FaultOnFirstInsertInterceptor();
        var faultOnCommit = new FaultOnFirstCommitInterceptor();
        var builder = Options(db, writer, logs);
        if (fault == Fault.BeforeBegin)
        {
            builder.AddInterceptors(faultOnOpen);
        }
        else if (fault == Fault.BusinessCommand)
        {
            builder.AddInterceptors(faultOnInsert);
        }
        else if (fault == Fault.AfterFlush)
        {
            // Registered after UseAuditTrail: runs after the flush and skips the database commit.
            builder.AddInterceptors(faultOnCommit);
        }

        var attempts = 0;
        await using (var context = new ItemsDbContext(builder.Options))
        {
            await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                attempts++;
                context.ChangeTracker.Clear();
                await using var transaction = await context.Database.BeginTransactionAsync(Ct);
                context.EnqueueAudit(Entry($"attempt-{attempts}"));
                context.Items.Add(new Item { Name = "business" });
                await context.SaveChangesAsync(Ct);
                await transaction.CommitAsync(Ct);
            });
        }

        Assert.Equal(2, attempts);
        Assert.Equal(fault == Fault.BeforeBegin, faultOnOpen.Faulted);
        Assert.Equal(fault == Fault.BusinessCommand, faultOnInsert.Faulted);
        Assert.Equal(fault == Fault.AfterFlush, faultOnCommit.Faulted);
        Assert.Equal(fault == Fault.Flush, writer.Failed);
        Assert.Equal(["business"], await db.ItemNamesAsync());
        Assert.Equal(["attempt-2"], await db.AuditActionsAsync());

        var discards = Discards(logs);
        if (fault == Fault.BeforeBegin)
        {
            Assert.Empty(discards);
        }
        else
        {
            var warning = Assert.Single(discards);
            Assert.Equal(LogLevel.Warning, warning.Level);
            Assert.Equal(1, warning.Value("Count"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Enqueue_outside_the_operation_throws_RetryingStrategyWithoutTransaction_and_queues_nothing(bool facade)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var logs = new CapturingLoggerProvider();
        var counter = new CommandCountingInterceptor();
        var services = new ServiceCollection();
        services.AddDbContext<ItemsDbContext>(options => Configure(options, db, db.Writer(), logs).AddInterceptors(counter));
        services.AddAuditTrailQueue<ItemsDbContext>();
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ItemsDbContext>();
            var auditQueue = scope.ServiceProvider.GetRequiredService<IAuditTrailQueue<ItemsDbContext>>();
            Action<AuditEntry> enqueue = facade ? auditQueue.Enqueue : context.EnqueueAudit;

            AssertRefused(enqueue, context, counter);

            await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await context.Database.BeginTransactionAsync(Ct);
                enqueue(Entry("own"));
                context.Items.Add(new Item { Name = "own" });
                await context.SaveChangesAsync(Ct);
                await transaction.CommitAsync(Ct);
            });
        }

        Assert.Equal(["own"], await db.ItemNamesAsync());
        Assert.Equal(["own"], await db.AuditActionsAsync());
        Assert.Empty(Discards(logs));
    }

    [Fact]
    public async Task Enqueue_inside_the_operation_before_BeginTransactionAsync_throws_RetryingStrategyWithoutTransaction()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var logs = new CapturingLoggerProvider();
        var counter = new CommandCountingInterceptor();

        await using (var context = new ItemsDbContext(Options(db, db.Writer(), logs).AddInterceptors(counter).Options))
        {
            // First enqueue of the context runs inside the operation, where EF suspends RetriesOnFailure.
            await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                AssertRefused(context.EnqueueAudit, context, counter);

                await using var transaction = await context.Database.BeginTransactionAsync(Ct);
                context.EnqueueAudit(Entry("own"));
                context.Items.Add(new Item { Name = "own" });
                await context.SaveChangesAsync(Ct);
                await transaction.CommitAsync(Ct);
            });
        }

        Assert.Equal(["own"], await db.ItemNamesAsync());
        Assert.Equal(["own"], await db.AuditActionsAsync());
        Assert.Empty(Discards(logs));
    }

    private static void AssertRefused(Action<AuditEntry> enqueue, DbContext context, CommandCountingInterceptor counter)
    {
        var commands = counter.Commands;
        var opens = counter.ConnectionOpens;

        var thrown = Assert.Throws<AuditTrailQueueException>(() => enqueue(Entry("refused")));

        Assert.Equal(AuditTrailQueueReason.RetryingStrategyWithoutTransaction, thrown.Reason);
        Assert.Equal(0, Assert.IsType<AuditQueue>(AuditQueue.Find(context)).Count);
        Assert.Equal(commands, counter.Commands);
        Assert.Equal(opens, counter.ConnectionOpens);
    }

    private static List<CapturedLogEntry> Discards(CapturingLoggerProvider logs) =>
        logs.Entries.Where(e => e.EventId.Name == "AuditEntriesDiscarded").ToList();

    private static AuditEntry Entry(string action) => new(new AuditSubject("item", "1"), action, new AuditActor("u1"), 1);

    private static NpgsqlException Transient() => new("Transient test fault.", new TimeoutException());

    private static DbContextOptionsBuilder<ItemsDbContext> Options(AuditDatabase db, IAuditTrailWriter writer, CapturingLoggerProvider logs) =>
        (DbContextOptionsBuilder<ItemsDbContext>)Configure(new DbContextOptionsBuilder<ItemsDbContext>(), db, writer, logs);

    private static DbContextOptionsBuilder Configure(
        DbContextOptionsBuilder options, AuditDatabase db, IAuditTrailWriter writer, CapturingLoggerProvider logs) =>
        options
            .UseNpgsql(db.ConnectionString, static npgsql => npgsql.EnableRetryOnFailure(1, TimeSpan.Zero, null))
            .UseAuditTrail(writer)
            .UseLoggerFactory(LoggerFactory.Create(builder => builder.AddProvider(logs)));

    private sealed class FailOnceWriter(IAuditTrailWriter inner, bool fail) : IAuditTrailWriter
    {
        public bool Failed { get; private set; }

        public Task AppendAsync(DbTransaction transaction, AuditEntry entry, CancellationToken ct = default) =>
            inner.AppendAsync(transaction, entry, ct);

        public Task AppendAsync(DbTransaction transaction, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default)
        {
            if (fail && !Failed)
            {
                Failed = true;
                return Task.FromException(Transient());
            }

            return inner.AppendAsync(transaction, entries, ct);
        }

        public Task AppendEnlistedAsync(DbConnection connection, AuditEntry entry, CancellationToken ct = default) =>
            inner.AppendEnlistedAsync(connection, entry, ct);

        public Task AppendEnlistedAsync(DbConnection connection, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default) =>
            inner.AppendEnlistedAsync(connection, entries, ct);
    }

    private sealed class FaultOnFirstOpenInterceptor : DbConnectionInterceptor
    {
        public bool Faulted { get; private set; }

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!Faulted)
            {
                Faulted = true;
                throw Transient();
            }

            return new(result);
        }
    }

    private sealed class FaultOnFirstInsertInterceptor : DbCommandInterceptor
    {
        public bool Faulted { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            FaultOnce(command);
            return new(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            FaultOnce(command);
            return new(result);
        }

        private void FaultOnce(DbCommand command)
        {
            if (!Faulted && command.CommandText.Contains("INSERT", StringComparison.OrdinalIgnoreCase))
            {
                Faulted = true;
                throw Transient();
            }
        }
    }

    private sealed class FaultOnFirstCommitInterceptor : DbTransactionInterceptor
    {
        public bool Faulted { get; private set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!Faulted)
            {
                Faulted = true;
                throw Transient();
            }

            return new(result);
        }
    }
}
