using Microsoft.EntityFrameworkCore;

namespace Pernix.AuditTrail.EntityFrameworkCore;

/// <summary>Queues audit entries on the scope's <typeparamref name="TContext"/> instance. Register with <c>AddAuditTrailQueue</c>.</summary>
/// <typeparam name="TContext">A context type configured with <c>UseAuditTrail</c> and registered scoped.</typeparam>
public interface IAuditTrailQueue<TContext>
    where TContext : DbContext
{
    /// <summary>Calls <c>EnqueueAudit</c> on the scope's <typeparamref name="TContext"/> instance. No database round trip.</summary>
    /// <remarks>
    /// Commit with <c>CommitAsync</c> on a transaction the context began with <c>Database.BeginTransaction[Async]</c>.
    /// Enqueue before <c>BeginTransactionAsync</c> is allowed. <c>created_at</c> is the commit time. The queue keeps a
    /// reference to the entry and its snapshot buffers until commit or rollback. See <c>EnqueueAudit</c> for every guard,
    /// the retrying-strategy rule, savepoints and the bypassed-commit limit.
    /// </remarks>
    /// <param name="entry">The entry to queue.</param>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    /// <exception cref="AuditTrailQueueException">A guard rejected the entry. Nothing is queued.</exception>
    void Enqueue(AuditEntry entry);
}
