namespace Pernix.AuditTrail.EntityFrameworkCore;

/// <summary>The guard that raised an <see cref="AuditTrailQueueException"/>. Values start at 1, so 0 is never valid.</summary>
public enum AuditTrailQueueReason
{
    /// <summary>
    /// The context has no audit queue. Call <c>UseAuditTrail(writer)</c> on its <c>DbContextOptionsBuilder</c>.
    /// </summary>
    NoQueue = 1,

    /// <summary>
    /// An append needed the context's current EF transaction and there was none. Begin one with
    /// <c>Database.BeginTransactionAsync</c>, or inside a <c>TransactionScope</c> use
    /// <c>IAuditTrailWriter.AppendEnlistedAsync</c> on the context's connection.
    /// </summary>
    NoTransaction,

    /// <summary>
    /// <c>SaveChanges</c> ran with queued entries and no EF transaction. Nothing was saved. Begin a transaction with
    /// <c>Database.BeginTransactionAsync</c> and commit it with <c>CommitAsync</c>.
    /// </summary>
    NoTransactionAtSave,

    /// <summary>
    /// The context's transaction came from <c>Database.UseTransaction</c>, which the queue does not write in. Call
    /// <c>IAuditTrailWriter.AppendAsync(DbContext, ...)</c> after the business writes instead.
    /// </summary>
    UsedTransaction,

    /// <summary>
    /// A transaction with queued entries was committed with the synchronous <c>Commit</c>. The transaction was not
    /// committed. Commit with <c>CommitAsync</c>.
    /// </summary>
    SyncCommit,

    /// <summary>
    /// Writing the queued entries failed in an earlier commit of this transaction. Roll back or dispose it and re-run
    /// the unit of work on a fresh context.
    /// </summary>
    PoisonedTransaction,

    /// <summary>
    /// The execution strategy retries and the context has no current EF transaction, so the entry was not queued.
    /// Enqueue inside the operation passed to <c>Database.CreateExecutionStrategy().ExecuteAsync</c>, after
    /// <c>Database.BeginTransactionAsync</c>.
    /// </summary>
    RetryingStrategyWithoutTransaction,

    /// <summary>
    /// <c>UseAuditTrail</c> was called twice on the same <c>DbContextOptionsBuilder</c>. Call it once.
    /// </summary>
    UseAuditTrailTwice,

    /// <summary>
    /// The transaction holding queued entries was completed outside EF, for example by
    /// <c>GetDbTransaction().Commit()</c>. The entries were discarded. Commit with <c>CommitAsync</c>, or write with
    /// <c>IAuditTrailWriter.AppendAsync(DbContext, ...)</c> before completing the transaction outside EF.
    /// </summary>
    BypassedCommit,
}
