namespace Pernix.AuditTrail.PostgreSql;

// Separate first and next page texts keep the keyset predicate an index condition (D8).
internal static class ReaderSql
{
    internal enum Shape
    {
        Subject,
        SubjectType,
        Prefix,
        Scopes,
        ScopesUnscoped,
    }

    internal enum Page
    {
        First,
        Next,
    }

    internal const int TextCount = 20;

    internal const int SubjectFilterCount = 4;
    internal const int SubjectTypeFilterCount = 3;
    internal const int PrefixFilterCount = 6;
    internal const int ScopesFilterCount = 3;

    private const string Separator = ", ";

    public static int FilterCount(Shape shape) => shape switch
    {
        Shape.Subject => SubjectFilterCount,
        Shape.SubjectType => SubjectTypeFilterCount,
        Shape.Prefix => PrefixFilterCount,
        Shape.Scopes or Shape.ScopesUnscoped => ScopesFilterCount,
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    public static int KeysetOrdinal(Shape shape) => FilterCount(shape) + 1;

    public static int LimitOrdinal(Shape shape, Page page) =>
        FilterCount(shape) + (page == Page.Next ? 3 : 1);

    public static int Index(Shape shape, AuditReadDirection direction, Page page) =>
        ((int)shape * 2 + (direction == AuditReadDirection.NewestFirst ? 0 : 1)) * 2 + (int)page;

    public static string[] Build(string table)
    {
        var texts = new string[TextCount];
        for (var shape = Shape.Subject; shape <= Shape.ScopesUnscoped; shape++)
        {
            foreach (var direction in new[] { AuditReadDirection.NewestFirst, AuditReadDirection.OldestFirst })
            {
                texts[Index(shape, direction, Page.First)] = Text(table, shape, direction, Page.First);
                texts[Index(shape, direction, Page.Next)] = Text(table, shape, direction, Page.Next);
            }
        }

        return texts;
    }

    private static string Text(string table, Shape shape, AuditReadDirection direction, Page page)
    {
        var newest = direction == AuditReadDirection.NewestFirst;
        var k = KeysetOrdinal(shape);
        var limit = "$" + LimitOrdinal(shape, page);

        string Keyset(string q) => page == Page.First
            ? string.Empty
            : $" AND {q}{AuditColumns.CreatedAt} {(newest ? "<=" : ">=")} ${k}"
                + $" AND ({q}{AuditColumns.CreatedAt}, {q}{AuditColumns.Id}) {(newest ? "<" : ">")} (${k}, ${k + 1})";

        string Order(string q) => newest
            ? $"{q}{AuditColumns.CreatedAt} DESC, {q}{AuditColumns.Id} DESC"
            : $"{q}{AuditColumns.CreatedAt}, {q}{AuditColumns.Id}";

        string Window(string q, int from) =>
            $"{q}{AuditColumns.CreatedAt} >= ${from} AND {q}{AuditColumns.CreatedAt} < ${from + 1}";

        var cols = Columns(string.Empty);
        switch (shape)
        {
            case Shape.Subject:
                return $"SELECT {cols} FROM {table}"
                    + $" WHERE {AuditColumns.SubjectType} = $1 AND {AuditColumns.SubjectId} = $2 AND {Window("", 3)}{Keyset("")}"
                    + $" ORDER BY {Order("")} LIMIT {limit}";
            case Shape.SubjectType:
                return $"SELECT {cols} FROM {table}"
                    + $" WHERE {AuditColumns.SubjectType} = $1 AND {Window("", 2)}{Keyset("")}"
                    + $" ORDER BY {Order("")} LIMIT {limit}";
            case Shape.Prefix:
                // Keep the OFFSET 0 fence: without it the generic next-page plan uses subject_type_idx with the
                // subject_id range as a filter instead of subject_idx (Req 6 AC7, design D13). ReadPlanTests guards it.
                return $"SELECT {cols} FROM (SELECT {cols} FROM {table}"
                    + $" WHERE {AuditColumns.SubjectType} = $1"
                    + $" AND ({AuditColumns.SubjectId} = $2 COLLATE \"C\""
                    + $" OR ({AuditColumns.SubjectId} >= $3 COLLATE \"C\" AND {AuditColumns.SubjectId} < $4 COLLATE \"C\"))"
                    + $" AND {Window("", 5)}{Keyset("")} OFFSET 0) m"
                    + $" ORDER BY {Order("")} LIMIT {limit}";
            default:
                var scoped = $"SELECT r.* FROM unnest($1::text[]) AS s({AuditColumns.Scope})"
                    + $" CROSS JOIN LATERAL (SELECT {Columns("t.")} FROM {table} t"
                    + $" WHERE t.{AuditColumns.Scope} = s.{AuditColumns.Scope} AND {Window("t.", 2)}{Keyset("t.")}"
                    + $" ORDER BY {Order("t.")} LIMIT {limit}) r";
                var unscoped = shape == Shape.ScopesUnscoped
                    ? $" UNION ALL (SELECT {cols} FROM {table}"
                        + $" WHERE {AuditColumns.Scope} IS NULL AND {Window("", 2)}{Keyset("")}"
                        + $" ORDER BY {Order("")} LIMIT {limit})"
                    : string.Empty;
                return scoped + unscoped + $" ORDER BY {Order("")} LIMIT {limit}";
        }
    }

    private static string Columns(string q) =>
        q + AuditColumns.Id + Separator
        + q + AuditColumns.CreatedAt + Separator
        + q + AuditColumns.SubjectType + Separator
        + q + AuditColumns.SubjectId + Separator
        + q + AuditColumns.Action + Separator
        + q + AuditColumns.ActorId + Separator
        + q + AuditColumns.ActorType + Separator
        + q + AuditColumns.OnBehalfOf + Separator
        + q + AuditColumns.Scope + Separator
        + q + AuditColumns.CorrelationId + Separator
        + q + AuditColumns.Source + Separator
        + q + AuditColumns.StateSchema + Separator
        + q + AuditColumns.Description + Separator
        + q + AuditColumns.Comment + Separator
        + q + AuditColumns.Before + Separator
        + q + AuditColumns.After;
}
