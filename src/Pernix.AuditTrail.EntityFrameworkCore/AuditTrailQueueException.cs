namespace Pernix.AuditTrail.EntityFrameworkCore;

/// <summary>
/// Thrown when an audit queue guard rejects an operation. The rejected operation sends no SQL.
/// </summary>
/// <remarks>
/// <see cref="Reason"/> names the guard. The message names the fix and never contains entry values.
/// </remarks>
public sealed class AuditTrailQueueException : InvalidOperationException
{
    internal AuditTrailQueueException(AuditTrailQueueReason reason, string message)
        : base(message)
    {
        Reason = reason;
    }

    /// <summary>Gets the guard that raised the exception.</summary>
    public AuditTrailQueueReason Reason { get; }
}
