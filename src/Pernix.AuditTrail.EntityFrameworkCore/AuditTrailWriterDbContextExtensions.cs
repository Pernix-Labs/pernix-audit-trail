using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Pernix.AuditTrail.EntityFrameworkCore;

/// <summary>Appends audit entries in the current EF transaction of a <see cref="DbContext"/>.</summary>
public static class AuditTrailWriterDbContextExtensions
{
    /// <summary>Writes <paramref name="entry"/> in <c>context.Database.CurrentTransaction</c>.</summary>
    /// <remarks>
    /// <para>
    /// Does not need <c>UseAuditTrail</c>, never queues and never writes queued entries. When the context has a queue,
    /// a transaction holding queued entries that was completed outside EF throws
    /// <see cref="AuditTrailQueueReason.BypassedCommit"/> first. Works with transactions from
    /// <c>Database.UseTransaction</c>, and is the path for transactions committed outside EF: call it before completing
    /// them. The package never begins, commits, rolls back, disposes or enlists the transaction, and never opens the
    /// connection. Writer exceptions propagate unchanged and the caller decides the transaction's fate.
    /// </para>
    /// <para>
    /// The bypass check misses a raw <c>COMMIT</c> followed by a new transaction on the same connection passed to
    /// <c>Database.UseTransaction</c> when the provider returns the same <c>DbTransaction</c> instance (Npgsql). The
    /// write then goes to the new transaction. See <c>pernix-architecture/adr/0001-transactional-row-writer-pattern.md</c>,
    /// "Amendment (2026-12-09): precise limits of the EF clarification", bullet "Rebinding after a raw commit is not
    /// detected".
    /// </para>
    /// <para>
    /// Inside a <c>TransactionScope</c>, EF has no current transaction. Use
    /// <c>IAuditTrailWriter.AppendEnlistedAsync(context.Database.GetDbConnection(), ...)</c>.
    /// </para>
    /// </remarks>
    /// <param name="writer">The writer that inserts the row.</param>
    /// <param name="context">The context whose current transaction receives the row.</param>
    /// <param name="entry">The entry to write.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The writer's task.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/>, <paramref name="context"/> or <paramref name="entry"/> is null.</exception>
    /// <exception cref="AuditTrailQueueException">
    /// <see cref="AuditTrailQueueReason.NoTransaction"/>: the context has no current EF transaction.
    /// <see cref="AuditTrailQueueReason.BypassedCommit"/>: see remarks. Nothing is written.
    /// </exception>
    public static Task AppendAsync(this IAuditTrailWriter writer, DbContext context, AuditEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(entry);

        return writer.AppendAsync(CurrentTransaction(context).GetDbTransaction(), entry, ct);
    }

    /// <summary>Writes <paramref name="entries"/> in <c>context.Database.CurrentTransaction</c> with one writer call.</summary>
    /// <remarks>
    /// <para>
    /// Passes <paramref name="entries"/> to the writer unchanged, without a copy. Does not need <c>UseAuditTrail</c>,
    /// never queues and never writes queued entries. When the context has a queue, a transaction holding queued entries
    /// that was completed outside EF throws <see cref="AuditTrailQueueReason.BypassedCommit"/> first. Works with
    /// transactions from <c>Database.UseTransaction</c>, and is the path for transactions committed outside EF: call it
    /// before completing them. The package never begins, commits, rolls back, disposes or enlists the transaction, and
    /// never opens the connection. Writer exceptions propagate unchanged and the caller decides the transaction's fate.
    /// </para>
    /// <para>
    /// The bypass check misses a raw <c>COMMIT</c> followed by a new transaction on the same connection passed to
    /// <c>Database.UseTransaction</c> when the provider returns the same <c>DbTransaction</c> instance (Npgsql). The
    /// write then goes to the new transaction. See <c>pernix-architecture/adr/0001-transactional-row-writer-pattern.md</c>,
    /// "Amendment (2026-12-09): precise limits of the EF clarification", bullet "Rebinding after a raw commit is not
    /// detected".
    /// </para>
    /// <para>
    /// Inside a <c>TransactionScope</c>, EF has no current transaction. Use
    /// <c>IAuditTrailWriter.AppendEnlistedAsync(context.Database.GetDbConnection(), ...)</c>.
    /// </para>
    /// </remarks>
    /// <param name="writer">The writer that inserts the rows.</param>
    /// <param name="context">The context whose current transaction receives the rows.</param>
    /// <param name="entries">The entries to write, in order.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The writer's task.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/>, <paramref name="context"/> or <paramref name="entries"/> is null.</exception>
    /// <exception cref="AuditTrailQueueException">
    /// <see cref="AuditTrailQueueReason.NoTransaction"/>: the context has no current EF transaction.
    /// <see cref="AuditTrailQueueReason.BypassedCommit"/>: see remarks. Nothing is written.
    /// </exception>
    public static Task AppendAsync(this IAuditTrailWriter writer, DbContext context, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(entries);

        return writer.AppendAsync(CurrentTransaction(context).GetDbTransaction(), entries, ct);
    }

    private static IDbContextTransaction CurrentTransaction(DbContext context)
    {
        var current = context.Database.CurrentTransaction ?? throw AuditQueueErrors.Create(AuditTrailQueueReason.NoTransaction);
        AuditQueue.Find(context)?.ThrowIfBypassed(current);
        return current;
    }
}
