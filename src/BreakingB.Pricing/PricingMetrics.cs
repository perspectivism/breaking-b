using System.Diagnostics;
using System.Diagnostics.Metrics;
using BreakingB.Engine;

namespace BreakingB.Pricing;

/// <summary>The channels a request arrives through, as telemetry labels them (OBS-01).</summary>
public static class Channels
{
    public const string Web = "web";
    public const string Rest = "rest";
    public const string Mcp = "mcp";
    public const string Bulk = "bulk";

    /// <summary>Pricing an AI feature does for itself, such as checking a supplied rate.</summary>
    public const string Ai = "ai";
}

/// <summary>
/// Pricing's metrics (OBS-01, operations.md Telemetry): how long each request takes, how it ended and why lines went
/// unpriced. Labels are fixed sets of names and reason codes, never request values (OBS-07).
/// </summary>
public static class PricingMetrics
{
    public const string MeterName = "BreakingB.Pricing";

    /// <summary>Seconds; the design values put pricing well under a second.</summary>
    private static readonly double[] Buckets = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10];

    private static readonly Meter Meter = new(MeterName);

    private static readonly Histogram<double> Duration = Meter.CreateHistogram(
        "breakingb.price.duration", "s", "How long a pricing request took.", advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = Buckets });

    private static readonly Counter<long> Requests = Meter.CreateCounter<long>("breakingb.price", "{request}", "Pricing requests, by how they ended.");

    private static readonly Counter<long> UnpricedLines = Meter.CreateCounter<long>("breakingb.unpriced", "{line}", "Lines with no amount, by reason code.");

    /// <summary>Records one request: <c>priced</c>, <c>unpriced</c> or <c>invalid</c>.</summary>
    internal static void Record(string channel, PricingResult? result, string outcome, long started)
    {
        var system = System(result);
        // One-line requests have their own latency target (SCL-10), so the alert reads them apart.
        var lines = result?.Requested?.Lines.Count switch { null => "none", 1 => "one", _ => "several" };
        var tags = new TagList { { "channel", channel }, { "payment_system", system }, { "outcome", outcome }, { "lines", lines } };
        Duration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, tags);
        Requests.Add(1, tags);
        foreach (var line in result?.Requested?.Lines ?? [])
        {
            if (Contract.PricingService.Unavailable(line) is { } reason)
            {
                UnpricedLines.Add(1, new KeyValuePair<string, object?>("reason", reason.Code));
            }
        }
    }

    // The payment system that priced the request: its name when there is one, mixed for several, none for none.
    private static string System(PricingResult? result)
    {
        var systems = (result?.Requested?.Lines ?? []).SelectMany(l => l.Estimates).Select(e => e.System).Distinct().Take(2).ToList();
        return systems switch
        {
            [] => "none",
            [var one] => one,
            _ => "mixed",
        };
    }
}
