namespace Pernix.AuditTrail.PostgreSql;

/// <summary>
/// Thrown before any row is sent when an audit entry holds U+0000, which PostgreSQL <c>text</c> and <c>jsonb</c> cannot store.
/// </summary>
/// <remarks>
/// The message names the column, the list index and the offset of the NUL. It never contains field values or snapshot content.
/// <see cref="ArgumentException.ParamName"/> is <c>entry</c> for single-entry calls and <c>entries</c> for list calls.
/// </remarks>
public sealed class AuditNulCharacterException : ArgumentException
{
    internal AuditNulCharacterException(string column, int index, int offset, bool inSnapshot, string paramName)
        : base(Format(column, index, offset, inSnapshot, paramName), paramName)
    {
        Column = column;
        Index = index;
        Offset = offset;
    }

    /// <summary>Gets the column holding the NUL, such as <c>subject_id</c> or <c>before</c>.</summary>
    public string Column { get; }

    /// <summary>Gets the index of the entry in the list, or -1 for single-entry calls.</summary>
    public int Index { get; }

    /// <summary>
    /// Gets the offset of the NUL: a char offset in a text column, or the byte offset of the <c>\u0000</c> escape in snapshot UTF-8.
    /// </summary>
    public int Offset { get; }

    private static string Format(string column, int index, int offset, bool inSnapshot, string paramName)
    {
        var owner = index < 0 ? paramName : $"{paramName}[{index}]";
        var position = inSnapshot ? $"byte offset {offset} (escape \\u0000)" : $"char offset {offset}";
        return $"Column '{column}' of {owner} contains U+0000 at {position}. PostgreSQL text and jsonb cannot store it.";
    }
}
