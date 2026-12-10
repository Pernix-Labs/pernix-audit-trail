# Migrations

The package ships the audit DDL as text and never runs it. `AuditTrailSchema` renders the scripts for your table and name prefix, and your migration tool applies them. This page shows EF Core migrations, DbUp and Flyway, and the test that keeps committed script files equal to the package scripts.

Examples on this page use table `audit.audit_trail`, the default prefix, app role `audit_app`, definer role `audit_redaction_owner` and caller role `audit_redaction_tool`. The schema `audit` and the three roles must exist before the scripts run: the scripts create no schema and no role.

## Scripts and order

| Step | Accessor | Kind | Notes |
|---|---|---|---|
| 1 | `AuditTrailSchema.Scripts(table, namePrefix)` | Versioned, `V001` to `V`+`AuditTrailSchema.Version` | Sequence, partitioned table, read indexes, partition functions, redaction function. Mandatory. |
| 2 | `AuditTrailSchema.ImmutabilityScripts(table, namePrefix)` | Versioned, `V001` to `V`+`AuditTrailSchema.ImmutabilityVersion` | Optional. Its own sequence, applied after step 1. Immutability `V002` fails with SQLSTATE `55000` before mandatory `V003`. |
| 3 | `AuditTrailSchema.PrivilegesScript(table, appRole, namePrefix)` | Unversioned, re-runnable | App role gets INSERT and SELECT only. |
| 4 | `AuditTrailSchema.RedactionPrivilegesScript(table, appRole, definerRole, callerRole, namePrefix)` | Unversioned, re-runnable | After steps 1 to 3. Runner precondition and role model: [Redaction](redaction.md#roles). |

`Scripts` and `ImmutabilityScripts` return `AuditSchemaScript(Version, Name, Sql)` records in `Version` order. `Name` is the script name without extension, for example `V001__create_audit_trail`. Both sequences start at `V001`, so a tool that journals by version needs its own numbering for the immutability scripts (see [Flyway](#flyway)).

The scripts create no partition. Run `<prefix>_create_partitions(months_ahead)` after step 1 and from a scheduler: [Partitions](partitions.md).

Run the scripts as the role that will own the table. Creating partitions later needs that ownership.

Schema upgrades. A later additive script ships in a minor version and a destructive one in a major, and `AuditTrailSchema.Version` or `AuditTrailSchema.ImmutabilityVersion` rises. Add one migration per new script, in order.

Two audit tables in one schema need two name prefixes, and their scripts need distinct names or versions in the migration tool.

## EF Core migrations

One migration per script. `migrationBuilder.Sql(script.Sql)` runs the rendered text. Look scripts up by `Version`, so each migration keeps running the same script when a later package version adds more.

<!-- snippet: migrations-ef-core -->
```csharp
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
```

Add the other migrations the same way, in this order:

| Migration | `Up` body |
|---|---|
| `AuditTrailV001` | `migrationBuilder.Sql(AuditDdl.Mandatory(1));` |
| `AuditTrailV002` | `migrationBuilder.Sql(AuditDdl.Mandatory(2));` |
| `AuditTrailV003` | `migrationBuilder.Sql(AuditDdl.Mandatory(3));` |
| `AuditTrailImmutabilityV001` | `migrationBuilder.Sql(AuditDdl.Immutability(1));` |
| `AuditTrailImmutabilityV002` | `migrationBuilder.Sql(AuditDdl.Immutability(2));` |
| `AuditTrailPrivileges` | `migrationBuilder.Sql(AuditTrailSchema.PrivilegesScript(AuditDdl.Table, "audit_app"));` |
| `AuditTrailRedactionPrivileges` | `migrationBuilder.Sql(AuditTrailSchema.RedactionPrivilegesScript(AuditDdl.Table, "audit_app", "audit_redaction_owner", "audit_redaction_tool"));` |

EF records each migration once. When a package version changes a privileges script, or you change a role, add a new migration that runs the script again.

The migration renders the scripts of the package version installed when the migration runs, and no file is committed. To review the DDL in source control, use the [committed-files test](#committed-files-test) as well.

## DbUp

Add the scripts with `WithScript`, in step order. DbUp journals by script name, so the table text in the name keeps a second audit table apart.

<!-- snippet: migrations-dbup -->
```csharp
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
```

`WithVariablesDisabled()` is required. The scripts use dollar quoting (`$fn$`, `$do$`, `$body$`), which DbUp variable substitution reads as `$variable$` and rejects.

DbUp orders scripts by name, not by the order they were added. The names above sort in step order: `V…` before `immutability/…` before `privileges` before `redaction-privileges`. Keep that property if you rename them. The two privileges scripts are re-runnable, so they run on every upgrade and pick up role or package changes.

## Flyway

Flyway reads the version from the file name, and both versioned sequences start at `V001`. Commit each versioned script under your project's next free Flyway version, and each privileges script as a repeatable migration. Map each script to its file name:

<!-- snippet: migrations-flyway-files -->
```csharp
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
```

Render the files into your Flyway location once and commit them. Write UTF-8 bytes, so no byte order mark is added:

<!-- snippet: migrations-flyway-render -->
```csharp
foreach (var (fileName, sql) in AuditFlywayFiles.Render(AuditTable.Parse("audit.audit_trail")))
{
    File.WriteAllBytes(Path.Combine(migrationsDir, fileName), Encoding.UTF8.GetBytes(sql));
}
```

Flyway applies repeatable migrations after all pending versioned migrations, in order of their description, and again whenever their checksum changes. The `1_` and `2_` in the descriptions keep the privileges script before the redaction privileges script.

The scripts contain no `${…}` text, so Flyway placeholder replacement leaves them unchanged.

## Committed-files test

ADR 0001 point 5 (`pernix-architecture`): committed script files must equal the package scripts. Keep a unit test that fails when they differ, byte for byte. It also fails with `KeyNotFoundException` when a package version ships a script with no file name in the map.

<!-- snippet: migrations-committed-files-test -->
```csharp
using System.Text;
using Pernix.AuditTrail.PostgreSql;
using Xunit;

public sealed class AuditMigrationFilesTests
{
    [Fact]
    public void Committed_audit_scripts_equal_the_package_scripts()
    {
        var migrationsDir = Path.Combine(RepoRoot(), "db", "migrations");

        foreach (var (fileName, sql) in AuditFlywayFiles.Render(AuditTable.Parse("audit.audit_trail")))
        {
            var path = Path.Combine(migrationsDir, fileName);
            Assert.True(File.Exists(path), $"{fileName} is missing. Render the package script to it.");
            Assert.True(
                File.ReadAllBytes(path).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(sql)),
                $"{fileName} differs from the package script. Render it again.");
        }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repo root not found above " + AppContext.BaseDirectory);
    }
}
```

When a package upgrade makes the test fail, render the files again, review the diff and commit it. Never edit a committed script by hand.

## Line endings

The package scripts use LF line endings. A Windows checkout with `core.autocrlf=true` rewrites committed `.sql` files to CRLF, and the byte-for-byte test fails. Add this line to the repository's `.gitattributes`:

```gitattributes
*.sql text eol=lf
```
