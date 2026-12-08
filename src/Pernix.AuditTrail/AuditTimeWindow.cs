namespace Pernix.AuditTrail;

/// <summary>Half-open read range <c>[From, To)</c>: <see cref="From"/> inclusive, <see cref="To"/> exclusive.</summary>
/// <remarks>
/// Readers compare UTC instants, so bounds with different offsets that name the same instant select the same rows.
/// <c>default(AuditTimeWindow)</c> has <c>From == To</c> and is invalid for reads. PostgreSQL stores timestamps with
/// microsecond precision.
/// </remarks>
public readonly struct AuditTimeWindow : IEquatable<AuditTimeWindow>
{
    /// <summary>Creates a window from <paramref name="from"/> (inclusive) to <paramref name="to"/> (exclusive).</summary>
    /// <exception cref="ArgumentException"><paramref name="to"/> is at or before <paramref name="from"/>.</exception>
    public AuditTimeWindow(DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from)
        {
            throw new ArgumentException("The window end must be after its start.", nameof(to));
        }

        From = from;
        To = to;
    }

    /// <summary>Gets the inclusive start, with the offset as given.</summary>
    public DateTimeOffset From { get; }

    /// <summary>Gets the exclusive end, with the offset as given.</summary>
    public DateTimeOffset To { get; }

    /// <summary>Returns whether both windows have the same start and end instants.</summary>
    public static bool operator ==(AuditTimeWindow left, AuditTimeWindow right) => left.Equals(right);

    /// <summary>Returns whether the windows differ in start or end instant.</summary>
    public static bool operator !=(AuditTimeWindow left, AuditTimeWindow right) => !left.Equals(right);

    /// <inheritdoc />
    public bool Equals(AuditTimeWindow other) => From.Equals(other.From) && To.Equals(other.To);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is AuditTimeWindow other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(From, To);
}
