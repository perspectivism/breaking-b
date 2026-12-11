using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace BreakingB.Catalog;

/// <summary>How long searches take, by mode (OBS-01): <c>code</c>, <c>modifier</c> or <c>semantic</c>. Never the search text (OBS-07).</summary>
public static class SearchMetrics
{
    public const string MeterName = "BreakingB.Catalog";

    private static readonly double[] Buckets = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10];

    private static readonly Meter Meter = new(MeterName);

    private static readonly Histogram<double> Duration = Meter.CreateHistogram(
        "breakingb.search.duration", "s", "How long a search took.", advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = Buckets });

    /// <param name="started">From <see cref="Stopwatch.GetTimestamp"/>.</param>
    public static void Record(string mode, long started) =>
        Duration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, new KeyValuePair<string, object?>("mode", mode));
}
