using System.Data.Common;

namespace Pernix.AuditTrail;

/// <summary>
/// Appends audit entries to the audit table inside the caller's transaction. An entry commits or rolls back with the
/// business writes it describes. Each member requires a <see cref="DbTransaction"/> or an ambient
/// <see cref="System.Transactions.TransactionScope"/>. A connection not enlisted in the scope follows its own autocommit
/// state.
/// </summary>
/// <remarks>
/// Implementations stamp <c>created_at</c> at append from an injected <see cref="TimeProvider"/>. The entry carries no
/// timestamp. No member commits, rolls back, disposes or enlists the caller's transaction.
/// </remarks>
public interface IAuditTrailWriter
{
    /// <summary>
    /// Inserts one audit row in <paramref name="transaction"/>. The row commits or rolls back with the transaction.
    /// </summary>
    /// <remarks>
    /// The insert runs now, on the transaction's connection. The method never commits, rolls back, disposes or enlists
    /// the transaction. Implementations stamp <c>created_at</c> from an injected <see cref="TimeProvider"/>.
    /// </remarks>
    /// <param name="transaction">The open transaction that holds the business writes.</param>
    /// <param name="entry">The entry to write.</param>
    /// <param name="ct">Cancels the insert. After cancellation the caller decides what happens to the transaction.</param>
    /// <returns>A task that completes when the row is inserted.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transaction"/> or <paramref name="entry"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The transaction belongs to another database provider or is already completed.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> is cancelled.</exception>
    Task AppendAsync(DbTransaction transaction, AuditEntry entry, CancellationToken ct = default);

    /// <summary>
    /// Inserts one audit row per entry in <paramref name="transaction"/>, in one round trip. Rows are inserted in list
    /// order. An empty list returns without contacting the database.
    /// </summary>
    /// <remarks>
    /// The method never commits, rolls back, disposes or enlists the transaction. Implementations stamp
    /// <c>created_at</c> from an injected <see cref="TimeProvider"/>. A large batch holds the caller's transaction open
    /// and its rows in memory until the round trip completes. The batch size is the caller's choice.
    /// </remarks>
    /// <param name="transaction">The open transaction that holds the business writes.</param>
    /// <param name="entries">The entries to write, in order.</param>
    /// <param name="ct">Cancels the insert. After cancellation the caller decides what happens to the transaction.</param>
    /// <returns>A task that completes when the rows are inserted.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transaction"/> or <paramref name="entries"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The transaction belongs to another database provider or is already completed.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> is cancelled.</exception>
    Task AppendAsync(DbTransaction transaction, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default);

    /// <summary>
    /// Inserts one audit row on <paramref name="connection"/>, inside the ambient
    /// <see cref="System.Transactions.TransactionScope"/>. Requires <see cref="System.Transactions.Transaction.Current"/>.
    /// </summary>
    /// <remarks>
    /// Open the connection inside the scope with enlistment on (<c>Enlist=true</c>, the provider default), and create
    /// the scope with <see cref="System.Transactions.TransactionScopeAsyncFlowOption.Enabled"/>. The insert runs in
    /// whatever transaction the connection is in. A connection opened before the scope is not enlisted, so its insert
    /// autocommits like its business writes. The method never commits, rolls back, disposes or enlists the transaction.
    /// Implementations stamp <c>created_at</c> from an injected <see cref="TimeProvider"/>. Without a scope, pass the
    /// <see cref="DbTransaction"/> to <see cref="AppendAsync(DbTransaction, AuditEntry, CancellationToken)"/> instead.
    /// </remarks>
    /// <param name="connection">The open connection, opened inside the scope, that holds the business writes.</param>
    /// <param name="entry">The entry to write.</param>
    /// <param name="ct">Cancels the insert. After cancellation the caller decides what happens to the scope.</param>
    /// <returns>A task that completes when the row is inserted.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="entry"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="System.Transactions.Transaction.Current"/> is null, the connection is not open, or it belongs to
    /// another database provider.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> is cancelled.</exception>
    Task AppendEnlistedAsync(DbConnection connection, AuditEntry entry, CancellationToken ct = default);

    /// <summary>
    /// Inserts one audit row per entry on <paramref name="connection"/>, inside the ambient
    /// <see cref="System.Transactions.TransactionScope"/>, in one round trip. Rows are inserted in list order. An empty
    /// list returns without contacting the database.
    /// </summary>
    /// <remarks>
    /// Open the connection inside the scope with enlistment on (<c>Enlist=true</c>, the provider default), and create
    /// the scope with <see cref="System.Transactions.TransactionScopeAsyncFlowOption.Enabled"/>. The method never
    /// commits, rolls back, disposes or enlists the transaction. Implementations stamp <c>created_at</c> from an
    /// injected <see cref="TimeProvider"/>. Without a scope, pass the <see cref="DbTransaction"/> to
    /// <see cref="AppendAsync(DbTransaction, IReadOnlyList{AuditEntry}, CancellationToken)"/> instead. A large batch
    /// holds the caller's transaction open and its rows in memory until the round trip completes.
    /// </remarks>
    /// <param name="connection">The open connection, opened inside the scope, that holds the business writes.</param>
    /// <param name="entries">The entries to write, in order.</param>
    /// <param name="ct">Cancels the insert. After cancellation the caller decides what happens to the scope.</param>
    /// <returns>A task that completes when the rows are inserted.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="entries"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="System.Transactions.Transaction.Current"/> is null, the connection is not open, or it belongs to
    /// another database provider.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> is cancelled.</exception>
    Task AppendEnlistedAsync(DbConnection connection, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default);
}
