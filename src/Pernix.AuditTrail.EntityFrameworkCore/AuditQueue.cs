using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Pernix.AuditTrail.EntityFrameworkCore;

internal sealed class AuditQueue : IResettableService, IDisposable
{
    private const string LoggerCategory = "Pernix.AuditTrail.EntityFrameworkCore.AuditQueue";

    private readonly List<AuditEntry> entries = [];
    private readonly ICurrentDbContext currentContext;
    private readonly ILoggerFactory loggerFactory;

    private Guid boundTxId;
    private bool boundIsUsed;
    private DbTransaction? boundDbTransaction;
    private Guid poisonedTxId;
    private Guid pendingTxId;
    private int pendingCount;
    private List<int>? savepoints;
    private IExecutionStrategy? executionStrategy;

    public AuditQueue(ICurrentDbContext currentContext, ILoggerFactory loggerFactory)
    {
        this.currentContext = currentContext;
        this.loggerFactory = loggerFactory;
    }

    public IReadOnlyList<AuditEntry> Entries => entries;

    public int Count => entries.Count;

    public Guid BoundTransactionId => boundTxId;

    // Savepoint events raised inside SaveChanges are EF's own and are ignored (design D4).
    public bool InSave { get; set; }

    public static AuditQueue? Find(DbContext? context) =>
        context is null
            ? null
            : ((IInfrastructure<IServiceProvider>)context).Instance.GetService(typeof(AuditQueue)) as AuditQueue;

    public void Enqueue(DatabaseFacade database, AuditEntry entry)
    {
        var current = database.CurrentTransaction;

        if (current is null && IsConfiguredToRetry(database))
        {
            throw AuditQueueErrors.Create(AuditTrailQueueReason.RetryingStrategyWithoutTransaction);
        }

        Sync(current);
        ThrowIfBypassed(current);

        if (current is not null && boundIsUsed)
        {
            throw AuditQueueErrors.Create(AuditTrailQueueReason.UsedTransaction);
        }

        entries.Add(entry);

        if (current is not null && boundTxId == Guid.Empty)
        {
            boundTxId = current.TransactionId;
            boundDbTransaction = current.GetDbTransaction();
        }
    }

    public void Sync(IDbContextTransaction? current)
    {
        if (boundTxId != Guid.Empty && (current is null || current.TransactionId != boundTxId))
        {
            Discard(entries.Count);
            ClearEntries();
            Unbind();
        }

        if (pendingTxId != Guid.Empty && (current is null || current.TransactionId != pendingTxId))
        {
            Discard(pendingCount);
            ResetPending();
        }
    }

    public void ThrowIfBypassed(IDbContextTransaction? current)
    {
        if (current is not null)
        {
            ThrowIfBypassed(current.TransactionId);
        }
    }

    public void ThrowIfBypassed(Guid transactionId)
    {
        if (DiscardIfBypassed(transactionId))
        {
            throw AuditQueueErrors.Create(AuditTrailQueueReason.BypassedCommit);
        }
    }

    public void Bind(Guid transactionId, DbTransaction transaction, bool used)
    {
        boundTxId = transactionId;
        boundDbTransaction = transaction;
        boundIsUsed = used;
        poisonedTxId = Guid.Empty;
    }

    public bool IsPoisoned(Guid transactionId) => poisonedTxId != Guid.Empty && poisonedTxId == transactionId;

    public void Poison(Guid transactionId)
    {
        poisonedTxId = transactionId;
        ClearEntries();
    }

    public void RecordPending(Guid transactionId, int count)
    {
        pendingTxId = transactionId;
        pendingCount = count;
    }

    public void ResetPending()
    {
        pendingTxId = Guid.Empty;
        pendingCount = 0;
    }

    public void Committed()
    {
        ResetPending();
        savepoints?.Clear();
        InSave = false;
    }

    public void RollBack(Guid transactionId)
    {
        DiscardIfBypassed(transactionId);

        // Poison first: if the provider rollback then fails, a later commit must not succeed without the entries.
        if (entries.Count > 0 && transactionId == boundTxId)
        {
            poisonedTxId = transactionId;
        }

        ClearEntries();
        Unbind();
        ResetPending();
    }

    public void Clear() => ClearEntries();

    public void SavepointCreated()
    {
        if (!InSave)
        {
            (savepoints ??= []).Add(entries.Count);
        }
    }

    public void RolledBackToSavepoint()
    {
        if (InSave || savepoints is not { Count: > 0 })
        {
            return;
        }

        var length = savepoints[^1];
        if (length < entries.Count)
        {
            entries.RemoveRange(length, entries.Count - length);
        }
    }

    public void SavepointReleased()
    {
        if (!InSave && savepoints is { Count: > 0 })
        {
            savepoints.RemoveAt(savepoints.Count - 1);
        }
    }

    public void ResetState()
    {
        Discard(entries.Count);
        ClearEntries();
        Unbind();
        poisonedTxId = Guid.Empty;
        ResetPending();
    }

    public Task ResetStateAsync(CancellationToken cancellationToken = default)
    {
        ResetState();
        return Task.CompletedTask;
    }

    public void Dispose() => ResetState();

    // EF suspends ExecutionStrategy.RetriesOnFailure inside ExecuteAsync, so MaxRetryCount is read instead.
    private bool IsConfiguredToRetry(DatabaseFacade database)
    {
        executionStrategy ??= database.CreateExecutionStrategy();
        return executionStrategy is ExecutionStrategy strategy
            ? strategy.MaxRetryCount > 0
            : executionStrategy.RetriesOnFailure;
    }

    private bool DiscardIfBypassed(Guid transactionId)
    {
        if (entries.Count == 0
            || transactionId != boundTxId
            || boundDbTransaction is null
            || !DbTransactionState.IsCompleted(boundDbTransaction))
        {
            return false;
        }

        Discard(entries.Count);
        ClearEntries();
        Unbind();
        return true;
    }

    private void ClearEntries()
    {
        entries.Clear();
        savepoints?.Clear();
    }

    private void Unbind()
    {
        boundTxId = Guid.Empty;
        boundIsUsed = false;
        boundDbTransaction = null;
        InSave = false;
    }

    private void Discard(int count)
    {
        if (count == 0)
        {
            return;
        }

        AuditQueueLog.Discarded(loggerFactory.CreateLogger(LoggerCategory), count, currentContext.Context.GetType().Name, null);
    }
}
