using System.Text;
using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

public sealed class CommittedScriptsTests : IDisposable
{
    private const string SchemaDir = "docs/schema/postgresql";

    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("audit-committed-");

    public void Dispose() => root.Delete(recursive: true);

    [Fact]
    public void Committed_scripts_equal_the_package_scripts()
    {
        Check(RepoFiles.Root, PackageScripts());
    }

    [Fact]
    public void Package_ships_seven_scripts()
    {
        Assert.Equal(
            [
                $"{SchemaDir}/V001__create_audit_trail.sql",
                $"{SchemaDir}/V002__partition_functions.sql",
                $"{SchemaDir}/V003__redaction_function.sql",
                $"{SchemaDir}/immutability/V001__reject_changes.sql",
                $"{SchemaDir}/immutability/V002__admit_redaction.sql",
                $"{SchemaDir}/privileges.sql",
                $"{SchemaDir}/redaction-privileges.sql",
            ],
            PackageScripts().Keys);
    }

    [Fact]
    public void Rendered_copy_passes_the_check()
    {
        Render(root.FullName, PackageScripts());

        Check(root.FullName, PackageScripts());
    }

    [Fact]
    public void One_changed_byte_fails_naming_the_file()
    {
        var scripts = PackageScripts();
        Render(root.FullName, scripts);
        var relativePath = scripts.Keys.First();
        var file = Path.Combine(root.FullName, relativePath);
        var bytes = File.ReadAllBytes(file);
        bytes[bytes.Length / 2] ^= 0x01;
        File.WriteAllBytes(file, bytes);

        var exception = Assert.Throws<InvalidOperationException>(() => Check(root.FullName, scripts));

        Assert.StartsWith(relativePath, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Package_script_without_committed_file_fails()
    {
        var scripts = PackageScripts();
        Render(root.FullName, scripts);
        scripts[$"{SchemaDir}/V004__new_script.sql"] = "SELECT 1;\n";

        var exception = Assert.Throws<InvalidOperationException>(() => Check(root.FullName, scripts));

        Assert.StartsWith($"{SchemaDir}/V004__new_script.sql", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Committed_file_without_package_script_fails()
    {
        var scripts = PackageScripts();
        Render(root.FullName, scripts);
        File.WriteAllText(Path.Combine(root.FullName, SchemaDir, "V004__stale.sql"), "SELECT 1;\n");

        var exception = Assert.Throws<InvalidOperationException>(() => Check(root.FullName, scripts));

        Assert.StartsWith($"{SchemaDir}/V004__stale.sql", exception.Message, StringComparison.Ordinal);
    }

    private static Dictionary<string, string> PackageScripts()
    {
        var table = AuditTable.Parse("audit.audit_trail");
        var scripts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var script in AuditTrailSchema.Scripts(table))
        {
            scripts[$"{SchemaDir}/{script.Name}.sql"] = script.Sql;
        }

        foreach (var script in AuditTrailSchema.ImmutabilityScripts(table))
        {
            scripts[$"{SchemaDir}/immutability/{script.Name}.sql"] = script.Sql;
        }

        scripts[$"{SchemaDir}/privileges.sql"] = AuditTrailSchema.PrivilegesScript(table, "audit_app");
        scripts[$"{SchemaDir}/redaction-privileges.sql"] =
            AuditTrailSchema.RedactionPrivilegesScript(table, "audit_app", "audit_redact_definer", "audit_redact_caller");
        return scripts;
    }

    private static void Render(string rootDir, IReadOnlyDictionary<string, string> scripts)
    {
        foreach (var (relativePath, sql) in scripts)
        {
            var path = Path.Combine(rootDir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes(sql));
        }
    }

    private static void Check(string rootDir, IReadOnlyDictionary<string, string> scripts)
    {
        foreach (var (relativePath, sql) in scripts)
        {
            var path = Path.Combine(rootDir, relativePath);
            if (!File.Exists(path))
            {
                throw new InvalidOperationException($"{relativePath} is missing. Render the package script to it.");
            }

            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(sql)))
            {
                throw new InvalidOperationException($"{relativePath} differs from the package script. Render it again.");
            }
        }

        var schemaDir = Path.Combine(rootDir, SchemaDir);
        var committed = Directory.Exists(schemaDir)
            ? Directory.GetFiles(schemaDir, "*", SearchOption.AllDirectories)
            : [];
        foreach (var file in committed.Order(StringComparer.Ordinal))
        {
            var relativePath = Path.GetRelativePath(rootDir, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!scripts.ContainsKey(relativePath))
            {
                throw new InvalidOperationException($"{relativePath} has no package script. Delete it.");
            }
        }
    }
}
