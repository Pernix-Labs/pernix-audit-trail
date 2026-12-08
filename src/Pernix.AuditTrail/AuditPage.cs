namespace Pernix.AuditTrail;

/// <summary>One page of audit records and the cursor for the next page.</summary>
public sealed class AuditPage
{
    /// <summary>Creates a page.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="records"/> is null.</exception>
    public AuditPage(IReadOnlyList<AuditRecord> records, string? nextCursor)
    {
        ArgumentNullException.ThrowIfNull(records);
        Records = records;
        NextCursor = nextCursor;
    }

    /// <summary>Gets the records of this page in read order.</summary>
    public IReadOnlyList<AuditRecord> Records { get; }

    /// <summary>Gets the cursor for the next page, or null when no more rows exist.</summary>
    /// <remarks>
    /// Opaque and provider-defined. Valid only for the same reader, read, filters, window and direction.
    /// It is not an access token.
    /// </remarks>
    public string? NextCursor { get; }
}
