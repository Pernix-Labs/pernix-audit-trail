namespace Pernix.AuditTrail;

/// <summary>One immutable, validated audit record. The writer stamps <c>created_at</c>.</summary>
public sealed class AuditEntry
{
    /// <summary>Creates an entry.</summary>
    public AuditEntry(
        AuditSubject subject,
        string action,
        AuditActor actor,
        int stateSchema,
        AuditSnapshot? before = null,
        AuditSnapshot? after = null,
        string? scope = null,
        string? correlationId = null,
        string? source = null,
        string? description = null,
        string? comment = null)
    {
        if (subject.Type is null)
        {
            throw new ArgumentException("Subject is default.", nameof(subject));
        }

        if (actor.Id is null)
        {
            throw new ArgumentException("Actor is default.", nameof(actor));
        }

        AuditSubject.RequireText(action, nameof(action));
        if (stateSchema < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(stateSchema), "State schema must be 1 or greater.");
        }

        AuditSubject.CheckSurrogates(scope, nameof(scope));
        AuditSubject.CheckSurrogates(correlationId, nameof(correlationId));
        AuditSubject.CheckSurrogates(source, nameof(source));
        AuditSubject.CheckSurrogates(description, nameof(description));
        AuditSubject.CheckSurrogates(comment, nameof(comment));

        Subject = subject;
        Action = action;
        Actor = actor;
        StateSchema = stateSchema;
        Before = before;
        After = after;
        Scope = scope;
        CorrelationId = correlationId;
        Source = source;
        Description = description;
        Comment = comment;
    }

    /// <summary>Gets the audited aggregate.</summary>
    public AuditSubject Subject { get; }

    /// <summary>Gets the intent-level action.</summary>
    public string Action { get; }

    /// <summary>Gets who performed the action.</summary>
    public AuditActor Actor { get; }

    /// <summary>Gets the version of the snapshot shape, 1 or greater.</summary>
    public int StateSchema { get; }

    /// <summary>Gets the state before the action, or null when absent.</summary>
    public AuditSnapshot? Before { get; }

    /// <summary>Gets the state after the action, or null when absent.</summary>
    public AuditSnapshot? After { get; }

    /// <summary>Gets the tenant or partition scope, or null.</summary>
    public string? Scope { get; }

    /// <summary>Gets the correlation id the caller passed, or null.</summary>
    public string? CorrelationId { get; }

    /// <summary>Gets the producing component, or null.</summary>
    public string? Source { get; }

    /// <summary>Gets the human-readable description, or null.</summary>
    public string? Description { get; }

    /// <summary>Gets the free-text comment, or null.</summary>
    public string? Comment { get; }
}
