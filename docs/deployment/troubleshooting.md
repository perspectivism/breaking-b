# Troubleshooting

Problems across the deployment paths, how to see what is wrong, and where each fix is. Each path's own page has a table for its common cases; alerts have [runbooks](../runbooks/README.md).

Abbreviations: application programming interface (API), architecture decision record (ADR), Hypertext Transfer Protocol Secure (HTTPS).

## Contents

- [Where to look first](#where-to-look-first)
- [Sign-in](#sign-in)
- [HTTPS and the address](#https-and-the-address)
- [Flux](#flux)
- [Pods](#pods)
- [Data](#data)
- [Related](#related)

## Where to look first

| Path | Look at |
| --- | --- |
| Any | The **Status** page (Admins): data in use, checks and warnings; `/health/ready` |
| Azure | `deploy.sh --show-endpoints`: the summary and **Needs attention**; Grafana's dashboards and alerts |
| Kubernetes | `kubectl get pods,jobs -n breaking-b` and `kubectl logs <pod> -n breaking-b`; on Azure, [reach the cluster](../runbooks/README.md#reaching-the-cluster) first |
| Docker Compose | `docker compose ps` and `docker compose logs <service>` |

Logs never contain uploaded claims or their contents (BULK-05); never share an uploaded file to report a problem.

## Sign-in

| Symptom | Cause and fix |
| --- | --- |
| "Need admin approval" at sign-in | Consent was not granted for the organization. An administrator grants it in the Entra admin center (the app registration, **API permissions**, **Grant admin consent**); people cannot consent themselves, since the application requires assignment. |
| Signed in, but refused | The person holds neither Admin nor User. Assign a role on the app registration's **Users and groups** page; group assignment needs Entra ID P1 or P2. |
| The Roles page lists nobody | [Let Breaking B list its role holders](azure.md#let-breaking-b-list-its-role-holders). |
| No Admin can sign in | See the [no Admin runbook](../runbooks/no-admin.md). |

## HTTPS and the address

| Symptom | Cause and fix |
| --- | --- |
| The hostname does not resolve | Add the address record that the summary names, or give `--dns-zone` to let the cluster publish it. |
| The browser reports a certificate error | Import a certificate for the hostname into the Key Vault as `breaking-b` ([ADR 0031](../adr/0031-gateway-certificate.md)); the gateway picks it up within minutes. |
| On Azure, the certificate and the address record are in place and nothing answers | [Reach the cluster](../runbooks/README.md#reaching-the-cluster), then `kubectl describe gateway breaking-b -n breaking-b` and `kubectl get secretproviderclass,secret,pods -n breaking-b`. Azure copies the certificate into the secret `kv-gw-cert-breaking-b-https` through a pod of that name; without the secret, HTTPS never starts, and that pod's events (`kubectl describe pod`) say why. `AADSTS700211` there means the service account `breaking-b-certificate` lacks its Workload ID label ([Microsoft's guide](https://learn.microsoft.com/troubleshoot/azure/azure-kubernetes/extensions/application-routing-gateway-api-dns-tls)). |
| The certificate is about to expire | See the [certificate runbook](../runbooks/certificate.md). |

## Flux

On Azure, Flux installs and upgrades the release. To see its state without cluster access:

```bash
az k8s-configuration flux show -g rg-breaking-b -c <cluster name> -t managedClusters -n breaking-b
```

`complianceState` is `Compliant` when the release is installed; otherwise `statuses` names the object that is not ready and why. With [Cluster Admin on the cluster](../runbooks/README.md#reaching-the-cluster), `kubectl get helmrelease,ocirepository -n flux-system` shows the same. A HelmRelease that failed three times is rolled back to the previous release, with the newer database schema kept ([upgrade](upgrade.md#going-back)).

## Pods

| Symptom | Cause and fix |
| --- | --- |
| `CrashLoopBackOff` | See the [crash loop runbook](../runbooks/crash-loop.md). |
| `ImagePullBackOff` | The release's image or digest is wrong, or the registry cannot be reached; check the HelmRelease's values. |
| `migrate` Job failed | Its log names the database script; the previous release keeps serving ([upgrade](upgrade.md#troubleshooting)). |
| Pods are refused by Pod Security | A value overrides a security setting; the namespace enforces the Restricted standard. |

## Data

| Symptom | Cause and fix |
| --- | --- |
| No prices for any date after deployment | The first data load is still running; watch the **Status** page. |
| A dataset is held | See the [release held runbook](../runbooks/release-held.md). |
| A release says its file could not be saved | The volume for downloaded files is full, or Breaking B may not write to it. Make room; the next check tries again. |
| Data is out of date | See the [data stale runbook](../runbooks/data-stale.md). |

## Related

- [Database access](database-access.md)
- [Deploy to Azure](azure.md)
- [Operations](../specification/operations.md)
- [Runbooks](../runbooks/README.md)
