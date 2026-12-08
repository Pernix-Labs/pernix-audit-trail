namespace Pernix.AuditTrail;

/// <summary>One stored audit row as returned by a reader.</summary>
/// <remarks>
/// <see cref="Before"/> and <see cref="After"/> hold the bytes the store returns. A store may normalise them (PostgreSQL
/// <c>jsonb</c> reorders keys and drops whitespace), so they can differ from the bytes written. Diff results are unaffected.
/// </remarks>
public sealed class AuditRecord
{
    /// <summary>Creates a record. Text and state bytes are not re-checked: <see cref="Changes"/> validates the bytes.</summary>
    /// <exception cref="ArgumentException"><paramref name="subject"/> or <paramref name="actor"/> is default.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is null.</exception>
    public AuditRecord(
        long id,
        DateTimeOffset createdAt,
        AuditSubject subject,
        string action,
        AuditActor actor,
        int stateSchema,
        string? scope,
        string? correlationId,
        string? source,
        string? description,
        string? comment,
        ReadOnlyMemory<byte>? before,
        ReadOnlyMemory<byte>? after)
    {
        if (subject.Type is null)
        {
            throw new ArgumentException("Subject is default.", nameof(subject));
        }

        if (actor.Id is null)
        {
            throw new ArgumentException("Actor is default.", nameof(actor));
        }

        ArgumentNullException.ThrowIfNull(action);
        Id = id;
        CreatedAt = createdAt;
        Subject = subject;
        Action = action;
        Actor = actor;
        StateSchema = stateSchema;
        Scope = scope;
        CorrelationId = correlationId;
        Source = source;
        Description = description;
        Comment = comment;
        Before = before;
        After = after;
    }

    /// <summary>Gets the store-assigned row id.</summary>
    public long Id { get; }

    /// <summary>Gets the creation time in UTC, as stamped by the writer's clock.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Gets the audited aggregate.</summary>
    public AuditSubject Subject { get; }

    /// <summary>Gets the action name.</summary>
    public string Action { get; }

    /// <summary>Gets who performed the action.</summary>
    public AuditActor Actor { get; }

    /// <summary>Gets the schema version of the state documents.</summary>
    public int StateSchema { get; }

    /// <summary>Gets the scope, or null when unscoped.</summary>
    public string? Scope { get; }

    /// <summary>Gets the correlation id, or null.</summary>
    public string? CorrelationId { get; }

    /// <summary>Gets the source, or null.</summary>
    public string? Source { get; }

    /// <summary>Gets the description, or null.</summary>
    public string? Description { get; }

    /// <summary>Gets the comment, or null.</summary>
    public string? Comment { get; }

    /// <summary>Gets the UTF-8 JSON state before the action. Null = absent. Bytes <c>null</c> = present JSON null.</summary>
    /// <remarks>Store-normalised bytes: key order and whitespace may differ from the written bytes.</remarks>
    public ReadOnlyMemory<byte>? Before { get; }

    /// <summary>Gets the UTF-8 JSON state after the action. Null = absent. Bytes <c>null</c> = present JSON null.</summary>
    /// <remarks>Store-normalised bytes: key order and whitespace may differ from the written bytes.</remarks>
    public ReadOnlyMemory<byte>? After { get; }

    /// <summary>Computes the structural diff from <see cref="Before"/> to <see cref="After"/>. Not cached: each call computes it.</summary>
    /// <exception cref="ArgumentException">The stored bytes are not valid for <see cref="AuditDiff.CompareUtf8"/>.</exception>
    public IReadOnlyList<AuditChange> Changes(AuditDiffOptions? options = null) => AuditDiff.CompareUtf8(Before, After, options);
}
