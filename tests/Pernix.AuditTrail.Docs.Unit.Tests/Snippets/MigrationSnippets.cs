using System.Text;
using DbUp;
using DbUp.Engine;
using DbUp.Support;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pernix.AuditTrail.PostgreSql;

namespace Pernix.AuditTrail.Docs.Unit.Tests.Snippets;

#region docs:migrations-ef-core
internal static class AuditDdl
{
    public static readonly AuditTable Table = AuditTable.Parse("audit.audit_trail");

    public static string Mandatory(int version) =>
        AuditTrailSchema.Scripts(Table).Single(s => s.Version == version).Sql;

    public static string Immutability(int version) =>
        AuditTrailSchema.ImmutabilityScripts(Table).Single(s => s.Version == version).Sql;
}

[DbContext(typeof(AppDb))]
[Migration("20261209000001_AuditTrailV001")]
public sealed class AuditTrailV001 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(AuditDdl.Mandatory(1));
}
#endregion

#region docs:migrations-flyway-files
internal static class AuditFlywayFiles
{
    // Your Flyway file names. Add an entry when a package version ships a new script.
    public static readonly IReadOnlyDictionary<int, string> Mandatory = new Dictionary<int, string>
    {
        [1] = "V42__audit_trail_create_audit_trail.sql",
        [2] = "V43__audit_trail_partition_functions.sql",
        [3] = "V44__audit_trail_redaction_function.sql",
    };

    public static readonly IReadOnlyDictionary<int, string> Immutability = new Dictionary<int, string>
    {
        [1] = "V45__audit_trail_reject_changes.sql",
        [2] = "V46__audit_trail_admit_redaction.sql",
    };

    public const string Privileges = "R__audit_trail_1_privileges.sql";
    public const string RedactionPrivileges = "R__audit_trail_2_redaction_privileges.sql";

    // File name to SQL for every audit script of the installed package version.
    public static IEnumerable<(string FileName, string Sql)> Render(AuditTable table)
    {
        foreach (var script in AuditTrailSchema.Scripts(table))
        {
            yield return (Mandatory[script.Version], script.Sql);
        }

        foreach (var script in AuditTrailSchema.ImmutabilityScripts(table))
        {
            yield return (Immutability[script.Version], script.Sql);
        }

        yield return (Privileges, AuditTrailSchema.PrivilegesScript(table, "audit_app"));
        yield return (RedactionPrivileges, AuditTrailSchema.RedactionPrivilegesScript(
            table, "audit_app", "audit_redaction_owner", "audit_redaction_tool"));
    }
}
#endregion

internal static class MigrationSnippets
{
    public static void ApplyWithDbUp(string connectionString)
    {
        #region docs:migrations-dbup
        var table = AuditTable.Parse("audit.audit_trail");
        var builder = DeployChanges.To.PostgresqlDatabase(connectionString);

        foreach (var script in AuditTrailSchema.Scripts(table))
        {
            builder.WithScript($"audit.audit_trail/{script.Name}", script.Sql);
        }

        foreach (var script in AuditTrailSchema.ImmutabilityScripts(table))
        {
            builder.WithScript($"audit.audit_trail/immutability/{script.Name}", script.Sql);
        }

        var runAlways = new SqlScriptOptions { ScriptType = ScriptType.RunAlways };
        builder.WithScript("audit.audit_trail/privileges", AuditTrailSchema.PrivilegesScript(table, "audit_app"), runAlways);
        builder.WithScript(
            "audit.audit_trail/redaction-privileges",
            AuditTrailSchema.RedactionPrivilegesScript(table, "audit_app", "audit_redaction_owner", "audit_redaction_tool"),
            runAlways);

        var result = builder
            .WithVariablesDisabled()
            .LogToConsole()
            .Build()
            .PerformUpgrade();
        if (!result.Successful)
        {
            throw result.Error;
        }
        #endregion
    }

    public static void RenderFlyway(string migrationsDir)
    {
        #region docs:migrations-flyway-render
        foreach (var (fileName, sql) in AuditFlywayFiles.Render(AuditTable.Parse("audit.audit_trail")))
        {
            File.WriteAllBytes(Path.Combine(migrationsDir, fileName), Encoding.UTF8.GetBytes(sql));
        }
        #endregion
    }
}
