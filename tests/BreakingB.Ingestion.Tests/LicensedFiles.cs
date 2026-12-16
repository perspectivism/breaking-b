using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// The licensed tier's files (TST-04), which scripts/dev/fetch-licensed.sh downloads into data/licensed/, a folder git
/// never tracks. A test without its files is skipped, as in CI; with BREAKINGB_LICENSED=required, as in the pre-release
/// run, it fails, so a missing file cannot pass for a clean run.
/// </summary>
internal static class LicensedFiles
{
    public static string Folder { get; } = Path.Combine(Repository.Root, "data", "licensed");

    public static void Require(params IEnumerable<string> paths)
    {
        var missing = paths.Where(p => !File.Exists(p)).Select(Path.GetFileName).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        var message = $"Not in data/licensed/: {string.Join(", ", missing)}. Run scripts/dev/fetch-licensed.sh.";
        if (Environment.GetEnvironmentVariable("BREAKINGB_LICENSED") == "required")
        {
            Assert.Fail(message);
        }

        Assert.Skip(message);
    }
}
