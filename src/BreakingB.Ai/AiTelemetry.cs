using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace BreakingB.Ai;

/// <summary>
/// AI telemetry (OBS-01): a client span and metrics for each attempt sent to Foundry, with the OpenTelemetry GenAI
/// conventions' names (ADR 0030) beside Breaking B's own, which the dashboards use. Never the content sent or received:
/// the conventions' message attributes are never set (OBS-07).
/// </summary>
public static class AiTelemetry
{
    public const string Name = "BreakingB.Ai";

    /// <summary>The GenAI conventions' provider name for Azure OpenAI, which serves Foundry's models here.</summary>
    public const string Provider = "azure.ai.openai";

    private static readonly double[] Seconds = [0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60];

    internal static readonly ActivitySource Source = new(Name);

    private static readonly Meter Meter = new(Name);

    private static readonly Counter<long> Requests = Meter.CreateCounter<long>("breakingb.ai.requests", "{request}", "Attempts sent to Foundry, by role and outcome.");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram(
        "breakingb.ai.duration", "s", "How long an attempt sent to Foundry took.", advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = Seconds });
    private static readonly Counter<long> Tokens = Meter.CreateCounter<long>("breakingb.ai.tokens", "{token}", "Tokens Foundry reported, by role, model and type.");
    private static readonly Counter<long> Searches = Meter.CreateCounter<long>("breakingb.ai.searches", "{search}", "Billable web searches Foundry reported, by role.");
    private static readonly Counter<long> ModelChanged = Meter.CreateCounter<long>(
        "breakingb.ai.embedding_mismatch", "{search}", "Searches that fell back to text because the deployed embedding model differs from the index (AI-13).");
    private static readonly Counter<long> Proposals = Meter.CreateCounter<long>("breakingb.ai.proposals", "{proposal}", "AI proposals decided by an Admin, by kind and decision.");

    private static readonly Histogram<double> InferenceDuration = Meter.CreateHistogram(
        "gen_ai.client.inference.duration", "s", "GenAI client inference duration.", advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = Seconds });
    private static readonly Histogram<double> EmbeddingsDuration = Meter.CreateHistogram(
        "gen_ai.client.embeddings.duration", "s", "GenAI client embeddings duration.", advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = Seconds });
    private static readonly Counter<long> InputTokens = Meter.CreateCounter<long>("gen_ai.client.inference.usage.input_tokens", "{token}", "GenAI input tokens.");
    private static readonly Counter<long> OutputTokens = Meter.CreateCounter<long>("gen_ai.client.inference.usage.output_tokens", "{token}", "GenAI output tokens.");

    /// <summary>The client span for one attempt, named as the conventions name it.</summary>
    internal static Activity? Start(string operation, string deployment, Uri? endpoint)
    {
        var activity = Source.StartActivity($"{operation} {deployment}", ActivityKind.Client);
        activity?.SetTag("gen_ai.operation.name", operation);
        activity?.SetTag("gen_ai.provider.name", Provider);
        activity?.SetTag("gen_ai.request.model", deployment);
        if (endpoint is not null)
        {
            activity?.SetTag("server.address", endpoint.Host);
            activity?.SetTag("server.port", endpoint.Port);
        }

        return activity;
    }

    /// <param name="priced">The model the deployment runs, by the name its price is kept under (ADR 0084).</param>
    /// <param name="outcome">As the usage ledger records it: ok, throttled, refused or unknown.</param>
    /// <param name="error">The conventions' error type when the attempt failed: a status code or exception type.</param>
    internal static void Finish(
        Activity? activity, string operation, string role, string deployment, string priced, string outcome, string? model, int? input, int? output, int? searches, string? error, long started)
    {
        var seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
        var own = new TagList { { "role", role }, { "outcome", outcome } };
        Requests.Add(1, own);
        Duration.Record(seconds, own);
        if (input is > 0)
        {
            Tokens.Add(input.Value, new TagList { { "role", role }, { "model", priced }, { "type", "input" } });
        }

        if (output is > 0)
        {
            Tokens.Add(output.Value, new TagList { { "role", role }, { "model", priced }, { "type", "output" } });
        }

        if (searches is > 0)
        {
            Searches.Add(searches.Value, new KeyValuePair<string, object?>("role", role));
        }

        var conventions = new TagList
        {
            { "gen_ai.operation.name", operation },
            { "gen_ai.provider.name", Provider },
            { "gen_ai.request.model", deployment },
        };
        if (model is not null)
        {
            conventions.Add("gen_ai.response.model", model);
        }

        if (error is not null)
        {
            conventions.Add("error.type", error);
        }

        (operation == Operations.Embeddings ? EmbeddingsDuration : InferenceDuration).Record(seconds, conventions);
        if (operation != Operations.Embeddings && error is null)
        {
            InputTokens.Add(input ?? 0, conventions);
            OutputTokens.Add(output ?? 0, conventions);
        }

        if (activity is null)
        {
            return;
        }

        if (model is not null)
        {
            activity.SetTag("gen_ai.response.model", model);
        }

        if (input is not null)
        {
            activity.SetTag("gen_ai.usage.input_tokens", input);
        }

        if (output is not null)
        {
            activity.SetTag("gen_ai.usage.output_tokens", output);
        }

        if (error is not null)
        {
            activity.SetTag("error.type", error);
            activity.SetStatus(ActivityStatusCode.Error);
        }
    }

    /// <summary>Counts a search that fell back to text because the embedding model no longer matches the index (AI-13).</summary>
    internal static void EmbeddingMismatch() => ModelChanged.Add(1);

    /// <summary>
    /// Starts each rare counter of a long-running process at zero, once its metrics are collected: Prometheus counts an
    /// increase only from a series' first sample, so a series that first appears at 1 would hide that first event.
    /// </summary>
    /// <param name="models">The models in use while AI is connected, so that the first use after a start counts in the cost.</param>
    public static void StartAtZero(ModelSet? models)
    {
        ModelChanged.Add(0);
        if (models is not null)
        {
            // Web searches run on the model for explanations (Gate.SearchAsync).
            Searches.Add(0, new KeyValuePair<string, object?>("role", ModelRoles.Explanations));
            foreach (var role in models.Roles)
            {
                foreach (var type in role.Role == ModelRoles.Embeddings ? ["input"] : (string[])["input", "output"])
                {
                    Tokens.Add(0, new TagList { { "role", role.Role }, { "model", role.Model }, { "type", type } });
                }
            }
        }

        foreach (var kind in (string[])["mapping", "source_location"])
        {
            foreach (var decision in (string[])["accepted", "rejected"])
            {
                Proposals.Add(0, new TagList { { "kind", kind }, { "decision", decision } });
            }
        }
    }

    /// <summary>Counts an Admin's decision on an AI proposal: <c>accepted</c> or <c>rejected</c>.</summary>
    public static void Decided(string kind, string decision) =>
        Proposals.Add(1, new TagList { { "kind", kind }, { "decision", decision } });

    /// <summary>The conventions' operation names for the calls Breaking B makes.</summary>
    internal static class Operations
    {
        public const string Chat = "chat";
        public const string Embeddings = "embeddings";
    }
}
