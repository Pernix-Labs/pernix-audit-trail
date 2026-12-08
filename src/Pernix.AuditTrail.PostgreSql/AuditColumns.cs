namespace Pernix.AuditTrail.PostgreSql;

// Column names, Req 4 AC1 order after Id. The writer builds its INSERT from all but Id.
internal static class AuditColumns
{
    public const string Id = "id";
    public const string SubjectType = "subject_type";
    public const string SubjectId = "subject_id";
    public const string Action = "action";
    public const string ActorId = "actor_id";
    public const string ActorType = "actor_type";
    public const string OnBehalfOf = "on_behalf_of";
    public const string Scope = "scope";
    public const string CorrelationId = "correlation_id";
    public const string Source = "source";
    public const string StateSchema = "state_schema";
    public const string Description = "description";
    public const string Comment = "comment";
    public const string Before = "before";
    public const string After = "after";
    public const string CreatedAt = "created_at";
}
