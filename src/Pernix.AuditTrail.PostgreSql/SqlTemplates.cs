using System.Text.RegularExpressions;

namespace Pernix.AuditTrail.PostgreSql;

// Embedded SQL templates (Sql/**/*.sql) and their token render.
internal static partial class SqlTemplates
{
    internal const int MaxIdentifierBytes = 63;

    private const string ResourceRoot = "Pernix.AuditTrail.PostgreSql.Sql.";
    private const string TableToken = "audit_trail";

    // "_yyyy_MM", appended at run time by the partition helper.
    private const int PartitionSuffixLength = 8;

    internal static readonly AuditSchemaScript[] Mandatory = LoadVersioned("Mandatory");

    internal static readonly AuditSchemaScript[] Immutability = LoadVersioned("Immutability");

    internal static readonly string Privileges = LoadSingle("Privileges");

    internal static readonly string RedactionPrivileges = LoadSingle("RedactionPrivileges");

    // Longest "_..." tail after a name token, "_partition_headroom" (19) in V002.
    internal static readonly int LongestSuffix = ComputeLongestSuffix();

    internal static readonly int MaxPrefixBytes = MaxIdentifierBytes - LongestSuffix;

    // One pass for all tokens: a second pass would rescan inserted table text that contains a token.
    internal static string Render(string template, string? schema, string table, string prefix, RoleNames roles)
    {
        var schemaText = schema is null ? string.Empty : schema + ".";
        var nameText = prefix + "_";
        return TokenRegex().Replace(template, match =>
            match.Groups["schema"].Success ? schemaText
            : match.Groups["name"].Success ? nameText
            : match.Groups["role"].Success ? roles.App ?? match.Value
            : match.Groups["definer"].Success ? roles.Definer ?? match.Value
            : match.Groups["caller"].Success ? roles.Caller ?? match.Value
            : table);
    }

    private static AuditSchemaScript[] LoadVersioned(string folder)
    {
        var scripts = new List<AuditSchemaScript>();
        foreach (var (fileName, sql) in Load(folder))
        {
            var match = ScriptFileRegex().Match(fileName);
            if (!match.Success)
            {
                throw new InvalidOperationException($"Embedded script '{folder}/{fileName}' does not match Vnnn__name.sql.");
            }

            scripts.Add(new AuditSchemaScript(int.Parse(match.Groups[1].ValueSpan), fileName[..^".sql".Length], sql));
        }

        scripts.Sort(static (a, b) => a.Version.CompareTo(b.Version));
        return scripts.ToArray();
    }

    private static string LoadSingle(string folder)
    {
        var scripts = Load(folder);
        if (scripts.Count != 1)
        {
            throw new InvalidOperationException($"Expected one embedded script under '{ResourceRoot}{folder}.', found {scripts.Count}.");
        }

        return scripts[0].Sql;
    }

    private static List<(string FileName, string Sql)> Load(string folder)
    {
        var prefix = ResourceRoot + folder + ".";
        var assembly = typeof(SqlTemplates).Assembly;
        var scripts = new List<(string, string)>();
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            scripts.Add((resource[prefix.Length..], CommentRegex().Replace(reader.ReadToEnd(), string.Empty).Trim()));
        }

        if (scripts.Count == 0)
        {
            throw new InvalidOperationException($"No embedded audit scripts found under '{prefix}'.");
        }

        return scripts;
    }

    private static int ComputeLongestSuffix()
    {
        var longest = PartitionSuffixLength;
        foreach (var sql in AllTemplates())
        {
            for (var match = TokenRegex().Match(sql); match.Success; match = match.NextMatch())
            {
                if (!match.Groups["name"].Success)
                {
                    continue;
                }

                var start = match.Index + TableToken.Length;
                var end = start;
                while (end < sql.Length && IsIdentifierChar(sql[end]))
                {
                    end++;
                }

                longest = Math.Max(longest, end - start);
            }
        }

        return longest;
    }

    private static IEnumerable<string> AllTemplates()
    {
        foreach (var script in Mandatory)
        {
            yield return script.Sql;
        }

        foreach (var script in Immutability)
        {
            yield return script.Sql;
        }

        yield return Privileges;
        yield return RedactionPrivileges;
    }

    private static bool IsIdentifierChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '$';

    // Schema token "audit_schema.", role tokens "audit_app_role", "audit_redaction_definer" and "audit_redaction_caller"
    // as whole words, name token "audit_trail_" (group "name"), or table
    // token "audit_trail" as a whole word. "x_audit_trail" never matches.
    [GeneratedRegex(
        @"(?<![A-Za-z0-9_$])(?:(?<schema>audit_schema\.)|(?<role>audit_app_role)(?![A-Za-z0-9_$])|(?<definer>audit_redaction_definer)(?![A-Za-z0-9_$])|(?<caller>audit_redaction_caller)(?![A-Za-z0-9_$])|audit_trail(?:(?<name>_)|(?![A-Za-z0-9_$])))",
        RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();

    // "--" to end of line, with the whitespace before it. Templates carry no "--" inside literals (tested).
    [GeneratedRegex(@"[ \t]*--[^\r\n]*", RegexOptions.CultureInvariant)]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"^V(\d{3})__(.+)\.sql$", RegexOptions.CultureInvariant)]
    private static partial Regex ScriptFileRegex();

    // Role names for the role tokens. A null name leaves its token in place.
    internal readonly record struct RoleNames(string? App = null, string? Definer = null, string? Caller = null);
}
