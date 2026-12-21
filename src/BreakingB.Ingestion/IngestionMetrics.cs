using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace BreakingB.Ingestion;

/// <summary>
/// Ingestion's metrics (OBS-01): each dataset check, each failed validation check, and each critical or warning finding,
/// by name only (OBS-07).
/// </summary>
public static class IngestionMetrics
{
    public const string MeterName = "BreakingB.Ingestion";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> Runs = Meter.CreateCounter<long>("breakingb.ingest.runs", "{run}", "Dataset checks, by outcome: ok or failed.");

    private static readonly Counter<long> ValidationFailures = Meter.CreateCounter<long>("breakingb.validation.failures", "{check}", "Validation checks a release failed, by check.");

    private static readonly Counter<long> ValidationFindings = Meter.CreateCounter<long>(
        "breakingb.validation.findings", "{finding}", "Critical and warning findings in the releases ingestion checked, by check and severity.");

    internal static void Ran(string dataset, bool ok) =>
        Runs.Add(1, new TagList { { "dataset", dataset }, { "outcome", ok ? "ok" : "failed" } });

    internal static void Failed(string dataset, string check) =>
        ValidationFailures.Add(1, new TagList { { "dataset", dataset }, { "check", check } });

    internal static void Found(string dataset, string check, string severity) =>
        ValidationFindings.Add(1, new TagList { { "dataset", dataset }, { "check", check }, { "severity", severity } });
}
