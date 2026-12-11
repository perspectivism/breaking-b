using System.Diagnostics;
using BreakingB.Admin;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// What the worker reports when an ingestion check fails (OBS-01, OBS-07, CPT-07): the failed run counts by dataset, and
/// neither telemetry nor the error the process writes holds the failure's message, which may quote what it failed on.
/// </summary>
public sealed class TelemetryTests : IAsyncLifetime
{
    private Bench _bench = null!;

    public async ValueTask InitializeAsync() => _bench = await Bench.CreateAsync("ambulance");

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "OBS-01")]
    [Trait("Req", "OBS-07")]
    [Trait("Req", "CPT-07")]
    public async Task A_failed_check_counts_and_is_reported_by_type_without_its_message()
    {
        var mark = "obsingest" + Guid.NewGuid().ToString("N")[..12];
        List<Metric> metrics = [];
        List<Activity> spans = [];
        using var meters = Sdk.CreateMeterProviderBuilder().Metrics(_ => null).AddInMemoryExporter(metrics).Build();
        using var traces = Sdk.CreateTracerProviderBuilder().Traces(_ => null).AddInMemoryExporter(spans).Build();

        _bench.Cms.Before(FakeCms.AmbulancePage, () => throw new InvalidOperationException($"Unexpected {mark}"));
        var failure = await Assert.ThrowsAsync<AggregateException>(_bench.CheckAsync);
        // Shutting down exports once more and stops the export of spans other tests end in parallel.
        Assert.True(meters.Shutdown());
        Assert.True(traces.Shutdown());

        // What the worker writes before it exits with 1.
        var described = Telemetry.Describe(failure);
        Assert.StartsWith($"Checking ambulance failed: {typeof(InvalidOperationException).FullName}", described, StringComparison.Ordinal);
        Assert.DoesNotContain(mark, described, StringComparison.Ordinal);

        var runs = Assert.Single(metrics, m => m.Name == "breakingb.ingest.runs");
        Assert.Contains(Labels(runs), l => l.Contains("dataset=ambulance") && l.Contains("outcome=failed"));
        Assert.Equal(1, await _bench.QueryAsync<int>("SELECT failed_runs FROM release.dataset WHERE id = 'ambulance'"));

        Assert.DoesNotContain(metrics.SelectMany(Labels), l => l.Contains(mark, StringComparison.Ordinal));
        Assert.DoesNotContain(
            spans.SelectMany(s => s.TagObjects.Select(t => $"{t.Value}").Append(s.StatusDescription ?? string.Empty).Concat(s.Events.Select(e => e.Name))),
            t => t.Contains(mark, StringComparison.Ordinal));
        Assert.All(spans, s => Assert.All(s.TagObjects, t => Assert.Contains(t.Key, Telemetry.SpanAttributes)));
    }

    private static IEnumerable<string> Labels(Metric metric)
    {
        foreach (ref readonly var point in metric.GetMetricPoints())
        {
            var labels = new List<string>();
            foreach (var tag in point.Tags)
            {
                labels.Add($"{tag.Key}={tag.Value}");
            }

            yield return string.Join(' ', labels);
        }
    }
}
