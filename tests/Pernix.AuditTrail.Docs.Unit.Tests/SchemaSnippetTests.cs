using System.Text;
using System.Text.RegularExpressions;
using Pernix.AuditTrail.Docs.Unit.Tests.Snippets;
using Pernix.AuditTrail.PostgreSql;
using Xunit;

namespace Pernix.AuditTrail.Docs.Unit.Tests;

public sealed partial class SchemaSnippetTests : IDisposable
{
    private const string Fence = "```";

    private const string RuntimeSchemaPlaceholder = "@nsp@";

    private static readonly AuditTable Table = AuditTable.Parse("audit.audit_trail");

    private readonly DirectoryInfo migrationsDir = Directory.CreateTempSubdirectory("audit-flyway-");

    public void Dispose() => migrationsDir.Delete(recursive: true);

    [Fact]
    public void Flyway_render_writes_every_script_byte_for_byte()
    {
        MigrationSnippets.RenderFlyway(migrationsDir.FullName);

        var expected = AuditTrailSchema.Scripts(Table).Select(s => (AuditFlywayFiles.Mandatory[s.Version], s.Sql))
            .Concat(AuditTrailSchema.ImmutabilityScripts(Table).Select(s => (AuditFlywayFiles.Immutability[s.Version], s.Sql)))
            .Append((AuditFlywayFiles.Privileges, AuditTrailSchema.PrivilegesScript(Table, "audit_app")))
            .Append((AuditFlywayFiles.RedactionPrivileges, AuditTrailSchema.RedactionPrivilegesScript(
                Table, "audit_app", "audit_redaction_owner", "audit_redaction_tool")))
            .ToList();

        Assert.Equal(
            expected.Select(e => e.Item1).Order(StringComparer.Ordinal),
            migrationsDir.GetFiles().Select(f => f.Name).Order(StringComparer.Ordinal));
        foreach (var (fileName, sql) in expected)
        {
            Assert.Equal(Encoding.UTF8.GetBytes(sql), File.ReadAllBytes(Path.Combine(migrationsDir.FullName, fileName)));
        }
    }

    [Fact]
    public void Flyway_map_has_one_file_per_script_version()
    {
        Assert.Equal(Enumerable.Range(1, AuditTrailSchema.Version), AuditFlywayFiles.Mandatory.Keys.Order());
        Assert.Equal(Enumerable.Range(1, AuditTrailSchema.ImmutabilityVersion), AuditFlywayFiles.Immutability.Keys.Order());
    }

    [Fact]
    public void Ef_migration_table_has_one_row_per_script_version()
    {
        var guide = RepoFiles.ReadDocument("docs/migrations.md");
        var mandatory = MigrationRowRegex().Matches(guide).Where(m => m.Groups["kind"].Value == "Mandatory").Select(m => int.Parse(m.Groups["v"].Value, System.Globalization.CultureInfo.InvariantCulture));
        var immutability = MigrationRowRegex().Matches(guide).Where(m => m.Groups["kind"].Value == "Immutability").Select(m => int.Parse(m.Groups["v"].Value, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(Enumerable.Range(1, AuditTrailSchema.Version), mandatory);
        Assert.Equal(Enumerable.Range(1, AuditTrailSchema.ImmutabilityVersion), immutability);
    }

    [Fact]
    public void Scripts_have_no_flyway_placeholder_and_lf_line_endings()
    {
        foreach (var (fileName, sql) in AuditFlywayFiles.Render(Table))
        {
            Assert.DoesNotContain("${", sql, StringComparison.Ordinal);
            Assert.DoesNotContain('\r', sql);
        }
    }

    [Fact]
    public void Redact_signature_block_equals_the_rendered_function_header()
    {
        var block = SqlBlocks().Single(b => b.StartsWith("<prefix>_redact(", StringComparison.Ordinal));
        var v003 = AuditTrailSchema.Scripts(Table).Single(s => s.Name == "V003__redaction_function").Sql;

        Assert.Contains("CREATE FUNCTION " + block.Replace("<prefix>", RuntimeSchemaPlaceholder + ".audit_trail", StringComparison.Ordinal) + "\n", v003, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_function_called_in_a_sql_block_is_created_by_the_scripts()
    {
        var scripts = string.Join('\n', AuditTrailSchema.Scripts(Table).Select(s => s.Sql));
        var called = SqlBlocks().SelectMany(b => FunctionCallRegex().Matches(b)).Select(m => m.Groups["name"].Value).Distinct().ToList();

        Assert.NotEmpty(called);
        Assert.All(called, name => Assert.Contains("CREATE FUNCTION audit." + name + "(", scripts, StringComparison.Ordinal));
    }

    private static List<string> SqlBlocks()
    {
        var blocks = new List<string>();
        foreach (var document in RepoFiles.CheckedDocuments())
        {
            var lines = RepoFiles.SplitLines(RepoFiles.ReadDocument(document));
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Trim() != Fence + "sql")
                {
                    continue;
                }

                var body = new List<string>();
                for (i++; i < lines.Length && lines[i].Trim() != Fence; i++)
                {
                    body.Add(lines[i]);
                }

                blocks.Add(string.Join('\n', body));
            }
        }

        return blocks;
    }

    [GeneratedRegex(@"\| `AuditTrail(?:Immutability)?V\d{3}` \| `migrationBuilder\.Sql\(AuditDdl\.(?<kind>Mandatory|Immutability)\((?<v>\d+)\)\);` \|")]
    private static partial Regex MigrationRowRegex();

    [GeneratedRegex(@"audit\.(?<name>audit_trail_[a-z_]+)\(")]
    private static partial Regex FunctionCallRegex();
}
