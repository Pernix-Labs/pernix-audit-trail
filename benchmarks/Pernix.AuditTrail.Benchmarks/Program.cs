using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Environments;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;
using Pernix.AuditTrail.Benchmarks;
using Pernix.AuditTrail.Benchmarks.Infrastructure;
using Perfolizer.Metrology;

// Run locally in Release, never in CI:
// dotnet run -c Release --project benchmarks/Pernix.AuditTrail.Benchmarks -- --filter '*'
// dotnet run -c Release --project benchmarks/Pernix.AuditTrail.Benchmarks -- plans
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

BenchPostgres? postgres = null;
string postgresql;
try
{
    postgres = await BenchPostgres.StartAsync();
    postgresql = postgres.Describe();
}
catch (Exception ex)
{
    // DB suites then fail in GlobalSetup through BenchPostgres.ConnectionString. Message chain only: nothing that could carry a connection string.
    Console.Error.WriteLine(BenchPostgres.Unavailable);
    for (var e = ex; e is not null; e = e.InnerException)
    {
        Console.Error.WriteLine($"{e.GetType().Name}: {e.Message}");
    }

    postgresql = "unavailable";
}

await using (postgres)
{
    Console.WriteLine(RunHeader(postgresql));
    if (args is ["plans"])
    {
        try
        {
            await Plans.RunAsync(Console.Out);
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Environment.ExitCode = 1;
        }

        return;
    }

    var config = DefaultConfig.Instance.WithSummaryStyle(SummaryStyle.Default.WithSizeUnit(SizeUnit.B));
    BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config);
}

static string RunHeader(string postgresql)
{
    var cpu = HostEnvironmentInfo.GetCurrent().Cpu.Value;
    var ram = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024 * 1024);
    return $"# commit={Commit()} cpu=\"{cpu.ProcessorName}\" cores={Environment.ProcessorCount} ram={ram:F1}GiB " +
        $"os=\"{RuntimeInformation.OSDescription}\" arch={RuntimeInformation.OSArchitecture} runtime=\"{RuntimeInformation.FrameworkDescription}\" " +
        $"gc={(GCSettings.IsServerGC ? "server" : "workstation")}/{GCSettings.LatencyMode} postgresql=\"{postgresql}\"";
}

static string Commit()
{
    try
    {
        using var git = Process.Start(new ProcessStartInfo("git", "rev-parse --short HEAD") { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = git.StandardOutput.ReadToEnd().Trim();
        git.WaitForExit();
        return git.ExitCode == 0 ? output : "unknown";
    }
    catch (System.ComponentModel.Win32Exception)
    {
        return "unknown";
    }
}
