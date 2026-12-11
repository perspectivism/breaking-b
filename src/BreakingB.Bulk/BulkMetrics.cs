using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace BreakingB.Bulk;

/// <summary>Bulk job metrics (OBS-03 batch performance): lines published, by outcome only (OBS-07).</summary>
public static class BulkMetrics
{
    public const string MeterName = "BreakingB.Bulk";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> Lines = Meter.CreateCounter<long>("breakingb.job.lines", "{line}", "Job lines published, by outcome: priced, provisional or unavailable.");

    private static readonly string[] Outcomes = ["priced", "provisional", "unavailable"];

    /// <summary>
    /// Starts each outcome at zero in a long-running process, once its metrics are collected: Prometheus counts an
    /// increase only from a series' first sample, so a series that first appears with a job's lines would hide them.
    /// </summary>
    public static void StartAtZero()
    {
        foreach (var outcome in Outcomes)
        {
            Lines.Add(0, new TagList { { "outcome", outcome } });
        }
    }

    internal static void Published(IEnumerable<string> outcomes)
    {
        foreach (var group in outcomes.GroupBy(o => o, StringComparer.Ordinal))
        {
            Lines.Add(group.LongCount(), new TagList { { "outcome", group.Key } });
        }
    }
}
