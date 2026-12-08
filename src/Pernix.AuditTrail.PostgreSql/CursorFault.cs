namespace Pernix.AuditTrail.PostgreSql;

internal enum CursorFault
{
    Malformed,
    UnknownVersion,
    Integrity,
    QueryMismatch,
}
