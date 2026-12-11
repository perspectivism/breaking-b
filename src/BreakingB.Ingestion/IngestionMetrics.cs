using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace BreakingB.Ingestion;

/// <summary>Ingestion's metrics (OBS-01): each dataset check and each failed validation check, by name only (OBS-07).</summary>
public static class IngestionMetrics
{
    public const string MeterName = "BreakingB.Ingestion";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> Runs = Meter.CreateCounter<long>("breakingb.ingest.runs", "{run}", "Dataset checks, by outcome: ok or failed.");

    private static readonly Counter<long> ValidationFailures = Meter.CreateCounter<long>("breakingb.validation.failures", "{check}", "Validation checks a release failed, by check.");

    internal static void Ran(string dataset, bool ok) =>
        Runs.Add(1, new TagList { { "dataset", dataset }, { "outcome", ok ? "ok" : "failed" } });

    internal static void Failed(string dataset, string check) =>
        ValidationFailures.Add(1, new TagList { { "dataset", dataset }, { "check", check } });
}
