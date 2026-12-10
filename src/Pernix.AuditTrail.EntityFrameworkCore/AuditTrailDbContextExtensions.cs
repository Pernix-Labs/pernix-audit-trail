using Microsoft.EntityFrameworkCore;

namespace Pernix.AuditTrail.EntityFrameworkCore;

/// <summary>Queues audit entries on a <see cref="DbContext"/> configured with <c>UseAuditTrail</c>.</summary>
public static class AuditTrailDbContextExtensions
{
    /// <summary>Appends <paramref name="entry"/> to this context instance's audit queue. No database round trip.</summary>
    /// <remarks>
    /// <para>
    /// Commit with <c>CommitAsync</c> on a transaction the context began with <c>Database.BeginTransaction[Async]</c>.
    /// The queue is written there with one <see cref="IAuditTrailWriter"/> list call, in enqueue order, before the
    /// commit. The package never begins, commits, rolls back or disposes the transaction. Enqueue before
    /// <c>BeginTransactionAsync</c> is allowed: the entries are written in the next transaction the context begins.
    /// <c>created_at</c> is the commit time, not the enqueue time, and all rows of one commit share it. The
    /// <c>IReadOnlyList&lt;AuditEntry&gt;</c> passed to <see cref="IAuditTrailWriter"/> <c>AppendAsync</c> at commit is the
    /// live queue, valid only for the duration of the call, and a writer must not keep the reference.
    /// </para>
    /// <para>
    /// Guards, each an <see cref="AuditTrailQueueException"/> with nothing queued and no SQL sent:
    /// <see cref="AuditTrailQueueReason.NoQueue"/> (no <c>UseAuditTrail</c>),
    /// <see cref="AuditTrailQueueReason.RetryingStrategyWithoutTransaction"/>,
    /// <see cref="AuditTrailQueueReason.UsedTransaction"/> (current transaction came from <c>Database.UseTransaction</c>),
    /// <see cref="AuditTrailQueueReason.BypassedCommit"/>. Later, <c>SaveChanges</c> with queued entries and no EF
    /// transaction throws <see cref="AuditTrailQueueReason.NoTransactionAtSave"/>, a synchronous <c>Commit</c> throws
    /// <see cref="AuditTrailQueueReason.SyncCommit"/>, and a commit after a failed queue write throws
    /// <see cref="AuditTrailQueueReason.PoisonedTransaction"/>. A failed queue write propagates the writer's exception
    /// unchanged and the transaction does not commit. Re-run the unit of work on a fresh context.
    /// </para>
    /// <para>
    /// Under a retrying execution strategy (<c>EnableRetryOnFailure</c> or a custom <c>IExecutionStrategy</c>), enqueue
    /// inside the operation passed to <c>strategy.ExecuteAsync</c>, after <c>BeginTransactionAsync</c>. An enqueue with
    /// no current EF transaction throws <see cref="AuditTrailQueueReason.RetryingStrategyWithoutTransaction"/>, because a
    /// retry could commit the business writes without the entry. Entries of a failed attempt are discarded with Warning
    /// <c>AuditEntriesDiscarded</c>. A custom strategy that does not derive from <c>ExecutionStrategy</c> and forwards
    /// <c>RetriesOnFailure</c> reads false inside <c>ExecuteAsync</c>, so the guard does not fire for it.
    /// </para>
    /// <para>
    /// <c>Rollback[Async]</c> through EF clears the queue. Disposing an uncommitted transaction raises no EF event: its
    /// entries are discarded with Warning <c>AuditEntriesDiscarded</c> at the next use of the context (enqueue,
    /// <c>SaveChanges</c>, begin or use of a transaction) or at context dispose or reset, and are never written. A rollback
    /// to a savepoint drops entries enqueued after the most recent live savepoint. Savepoint events carry no name and a
    /// rolled-back savepoint stays live, so truncation is exact only when no entries are enqueued between two savepoints
    /// that are both live at the outer rollback. Otherwise later entries are kept (an extra row, never a lost one). See
    /// ADR 0001, Amendment 2026-12-10. Entries dropped without a commit (context disposed or returned to the pool,
    /// transaction ended outside EF) are logged as Warning <c>AuditEntriesDiscarded</c> with count and context type.
    /// </para>
    /// <para>
    /// A commit no EF interceptor sees (<c>GetDbTransaction().Commit()</c>, raw SQL <c>COMMIT</c>) commits the business
    /// writes without the queued entries. While EF still holds that transaction, the next <c>SaveChanges[Async]</c>,
    /// <c>EnqueueAudit</c>, <c>IAuditTrailWriter.AppendAsync(DbContext, ...)</c> or <c>Commit[Async]</c> discards the
    /// entries and throws <see cref="AuditTrailQueueReason.BypassedCommit"/>. Once EF has disposed the transaction, or
    /// the context is disposed, only the Warning is logged. A raw <c>COMMIT</c> followed by a new transaction on the same
    /// connection passed to <c>Database.UseTransaction</c> is not detected when the provider returns the same
    /// <c>DbTransaction</c> instance (Npgsql): <c>CommitAsync</c> writes the entries in the new transaction, not the one
    /// that committed the business writes. For transactions completed outside EF, write with
    /// <c>IAuditTrailWriter.AppendAsync(DbContext, ...)</c> before completing them. See
    /// <c>pernix-architecture/adr/0001-transactional-row-writer-pattern.md</c>, "Clarification (2026-12-08): EF-invisible
    /// commits and savepoints" and "Amendment (2026-12-09): precise limits of the EF clarification", bullet "Rebinding
    /// after a raw commit is not detected".
    /// </para>
    /// <para>
    /// The queue keeps a reference to <paramref name="entry"/> and its snapshot buffers until the transaction commits or
    /// rolls back, or the queue discards it. Do not change or reuse those buffers before then. Inside a
    /// <c>TransactionScope</c>, use <c>IAuditTrailWriter.AppendEnlistedAsync(context.Database.GetDbConnection(), ...)</c>.
    /// </para>
    /// </remarks>
    /// <param name="context">The context whose queue receives the entry.</param>
    /// <param name="entry">The entry to queue.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="entry"/> is null.</exception>
    /// <exception cref="AuditTrailQueueException">A guard listed in remarks rejected the entry. Nothing is queued.</exception>
    public static void EnqueueAudit(this DbContext context, AuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(entry);

        var queue = AuditQueue.Find(context) ?? throw AuditQueueErrors.NoQueue(context);
        queue.Enqueue(context.Database, entry);
    }
}
