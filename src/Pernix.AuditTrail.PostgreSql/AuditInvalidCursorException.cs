namespace Pernix.AuditTrail.PostgreSql;

/// <summary>
/// Thrown before any SQL runs when a read cursor is malformed, has an unknown version, fails its integrity check,
/// or was issued for a different read, filter, window, direction or table.
/// </summary>
/// <remarks>
/// <see cref="ArgumentException.ParamName"/> is <c>cursor</c>. The message never contains the cursor text or decoded values.
/// The caller restarts paging from the first page by passing a <see langword="null"/> cursor.
/// A cursor is not an access token: its integrity check uses no secret and only detects accidental and casual edits.
/// </remarks>
public sealed class AuditInvalidCursorException : ArgumentException
{
    internal AuditInvalidCursorException(CursorFault fault)
        : base(Format(fault), "cursor")
    {
        Fault = fault;
    }

    internal CursorFault Fault { get; }

    private static string Format(CursorFault fault) => fault switch
    {
        CursorFault.UnknownVersion => "The cursor format version is not supported. Restart paging without a cursor.",
        CursorFault.Integrity => "The cursor failed its integrity check. Restart paging without a cursor.",
        CursorFault.QueryMismatch =>
            "The cursor was issued for a different read, filter, window, direction or table. Restart paging without a cursor.",
        _ => "The cursor is malformed. Restart paging without a cursor.",
    };
}
