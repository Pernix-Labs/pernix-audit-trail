namespace Pernix.AuditTrail.PostgreSql;

/// <summary>
/// Thrown before any row is sent when an audit entry has no <c>Before</c> and an <c>After</c> object with a top-level
/// <c>"$redaction"</c> member. That shape is reserved for redaction records written by the redaction function.
/// </summary>
/// <remarks>
/// The message names the entry and the reserved member. It never contains field values or snapshot content.
/// <see cref="ArgumentException.ParamName"/> is <c>entry</c> for single-entry calls and <c>entries</c> for list calls.
/// </remarks>
public sealed class AuditReservedRecordException : ArgumentException
{
    internal AuditReservedRecordException(int index, string paramName)
        : base(Format(index, paramName), paramName) => Index = index;

    /// <summary>Gets the index of the entry in the list, or -1 for single-entry calls.</summary>
    public int Index { get; }

    private static string Format(int index, string paramName)
    {
        var owner = index < 0 ? paramName : $"{paramName}[{index}]";
        return $"{owner} has no before and a top-level \"$redaction\" member in after. That shape is reserved for redaction records written by the redaction function.";
    }
}
