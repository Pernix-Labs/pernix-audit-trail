using System.Data.Common;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Xunit;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

// Pins design.md F1–F8 and the DbTransactionState probe on EF 10 + Npgsql 10. No package code.
public sealed class EfBehaviourPinTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task F1_CurrentTransaction_is_null_at_SavingChanges_for_plain_save_and_ambient_scope()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var recorder = new EventRecorder();

        await using (var context = CreateContext(db, recorder))
        {
            context.Items.Add(new Item { Name = "plain-sync" });
            context.SaveChanges();
            context.Items.Add(new Item { Name = "plain-async" });
            await context.SaveChangesAsync(Ct);
        }

        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await using var context = CreateContext(db, recorder);
            context.Items.Add(new Item { Name = "ambient" });
            await context.SaveChangesAsync(Ct);
        }

        var saves = recorder.Matching("SavingChanges");
        Assert.Equal(3, saves.Count);
        Assert.All(saves, e => Assert.False(e.HadCurrentTransaction));
        Assert.Equal(["plain-sync", "plain-async"], await db.ItemNamesAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task F1_SavingChanges_exception_prevents_any_command(bool async, bool ambient)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var boom = new InvalidOperationException("boom");
        var counter = new CommandCountingInterceptor();
        var recorder = new EventRecorder { ThrowOn = async ? "SavingChangesAsync" : "SavingChanges", Exception = boom };

        using (ambient ? new TransactionScope(TransactionScopeAsyncFlowOption.Enabled) : null)
        {
            await using var context = CreateContext(db, counter, recorder);
            context.Items.Add(new Item { Name = "f1" });

            var thrown = async
                ? await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync(Ct))
                : Assert.Throws<InvalidOperationException>(() => context.SaveChanges());

            Assert.Same(boom, thrown);
            Assert.Equal(0, counter.Commands);
        }

        Assert.Empty(await db.ItemNamesAsync());
    }

    [Fact]
    public async Task F2_TransactionCommittingAsync_exception_prevents_commit_and_propagates()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var boom = new InvalidOperationException("boom");
        var recorder = new EventRecorder { ThrowOn = "TransactionCommittingAsync", Exception = boom };
        await using var context = CreateContext(db, recorder);

        await using (var transaction = await context.Database.BeginTransactionAsync(Ct))
        {
            context.Items.Add(new Item { Name = "f2" });
            await context.SaveChangesAsync(Ct);

            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.CommitAsync(Ct));

            Assert.Same(boom, thrown);
            Assert.Same(transaction, context.Database.CurrentTransaction);
            Assert.Empty(recorder.Matching("TransactionCommitted"));
        }

        Assert.Empty(await db.ItemNamesAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task F3_Disposing_transaction_without_commit_raises_no_transaction_event(bool async)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var recorder = new EventRecorder();
        await using var context = CreateContext(db, recorder);

        var transaction = async ? await context.Database.BeginTransactionAsync(Ct) : context.Database.BeginTransaction();
        context.Items.Add(new Item { Name = "f3" });
        await context.SaveChangesAsync(Ct);
        recorder.Clear();

        if (async)
        {
            await transaction.DisposeAsync();
        }
        else
        {
            transaction.Dispose();
        }

        Assert.Empty(recorder.Events);
        Assert.Null(context.Database.CurrentTransaction);
        Assert.Empty(await db.ItemNamesAsync());
    }

    [Fact]
    public async Task F4_TransactionStarted_id_equals_context_transaction_id()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var recorder = new EventRecorder();
        await using var context = CreateContext(db, recorder);

        using (var transaction = context.Database.BeginTransaction())
        {
            var started = Assert.Single(recorder.Matching("TransactionStarted"));
            Assert.Equal("TransactionStarted", started.Name);
            Assert.NotEqual(Guid.Empty, started.TransactionId);
            Assert.Equal(transaction.TransactionId, started.TransactionId);
            Assert.False(started.HadCurrentTransaction);
        }

        recorder.Clear();
        await using (var transaction = await context.Database.BeginTransactionAsync(Ct))
        {
            var started = Assert.Single(recorder.Matching("TransactionStarted"));
            Assert.Equal("TransactionStartedAsync", started.Name);
            Assert.Equal(transaction.TransactionId, started.TransactionId);
            Assert.False(started.HadCurrentTransaction);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task F5_TransactionUsed_fires_and_its_exception_leaves_no_current_transaction(bool async)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var eventName = async ? "TransactionUsedAsync" : "TransactionUsed";
        await using var connection = await db.OpenAsync();
        await using var dbTransaction = await connection.BeginTransactionAsync(Ct);

        var recorder = new EventRecorder();
        await using (var context = CreateContext(connection, recorder))
        {
            var used = async
                ? await context.Database.UseTransactionAsync(dbTransaction, Ct)
                : context.Database.UseTransaction(dbTransaction);

            var usedEvent = Assert.Single(recorder.Matching("TransactionUsed"));
            Assert.Equal(eventName, usedEvent.Name);
            Assert.NotNull(used);
            Assert.Same(used, context.Database.CurrentTransaction);
            Assert.Equal(used.TransactionId, usedEvent.TransactionId);
            Assert.Same(dbTransaction, used.GetDbTransaction());
        }

        var boom = new InvalidOperationException("boom");
        var throwing = new EventRecorder { ThrowOn = eventName, Exception = boom };
        await using (var context = CreateContext(connection, throwing))
        {
            var thrown = async
                ? await Assert.ThrowsAsync<InvalidOperationException>(() => context.Database.UseTransactionAsync(dbTransaction, Ct))
                : Assert.Throws<InvalidOperationException>(() => context.Database.UseTransaction(dbTransaction));

            Assert.Same(boom, thrown);
            Assert.Null(context.Database.CurrentTransaction);
        }
    }

    [Fact]
    public async Task F6_Failed_save_in_user_transaction_raises_savepoint_events_only()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var recorder = new EventRecorder();
        await using var context = CreateContext(db, recorder);
        await using var transaction = await context.Database.BeginTransactionAsync(Ct);
        context.Items.Add(new Item { Name = "dup" });
        await context.SaveChangesAsync(Ct);
        context.ChangeTracker.Clear();
        recorder.Clear();

        context.Items.Add(new Item { Name = "dup" });
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(Ct));

        var names = Names(recorder.Events);
        Assert.Contains("CreatingSavepointAsync", names);
        Assert.Contains("RollingBackToSavepointAsync", names);
        Assert.DoesNotContain(names, n => n.StartsWith("TransactionRol", StringComparison.Ordinal));
        Assert.Same(transaction, context.Database.CurrentTransaction);
    }

    [Fact]
    public async Task F7_Adopter_savepoints_raise_nameless_events_outside_any_save()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var recorder = new EventRecorder();
        await using var context = CreateContext(db, recorder);
        await using var transaction = await context.Database.BeginTransactionAsync(Ct);
        recorder.Clear();

        await transaction.CreateSavepointAsync("a", Ct);
        await transaction.RollbackToSavepointAsync("a", Ct);
        await transaction.ReleaseSavepointAsync("a", Ct);

        Assert.Equal(
            [
                "CreatingSavepointAsync", "CreatedSavepointAsync",
                "RollingBackToSavepointAsync", "RolledBackToSavepointAsync",
                "ReleasingSavepointAsync", "ReleasedSavepointAsync",
            ],
            Names(recorder.Events));
        Assert.All(recorder.Events, e =>
        {
            Assert.Equal(typeof(TransactionEventData), e.EventDataType);
            Assert.Equal(transaction.TransactionId, e.TransactionId);
        });
        Assert.Empty(recorder.Matching("SavingChanges"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task F8_BeginTransaction_while_current_throws_without_interceptor_event(bool async)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        var recorder = new EventRecorder();
        await using var context = CreateContext(db, recorder);
        await using var transaction = await context.Database.BeginTransactionAsync(Ct);
        recorder.Clear();

        var thrown = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => context.Database.BeginTransactionAsync(Ct))
            : Assert.Throws<InvalidOperationException>(() => context.Database.BeginTransaction());

        Assert.Contains("already in a transaction", thrown.Message, StringComparison.Ordinal);

        Assert.Empty(recorder.Events);
        Assert.Same(transaction, context.Database.CurrentTransaction);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task F8_UseTransaction_of_other_transaction_while_current_raises_TransactionUsed_then_throws(bool async)
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        await using var other = await db.OpenAsync();
        await using var otherTransaction = await other.BeginTransactionAsync(Ct);
        var recorder = new EventRecorder();
        await using var context = CreateContext(db, recorder);
        await using var transaction = await context.Database.BeginTransactionAsync(Ct);
        recorder.Clear();

        var thrown = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => context.Database.UseTransactionAsync(otherTransaction, Ct))
            : Assert.Throws<InvalidOperationException>(() => context.Database.UseTransaction(otherTransaction));

        // Deviation from design.md F8: EF raises TransactionUsed before rejecting a transaction of another connection.
        Assert.Contains("not associated with the current connection", thrown.Message, StringComparison.Ordinal);
        var used = Assert.Single(recorder.Events);
        Assert.Equal(async ? "TransactionUsedAsync" : "TransactionUsed", used.Name);
        Assert.True(used.HadCurrentTransaction);
        Assert.Same(transaction, context.Database.CurrentTransaction);
    }

    [Fact]
    public async Task DbTransaction_Connection_stays_set_after_direct_commit_while_ef_holds_transaction()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        await using var context = CreateContext(db);
        await using var transaction = await context.Database.BeginTransactionAsync(Ct);
        var dbTransaction = transaction.GetDbTransaction();
        Assert.NotNull(dbTransaction.Connection);

        dbTransaction.Commit();

        // Deviation from design.md DbTransactionState (R1): Npgsql 10 keeps Connection set. Completion shows as a throwing IsolationLevel.
        Assert.NotNull(dbTransaction.Connection);
        AssertCompleted(dbTransaction);
        Assert.Same(transaction, context.Database.CurrentTransaction);
    }

    [Fact]
    public async Task DbTransaction_Connection_stays_set_after_raw_sql_commit_while_ef_holds_transaction()
    {
        using var db = await AuditDatabase.CreateAsync(postgres);
        await using var context = CreateContext(db);
        await using var transaction = await context.Database.BeginTransactionAsync(Ct);
        var dbTransaction = transaction.GetDbTransaction();
        context.Items.Add(new Item { Name = "raw" });
        await context.SaveChangesAsync(Ct);

        await context.Database.ExecuteSqlRawAsync("COMMIT", Ct);

        Assert.NotNull(dbTransaction.Connection);
        AssertCompleted(dbTransaction);
        Assert.Same(transaction, context.Database.CurrentTransaction);
        Assert.Equal(["raw"], await db.ItemNamesAsync());
    }

    private static ItemsDbContext CreateContext(AuditDatabase db, params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<ItemsDbContext>().UseNpgsql(db.ConnectionString).AddInterceptors(interceptors).Options);

    private static ItemsDbContext CreateContext(DbConnection connection, params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<ItemsDbContext>().UseNpgsql(connection).AddInterceptors(interceptors).Options);

    private static void AssertCompleted(DbTransaction transaction)
    {
        var thrown = Assert.Throws<InvalidOperationException>(() => transaction.IsolationLevel);
        Assert.Contains("has completed", thrown.Message, StringComparison.Ordinal);
    }

    private static List<string> Names(IEnumerable<RecordedEvent> events) => events.Select(e => e.Name).ToList();
}
