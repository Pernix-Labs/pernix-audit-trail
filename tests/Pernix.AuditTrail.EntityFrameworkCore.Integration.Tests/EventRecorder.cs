using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

public sealed record RecordedEvent(string Name, DbContext? Context, Guid TransactionId, bool HadCurrentTransaction, Type EventDataType);

public sealed class EventRecorder : ISaveChangesInterceptor, IDbTransactionInterceptor
{
    private readonly List<RecordedEvent> events = [];

    public string? ThrowOn { get; init; }

    public Exception? Exception { get; init; }

    public IReadOnlyList<RecordedEvent> Events => events;

    public List<RecordedEvent> Matching(params string[] prefixes) =>
        events.Where(e => prefixes.Any(p => e.Name.StartsWith(p, StringComparison.Ordinal))).ToList();

    public void Clear() => events.Clear();

    public InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        RecordSave(nameof(SavingChanges), eventData);
        return result;
    }

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        RecordSave(nameof(SavingChangesAsync), eventData);
        return new(result);
    }

    public InterceptionResult<DbTransaction> TransactionStarting(
        DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result)
    {
        Record(nameof(TransactionStarting), eventData.Context, eventData.TransactionId, eventData);
        return result;
    }

    public ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
        DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
    {
        Record(nameof(TransactionStartingAsync), eventData.Context, eventData.TransactionId, eventData);
        return new(result);
    }

    public DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        Record(nameof(TransactionStarted), eventData);
        return result;
    }

    public ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        Record(nameof(TransactionStartedAsync), eventData);
        return new(result);
    }

    public DbTransaction TransactionUsed(DbConnection connection, TransactionEventData eventData, DbTransaction result)
    {
        Record(nameof(TransactionUsed), eventData);
        return result;
    }

    public ValueTask<DbTransaction> TransactionUsedAsync(
        DbConnection connection, TransactionEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        Record(nameof(TransactionUsedAsync), eventData);
        return new(result);
    }

    public InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        Record(nameof(TransactionCommitting), eventData);
        return result;
    }

    public ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        Record(nameof(TransactionCommittingAsync), eventData);
        return new(result);
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        Record(nameof(TransactionCommitted), eventData);

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Record(nameof(TransactionCommittedAsync), eventData);
        return Task.CompletedTask;
    }

    public InterceptionResult TransactionRollingBack(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        Record(nameof(TransactionRollingBack), eventData);
        return result;
    }

    public ValueTask<InterceptionResult> TransactionRollingBackAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        Record(nameof(TransactionRollingBackAsync), eventData);
        return new(result);
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        Record(nameof(TransactionRolledBack), eventData);

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Record(nameof(TransactionRolledBackAsync), eventData);
        return Task.CompletedTask;
    }

    public InterceptionResult CreatingSavepoint(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        Record(nameof(CreatingSavepoint), eventData);
        return result;
    }

    public ValueTask<InterceptionResult> CreatingSavepointAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        Record(nameof(CreatingSavepointAsync), eventData);
        return new(result);
    }

    public void CreatedSavepoint(DbTransaction transaction, TransactionEventData eventData) =>
        Record(nameof(CreatedSavepoint), eventData);

    public Task CreatedSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
    {
        Record(nameof(CreatedSavepointAsync), eventData);
        return Task.CompletedTask;
    }

    public InterceptionResult RollingBackToSavepoint(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        Record(nameof(RollingBackToSavepoint), eventData);
        return result;
    }

    public ValueTask<InterceptionResult> RollingBackToSavepointAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        Record(nameof(RollingBackToSavepointAsync), eventData);
        return new(result);
    }

    public void RolledBackToSavepoint(DbTransaction transaction, TransactionEventData eventData) =>
        Record(nameof(RolledBackToSavepoint), eventData);

    public Task RolledBackToSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
    {
        Record(nameof(RolledBackToSavepointAsync), eventData);
        return Task.CompletedTask;
    }

    public InterceptionResult ReleasingSavepoint(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        Record(nameof(ReleasingSavepoint), eventData);
        return result;
    }

    public ValueTask<InterceptionResult> ReleasingSavepointAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        Record(nameof(ReleasingSavepointAsync), eventData);
        return new(result);
    }

    public void ReleasedSavepoint(DbTransaction transaction, TransactionEventData eventData) =>
        Record(nameof(ReleasedSavepoint), eventData);

    public Task ReleasedSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
    {
        Record(nameof(ReleasedSavepointAsync), eventData);
        return Task.CompletedTask;
    }

    public void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) =>
        Record(nameof(TransactionFailed), eventData);

    public Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Record(nameof(TransactionFailedAsync), eventData);
        return Task.CompletedTask;
    }

    private void RecordSave(string name, DbContextEventData eventData) => Record(name, eventData.Context, Guid.Empty, eventData);

    private void Record(string name, TransactionEventData eventData) => Record(name, eventData.Context, eventData.TransactionId, eventData);

    private void Record(string name, DbContext? context, Guid transactionId, EventData eventData)
    {
        events.Add(new RecordedEvent(name, context, transactionId, context?.Database.CurrentTransaction is not null, eventData.GetType()));
        ThrowIfConfigured(name);
    }

    private void ThrowIfConfigured(string name)
    {
        if (name == ThrowOn)
        {
            throw Exception!;
        }
    }
}
