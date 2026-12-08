using System.Collections.Frozen;

namespace Pernix.AuditTrail.PostgreSql;

internal static class Identifier
{
    internal const int MaxPartLength = 63;

    // PostgreSQL 17 keywords of category R ("reserved") and T ("reserved (can be function or type)"), from
    // pg_get_keywords(). Identifiers are written unquoted, so such a part is a syntax error in the INSERT and the DDL.
    private static readonly FrozenSet<string> ReservedKeywords = FrozenSet.ToFrozenSet(
        [
            // R
            "all", "analyse", "analyze", "and", "any", "array", "as", "asc", "asymmetric", "both", "case", "cast", "check",
            "collate", "column", "constraint", "create", "current_catalog", "current_date", "current_role", "current_time",
            "current_timestamp", "current_user", "default", "deferrable", "desc", "distinct", "do", "else", "end", "except",
            "false", "fetch", "for", "foreign", "from", "grant", "group", "having", "in", "initially", "intersect", "into",
            "lateral", "leading", "limit", "localtime", "localtimestamp", "not", "null", "offset", "on", "only", "or",
            "order", "placing", "primary", "references", "returning", "select", "session_user", "some", "symmetric",
            "system_user", "table", "then", "to", "trailing", "true", "union", "unique", "user", "using", "variadic",
            "when", "where", "window", "with",
            // T
            "authorization", "binary", "collation", "concurrently", "cross", "current_schema", "freeze", "full", "ilike",
            "inner", "is", "isnull", "join", "left", "like", "natural", "notnull", "outer", "overlaps", "right", "similar",
            "tablesample", "verbose",
        ],
        StringComparer.OrdinalIgnoreCase);

    internal static bool IsValidPart(ReadOnlySpan<char> part)
    {
        if (part.Length is 0 or > MaxPartLength || !IsStart(part[0]))
        {
            return false;
        }

        for (var i = 1; i < part.Length; i++)
        {
            if (!IsStart(part[i]) && !char.IsAsciiDigit(part[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsReserved(string part) => ReservedKeywords.Contains(part);

    private static bool IsStart(char c) => char.IsAsciiLetter(c) || c == '_';
}
