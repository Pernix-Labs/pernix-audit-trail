using Pernix.AuditTrail.Docs.Unit.Tests.Snippets;
using FactAttribute = Pernix.AuditTrail.Docs.Unit.Tests.Snippets.CompileOnlyFactAttribute;

#region docs:migrations-committed-files-test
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
#endregion
