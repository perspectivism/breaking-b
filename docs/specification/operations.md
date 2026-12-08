# Operations

Dashboards, alerts, failure scenarios and recovery. Alert thresholds are starting values until real traffic is measured.

Abbreviations: application programming interface (API), artificial intelligence (AI), Centers for Medicare & Medicaid Services (CMS), Current Procedural Terminology (CPT), Model Context Protocol (MCP), protected health information (PHI).

## Contents

- [Telemetry](#telemetry)
- [Dashboards](#dashboards)
- [Alerts](#alerts)
- [Failures and recovery](#failures-and-recovery)
- [Backup and restore](#backup-and-restore)
- [Entry points](#entry-points)
- [Related](#related)

## Telemetry

OpenTelemetry from every unit: traces, metrics and structured logs. Prometheus collects metrics and Grafana shows them, both in the cluster. Application Insights and Log Analytics are not used by default, so traces and logs stay in the pod's output unless an operator configures an exporter.

**Never recorded (OBS-07):** pricing inputs, anything uploaded, CPT content, questions, search text, tokens. Logs carry reason codes and opaque IDs. A test sends marked synthetic values through every entry point and scans the output.

| Metric | Labels |
| --- | --- |
| `breakingb_price_duration_seconds`, `breakingb_price_total` | Channel, payment system, outcome |
| `breakingb_search_duration_seconds` | Mode |
| `breakingb_unpriced_total` | Reason code |
| `breakingb_jobs`, `breakingb_job_oldest_seconds` | State |
| `breakingb_job_lines_total` | Outcome |
| `breakingb_release_state`, `breakingb_dataset_age_seconds` | Dataset, state |
| `breakingb_ingest_runs_total`, `breakingb_validation_failures_total` | Dataset, outcome or check |
| `breakingb_snapshot_info` | Bundle |
| `breakingb_ai_requests_total`, `breakingb_ai_tokens_total`, `breakingb_ai_searches_total` | Role, outcome |
| `breakingb_ai_proposals_total` | Kind, decision |
| `breakingb_admin_assignments` |  |
| `breakingb_rate_limited_total` | Channel |

## Dashboards

| Dashboard | Shows |
| --- | --- |
| Application | Requests, errors, pricing and search latency, unpriced reasons, database time, jobs |
| Kubernetes | Pods, restarts, processor and memory, rollouts, job runs |
| Data integrity | Each dataset's version, age and state; runs; validation failures; record counts; the bundle each pod serves |
| AI | Requests, latency, tokens, searches against limits, estimated cost, proposals, evaluation results |

## Alerts

Each links a runbook in `docs/runbooks/`.

| Alert | Fires when | Severity |
| --- | --- | --- |
| Ingestion failing | Three runs of a dataset fail in a row | Warning |
| Data stale | No successful check for 3 days | Warning |
| Release held | Held for over an hour | Warning |
| Publication failed | Any publish transaction fails | Critical |
| Pods disagree | Pods serve different bundles for 15 minutes | Critical |
| Error rate | Over 2 percent server errors for 10 minutes | Critical |
| Latency | Pricing over twice its [target](non-functional-requirements.md#design-values) for 15 minutes | Warning |
| Crash loop | Over 3 restarts in 15 minutes | Critical |
| Job backlog | Oldest queued job over 15 minutes | Warning |
| AI failing | Over half of requests fail for 15 minutes | Warning |
| AI limit | 80 percent of a daily limit used | Info |
| Model change | Deployed embedding version differs from the index | Warning |
| No Admin | No Admin assignment remains | Critical |
| Certificate | Expires within 14 days | Critical |
| Budget | Azure's own budget alert | Warning |

Alerts appear in Grafana. `api` reads them from Prometheus, shows them as notices and sends them to webhooks an Admin registered. Payloads name the alert and dataset only.

## Failures and recovery

| Failure | What users see | Automatic response | Person's recovery |
| --- | --- | --- | --- |
| CMS site down or file moved | Nothing; older data dates on the Status page | Retry, rediscover, then hold | Fix the landing page, or import the file |
| CMS changes a layout | Nothing | Hold with a diff | Mapping pack, proposal or edit |
| Wrong data published | Wrong amounts | None: checks did not catch it | Roll back the release; results name their bundle, so affected ones can be found by whoever saved them |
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
| License text changes | CPT content disabled | Serving stops at once | An Admin reads and accepts |
| Certificate not renewed | Browser warnings | Alert 14 days before | Runbook |

**Pricing when the database is down.** The engine could still answer from memory, but the shared rate limit could not be enforced. Failing closed is simpler and safe ([ADR 0008](../adr/0008-pricing-from-memory.md), an architecture decision record).

**Rehearsed (OBS-06):** Foundry unavailable, failed ingestion, rollout and rollback, and restore, in P2 (DS-12 to DS-17) and, for restore, as part of P2's evidence.

## Backup and restore

| Data | Protected by | Lost in the worst case |
| --- | --- | --- |
| Settings, audit, attestations, releases | PostgreSQL backups, 7 days, point in time | Minutes |
| Prices and codes | Same; also reloadable from the archive or CMS | Versions CMS no longer publishes, if the archive is lost too |
| CMS archive | Storage redundancy | Files can be fetched again while CMS lists them |
| Jobs | Not worth restoring; they expire in a day | All |

A restored database could bring back jobs their owners deleted, CPT content since removed, or permissions since withdrawn, and cannot know about changes made after the backup. So **before** the application starts, the restore runbook deletes every job, turns CPT content off in every channel and for AI, and deletes all CPT content. An Admin then accepts the license again; CMS files reload, and a licensed file the Admin had uploaded must be uploaded again. Removed content leaves backups within 7 days.

## Entry points

Metrics and logs cover requests through EP-01 to EP-08 and EP-17 by channel, EP-09, EP-10 and EP-15 by dataset, and EP-11 by AI outcome. EP-13 is how Admins see them. EP-12, EP-14 and EP-16 run on the operator's machine, and Azure's own activity log covers them.

## Related

- [Deployment design](deployment.md)
- [Ingestion](ingestion.md)
- [Testing strategy](testing.md)
