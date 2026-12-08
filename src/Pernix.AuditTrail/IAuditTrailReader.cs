using System.Data.Common;

namespace Pernix.AuditTrail;

/// <summary>
/// Reads audit rows in keyset pages on the caller's open connection, in the caller's transaction when given. Every
/// read is bounded by a time window, a page size and a direction.
/// </summary>
/// <remarks>
/// <para>
/// Rows are ordered by <c>created_at</c>, stamped from the application clock at write, then by <c>id</c>. This is not
/// commit order. A transaction that commits after a page is read may hold rows whose <c>(created_at, id)</c> lies
/// before the cursor, and paging forward does not return them. Rows of one write call share <c>created_at</c> and
/// order by <c>id</c>.
/// </para>
/// <para>
/// The window <c>[from, to)</c> must stay fixed across the pages of one read. A sliding bound, such as
/// <c>to = now</c> on each call, invalidates the cursor.
/// </para>
/// <para>
/// No member performs authorization. The caller decides which subjects, types and scopes it may read. The caller
/// owns the connection and the transaction. No member opens, closes, begins, commits, rolls back or enlists anything.
/// A database error raised by a read aborts the caller's transaction where the database does so.
/// </para>
/// </remarks>
public interface IAuditTrailReader
{
    /// <summary>
    /// Reads one page of rows whose subject type and subject id equal those of <paramref name="subject"/>, within
    /// <paramref name="window"/>, in <paramref name="direction"/>.
    /// </summary>
    /// <remarks>Type and id compare byte-wise.</remarks>
    /// <param name="connection">The open connection to read on.</param>
    /// <param name="transaction">The caller's transaction on <paramref name="connection"/>, or null for none.</param>
    /// <param name="subject">The subject to read.</param>
    /// <param name="window">The time window <c>[from, to)</c> applied to <c>created_at</c>.</param>
    /// <param name="direction">The read order.</param>
    /// <param name="pageSize">The maximum number of rows in the page.</param>
    /// <param name="cursor">
    /// The <see cref="AuditPage.NextCursor"/> of the previous page of the same read, or null for the first page.
    /// </param>
    /// <param name="ct">Cancels the read. After cancellation the caller decides what happens to the transaction.</param>
    /// <returns>The page and the cursor for the next page.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The connection or transaction belongs to another database provider, the connection is not open, the
    /// transaction is completed, or the transaction belongs to another connection.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="subject"/> or <paramref name="window"/> is default, or <paramref name="cursor"/> is invalid,
    /// tampered or issued for another read, table, filter, window or direction. Nothing is sent to the database.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="direction"/> is not a defined member, or <paramref name="pageSize"/> is outside the range the
    /// implementation allows.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> is cancelled.</exception>
    Task<AuditPage> BySubjectAsync(
        DbConnection connection,
        DbTransaction? transaction,
        AuditSubject subject,
        AuditTimeWindow window,
        AuditReadDirection direction,
        int pageSize,
        string? cursor,
        CancellationToken ct = default);

    /// <summary>
    /// Reads one page of rows whose subject type equals <paramref name="subjectType"/>, within
    /// <paramref name="window"/>, in <paramref name="direction"/>.
    /// </summary>
    /// <remarks>The type compares byte-wise.</remarks>
    /// <param name="connection">The open connection to read on.</param>
    /// <param name="transaction">The caller's transaction on <paramref name="connection"/>, or null for none.</param>
    /// <param name="subjectType">The subject type to read.</param>
    /// <param name="window">The time window <c>[from, to)</c> applied to <c>created_at</c>.</param>
    /// <param name="direction">The read order.</param>
    /// <param name="pageSize">The maximum number of rows in the page.</param>
    /// <param name="cursor">
    /// The <see cref="AuditPage.NextCursor"/> of the previous page of the same read, or null for the first page.
    /// </param>
    /// <param name="ct">Cancels the read. After cancellation the caller decides what happens to the transaction.</param>
    /// <returns>The page and the cursor for the next page.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="connection"/> or <paramref name="subjectType"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The connection or transaction belongs to another database provider, the connection is not open, the
    /// transaction is completed, or the transaction belongs to another connection.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="subjectType"/> is empty or holds characters the store cannot hold, <paramref name="window"/>
    /// is default, or <paramref name="cursor"/> is invalid, tampered or issued for another read, table, filter, window
    /// or direction. Nothing is sent to the database.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="direction"/> is not a defined member, or <paramref name="pageSize"/> is outside the range the
    /// implementation allows.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> is cancelled.</exception>
    Task<AuditPage> BySubjectTypeAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string subjectType,
        AuditTimeWindow window,
        AuditReadDirection direction,
        int pageSize,
        string? cursor,
        CancellationToken ct = default);

    /// <summary>
    /// Reads one page of rows of <paramref name="subjectType"/> whose subject id equals
    /// <paramref name="subjectIdPrefix"/> or starts with <paramref name="subjectIdPrefix"/> followed by
    /// <paramref name="separator"/>, within <paramref name="window"/>, in <paramref name="direction"/>.
    /// </summary>
    /// <remarks>
    /// Matching is byte-wise. Prefix <c>order-1</c> with separator <c>/</c> matches <c>order-1</c> and
    /// <c>order-1/5</c>, never <c>order-10</c>. Every character of the prefix matches literally. A prefix read sorts
    /// every match in the window before it returns a page. A narrow window keeps it cheap because partition pruning
    /// applies.
    /// </remarks>
    /// <param name="connection">The open connection to read on.</param>
    /// <param name="transaction">The caller's transaction on <paramref name="connection"/>, or null for none.</param>
    /// <param name="subjectType">The subject type to read.</param>
    /// <param name="subjectIdPrefix">The subject id, or the id prefix of its children. Must not end with
    /// <paramref name="separator"/>.</param>
    /// <param name="separator">The character that separates id levels.</param>
    /// <param name="window">The time window <c>[from, to)</c> applied to <c>created_at</c>.</param>
    /// <param name="direction">The read order.</param>
    /// <param name="pageSize">The maximum number of rows in the page.</param>
    /// <param name="cursor">
    /// The <see cref="AuditPage.NextCursor"/> of the previous page of the same read, or null for the first page.
    /// </param>
    /// <param name="ct">Cancels the read. After cancellation the caller decides what happens to the transaction.</param>
    /// <returns>The page and the cursor for the next page.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="connection"/>, <paramref name="subjectType"/> or <paramref name="subjectIdPrefix"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The connection or transaction belongs to another database provider, the connection is not open, the
    /// transaction is completed, or the transaction belongs to another connection.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="subjectType"/> or <paramref name="subjectIdPrefix"/> is empty or holds characters the store
    /// cannot hold, <paramref name="subjectIdPrefix"/> ends with <paramref name="separator"/>,
    /// <paramref name="separator"/> is U+0000 or a surrogate, <paramref name="window"/> is default, or
    /// <paramref name="cursor"/> is invalid, tampered or issued for another read, table, filter, window or direction.
    /// Nothing is sent to the database.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="direction"/> is not a defined member, or <paramref name="pageSize"/> is outside the range the
    /// implementation allows.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> is cancelled.</exception>
    Task<AuditPage> BySubjectIdPrefixAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string subjectType,
        string subjectIdPrefix,
        char separator,
        AuditTimeWindow window,
        AuditReadDirection direction,
        int pageSize,
        string? cursor,
        CancellationToken ct = default);

    /// <summary>
    /// Reads one page of rows whose scope equals any element of <paramref name="scopes"/>, within
    /// <paramref name="window"/>, in <paramref name="direction"/>.
    /// </summary>
    /// <remarks>
    /// Scopes compare byte-wise. Duplicate scopes are ignored, so each row appears once. Element order does not
    /// change the result or the cursor. When <paramref name="includeUnscoped"/> is true, rows with a NULL scope are
    /// returned too. That branch may be served by a primary-key scan filtered on <c>scope IS NULL</c>, whose cost
    /// grows with the window. A narrow window keeps it cheap.
    /// </remarks>
    /// <param name="connection">The open connection to read on.</param>
    /// <param name="transaction">The caller's transaction on <paramref name="connection"/>, or null for none.</param>
    /// <param name="scopes">The scopes to read.</param>
    /// <param name="includeUnscoped">True to also return rows with a NULL scope.</param>
    /// <param name="window">The time window <c>[from, to)</c> applied to <c>created_at</c>.</param>
    /// <param name="direction">The read order.</param>
    /// <param name="pageSize">The maximum number of rows in the page.</param>
    /// <param name="cursor">
    /// The <see cref="AuditPage.NextCursor"/> of the previous page of the same read, or null for the first page.
    /// </param>
    /// <param name="ct">Cancels the read. After cancellation the caller decides what happens to the transaction.</param>
    /// <returns>The page and the cursor for the next page.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="connection"/> or <paramref name="scopes"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The connection or transaction belongs to another database provider, the connection is not open, the
    /// transaction is completed, or the transaction belongs to another connection.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="scopes"/> is empty, exceeds the size the implementation allows, or has a null, empty or
    /// unstorable element, <paramref name="window"/> is default, or <paramref name="cursor"/> is invalid, tampered or
    /// issued for another read, table, filter, window or direction. Nothing is sent to the database.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="direction"/> is not a defined member, or <paramref name="pageSize"/> is outside the range the
    /// implementation allows.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> is cancelled.</exception>
    Task<AuditPage> ByScopesAsync(
        DbConnection connection,
        DbTransaction? transaction,
        IReadOnlyList<string> scopes,
        bool includeUnscoped,
        AuditTimeWindow window,
        AuditReadDirection direction,
        int pageSize,
        string? cursor,
        CancellationToken ct = default);
}
