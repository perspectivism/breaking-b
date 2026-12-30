using System.Diagnostics;
using System.Text.RegularExpressions;
using Xunit;

namespace BreakingB.Architecture.Tests;

/// <summary>The commands the chart's Jobs run are ones the worker takes, so none fails on its first start in a cluster.</summary>
[Trait("Req", "K8S-01")]
public sealed partial class WorkerCommandTests
{
    public static TheoryData<string> Commands()
    {
        var chart = Path.Combine(Path.GetDirectoryName(Modules.SourceRoot)!, "deploy", "helm", "breaking-b", "templates", "ingest.yaml");
        return [.. Lists().Matches(File.ReadAllText(chart)).Select(m => m.Groups[1].Value.Replace("\"", "", StringComparison.Ordinal)).Distinct()];
    }

    [Fact]
    public void The_chart_runs_each_ingest_command() =>
        Assert.Equal(["ai embed due", "ingest check", "ingest commands"], Commands().Select(row => row.Data).Order());

    [Theory]
    [MemberData(nameof(Commands))]
    public async Task The_worker_takes_each_command(string command)
    {
        // Without a database it stops right after it has understood the command; one it does not know gets the usage text.
        var start = new ProcessStartInfo("dotnet", [Worker, .. command.Split(' ')]) { RedirectStandardError = true };
        start.Environment.Remove("ConnectionStrings__Database");
        using var worker = Process.Start(start)!;
        var said = await worker.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await worker.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Contains("ConnectionStrings__Database", said, StringComparison.Ordinal);
        Assert.DoesNotContain("Usage:", said, StringComparison.Ordinal);
    }

    // The worker's own output, beside the test's: the copy here lacks what its shared framework gives.
    private static string Worker
    {
        get
        {
            var framework = new DirectoryInfo(AppContext.BaseDirectory);
            return Path.Combine(Modules.SourceRoot, "BreakingB.Worker", "bin", framework.Parent!.Name, framework.Name, "BreakingB.Worker.dll");
        }
    }

    [GeneratedRegex("""\(list ((?:"[a-z]+" ?){2,})\)""")]
    private static partial Regex Lists();
}
