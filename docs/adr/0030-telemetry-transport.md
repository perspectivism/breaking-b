# 0030: Metrics pushed to Prometheus over OTLP

- **Status:** Accepted
- **Date:** 2026-12-11
- **Affected scope:** OBS-01, OBS-02, OBS-07, CPT-07; B11, B12

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Verified facts](#verified-facts)
- [Related](#related)

## Context and problem statement

[ADR 0018](0018-observability.md) puts Prometheus and Grafana in the cluster, with OpenTelemetry in the application. It does not say how metrics reach Prometheus. `api` runs for days, but `ingest`, catalog loads, Admin decisions and bulk-job workers are processes that start, work and exit, often within one scrape interval.

## Considered options

1. **Scrape:** each process serves `/metrics` with the OpenTelemetry Prometheus exporter, and Prometheus scrapes it.
2. **Push over the OpenTelemetry Protocol (OTLP):** each process sends metrics with the stable OTLP exporter to Prometheus's OTLP receiver.
3. **Push to an OpenTelemetry Collector** in the cluster, which Prometheus scrapes.

## Decision outcome

Option 2.

- **Packages:** only stable releases. The OTLP exporter and the core OpenTelemetry packages are stable; the ASP.NET Core Prometheus exporter is still a beta.
- **Short-lived processes:** a process that exits before a scrape still delivers its metrics, because it sends them when it stops.
- **No extra component:** a Collector would be a fourth thing to run, secure and size, and nothing here needs its processing.
- **Metrics** use OTLP over Hypertext Transfer Protocol (HTTP) with protobuf to Prometheus's `/api/v1/otlp/v1/metrics`, with cumulative temporality, which Prometheus stores natively. Names become Prometheus names by its default translation: `breakingb.price.duration` in seconds is `breakingb_price_duration_seconds`, and a counter gains `_total`.
- **Process memory:** of the .NET runtime's own metrics only the memory each process uses is sent, so that a stack without Kubernetes shows it too. The host's name is a resource attribute and a promoted label: on Kubernetes it is the pod's.
- **Traces** are sent only when an operator sets an OTLP traces endpoint. None is set by default, so nothing is kept.
- **Logs:** `api` writes JavaScript Object Notation (JSON) lines on standard output; worker commands write plain progress lines on standard output and errors on standard error. Both are kept as the cluster's pod logs ([ADR 0018](0018-observability.md)).
- **What telemetry never holds (OBS-07, CPT-07):** span and metric attributes come from allowlists, so Uniform Resource Locator (URL) paths, query strings, full URLs and connection details are removed; framework request logs are off below warnings; log lines carry exception types and stack frames, never messages; a span with an event is not exported; and the generative artificial intelligence (GenAI) message-content attributes are never set. [Operations](../specification/operations.md#telemetry) lists the entry points the tests send marked values through.
- **GenAI conventions:** each Foundry attempt is a client span with the GenAI attributes for its operation, model, provider (`azure.ai.openai`), token use and error type, and the conventions' duration and token metrics are recorded alongside Breaking B's own. The conventions are still marked Development, so names may change; the dashboards use Breaking B's own metrics.

### Consequences

- Good: one exporter for every process, with stable packages only.
- Bad: Prometheus accepts writes. Only pods of this release may reach the receiver (a NetworkPolicy, B12), and it is never routed through the gateway. The threat model records the risk.
- Bad: a pod that dies without stopping cleanly loses the metrics since its last export, at most one export interval.

## Verified facts

Retrieved 2026-12-11:

- Prometheus's [OpenTelemetry guide](https://prometheus.io/docs/guides/opentelemetry/): the receiver is turned on with `--web.enable-otlp-receiver`, takes OTLP over HTTP at `/api/v1/otlp/v1/metrics`, and stores cumulative temporality natively. The guide recommends promoting the `service.*` resource attributes, keeping identifying attributes in `target_info`, and a 30-minute `out_of_order_time_window`. The default translation, `UnderscoreEscapingWithSuffixes`, adds type and unit suffixes.
- NuGet listings: `OpenTelemetry`, `OpenTelemetry.Extensions.Hosting` and `OpenTelemetry.Exporter.OpenTelemetryProtocol` 1.21.0 are stable; `OpenTelemetry.Exporter.Prometheus.AspNetCore` is at 1.21.0-beta.1.
- [.NET observability with OpenTelemetry](https://learn.microsoft.com/dotnet/core/diagnostics/observability-with-otel) on Microsoft Learn lists the OTLP and Prometheus exporters; its Prometheus samples install the exporter as a prerelease.
- [OpenTelemetry GenAI semantic conventions](https://github.com/open-telemetry/semantic-conventions-genai): status Development. A client inference span is named `{gen_ai.operation.name} {gen_ai.request.model}` with kind `CLIENT`, and `gen_ai.provider.name` is `azure.ai.openai` for Azure OpenAI. Duration metrics are `gen_ai.client.inference.duration` and `gen_ai.client.embeddings.duration` in seconds. Token counters are `gen_ai.client.inference.usage.input_tokens` and `.output_tokens`. Message content attributes are opt-in.

## Related

- [ADR 0018: Prometheus and Grafana in the cluster](0018-observability.md)
- [Operations](../specification/operations.md)
- [Threat model](../security/threat-model.md)
