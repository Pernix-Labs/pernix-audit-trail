namespace Pernix.AuditTrail.PostgreSql;

internal enum ReadKind
{
    Subject = 1,
    SubjectType = 2,
    SubjectIdPrefix = 3,
    Scopes = 4,
}
