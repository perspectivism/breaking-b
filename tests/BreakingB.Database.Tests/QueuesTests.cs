using BreakingB.Ingestion.Tests;
using Xunit;

namespace BreakingB.Database.Tests;

/// <summary>The chart's KEDA triggers read the same counts the application's queries define (SCL-02).</summary>
[Trait("Req", "SCL-02")]
public sealed class QueuesTests
{
    [Theory]
    [InlineData("worker.yaml", Queues.WaitingJobs)]
    [InlineData("ingest.yaml", Queues.WaitingRequests)]
    [InlineData("ingest.yaml", Queues.DueEmbedding)]
    public void The_charts_trigger_runs_the_applications_query(string template, string query)
    {
        var text = File.ReadAllText(Path.Combine(Repository.Root, "deploy", "helm", "breaking-b", "templates", template));

        Assert.Contains($"query: \"{query}\"", text, StringComparison.Ordinal);
    }
}
