# Operations

Dashboards, alerts, failure scenarios and recovery. Alert thresholds are starting values until real traffic is measured.

Abbreviations: application programming interface (API), artificial intelligence (AI), Centers for Medicare & Medicaid Services (CMS), Current Procedural Terminology (CPT), JavaScript Object Notation (JSON), Model Context Protocol (MCP), protected health information (PHI).

## Contents

- [Telemetry](#telemetry)
- [Dashboards](#dashboards)
- [Alerts](#alerts)
- [Failures and recovery](#failures-and-recovery)
- [Backup and restore](#backup-and-restore)
- [Entry points](#entry-points)
- [Related](#related)

## Telemetry

OpenTelemetry from every unit: traces, metrics and structured logs. Every process pushes its metrics to Prometheus's OpenTelemetry Protocol (OTLP) receiver every 15 seconds and when it stops, so short-lived `ingest` and `worker` runs are counted too ([ADR 0030](../adr/0030-telemetry-transport.md)); Grafana shows them, both in the cluster. `api` writes its logs as JSON lines on standard output; worker commands write plain progress lines on standard output and errors on standard error. Both are kept as pod logs. Traces are exported only to an OTLP endpoint an operator sets (`OTEL_EXPORTER_OTLP_TRACES_ENDPOINT`). Application Insights and Log Analytics are not used by default.

**Never recorded (OBS-07, CPT-07):** pricing inputs, anything uploaded, CPT content, questions, search text, access tokens. Span and metric attributes come from allowlists, so paths, query strings and connection details never leave the process; framework request logs are off below warnings; log lines and failed commands write exception types and stack frames, never messages; a span with an event, such as a recorded exception, is not exported. Logs carry reason codes and opaque IDs. Tests send marked synthetic values through every entry point that takes input in `api` (EP-01 to EP-08, EP-11 and EP-17, including an Admin's CPT description upload and a file supplied for a held release) and the bulk job that prices the uploads, and a CPT-shaped code through pricing, search, questions, MCP, the CSV and EDI uploads and those two Admin uploads. They also raise an unhandled exception and a failed database command, and fail an ingestion check, then search every log line, span and metric for them. Downloads (EP-09, EP-10, EP-15) may hold licensed CPT content; ingestion labels its metrics with dataset and check names only, under the same allowlists, and writes a failed check by type, as its test shows. Grafana (EP-13) only reads Prometheus. The operator entry points (EP-12, EP-14, EP-16) run outside the application.

Metrics by their Prometheus names. Gauges that describe the database come from `api`, which reads it every 30 seconds:

| Metric | Labels |
| --- | --- |
| `breakingb_price_duration_seconds`, `breakingb_price_total` | Channel, payment system, outcome, lines |
| `breakingb_search_duration_seconds` | Mode |
| `breakingb_unpriced_total` | Reason code |
| `breakingb_rate_limited_total` | Channel |
| `breakingb_jobs`, `breakingb_job_oldest_seconds` | State |
| `breakingb_job_lines_total` | Outcome |
| `breakingb_release_state` | Dataset, state |
| `breakingb_release_held`, `breakingb_release_held_age_seconds` | Dataset, reason, stage |
| `breakingb_dataset_age_seconds`, `breakingb_ingest_failed_runs` | Dataset |
| `breakingb_ingest_check_every_seconds` |  |
| `breakingb_ingest_runs_total`, `breakingb_validation_failures_total` | Dataset, outcome or check |
| `breakingb_validation_findings_total` | Dataset, check, severity: critical or warning ([decision 0060](../adr/0060-change-checks-report.md)) |
| `breakingb_ref_rows` | Table |
| `breakingb_database_size_bytes` |  |
| `breakingb_bundle_published` |  |
| `breakingb_snapshot_bundle` |  |
| `breakingb_ai_requests_total`, `breakingb_ai_duration_seconds` | Role, outcome |
| `breakingb_ai_tokens_total` | Role, model, type |
| `breakingb_ai_searches_total` | Role |
| `breakingb_ai_price`, `breakingb_ai_price_read_seconds` | Model, type: US dollars per million tokens, or per 1,000 web searches, and when read ([decision 0084](../adr/0084-what-ai-costs.md)) |
| `breakingb_ai_daily_used`, `breakingb_ai_daily_limit` | Kind: answers, requests, searches |
| `breakingb_ai_embedding_mismatch_total` |  |
| `breakingb_ai_proposals_total` | Kind, decision |
| `breakingb_ai_evaluation_ratio` | Set, metric, role, model |
| `breakingb_admin_assignments` |  |
| `breakingb_certificate_expiry_seconds` |  |

Foundry calls also follow the OpenTelemetry generative AI conventions (`gen_ai_client_*`), which are still marked Development. ASP.NET Core and Npgsql add request and database metrics, the .NET runtime each process's memory (`dotnet_process_memory_working_set_bytes`, the only one of its metrics kept), and kube-state-metrics and cAdvisor the cluster's: the pods, deployments and jobs of the release's own namespace, which the Kubernetes dashboard and the crash loop and copies missing alerts therefore cover. Every series carries `host_name`, on Kubernetes the pod's name. Each process reports under a service name: `breakingb-api`; `breakingb-jobs` for `worker`'s `jobs run`, which runs while jobs keep coming; `breakingb-watch` for `ingest watch`, which runs as long as the local stack; and `breakingb-worker` for every other command, which exits when done. On the dashboards, the counters of the first three count by their increase. Prometheus counts an increase only from a series' first sample, so each of them starts its fixed series at zero and exports them as it starts: AI proposal decisions, embedding mismatches, web searches and the tokens of each model in use in `api` and `ingest watch`, job lines by outcome in `jobs run`. Each other run counts from zero under its own instance, so its largest value in the window is added; a run that started before the window counts whole. Failed checks and validation failures take each instance's count at the end of the window less its count at the start, which holds for every process, so the first failure of a check is counted too. `make lint` checks that every dashboard and alert reads counters this way. Series whose labels no fixed list names (pricing requests and unpriced lines, AI requests, rate-limited requests) lose what they count before their first export: at most one export interval after a new label set first appears in a process, in every process that runs on. Requests count without the cluster's health probes (`/health/…`). Request rates, latency percentiles and the AI failing alert cover `api` only.

## Dashboards

| Dashboard | Shows |
| --- | --- |
| Application | Alerts that fired, days to certificate expiry, Admins; requests, errors and latency by route; pricing and search latency; unpriced reasons; database time, connections and size; memory by process; jobs |
| Data integrity | The data version each copy prices with; each dataset's age, failed checks, held releases and releases part-way through loading; validation failures; record counts |
| AI | Requests, failures, latency, tokens, use of each daily limit, estimated cost by model with the date of each price, proposals decided, evaluation results |
| Kubernetes | Pods, restarts, containers stopped for lack of memory, processor, memory against the limit, rollouts, schedules and failed job runs. Empty under Docker Compose. Its queries follow the documentation of kube-state-metrics and cAdvisor and have not been run on a cluster ([open item 113](../open-items.md)) |

Each dashboard opens with its name and links all four, with **✓** on the one shown. Application and Data integrity say when `api` last reported, since a table keeps its last values when it stops. A time range may end later than the newest measurement, as "this week" does: tables and totals then show the last value measured in the range, and leave out pods that stopped and holds that ended before it. Rates are averaged over at least four minutes, and over more when the range is long, so no measurement falls between two points of a graph.

## Alerts

Each links a runbook in `docs/runbooks/`.

| Alert | Fires when | Severity |
| --- | --- | --- |
| Ingestion failing | Three runs of a dataset fail in a row | Warning |
| Data stale | No successful check for 2 days past the schedule; 3 days with the default daily check | Warning |
| Validation failure | A release fails its checks and is held | Warning |
| Release held | Held for over an hour | Warning |
| Publication failed | Any publish transaction fails | Critical |
| Pods disagree | Two pods serve different bundles for 15 minutes | Critical |
| Error rate | Over 2 percent server errors for 10 minutes, health probes left out | Critical |
| Latency | Pricing over twice its [target](non-functional-requirements.md#design-values) for 15 minutes | Warning |
| Crash loop | Over 3 restarts of a pod in 30 minutes in the release's namespace | Critical |
| Copies missing | Fewer `api` pods ready than wanted for 15 minutes | Warning |
| Job backlog | Oldest queued job over 15 minutes | Warning |
| AI failing | Over half of requests fail for 15 minutes | Warning |
| AI limit | 80 percent of a daily limit used | Info |
| Model change | Deployed embedding version differs from the index | Warning |
| No Admin | No Admin assignment remains | Critical |
| Certificate | Expires within 14 days | Critical |
| Budget | Azure's own budget alert | Warning |

Alerts appear in Grafana. `api` reads the firing ones from Prometheus every minute (`Prometheus:Url`), keeps each in `ops.alert` while it fires, shows it as a notice on the Status screen, and sends it to each webhook an Admin registered when it starts. `ops.alert_delivery` records each webhook that took it: one that failed is tried again every minute for a day without the others getting it again, so a webhook that answers within a day while the alert fires gets it at least once, and more only when its answer was lost; one that is down longer, or until the alert resolves, never gets it. A notice names the alert, its dataset and the rule's fixed summary only. One `api` instance at a time does this, under a database lock; when Prometheus cannot be read, open alerts stay open.

The rules, the Prometheus and Grafana configuration and the dashboards are files in `deploy/helm/breaking-b/files/`. `make lint` checks them against this table, the runbooks and the metrics the code exports.

## Failures and recovery

| Failure | What users see | Automatic response | Person's recovery |
| --- | --- | --- | --- |
| CMS site down or file moved | Nothing; older data dates on the Status page | Retry, rediscover, then hold | Fix the landing page, or import the file |
| CMS changes a layout | Nothing | Hold with a diff | Mapping pack, proposal or edit |
| Wrong data published | Wrong amounts | A critical finding, if the release changed far more than the one before it; otherwise none | Roll back the release; results name their bundle, so affected ones can be found by whoever saved them |
| Ingestion crashes midway | Nothing | Lock expires; the next run resumes | None |
| Two ingestion runs at once | Nothing | One waits on the lock | None |
| Database down | Search, jobs, sign-in roles and limits fail; pricing fails because limits cannot be checked | Retry; pods stay alive with their snapshot | Azure recovers it, or restore |
| Pod restarts | Brief delay | Reload the snapshot before taking traffic | None |
| Worker dies in a job | The job takes longer | Lease expires, another retries; failed after 3 | Resubmit |
| Upload interrupted | Told to upload again | Pending data deleted | Upload again |
| Foundry down or throttled | AI features unavailable | Text search; backoff | None |
| Embedding model retired | Text search only | Detect and fall back | Rebuild the index |
| Last Admin removed | A banner | Alert | Assign one in Entra |
| Bad deployment | Old pods keep serving | Rollout stops on failed probes | Roll the chart back |
| Migration fails | Old version keeps serving | Rollout does not start | Fix forward; restore only if data was damaged |
| License text changes, other than its copyright year | CPT content disabled | Serving stops at once | An Admin reads and accepts |
| Certificate not renewed | Browser warnings | Alert 14 days before | Runbook |

**Pricing when the database is down.** The engine could still answer from memory, but the shared rate limit could not be enforced. Failing closed is simpler and safe ([ADR 0008](../adr/0008-pricing-from-memory.md), an architecture decision record).

**Rehearsed (OBS-06):** Foundry unavailable, failed ingestion, rollout and rollback, and restore, in P2 (DS-12 to DS-17) and, for restore, as part of P2's evidence. The procedures are [runbooks](../runbooks/README.md).

## Backup and restore

| Data | Protected by | Lost in the worst case |
| --- | --- | --- |
| Settings, audit, attestations, releases | PostgreSQL backups, 7 days, point in time | Minutes |
| Prices and codes | Same; also reloadable from the archive or CMS | Versions CMS no longer publishes, if the archive is lost too |
| CMS archive | Storage redundancy | Files can be fetched again while CMS lists them |
| Jobs | Not worth restoring; they expire in a day | All |

A restored database could bring back jobs their owners deleted, CPT content since removed, or permissions since withdrawn, and cannot know about changes made after the backup. So **before** the application starts, the [restore runbook](../runbooks/restore.md) runs `restore prepare`, which deletes every job, turns CPT content off in every channel and for AI, and asks for all CPT content to be removed; one `ingest` run removes it before the application starts. An Admin then accepts the license again; CMS files reload, and a licensed file the Admin had uploaded must be uploaded again. Removed content leaves backups within 7 days.

## Entry points

Metrics and logs cover requests through EP-01 to EP-08 and EP-17 by channel, EP-09, EP-10 and EP-15 by dataset, and EP-11 by AI outcome. EP-13 is how Admins see them. EP-12, EP-14 and EP-16 run on the operator's machine, and Azure's own activity log covers them.

## Related

- [ADR 0030: metrics pushed to Prometheus over OTLP](../adr/0030-telemetry-transport.md)
- [Deployment design](deployment.md)
- [Ingestion](ingestion.md)
- [Runbooks](../runbooks/README.md)
- [Testing strategy](testing.md)
