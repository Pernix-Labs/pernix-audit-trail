namespace Pernix.AuditTrail.PostgreSql;

// D7: U+0000 aborts the caller's transaction and a lone surrogate fails in Npgsql, so both are rejected before send.
internal static class FilterText
{
    private const int MaxScopes = 100;

    public static void Require(string? value, string paramName)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        var fault = Fault(value);
        if (fault is not null)
        {
            throw new ArgumentException($"Value {fault}.", paramName);
        }
    }

    public static void Separator(char c)
    {
        if (c == '\0' || char.IsSurrogate(c))
        {
            throw new ArgumentException("Separator is U+0000 or a UTF-16 surrogate.", "separator");
        }
    }

    public static void Prefix(string? subjectIdPrefix, char separator)
    {
        Require(subjectIdPrefix, nameof(subjectIdPrefix));
        if (subjectIdPrefix![^1] == separator)
        {
            throw new ArgumentException("Prefix ends with the separator.", nameof(subjectIdPrefix));
        }
    }

    public static void Subject(AuditSubject subject)
    {
        if (subject.Type is null)
        {
            throw new ArgumentException("Subject is default.", nameof(subject));
        }

        if (subject.Type.Contains('\0') || subject.Id.Contains('\0'))
        {
            throw new ArgumentException("Subject contains U+0000.", nameof(subject));
        }
    }

    public static string[] Scopes(IReadOnlyList<string> scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        var count = scopes.Count;
        if (count == 0 || count > MaxScopes)
        {
            throw new ArgumentException($"Scope count must be 1 to {MaxScopes}.", nameof(scopes));
        }

        var sorted = new string[count];
        for (var i = 0; i < count; i++)
        {
            var scope = scopes[i];
            var fault = scope is null ? "is null" : Fault(scope);
            if (fault is not null)
            {
                throw new ArgumentException($"Element scopes[{i}] {fault}.", nameof(scopes));
            }

            sorted[i] = scope!;
        }

        Array.Sort(sorted, StringComparer.Ordinal);
        var distinct = 1;
        for (var i = 1; i < count; i++)
        {
            if (!string.Equals(sorted[i], sorted[distinct - 1], StringComparison.Ordinal))
            {
                sorted[distinct++] = sorted[i];
            }
        }

        if (distinct < count)
        {
            Array.Resize(ref sorted, distinct);
        }

        return sorted;
    }

    private static string? Fault(string value)
    {
        if (value.Length == 0)
        {
            return "is empty";
        }

        if (value.Contains('\0'))
        {
            return "contains U+0000";
        }

        return HasLoneSurrogate(value) ? "contains a lone UTF-16 surrogate" : null;
    }

    private static bool HasLoneSurrogate(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(c))
            {
                return true;
            }
        }

        return false;
    }
}
