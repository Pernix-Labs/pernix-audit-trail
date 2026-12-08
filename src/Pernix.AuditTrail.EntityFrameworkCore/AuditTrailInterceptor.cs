using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Pernix.AuditTrail.EntityFrameworkCore;

internal sealed class AuditTrailInterceptor : ISaveChangesInterceptor, IDbTransactionInterceptor
{
    private readonly IAuditTrailWriter writer;

    public AuditTrailInterceptor(IAuditTrailWriter writer)
    {
        this.writer = writer;
    }

    public InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Guard(eventData.Context);
        return result;
    }

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Guard(eventData.Context);
        return new ValueTask<InterceptionResult<int>>(result);
    }

    public int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        EndSave(eventData.Context);
        return result;
    }

    public ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        EndSave(eventData.Context);
        return new ValueTask<int>(result);
    }

    public void SaveChangesFailed(DbContextErrorEventData eventData) => EndSave(eventData.Context);

    public Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        EndSave(eventData.Context);
        return Task.CompletedTask;
    }

    public void SaveChangesCanceled(DbContextEventData eventData) => EndSave(eventData.Context);

    public Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        EndSave(eventData.Context);
        return Task.CompletedTask;
    }

    public DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        Started(eventData, result);
        return result;
    }

    public ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        Started(eventData, result);
        return new ValueTask<DbTransaction>(result);
    }

    public DbTransaction TransactionUsed(DbConnection connection, TransactionEventData eventData, DbTransaction result)
    {
        Used(eventData, result);
        return result;
    }

    public ValueTask<DbTransaction> TransactionUsedAsync(
        DbConnection connection,
        TransactionEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        Used(eventData, result);
        return new ValueTask<DbTransaction>(result);
    }

    public InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        var queue = AuditQueue.Find(eventData.Context);
        if (queue is null)
        {
            return result;
        }

        CheckCommit(queue, eventData.TransactionId);

        if (queue.Count > 0)
        {
            throw AuditQueueErrors.Create(AuditTrailQueueReason.SyncCommit);
        }

        return result;
    }

    public ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        var queue = AuditQueue.Find(eventData.Context);
        if (queue is null)
        {
            return new ValueTask<InterceptionResult>(result);
        }

        CheckCommit(queue, eventData.TransactionId);

        if (queue.Count == 0)
        {
            return new ValueTask<InterceptionResult>(result);
        }

        return FlushAsync(queue, transaction, eventData.TransactionId, result, cancellationToken);
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        AuditQueue.Find(eventData.Context)?.Committed();

    public Task TransactionCommittedAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        AuditQueue.Find(eventData.Context)?.Committed();
        return Task.CompletedTask;
    }

    public InterceptionResult TransactionRollingBack(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        AuditQueue.Find(eventData.Context)?.RollBack(eventData.TransactionId);
        return result;
    }

    public ValueTask<InterceptionResult> TransactionRollingBackAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        AuditQueue.Find(eventData.Context)?.RollBack(eventData.TransactionId);
        return new ValueTask<InterceptionResult>(result);
    }

    public void CreatedSavepoint(DbTransaction transaction, TransactionEventData eventData) =>
        BoundQueue(eventData)?.SavepointCreated();

    public Task CreatedSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
    {
        BoundQueue(eventData)?.SavepointCreated();
        return Task.CompletedTask;
    }

    public void RolledBackToSavepoint(DbTransaction transaction, TransactionEventData eventData) =>
        BoundQueue(eventData)?.RolledBackToSavepoint();

    public Task RolledBackToSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
    {
        BoundQueue(eventData)?.RolledBackToSavepoint();
        return Task.CompletedTask;
    }

    public void ReleasedSavepoint(DbTransaction transaction, TransactionEventData eventData) =>
        BoundQueue(eventData)?.SavepointReleased();

    public Task ReleasedSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
    {
        BoundQueue(eventData)?.SavepointReleased();
        return Task.CompletedTask;
    }

    private static void Guard(DbContext? context)
    {
        var queue = AuditQueue.Find(context);
        if (queue is null)
        {
            return;
        }

        var current = context!.Database.CurrentTransaction;
        queue.Sync(current);
        queue.ThrowIfBypassed(current);
        if (queue.Count > 0 && current is null)
        {
            throw AuditQueueErrors.Create(AuditTrailQueueReason.NoTransactionAtSave);
        }

        queue.InSave = true;
    }

    private static void EndSave(DbContext? context)
    {
        var queue = AuditQueue.Find(context);
        if (queue is not null)
        {
            queue.InSave = false;
        }
    }

    // CurrentTransaction is not yet assigned here, and any bound transaction has ended.
    private static void Started(TransactionEndEventData eventData, DbTransaction transaction)
    {
        var queue = AuditQueue.Find(eventData.Context);
        if (queue is null)
        {
            return;
        }

        queue.Sync(null);
        queue.Bind(eventData.TransactionId, transaction, used: false);
    }

    // CurrentTransaction still set: EF throws after this event (design F8), so the binding stays.
    private static void Used(TransactionEventData eventData, DbTransaction transaction)
    {
        var queue = AuditQueue.Find(eventData.Context);
        if (queue is null)
        {
            return;
        }

        var current = eventData.Context!.Database.CurrentTransaction;
        if (current is null)
        {
            queue.Sync(null);
        }
        else
        {
            queue.ThrowIfBypassed(current);
        }

        if (queue.Count > 0)
        {
            throw AuditQueueErrors.Create(AuditTrailQueueReason.UsedTransaction);
        }

        if (current is null)
        {
            queue.Bind(eventData.TransactionId, transaction, used: true);
        }
    }

    // Bypass before poison, so a bypassed commit is reported as BypassedCommit (design D8).
    private static void CheckCommit(AuditQueue queue, Guid transactionId)
    {
        queue.ThrowIfBypassed(transactionId);

        if (queue.IsPoisoned(transactionId))
        {
            throw AuditQueueErrors.Create(AuditTrailQueueReason.PoisonedTransaction);
        }
    }

    private static AuditQueue? BoundQueue(TransactionEventData eventData)
    {
        var queue = AuditQueue.Find(eventData.Context);
        return queue is not null && queue.BoundTransactionId == eventData.TransactionId ? queue : null;
    }

    private async ValueTask<InterceptionResult> FlushAsync(
        AuditQueue queue,
        DbTransaction transaction,
        Guid transactionId,
        InterceptionResult result,
        CancellationToken cancellationToken)
    {
        var count = queue.Count;
        try
        {
            await writer.AppendAsync(transaction, queue.Entries, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            queue.RecordPending(transactionId, count);
            queue.Poison(transactionId);
            throw;
        }

        queue.RecordPending(transactionId, count);
        queue.Clear();
        return result;
    }
}
