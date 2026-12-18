# Runbooks

What to do when an alert fires, and the rehearsed procedures. Every alert in [Operations](../specification/operations.md#alerts) links its runbook here; `scripts/build/check-observability.mjs` checks that each exists.

Abbreviations: artificial intelligence (AI).

## Alerts

| Alert | Severity | Runbook |
| --- | --- | --- |
| Ingestion failing | Warning | [ingestion-failing.md](ingestion-failing.md) |
| Data stale | Warning | [data-stale.md](data-stale.md) |
| Validation failure | Warning | [validation-failure.md](validation-failure.md) |
| Release held | Warning | [release-held.md](release-held.md) |
| Publication failed | Critical | [publication-failed.md](publication-failed.md) |
| Pods disagree | Critical | [pods-disagree.md](pods-disagree.md) |
| Error rate | Critical | [error-rate.md](error-rate.md) |
| Latency | Warning | [latency.md](latency.md) |
| Crash loop | Critical | [crash-loop.md](crash-loop.md) |
| Job backlog | Warning | [job-backlog.md](job-backlog.md) |
| AI failing | Warning | [ai-failing.md](ai-failing.md) |
| AI limit | Info | [ai-limit.md](ai-limit.md) |
| Model change | Warning | [model-change.md](model-change.md) |
| No Admin | Critical | [no-admin.md](no-admin.md) |
| Certificate | Critical | [certificate.md](certificate.md) |
| Budget | Warning | [budget.md](budget.md) |

Alerts appear in Grafana, at `/grafana` for Admins, and as notices on the **Status** screen in administration; each is sent to the registered webhooks when it starts. The Budget alert is the exception: Azure emails it to the budget's addresses (`--budget-email`, by default the deploying account), and it appears nowhere else.

## Procedures

| Procedure (OBS-06) | Runbook |
| --- | --- |
| Running while Foundry is unavailable | [ai-failing.md](ai-failing.md) |
| Recovering failed ingestion | [ingestion-failing.md](ingestion-failing.md) |
| Deploying safely and rolling back | [deploy-and-rollback.md](deploy-and-rollback.md) |
| Restoring the database | [restore.md](restore.md) |
| Restoring Admin access (IAM-06) | [no-admin.md](no-admin.md) |
| Model retirement and embedding migration (AI-13) | [model-change.md](model-change.md) |

Commands use placeholders such as `<ingest cronjob>` for names the Helm release gives.

## Related

- [Operations](../specification/operations.md)
- [Data pipeline](../data-pipeline.md)
- [Deployment design](../specification/deployment.md)
