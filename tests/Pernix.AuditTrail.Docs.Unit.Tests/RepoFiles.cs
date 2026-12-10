using Xunit;

namespace Pernix.AuditTrail.Docs.Unit.Tests;

internal static class RepoFiles
{
    private static readonly Lazy<string> RootPath = new(FindRepoRoot);

    public static string Root => RootPath.Value;

    public const string Readme = "README.md";

    public static string[] CheckedDocuments()
    {
        var pages = Directory.GetFiles(Path.Combine(Root, "docs"), "*.md", SearchOption.TopDirectoryOnly)
            .Select(f => "docs/" + Path.GetFileName(f))
            .Order(StringComparer.Ordinal);
        return [Readme, .. pages];
    }

    public static string ReadDocument(string relativePath) => File.ReadAllText(Path.Combine(Root, relativePath));

    public static string[] EnumerateSnippetFiles()
    {
        var dir = Path.Combine(Root, "tests", "Pernix.AuditTrail.Docs.Unit.Tests", "Snippets");
        var files = Directory.GetFiles(dir, "*.cs", SearchOption.TopDirectoryOnly);
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    public static string ReadSource(string relativePath) => File.ReadAllText(Path.Combine(Root, "src", relativePath));

    public static string[] SplitLines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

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
