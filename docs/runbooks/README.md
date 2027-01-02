# Runbooks

What to do when an alert fires, and the rehearsed procedures. Every alert in [Operations](../specification/operations.md#alerts) links its runbook here; `scripts/build/check-observability.mjs` checks that each exists.

Abbreviations: artificial intelligence (AI), Azure Kubernetes Service (AKS), Kubernetes Event-driven Autoscaling (KEDA), role-based access control (RBAC).

## Contents

- [Alerts](#alerts)
- [Procedures](#procedures)
- [Reaching the cluster](#reaching-the-cluster)
- [Related](#related)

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
| Copies missing | Warning | [copies-missing.md](copies-missing.md) |
| Job backlog | Warning | [job-backlog.md](job-backlog.md) |
| AI failing | Warning | [ai-failing.md](ai-failing.md) |
| AI limit | Info | [ai-limit.md](ai-limit.md) |
| Model change | Warning | [model-change.md](model-change.md) |
| No Admin | Critical | [no-admin.md](no-admin.md) |
| Certificate | Critical | [certificate.md](certificate.md) |
| Budget | Warning | [budget.md](budget.md) |

Alerts appear in Grafana ([who can open it](../deployment/azure.md#who-can-open-grafana)), and as notices on the **Status** screen in administration; each is sent to the registered webhooks when it starts. The Budget alert is the exception: Azure emails it to the budget's addresses (`--budget-email`, by default the deploying account), and it appears nowhere else.

## Procedures

| Procedure (OBS-06) | Runbook |
| --- | --- |
| Running while Foundry is unavailable | [ai-failing.md](ai-failing.md) |
| Recovering failed ingestion | [ingestion-failing.md](ingestion-failing.md) |
| Deploying safely and rolling back | [deploy-and-rollback.md](deploy-and-rollback.md) |
| Restoring the database | [restore.md](restore.md) |
| Restoring Admin access (IAM-06) | [no-admin.md](no-admin.md) |
| Model retirement and embedding migration (AI-13) | [model-change.md](model-change.md) |

## Reaching the cluster

The runbooks' `kubectl` commands name the namespace `breaking-b`, where `deploy.sh` installs the release; use your own if you installed the chart elsewhere. Placeholders such as `<ingest cronjob>` stand for names that start with the Helm release's name, `breaking-b` on Azure: `kubectl get all -n breaking-b` lists them.

On Azure the cluster's API server accepts no outside address unless `--api-server-cidrs` named one, so try the **Status** page, Grafana and `deploy.sh --show-endpoints` first; they need no cluster access. When you do need `kubectl`, with Contributor on the cluster:

1. Read the allowed addresses, then set the list again with yours added. Leave out `0.0.0.0/32`, which stands for "none". The change can take [up to two minutes](https://learn.microsoft.com/azure/aks/api-server-authorized-ip-ranges) to apply.

   ```bash
   az aks show -g rg-breaking-b -n <cluster name> --query apiServerAccessProfile.authorizedIpRanges -o tsv
   az aks update -g rg-breaking-b -n <cluster name> --api-server-authorized-ip-ranges "<each listed address>,<your public address>/32"
   ```

2. Sign `kubectl` in with your Azure account (`az aks install-cli` installs `kubectl` and kubelogin):

   ```bash
   az aks get-credentials -g rg-breaking-b -n <cluster name>
   kubelogin convert-kubeconfig -l azurecli
   kubectl get pods -n breaking-b
   ```

3. When you are done, set the list from step 1 again, `0.0.0.0/32` included if that was all it held. **Never set an empty list: it opens the API server to every address.** Running `deploy.sh` again also sets its own list back.

What you may do there depends on your Azure role:

| Role | Covers |
| --- | --- |
| Azure Kubernetes Service RBAC Writer on the `breaking-b` namespace, which `deploy.sh` gives the person deploying | That namespace's pods, logs, jobs, CronJobs, Deployments, autoscalers and events |
| Azure Kubernetes Service RBAC Cluster Admin on the cluster | Everything. The Gateway, its routes and the SecretProviderClass, KEDA's ScaledObjects and ScaledJobs, the Flux objects in `flux-system`, and nodes need it |

Someone who may assign roles gives either in the Azure portal, under the cluster's **Access control (IAM)**; it can take a few minutes to apply. Remove Cluster Admin once the work is done. Roles: [Use Azure RBAC for Kubernetes authorization](https://learn.microsoft.com/azure/aks/manage-azure-rbac) (pages retrieved 2026-12-18).

## Related

- [Operations](../specification/operations.md)
- [Data pipeline](../data-pipeline.md)
- [Deployment design](../specification/deployment.md)
