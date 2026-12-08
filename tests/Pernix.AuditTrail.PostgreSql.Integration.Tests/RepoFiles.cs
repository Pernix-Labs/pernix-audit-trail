using Xunit;

namespace Pernix.AuditTrail.PostgreSql.Integration.Tests;

internal static class RepoFiles
{
    private static readonly Lazy<string> RootPath = new(FindRepoRoot);

    public static string Root => RootPath.Value;

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AuditTrail.slnx")))
            {
                return dir.FullName;
            }
        }

        Assert.Fail("Repo root with AuditTrail.slnx not found above " + AppContext.BaseDirectory);
        return null!;
    }
}
