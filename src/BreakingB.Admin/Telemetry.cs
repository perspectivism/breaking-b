using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace BreakingB.Admin;

/// <summary>
/// OpenTelemetry for every unit (OBS-01, ADR 0030). Metrics go over OTLP to Prometheus when an endpoint is set; traces
/// only when a traces endpoint is set. What telemetry may hold is an allowlist: span attributes and framework metric
/// labels not named here are dropped, so URL paths, query strings, addresses of callers and connection details never
/// leave the process, and an error's description is cleared (OBS-07, CPT-07).
/// </summary>
public static class Telemetry
{
    /// <summary>Breaking B's own meters and activity sources, by name.</summary>
    public const string Own = "BreakingB.*";

    /// <summary>Npgsql's meter and activity source.</summary>
    public const string Npgsql = "Npgsql";

    /// <summary>How often metrics are sent, unless <c>OTEL_METRIC_EXPORT_INTERVAL</c> says otherwise.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    /// <summary>The span attributes kept; any other is removed before a span is exported.</summary>
    public static readonly IReadOnlySet<string> SpanAttributes = new HashSet<string>(StringComparer.Ordinal)
    {
        "db.operation.name",
        "db.system.name",
        "error.type",
        "gen_ai.operation.name",
        "gen_ai.provider.name",
        "gen_ai.request.model",
        "gen_ai.response.model",
        "gen_ai.usage.input_tokens",
        "gen_ai.usage.output_tokens",
        "http.request.method",
        "http.response.status_code",
        "http.route",
        "network.protocol.version",
        "server.address",
        "server.port",
        "url.scheme",
    };

    // The labels kept on framework metrics, which may otherwise carry hosts, pool names or connection strings.
    private static readonly string[] HttpLabels = ["error.type", "http.request.method", "http.response.status_code", "http.route"];
    private static readonly string[] DatabaseLabels = ["db.client.connection.state", "error.type"];

    // The .NET runtime's meter, of which only the process's memory is kept.
    private const string Runtime = "System.Runtime";
    private const string Memory = "dotnet.process.memory.working_set";

    /// <summary>The OTLP endpoint for metrics, or null when none is set, from the standard variables.</summary>
    public static Uri? MetricsEndpoint(Func<string, string?> setting) => Endpoint(setting, "OTEL_EXPORTER_OTLP_METRICS_ENDPOINT");

    /// <summary>The OTLP endpoint for traces, or null when none is set: traces are kept only when an operator asks.</summary>
    public static Uri? TracesEndpoint(Func<string, string?> setting) =>
        Uri.TryCreate(setting("OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"), UriKind.Absolute, out var endpoint) ? endpoint : null;

    private static Uri? Endpoint(Func<string, string?> setting, string signal) =>
        Uri.TryCreate(setting(signal), UriKind.Absolute, out var endpoint) ? endpoint
        : Uri.TryCreate(setting("OTEL_EXPORTER_OTLP_ENDPOINT"), UriKind.Absolute, out var shared) ? new Uri(shared.ToString().TrimEnd('/') + "/v1/metrics")
        : null;

    /// <summary>The process: its unit, version and a fresh instance ID, so each run of a job is its own series.</summary>
    public static ResourceBuilder Resource(string unit, string? version) => ResourceBuilder.CreateEmpty().Service(unit, version);

    /// <summary>
    /// Adds the unit, its version, a fresh instance ID and the host's name to a resource. On Kubernetes the host's name is the
    /// pod's, which an instance ID alone does not tell.
    /// </summary>
    public static ResourceBuilder Service(this ResourceBuilder resource, string unit, string? version) =>
        resource.AddService("breakingb-" + unit, "breakingb", version, autoGenerateServiceInstanceId: true)
            .AddAttributes([new KeyValuePair<string, object>("host.name", Environment.MachineName)]);

    /// <summary>Metrics: Breaking B's, Npgsql's, the framework's and the process's memory, with only the labels named here.</summary>
    /// <param name="frameworkMeters">The framework's meters to add, such as ASP.NET Core's.</param>
    public static MeterProviderBuilder Metrics(this MeterProviderBuilder builder, Func<string, string?> setting, params string[] frameworkMeters)
    {
        builder.AddMeter(Own, Npgsql).AddMeter(frameworkMeters).AddMeter("System.Net.Http", Runtime)
            .AddView(i => i.Meter.Name == Runtime && i.Name != Memory ? MetricStreamConfiguration.Drop : null)
            .AddView(i => i.Name.StartsWith("http.", StringComparison.Ordinal) ? new MetricStreamConfiguration { TagKeys = HttpLabels } : null)
            .AddView(i => i.Name.StartsWith("db.client.", StringComparison.Ordinal) ? new MetricStreamConfiguration { TagKeys = DatabaseLabels } : null);
        if (MetricsEndpoint(setting) is { } endpoint)
        {
            builder.AddOtlpExporter((exporter, reader) =>
            {
                // Prometheus's receiver takes OTLP over HTTP only (ADR 0030).
                exporter.Endpoint = endpoint;
                exporter.Protocol = OtlpExportProtocol.HttpProtobuf;
                reader.TemporalityPreference = MetricReaderTemporalityPreference.Cumulative;
                if (setting("OTEL_METRIC_EXPORT_INTERVAL") is null)
                {
                    reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = (int)Interval.TotalMilliseconds;
                }
            });
        }

        return builder;
    }

    /// <summary>Traces: Breaking B's and Npgsql's, with the attribute allowlist applied, exported only to a traces endpoint.</summary>
    public static TracerProviderBuilder Traces(this TracerProviderBuilder builder, Func<string, string?> setting)
    {
        builder.AddSource(Own, Npgsql).AddHttpClientInstrumentation().AddProcessor(new Redaction());
        if (TracesEndpoint(setting) is { } endpoint)
        {
            builder.AddOtlpExporter(exporter =>
            {
                exporter.Endpoint = endpoint;
                exporter.Protocol = OtlpExportProtocol.HttpProtobuf;
            });
        }

        return builder;
    }

    /// <summary>Removes every attribute not on <see cref="SpanAttributes"/>, and an error's description, before export.</summary>
    public sealed class Redaction : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data)
        {
            foreach (var tag in data.TagObjects.Select(t => t.Key).Where(k => !SpanAttributes.Contains(k)).ToList())
            {
                data.SetTag(tag, null);
            }

            // A caller's tracestate header is its own text.
            data.TraceStateString = null;

            // An error's text may quote what it failed on; its type stays in error.type.
            if (data.Status == ActivityStatusCode.Error)
            {
                data.SetStatus(ActivityStatusCode.Error);
            }

            // Events cannot be removed, and one such as an exception record holds its message, which may quote a value:
            // a span with any event is not exported. Exporters skip a span that is not recorded.
            if (data.Events.Any())
            {
                data.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
            }
        }
    }

    /// <summary>
    /// An exception as its types and stack frames, without any message but those Breaking B writes itself
    /// (<see cref="OwnMessageException"/>): another message may quote an upload, a file or a value (OBS-07, CPT-07).
    /// </summary>
    public static string Describe(Exception e) => e switch
    {
        AggregateException all => string.Join(Environment.NewLine, all.InnerExceptions.Select(Describe)),
        OwnMessageException own => own.InnerException is { } cause ? $"{own.Message} {Describe(cause)}" : $"{own.Message}{Environment.NewLine}{own.StackTrace}",
        _ => $"{e.GetType().FullName}{(e.InnerException is { } inner ? $" from {Describe(inner)}" : string.Empty)}{Environment.NewLine}{e.StackTrace}",
    };
}

/// <summary>An exception whose message Breaking B writes from its own identifiers only, so it may be logged (OBS-07).</summary>
public class OwnMessageException(string message, Exception? inner = null) : Exception(message, inner);
