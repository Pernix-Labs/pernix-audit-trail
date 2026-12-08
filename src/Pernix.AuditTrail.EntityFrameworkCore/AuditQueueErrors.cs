using Microsoft.EntityFrameworkCore;

namespace Pernix.AuditTrail.EntityFrameworkCore;

internal static class AuditQueueErrors
{
    private const string NoTransaction =
        "The context has no current EF transaction. Begin one with Database.BeginTransactionAsync before appending. Inside a TransactionScope, use IAuditTrailWriter.AppendEnlistedAsync(context.Database.GetDbConnection(), ...).";

    private const string NoTransactionAtSave =
        "SaveChanges was called with queued audit entries and no EF transaction, so the entries could not be written atomically. Nothing was saved. Begin a transaction with Database.BeginTransactionAsync and commit it with CommitAsync, or append in your own transaction with IAuditTrailWriter.AppendAsync(DbContext, ...).";

    private const string UsedTransaction =
        "The context's transaction came from Database.UseTransaction. The audit queue writes only in transactions the context begins with Database.BeginTransaction[Async]. Call IAuditTrailWriter.AppendAsync(DbContext, ...) after the business writes instead.";

    private const string SyncCommit =
        "The EF transaction has queued audit entries, which are written asynchronously at commit. Commit with CommitAsync. The transaction was not committed.";

    private const string PoisonedTransaction =
        "Writing the queued audit entries failed in an earlier commit of this EF transaction. Roll back or dispose the transaction and re-run the unit of work on a fresh context.";

    private const string RetryingStrategyWithoutTransaction =
        "The context's execution strategy retries on failure and the context has no current EF transaction, so a retry could commit the business writes without this entry. The entry was not queued. Enqueue inside the operation passed to Database.CreateExecutionStrategy().ExecuteAsync, after Database.BeginTransactionAsync.";

    private const string UseAuditTrailTwice =
        "UseAuditTrail was already called on this DbContextOptionsBuilder. A context has one audit queue and one writer.";

    private const string BypassedCommit =
        "The EF transaction holding queued audit entries was completed outside EF, for example by GetDbTransaction().Commit(), so its business writes may have committed without them. The queued entries were discarded. Commit with CommitAsync, or write with IAuditTrailWriter.AppendAsync(DbContext, ...) before completing the transaction outside EF.";

    public static AuditTrailQueueException Create(AuditTrailQueueReason reason) => reason switch
    {
        AuditTrailQueueReason.NoTransaction => new(reason, NoTransaction),
        AuditTrailQueueReason.NoTransactionAtSave => new(reason, NoTransactionAtSave),
        AuditTrailQueueReason.UsedTransaction => new(reason, UsedTransaction),
        AuditTrailQueueReason.SyncCommit => new(reason, SyncCommit),
        AuditTrailQueueReason.PoisonedTransaction => new(reason, PoisonedTransaction),
        AuditTrailQueueReason.RetryingStrategyWithoutTransaction => new(reason, RetryingStrategyWithoutTransaction),
        AuditTrailQueueReason.UseAuditTrailTwice => new(reason, UseAuditTrailTwice),
        AuditTrailQueueReason.BypassedCommit => new(reason, BypassedCommit),
        AuditTrailQueueReason.NoQueue => throw new ArgumentException("NoQueue needs the context. Call NoQueue(DbContext).", nameof(reason)),
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };

    public static AuditTrailQueueException NoQueue(DbContext context) =>
        new(
            AuditTrailQueueReason.NoQueue,
            $"DbContext type '{context.GetType().Name}' has no audit queue. Call UseAuditTrail(writer) on its DbContextOptionsBuilder.");
}
