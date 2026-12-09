using System.Text.RegularExpressions;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed partial class SchemaScriptsTests
{
    private const string ResourceRoot = "Pernix.AuditTrail.PostgreSql.Sql.";

    private static readonly AuditTable Table = AuditTable.Parse("audit_trail");

    [Fact]
    public void Version_is_3_and_immutability_version_is_2()
    {
        Assert.Equal(3, AuditTrailSchema.Version);
        Assert.Equal(2, AuditTrailSchema.ImmutabilityVersion);
    }

    [Fact]
    public void Scripts_returns_v001_to_v003_in_order()
    {
        var scripts = AuditTrailSchema.Scripts(Table);

        Assert.Equal(
            ["V001__create_audit_trail", "V002__partition_functions", "V003__redaction_function"], scripts.Select(s => s.Name));
        Assert.Equal([1, 2, 3], scripts.Select(s => s.Version));
        Assert.Equal(AuditTrailSchema.Version, scripts[^1].Version);
    }

    [Fact]
    public void Immutability_scripts_return_v001_and_v002_in_order()
    {
        var scripts = AuditTrailSchema.ImmutabilityScripts(Table);

        Assert.Equal(["V001__reject_changes", "V002__admit_redaction"], scripts.Select(s => s.Name));
        Assert.Equal([1, 2], scripts.Select(s => s.Version));
        Assert.Equal(AuditTrailSchema.ImmutabilityVersion, scripts[^1].Version);
    }

    // V003 resolves schema and table at apply time through these placeholders. The render must not touch them.
    [Fact]
    public void Apply_time_placeholders_survive_render()
    {
        var table = AuditTable.Parse("s.t");
        var v003 = AuditTrailSchema.Scripts(table, "p")[2].Sql;
        var v002 = AuditTrailSchema.ImmutabilityScripts(table, "p")[1].Sql;

        Assert.Contains("CREATE FUNCTION @nsp@.p_redact(", v003, StringComparison.Ordinal);
        Assert.Contains("FROM @nsp@.@rel@ t", v003, StringComparison.Ordinal);
        Assert.Contains("BEFORE INSERT ON @nsp@.@rel@ FOR EACH ROW", v003, StringComparison.Ordinal);
        Assert.Contains("'s.t'::regclass", v003, StringComparison.Ordinal);
        Assert.Contains("'pernix_audit.p_redact'", v003, StringComparison.Ordinal);
        Assert.Contains("CREATE OR REPLACE FUNCTION @fnnsp@.@fnname@()", v002, StringComparison.Ordinal);
        Assert.Contains("'pernix_audit.p_redact'", v002, StringComparison.Ordinal);
    }

    [Fact]
    public void Script_names_match_vnnn_name()
    {
        foreach (var script in AuditTrailSchema.Scripts(Table).Concat(AuditTrailSchema.ImmutabilityScripts(Table)))
        {
            var match = ScriptNameRegex().Match(script.Name);
            Assert.True(match.Success, script.Name);
            Assert.Equal(script.Version, int.Parse(match.Groups[1].Value));
        }
    }

    [Fact]
    public void Every_versioned_template_file_name_matches_the_regex()
    {
        var names = Resources("Mandatory").Concat(Resources("Immutability")).Select(r => r.FileName).ToArray();

        Assert.Equal(5, names.Length);
        Assert.All(names, name => Assert.Matches(ScriptFileRegex(), name));
        Assert.Equal(["grant_app_role.sql"], Resources("Privileges").Select(r => r.FileName));
        Assert.Equal(["grant_redaction_roles.sql"], Resources("RedactionPrivileges").Select(r => r.FileName));
    }

    [Fact]
    public void Accessors_return_a_new_list_on_every_call()
    {
        Assert.NotSame(AuditTrailSchema.Scripts(Table), AuditTrailSchema.Scripts(Table));
        Assert.NotSame(AuditTrailSchema.ImmutabilityScripts(Table), AuditTrailSchema.ImmutabilityScripts(Table));
    }

    [Fact]
    public void Prefix_defaults_to_the_table_name_without_schema()
    {
        var sql = AuditTrailSchema.Scripts(AuditTable.Parse("risk.orders_audit"))[0].Sql;

        Assert.Contains("CREATE SEQUENCE risk.orders_audit_id_seq AS bigint;", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE risk.orders_audit (", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE INDEX orders_audit_scope_idx ", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Unqualified_table_renders_no_schema()
    {
        var sql = AuditTrailSchema.Scripts(AuditTable.Parse("orders_audit"), "p")[0].Sql;

        Assert.Contains("CREATE SEQUENCE p_id_seq AS bigint;", sql, StringComparison.Ordinal);
        Assert.Contains("nextval('p_id_seq'::regclass)", sql, StringComparison.Ordinal);
        Assert.Contains("OWNED BY orders_audit.id;", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_with_distinct_table_and_prefix_leaves_no_token()
    {
        var table = AuditTable.Parse("s.t");
        var all = AuditTrailSchema.Scripts(table, "p").Concat(AuditTrailSchema.ImmutabilityScripts(table, "p")).Select(s => s.Sql)
            .Append(AuditTrailSchema.PrivilegesScript(table, "app", "p"))
            .Append(AuditTrailSchema.RedactionPrivilegesScript(table, "app", "definer", "caller", "p"));

        foreach (var sql in all)
        {
            Assert.DoesNotContain("audit_trail", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("audit_schema", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("audit_app_role", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("audit_redaction_definer", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("audit_redaction_caller", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("--", sql, StringComparison.Ordinal);
        }
    }

    // Sequential replacement would rescan "risk.audit_trail_x" and render "risk.audit_trail_x_x".
    [Fact]
    public void Table_name_that_contains_the_name_token_renders_intact()
    {
        var sql = AuditTrailSchema.Scripts(AuditTable.Parse("risk.audit_trail_x"))[0].Sql;

        Assert.Contains("CREATE TABLE risk.audit_trail_x (", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE SEQUENCE risk.audit_trail_x_id_seq ", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("audit_trail_x_x", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("risk.risk", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Privileges_script_renders_role_table_and_sequence()
    {
        var sql = AuditTrailSchema.PrivilegesScript(AuditTable.Parse("s.t"), "app_writer", "p");

        Assert.Contains("REVOKE ALL ON s.t FROM app_writer;", sql, StringComparison.Ordinal);
        Assert.Contains("GRANT SELECT, INSERT ON s.t TO app_writer;", sql, StringComparison.Ordinal);
        Assert.Contains("GRANT USAGE ON SEQUENCE s.p_id_seq TO app_writer;", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Prefix_of_44_bytes_is_accepted_and_45_throws()
    {
        var prefix = new string('p', 44);

        var sql = AuditTrailSchema.Scripts(Table, prefix)[1].Sql;

        Assert.Contains($"{prefix}_partition_headroom()", sql, StringComparison.Ordinal);
        Assert.Equal(63, (prefix + "_partition_headroom").Length);
        var ex = Assert.Throws<ArgumentException>("namePrefix", () => AuditTrailSchema.Scripts(Table, prefix + "p"));
        Assert.Contains("44", ex.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>("namePrefix", () => AuditTrailSchema.ImmutabilityScripts(Table, prefix + "p"));
        Assert.Throws<ArgumentException>("namePrefix", () => AuditTrailSchema.PrivilegesScript(Table, "app", prefix + "p"));
        Assert.Throws<ArgumentException>(
            "namePrefix", () => AuditTrailSchema.RedactionPrivilegesScript(Table, "app", "definer", "caller", prefix + "p"));
    }

    // 63 minus the longest suffix "_partition_headroom" (19) is 44. New templates must not add a longer suffix.
    [Fact]
    public void Longest_suffix_is_19()
    {
        Assert.Equal(19, SqlTemplates.LongestSuffix);
        Assert.Equal(44, SqlTemplates.MaxPrefixBytes);
    }

    [Fact]
    public void Default_prefix_from_a_long_table_name_throws()
    {
        var ex = Assert.Throws<ArgumentException>("namePrefix", () => AuditTrailSchema.Scripts(AuditTable.Parse("s." + new string('t', 45))));

        Assert.Contains("defaulted from the table name", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1p")]
    [InlineData("p-q")]
    [InlineData("p.q")]
    [InlineData("p q")]
    [InlineData("p$")]
    [InlineData("ä")]
    public void Prefix_outside_the_grammar_throws(string prefix)
    {
        Assert.Throws<ArgumentException>("namePrefix", () => AuditTrailSchema.Scripts(Table, prefix));
        Assert.Throws<ArgumentException>("namePrefix", () => AuditTrailSchema.ImmutabilityScripts(Table, prefix));
        Assert.Throws<ArgumentException>("namePrefix", () => AuditTrailSchema.PrivilegesScript(Table, "app", prefix));
    }

    [Fact]
    public void Default_table_throws()
    {
        Assert.Throws<ArgumentException>("table", () => AuditTrailSchema.Scripts(default));
        Assert.Throws<ArgumentException>("table", () => AuditTrailSchema.ImmutabilityScripts(default));
        Assert.Throws<ArgumentException>("table", () => AuditTrailSchema.PrivilegesScript(default, "app"));
    }

    [Fact]
    public void Null_role_throws()
    {
        Assert.Throws<ArgumentNullException>("appRole", () => AuditTrailSchema.PrivilegesScript(Table, null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1app")]
    [InlineData("app-role")]
    [InlineData("app role")]
    [InlineData("\"app\"")]
    [InlineData("app;drop")]
    [InlineData("s.app")]
    [InlineData("select")]
    [InlineData("USER")]
    [InlineData("public")]
    [InlineData("PUBLIC")]
    [InlineData("Public")]
    public void Invalid_role_throws(string role)
    {
        Assert.Throws<ArgumentException>("appRole", () => AuditTrailSchema.PrivilegesScript(Table, role));
    }

    [Fact]
    public void Reserved_role_message_is_unchanged()
    {
        Assert.Equal(
            "appRole 'public' is a PostgreSQL reserved keyword or 'public', which would grant to every role. Use the writer's own role. (Parameter 'appRole')",
            Assert.Throws<ArgumentException>("appRole", () => AuditTrailSchema.PrivilegesScript(Table, "public")).Message);
    }

    [Fact]
    public void Role_of_63_characters_is_accepted_and_64_throws()
    {
        var role = "a" + new string('b', 62);

        Assert.Contains($"TO {role};", AuditTrailSchema.PrivilegesScript(Table, role), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>("appRole", () => AuditTrailSchema.PrivilegesScript(Table, role + "b"));
    }

    [Fact]
    public void No_template_has_a_comment_marker_inside_a_literal()
    {
        foreach (var (fileName, sql) in Resources("Mandatory").Concat(Resources("Immutability")).Concat(Resources("Privileges"))
            .Concat(Resources("RedactionPrivileges")))
        {
            Assert.Null(FindLexProblem(sql) is { } problem ? $"{fileName}: {problem}" : null);
        }
    }

    [Theory]
    [InlineData("SELECT 'a--b'")]
    [InlineData("SELECT \"a--b\"")]
    [InlineData("DO $fn$ BEGIN PERFORM 'a--b'; END $fn$")]
    public void Lexer_flags_comment_marker_inside_a_literal(string sql)
    {
        Assert.StartsWith("'--' inside a literal", FindLexProblem(sql));
    }

    [Theory]
    [InlineData("SELECT 'it''s' -- 'comment")]
    [InlineData("SELECT regexp_match(x, '\\(''([^'']*)''\\)$')")]
    public void Lexer_accepts_safe_scripts(string sql)
    {
        Assert.Null(FindLexProblem(sql));
    }

    private static List<(string FileName, string Sql)> Resources(string folder)
    {
        var prefix = ResourceRoot + folder + ".";
        var assembly = typeof(AuditTrailSchema).Assembly;
        var resources = new List<(string, string)>();
        foreach (var resource in assembly.GetManifestResourceNames().Where(r => r.StartsWith(prefix, StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            resources.Add((resource[prefix.Length..], reader.ReadToEnd()));
        }

        return resources;
    }

    // Mini lexer: line comments, '...' literals ('' escape), "..." identifiers ("" escape). Dollar-quoted bodies are
    // lexed as code: the comment strip applies inside them too.
    private static string? FindLexProblem(string sql)
    {
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                while (i < sql.Length && sql[i] != '\n')
                {
                    i++;
                }
            }
            else if (c is '\'' or '"')
            {
                var start = i++;
                while (true)
                {
                    if (i >= sql.Length)
                    {
                        return $"unterminated literal at {start}";
                    }

                    if (sql[i] == c)
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == c)
                        {
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    if (sql[i] == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
                    {
                        return $"'--' inside a literal at {i}";
                    }

                    i++;
                }
            }
            else
            {
                i++;
            }
        }

        return null;
    }

    [GeneratedRegex(@"^V(\d{3})__([a-z0-9_]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ScriptNameRegex();

    [GeneratedRegex(@"^V\d{3}__[a-z0-9_]+\.sql$", RegexOptions.CultureInvariant)]
    private static partial Regex ScriptFileRegex();
}
