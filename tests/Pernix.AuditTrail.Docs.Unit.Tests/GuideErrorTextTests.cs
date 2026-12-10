using System.Data.Common;
using System.Reflection;
using System.Text.RegularExpressions;
using Pernix.AuditTrail.EntityFrameworkCore;
using Pernix.AuditTrail.PostgreSql;
using Xunit;

namespace Pernix.AuditTrail.Docs.Unit.Tests;

public sealed partial class GuideErrorTextTests
{
    private static readonly Dictionary<string, string> ConditionCodes = new(StringComparer.Ordinal)
    {
        ["invalid_parameter_value"] = "22023",
        ["restrict_violation"] = "23001",
        ["insufficient_privilege"] = "42501",
        ["object_not_in_prerequisite_state"] = "55000",
        ["invalid_grant_operation"] = "0LP01",
    };

    private static readonly HashSet<string> PostgreSqlRaisedCodes = new(StringComparer.Ordinal)
    {
        "40001",
        "42501",
    };

    private static readonly AuditTable Table = AuditTable.Parse("audit.audit_trail");

    [Fact]
    public void Queue_reason_table_lists_every_reason_in_enum_order()
    {
        var rows = TableColumn("docs/efcore.md", "| Reason | Raised when |", 0).Select(Unquote);

        Assert.Equal(Enum.GetNames<AuditTrailQueueReason>(), rows);
    }

    [Fact]
    public void Discarded_entries_warning_has_the_documented_event_name()
    {
        var efcore = RepoFiles.ReadDocument("docs/efcore.md");
        var log = RepoFiles.ReadSource("Pernix.AuditTrail.EntityFrameworkCore/AuditQueueLog.cs");

        Assert.Contains("Warning `AuditEntriesDiscarded`", efcore, StringComparison.Ordinal);
        Assert.Contains("LogLevel.Warning,", log, StringComparison.Ordinal);
        Assert.Contains("new EventId(1, \"AuditEntriesDiscarded\")", log, StringComparison.Ordinal);
    }

    [Fact]
    public void Partition_missing_exception_matches_its_member_table()
    {
        var rows = TableRows("docs/partitions.md", "| Member | Value |");
        var inner = new InvalidOperationException("provider error");
        var exception = Create<AuditPartitionMissingException>(Table, inner);

        Assert.Equal(["Base type", "`Table`", "`IsTransient`", "`InnerException`", "`Message`"], rows.Select(r => r[0]));
        Assert.Equal("`DbException`", rows[0][1]);
        Assert.Equal(typeof(DbException), typeof(AuditPartitionMissingException).BaseType);
        Assert.Equal(Table.ToString(), exception.Table.ToString());
        Assert.StartsWith("`false`", rows[2][1], StringComparison.Ordinal);
        Assert.False(exception.IsTransient);
        Assert.Same(inner, exception.InnerException);
        Assert.Contains("'audit.audit_trail'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("<prefix>_create_partitions(months_ahead)", exception.Message, StringComparison.Ordinal);
        Assert.Contains("<prefix>_partition_headroom()", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_cursor_exception_matches_its_table()
    {
        var rows = TableRows("docs/reads.md", "| `AuditInvalidCursorException` | Value |");
        var faultType = typeof(AuditInvalidCursorException).Assembly.GetType("Pernix.AuditTrail.PostgreSql.CursorFault", throwOnError: true)!;
        var messages = Enum.GetValues(faultType).Cast<object>().Select(f => Create<AuditInvalidCursorException>(f)).ToList();

        Assert.Equal(["Base type", "`ParamName`", "`Message`", "Recovery"], rows.Select(r => r[0]));
        Assert.Equal("`ArgumentException`", rows[0][1]);
        Assert.Equal(typeof(ArgumentException), typeof(AuditInvalidCursorException).BaseType);
        Assert.Equal("`cursor`", rows[1][1]);
        Assert.All(messages, e => Assert.Equal("cursor", e.ParamName));
        Assert.StartsWith("Restart paging from the first page with a `null` cursor", rows[3][1], StringComparison.Ordinal);
        Assert.All(messages, e => Assert.Contains("Restart paging without a cursor.", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void Reserved_record_exception_is_the_documented_argument_exception()
    {
        Assert.Contains("`AuditReservedRecordException`", RepoFiles.ReadDocument("docs/redaction.md"), StringComparison.Ordinal);
        Assert.Equal(typeof(ArgumentException), typeof(AuditReservedRecordException).BaseType);
    }

    [Fact]
    public void Redaction_privileges_condition_table_matches_the_script_error_codes()
    {
        var documented = TableColumn("docs/redaction.md", "| Condition | SQLSTATE |", 1).Select(Unquote).Order(StringComparer.Ordinal);
        var script = AuditTrailSchema.RedactionPrivilegesScript(Table, "audit_app", "audit_redaction_owner", "audit_redaction_tool");

        Assert.Equal(documented, ErrorCodes(script).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_documented_sqlstate_is_raised_by_a_package_script_or_by_postgresql()
    {
        var raised = AllScripts().SelectMany(ErrorCodes).ToHashSet(StringComparer.Ordinal);
        var failures = new List<string>();
        foreach (var document in RepoFiles.CheckedDocuments())
        {
            foreach (Match match in SqlStateRegex().Matches(RepoFiles.ReadDocument(document)))
            {
                var code = match.Groups["code"].Value;
                if (!raised.Contains(code) && !PostgreSqlRaisedCodes.Contains(code))
                {
                    failures.Add($"{document}: SQLSTATE {code}");
                }
            }
        }

        Assert.True(failures.Count == 0, "SQLSTATE not raised by any package script: " + string.Join(", ", failures));
    }

    [Fact]
    public void Every_error_condition_in_the_scripts_has_a_known_sqlstate()
    {
        var unknown = AllScripts()
            .SelectMany(s => ConditionRegex().Matches(s).Select(m => m.Groups["name"].Value))
            .Where(name => !ConditionCodes.ContainsKey(name))
            .Distinct()
            .ToList();

        Assert.True(unknown.Count == 0, "Add the SQLSTATE of these conditions to ConditionCodes: " + string.Join(", ", unknown));
    }

    [Theory]
    [InlineData("audit-app", "audit_redaction_owner", "audit_redaction_tool")]
    [InlineData("1audit", "audit_redaction_owner", "audit_redaction_tool")]
    [InlineData("select", "audit_redaction_owner", "audit_redaction_tool")]
    [InlineData("audit_app", "PUBLIC", "audit_redaction_tool")]
    [InlineData("audit_app", "Audit_App", "audit_redaction_tool")]
    [InlineData("audit_app", "audit_redaction_owner", "AUDIT_REDACTION_OWNER")]
    [InlineData("audit_app", "audit_redaction_owner", "audit_app")]
    public void Redaction_privileges_rejects_the_documented_role_names(string appRole, string definerRole, string callerRole)
    {
        Assert.Throws<ArgumentException>(() => AuditTrailSchema.RedactionPrivilegesScript(Table, appRole, definerRole, callerRole));
    }

    private static IEnumerable<string> AllScripts() =>
        AuditTrailSchema.Scripts(Table).Concat(AuditTrailSchema.ImmutabilityScripts(Table)).Select(s => s.Sql)
            .Append(AuditTrailSchema.PrivilegesScript(Table, "audit_app"))
            .Append(AuditTrailSchema.RedactionPrivilegesScript(Table, "audit_app", "audit_redaction_owner", "audit_redaction_tool"));

    private static IEnumerable<string> ErrorCodes(string sql) =>
        ConditionRegex().Matches(sql).Select(m => ConditionCodes.TryGetValue(m.Groups["name"].Value, out var code) ? code : m.Groups["name"].Value);

    private static T Create<T>(params object[] args)
        where T : Exception
    {
        var ctor = typeof(T).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        return (T)ctor.Invoke(args);
    }

    private static string Unquote(string cell) => cell.Trim('`');

    private static List<string> TableColumn(string document, string header, int column) =>
        TableRows(document, header).Select(r => r[column]).ToList();

    private static List<string[]> TableRows(string document, string header)
    {
        var lines = RepoFiles.SplitLines(RepoFiles.ReadDocument(document));
        var start = Array.FindIndex(lines, l => l.Trim() == header);
        Assert.True(start >= 0, $"{document}: no table with header '{header}'.");

        return lines.Skip(start + 2)
            .TakeWhile(l => l.StartsWith('|'))
            .Select(l => l.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray())
            .ToList();
    }

    [GeneratedRegex(@"ERRCODE = '(?<name>[a-z_]+)'")]
    private static partial Regex ConditionRegex();

    [GeneratedRegex(@"SQLSTATE `(?<code>[0-9A-Z]{5})`")]
    private static partial Regex SqlStateRegex();
}
