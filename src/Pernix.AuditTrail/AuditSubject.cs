namespace Pernix.AuditTrail;

/// <summary>The audited aggregate as opaque, ordinally compared text.</summary>
public readonly struct AuditSubject : IEquatable<AuditSubject>
{
    /// <summary>Creates a subject.</summary>
    public AuditSubject(string type, string id)
    {
        RequireText(type, nameof(type));
        RequireText(id, nameof(id));
        Type = type;
        Id = id;
    }

    /// <summary>Gets the aggregate type. Null only on <c>default(AuditSubject)</c>.</summary>
    public string Type { get; }

    /// <summary>Gets the aggregate id. Null only on <c>default(AuditSubject)</c>.</summary>
    public string Id { get; }

    /// <summary>Returns whether both subjects have ordinally equal type and id.</summary>
    public static bool operator ==(AuditSubject left, AuditSubject right) => left.Equals(right);

    /// <summary>Returns whether the subjects differ in type or id.</summary>
    public static bool operator !=(AuditSubject left, AuditSubject right) => !left.Equals(right);

    /// <inheritdoc />
    public bool Equals(AuditSubject other) =>
        string.Equals(Type, other.Type, StringComparison.Ordinal) && string.Equals(Id, other.Id, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is AuditSubject other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Type, Id);

    internal static void RequireText(string? value, string paramName)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        if (value.Length == 0)
        {
            throw new ArgumentException("Value is empty.", paramName);
        }

        CheckSurrogates(value, paramName);
    }

    internal static void CheckSurrogates(string? value, string paramName)
    {
        if (value is not null && TextRules.HasLoneSurrogate(value))
        {
            throw new ArgumentException("Value contains a lone UTF-16 surrogate.", paramName);
        }
    }
}
