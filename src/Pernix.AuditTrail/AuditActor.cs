namespace Pernix.AuditTrail;

/// <summary>Who performed the action, as opaque, ordinally compared text.</summary>
public readonly struct AuditActor : IEquatable<AuditActor>
{
    /// <summary>Creates an actor.</summary>
    public AuditActor(string id, string? type = null, string? onBehalfOf = null)
    {
        AuditSubject.RequireText(id, nameof(id));
        AuditSubject.CheckSurrogates(type, nameof(type));
        AuditSubject.CheckSurrogates(onBehalfOf, nameof(onBehalfOf));
        Id = id;
        Type = type;
        OnBehalfOf = onBehalfOf;
    }

    /// <summary>Gets the actor id. Null only on <c>default(AuditActor)</c>.</summary>
    public string Id { get; }

    /// <summary>Gets the actor type, or null when not given.</summary>
    public string? Type { get; }

    /// <summary>Gets the principal the actor acts for, or null when not given.</summary>
    public string? OnBehalfOf { get; }

    /// <summary>Returns whether both actors have ordinally equal id, type and on-behalf-of values.</summary>
    public static bool operator ==(AuditActor left, AuditActor right) => left.Equals(right);

    /// <summary>Returns whether the actors differ in id, type or on-behalf-of value.</summary>
    public static bool operator !=(AuditActor left, AuditActor right) => !left.Equals(right);

    /// <inheritdoc />
    public bool Equals(AuditActor other) =>
        string.Equals(Id, other.Id, StringComparison.Ordinal)
        && string.Equals(Type, other.Type, StringComparison.Ordinal)
        && string.Equals(OnBehalfOf, other.OnBehalfOf, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is AuditActor other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, Type, OnBehalfOf);
}
