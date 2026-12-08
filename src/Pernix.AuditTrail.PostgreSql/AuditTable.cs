namespace Pernix.AuditTrail.PostgreSql;

/// <summary>
/// The audit table name, as <c>name</c> or <c>schema.name</c>. Create one with <see cref="Parse"/>.
/// <c>default(AuditTable)</c> is not a valid table.
/// </summary>
public readonly struct AuditTable
{
    private readonly string? text;
    private readonly string? name;

    private AuditTable(string text, string? schema, string name)
    {
        this.text = text;
        Schema = schema;
        this.name = name;
    }

    /// <summary>Gets the schema part, or null when the text has no schema.</summary>
    public string? Schema { get; }

    /// <summary>Gets the table name part. Empty for <c>default(AuditTable)</c>.</summary>
    public string Name => name ?? string.Empty;

    /// <summary>
    /// Parses <c>name</c> or <c>schema.name</c>. Each part matches <c>[A-Za-z_][A-Za-z0-9_]*</c>, has at most 63
    /// characters and is not a PostgreSQL reserved keyword (any case). The text is kept verbatim: no quoting, no case
    /// change.
    /// </summary>
    /// <param name="text">The table text.</param>
    /// <returns>The table.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="text"/> is null, empty, has more than two parts, an empty part, a part outside the grammar, or a
    /// part that is a PostgreSQL reserved keyword.
    /// </exception>
    public static AuditTable Parse(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            throw new ArgumentException("Audit table text is null or empty. Expected 'name' or 'schema.name'.", nameof(text));
        }

        var dot = text.IndexOf('.');
        if (dot < 0)
        {
            if (!Identifier.IsValidPart(text))
            {
                throw Invalid(text);
            }

            ThrowIfReserved(text, text);
            return new AuditTable(text, null, text);
        }

        var schema = text.AsSpan(0, dot);
        var name = text.AsSpan(dot + 1);
        if (!Identifier.IsValidPart(schema) || !Identifier.IsValidPart(name))
        {
            throw Invalid(text);
        }

        var schemaText = schema.ToString();
        var nameText = name.ToString();
        ThrowIfReserved(text, schemaText);
        ThrowIfReserved(text, nameText);
        return new AuditTable(text, schemaText, nameText);
    }

    /// <summary>Returns the parsed text verbatim, or an empty string for <c>default(AuditTable)</c>.</summary>
    /// <returns>The table text as given to <see cref="Parse"/>.</returns>
    public override string ToString() => text ?? string.Empty;

    private static void ThrowIfReserved(string text, string part)
    {
        if (Identifier.IsReserved(part))
        {
            throw new ArgumentException(
                $"Audit table '{text}' is invalid. '{part}' is a PostgreSQL reserved keyword, and the writer and reader use the table text unquoted. Use another name.",
                nameof(text));
        }
    }

    private static ArgumentException Invalid(string text) =>
        new($"Audit table '{text}' is invalid. Expected 'name' or 'schema.name', each part [A-Za-z_][A-Za-z0-9_]* with at most {Identifier.MaxPartLength} characters.", nameof(text));
}
