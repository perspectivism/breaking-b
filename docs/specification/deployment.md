# Deployment design

The Kubernetes, Helm and Bicep design, and the delivery pipeline. Microsoft details come from [Phase A questions](phase-a-questions.md#platform); the choices are in the [architecture decision records](../adr/README.md) (ADRs), mainly [0014](../adr/0014-aks-hosting.md).

Abbreviations: application programming interface (API), artificial intelligence (AI), Azure Kubernetes Service (AKS), Centers for Medicare & Medicaid Services (CMS), command-line interface (CLI), continuous integration and delivery (CI/CD), Domain Name System (DNS), Hypertext Transfer Protocol Secure (HTTPS), Kubernetes Event-driven Autoscaling (KEDA), Model Context Protocol (MCP), Open Container Initiative (OCI), OpenID Connect (OIDC), OpenTelemetry Protocol (OTLP), role-based access control (RBAC), software bill of materials (SBOM).

## Contents

- [Azure overview](#azure-overview)
- [Bicep modules](#bicep-modules)
- [Identities](#identities)
- [Helm chart](#helm-chart)
- [Size presets](#size-presets)
- [Deployment paths](#deployment-paths)
- [Deploy and teardown scripts](#deploy-and-teardown-scripts)
- [Local stack](#local-stack)
- [CI/CD](#cicd)
- [Open decisions](#open-decisions)
- [Related](#related)

## Azure overview

```mermaid
flowchart TB
  people([People, API clients, agents]) -->|HTTPS| gw
  op([Operator]) -->|EP-12 deploy.sh| arm[Azure Resource Manager]
  op -->|EP-14 tunnel through the cluster| pg
  arm -. creates .-> rg
  ghcr[GitHub Container Registry] -->|signed chart| flux
  ghcr -->|images by digest| aks

  subgraph rg[Resource group]
    subgraph vnet[Virtual network]
      subgraph aks[AKS]
        gw[Gateway: /, /api, /mcp, /openapi; Grafana at its own name]
        api[api pods]
        wk[worker pods]
        ing[ingest jobs]
        mig[migration job]
        graf[Grafana]
        prom[Prometheus, not exposed]
        flux[Flux]
      end
      pg[(PostgreSQL flexible server, private)]
    end
    st[(Storage: CMS archive)]
    fd[Microsoft Foundry, optional]
  end
  entra[Entra ID]
  cms[CMS and contractor sites]

  gw --> api
  gw --> graf
  api --> pg
  wk --> pg
  ing --> pg
  mig --> pg
  ing --> st
  api --> st
  api --> fd
  ing --> fd
  cms -->|EP-10 files| ing
  gh[Project releases on GitHub] -->|EP-15 mapping packs| ing
  graf --> prom
  api -->|alerts| prom
  api -->|OTLP metrics| prom
  wk -->|OTLP metrics| prom
  ing -->|OTLP metrics| prom
  api -. tokens .- entra
```

EP-01 to EP-08, EP-13 and EP-17 enter through the gateway. EP-11 pages are fetched by `api`. EP-09 is the `ingest` schedule itself. EP-16 is local only.

## Bicep modules

In `deploy/bicep/`, using Azure Verified Modules where they fit.

| Module | Creates | Key settings |
| --- | --- | --- |
| `network` | Virtual network, subnets, private DNS | Database subnet delegated |
| `cluster` | AKS, node pools with the cluster autoscaler, add-ons | Local accounts off; Entra with Azure roles; workload identity; KEDA; Gateway API; automatic upgrades to new Kubernetes versions and node images, in the update window; a node that is upgraded or removed waits for a worker's job; API server access limited; LocalDNS off in every pool, since the network policies allow name lookups only to cluster DNS |
| `database` | PostgreSQL flexible server | Password sign-in off; private access; backups; `vector`, `pg_trgm` and `btree_gist` allowed |
| `storage` | Storage account | Shared keys off; no public blobs |
| `foundry` | Foundry and model deployments | Key sign-in off; only when AI is on. Each deployment is named after its role and model, such as `explanations-<model>`, and the chart is given each name (AI-11) |
| `keyvault` | Key Vault for the gateway's certificate ([ADR 0031](../adr/0031-gateway-certificate.md)) | Azure roles only; soft delete 7 days, purge protection off so teardown can purge |
| `identity` | Managed identities, federated credentials, role assignments | Least privilege, below |
| `directory` | Entra application, roles, service principal, users' role assignments | Microsoft Graph extension; assignment required. Groups get their roles from `deploy.sh` afterwards ([ADR 0011](../adr/0011-sign-in.md#group-role-assignments)) |
| `grafana-directory` | Grafana's Entra application, its Viewer role, and that role for the person deploying | Assignment required; the pod's service account in place of a secret ([ADR 0087](../adr/0087-less-trust-on-azure.md)) |
| `gitops` | Flux extension and configuration | Applies `deploy/flux` from the release tag, with this deployment's values substituted; verifies the chart's signature |
| `budget`, `budget-subscription` | Budget alert, one or the other | Amount is a parameter. On the subscription, filtered to the deployment's and the cluster's node resource groups, when the deployer may create it there; otherwise on the deployment's group, without the nodes |

Every resource carries the tags `app` and `breaking-b-deployment`. The app registrations carry the deployment ID and the resource group's ID in their own tags, and the budget, which takes no tags, names the deployment ID in its notifications; `deploy.sh` refuses to change one with the same name that belongs to something else. Outputs record endpoints, identifiers and what the deployment owns, including whether it created the resource group. A `what-if` preview [does not support the Graph resources](https://learn.microsoft.com/graph/templates/bicep/limitations), so `deploy.sh` lists those itself.

## Identities

No passwords or keys.

| Identity | Can |
| --- | --- |
| `api` | Read prices; write settings, jobs and search data; read the archive; call Foundry models; read Graph role assignments |
| `worker` | Read prices and settings; write jobs |
| `ingest` | Read settings; write releases, prices and documents; write the archive; call the embedding model |
| `migrate` | Change the schema; create the other identities' database principals |
| `gateway` | Read the certificate from Key Vault |
| `scaler` (KEDA) | Read the waiting counts (`queue_reader`) |
| Grafana | Sign people in through its own application registration |
| GitHub, optional | Deploy from a protected environment, through OIDC |
| Cluster control plane | Network Contributor on the node subnet, which AKS needs in a virtual network it did not create; a user-assigned identity, so it holds the role before the cluster exists |

The person deploying gets Key Vault Certificates Officer on the vault and Azure Kubernetes Service RBAC Writer (RBAC: role-based access control) on the `breaking-b` namespace, for the certificate import and the [database tunnel](../deployment/database-access.md#azure). A service principal deploying, such as the GitHub workflow's identity, gets no namespace role: it opens no tunnel, and the role would let it run a pod as `migrate`, the database administrator. Writer also lets the person holding it run pods as any service account in that namespace, `migrate` included, so it amounts to full control of the database; it is for operators only, and `teardown.sh` removes it.

Graph needs `Application.Read.All`, [granted once](../deployment/azure.md#let-breaking-b-list-its-role-holders) by a Privileged Role Administrator; `deploy.sh` says when it is missing. Without it the roles screen says so and the no-Admin warning is unavailable; nothing else is affected.

## Helm chart

| Object | Notes |
| --- | --- |
| Deployments `api`, `worker` | Non-root, read-only file system, restricted Pod Security |
| CronJob `ingest`; `ScaledJob` for catalog loads and Admin decisions | Forbids concurrent runs; the dataset lock covers the rest |
| Job `migrate` | Before install and upgrade |
| Job `restore` | With `restore.prepare`, after a database restore ([runbook](../runbooks/restore.md)) |
| Archive | PersistentVolumeClaim, or the Blob container mounted with workload identity; kept on uninstall |
| Horizontal Pod Autoscaler | `api`: processor 70 percent, or requests per second |
| `ScaledObject` | `worker`: queued jobs, and running jobs with an expired lease; minimum zero |
| PodDisruptionBudget | `api`: one pod down at a time, so a single pod (Small) never blocks a node drain |
| NetworkPolicies | Deny by default; [allowed paths](#network-paths) |
| HTTPRoutes | `/`, `/api`, `/mcp`, `/openapi`, the MCP metadata address; Grafana's, at its own host name |
| Probes | Startup waits for the first snapshot or an empty database; readiness needs a snapshot once one exists; liveness is the process alone |
| Prometheus, kube-state-metrics, Grafana | Dashboards and alerts as files |

Azure-only parts (Gateway class, workload identity annotations) are values, off by default, so the chart also runs in `kind`. Rolling back the chart keeps the newer schema, which migrations keep usable by the previous version (DB-05).

### Network paths

Besides cluster DNS and Entra sign-in:

| From | To |
| --- | --- |
| Gateway | `api`, Grafana |
| `api` | PostgreSQL, storage, Foundry, Microsoft Graph, Prometheus (current alerts), registered webhooks, public HTTPS for publisher pages (EP-11), for Microsoft's price list (daily while AI is on) and for its own public address (hourly certificate check), which Cilium treats as a connection to the gateway's pods (port 443; with `networkPolicy.gatewayNamespace`, every pod and port in that namespace); optionally Azure Cost Management |
| `api`, `worker`, `ingest`, `migrate` | Prometheus's OTLP receiver (metrics) |
| `worker`, `migrate` | PostgreSQL |
| `ingest` | PostgreSQL, storage, Foundry, registered webhooks, public HTTPS for CMS, contractor and GitHub downloads |
| KEDA | PostgreSQL |
| Grafana | Prometheus |
| Prometheus | The Kubernetes API server (to discover nodes, and pods in the release's namespace), each node's kubelet (container metrics), kube-state-metrics |
| `db-connect.sh` tunnel | PostgreSQL |

A network policy cannot name public sites, so the application's own allowlist and address checks (ING-02, SEC-06) do; the policy blocks private ranges except the rows above. CMS is the Centers for Medicare & Medicaid Services.

## Size presets

Starting points until P3 measures them. The nodes are Azure's `Das` machines of the v6 generation, or of v5 or v7 with `--node-generation`. A subscription's quota is set for each generation: when it has too little for the one asked for, preflight names one that has room, and the quota to request.

|  | Small | Standard | Large |
| --- | --- | --- | --- |
| Control plane tier | Free | Standard | Standard |
| System nodes, for AKS's own pods | 2 to 3 of 4 vCPU, 16 GiB | Same | Same |
| App nodes to start with | 1 of 2 vCPU, 8 GiB | 2 of 4 vCPU, 16 GiB | 4 of 4 vCPU, 16 GiB |
| `api` pods | 1 to 3 | 2 to 6 | 3 to 12 |
| `worker` pods | 0 to 2 | 0 to 5 | 0 to 10 |
| PostgreSQL | B2s, 32 GiB | D2ds_v5, 64 GiB | D4ds_v5, 128 GiB |
| AI tokens a minute, per model deployment (default) | 30,000 | 60,000 | 100,000 |
| Zones | One | Open ([SCL-14](non-functional-requirements.md#design-values)) | Same |
| Estimated cost | [Costs](costs.md) |  |  |

AI (artificial intelligence) quotas stay within the [100,000 tokens a minute](phase-a-questions.md#artificial-intelligence) of a Tier 1 subscription; preflight checks the actual quota.

## Deployment paths

| Path | Uses | Document |
| --- | --- | --- |
| One command in your own terminal or Cloud Shell | `deploy.sh`, Bicep, Flux | [Deploy to Azure](../deployment/azure.md) |
| Azure Developer CLI (`azd`) | The same Bicep; hooks run `deploy.sh --parameters-only` before and `--after-deployment` after | [azd](../deployment/azd.md) |
| Helm into an existing cluster | The chart; your own PostgreSQL and identity | [Helm](../deployment/helm.md) |
| Docker Compose | Local evaluation | [Docker Compose](../deployment/docker-compose.md) |

## Deploy and teardown scripts

```mermaid
flowchart TD
  a[Read flags, environment, file, prompts, defaults] --> b[Preflight: tools, quota, models, names, permissions]
  b -->|fails| x[Explain the fix; nothing created]
  b --> c[Show plan and estimated cost]
  c -->|declined| y[Stop]
  c -->|confirmed or --yes| d[Deploy Bicep; Flux starts installing the chart]
  d --> h[Namespace role for the person deploying; certificate import]
  h --> f[Wait for Flux to report the release installed]
  f --> g[Print the summary; check certificate, DNS record and HTTPS; list what needs attention]
```

Teardown lists what the deployment owns, from tags and outputs; confirms; deletes it; removes the group only if it created it and nothing else is inside; removes directory objects; and checks again. `db-connect.sh` adds the caller's address to the cluster's allowed addresses, starts a short-lived relay pod with no service account token, forwards a local port to it, and signs in to PostgreSQL with the caller's Entra token; it removes the pod and the address when it ends. All three, with `ai-setup.sh`, share one bash library (`scripts/lib/common.sh`), tested against a fake `az` (`scripts/test-deploy.sh`). [Deploy flags](../reference/deploy-flags.md) is generated from their help.

## Local stack

`compose.yaml`: application, worker, ingestion, PostgreSQL with pgvector, Prometheus, Grafana and a one-time credential service. Ports bind to `127.0.0.1`. Sign-in is the development mode, which refuses to start in Production. Credentials are generated into volumes, never into the repository ([Docker Compose](../deployment/docker-compose.md#local-credentials)). The [host test](../deployment/helm.md#host-test) runs this stack and the chart in `kind` before each release.

## CI/CD

```mermaid
flowchart LR
  push[Push or pull request] --> guards[guards.yml: secrets, CPT, personal data]
  push --> docs[docs.yml: links, diagrams]
  push --> ci[ci.yml: build, test, lint, drift, browser, licenses]
  push -->|deploy scripts changed| mac[deploy-scripts-macos.yml]
  push --> acc[accuracy.yml: golden masters]
  push --> ql[codeql.yml]
  push --> host[Host test: Compose and kind]
  main[Push to main by the maintainer] --> rp[release-please opens a release pull request]
  rp -->|maintainer merges| tag[Tag and release]
  tag --> gate{Host test passed for this commit?}
  gate -->|yes| pub[Build, scan, SBOM, attest, publish images, chart, scripts, mapping pack]
  gate -->|no| stop[Stop]
  pub -. optional, manual .-> dep[Deploy workflow through OIDC]
```

| Workflow | Permissions beyond read | Trigger |
| --- | --- | --- |
| `ci.yml`, `accuracy.yml`, host test | None | Push, pull request |
| `codeql.yml`, `scorecard.yml` | Write security events; Scorecard adds an identity token to publish | Push; weekly |
| `release.yml` | Write contents, packages, pull requests, attestations; identity token | Push to `main`; manual rerun by tag |
| `deploy.yml` | Identity token, protected environment | Manual |

CPT there means Current Procedural Terminology. Actions are pinned to commits. Publishing is idempotent, and only the maintainer's push and merge start it.

## Open decisions

| Decision | When |
| --- | --- |
| Zone redundancy ([ADR 0019](../adr/0019-zone-redundancy.md)); built as a parameter, off by default | Maintainer's availability target |

The certificate issuer is settled by [ADR 0031](../adr/0031-gateway-certificate.md), and database sign-in by [ADR 0032](../adr/0032-database-sign-in.md).

## Related

- [Architecture](architecture.md)
- [Costs](costs.md)
- [Operations](operations.md)
