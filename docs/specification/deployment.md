# Deployment design

The Kubernetes, Helm and Bicep design, and the delivery pipeline. Microsoft details come from [Phase A questions](phase-a-questions.md#platform); the choices are in the [architecture decision records](../adr/README.md) (ADRs), mainly [0014](../adr/0014-aks-hosting.md).

Abbreviations: Azure Kubernetes Service (AKS), command-line interface (CLI), continuous integration and delivery (CI/CD), Domain Name System (DNS), Kubernetes Event-driven Autoscaling (KEDA), Model Context Protocol (MCP), Open Container Initiative (OCI), OpenID Connect (OIDC), OpenTelemetry Protocol (OTLP), software bill of materials (SBOM).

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
        gw[Gateway: /, /api, /mcp, /openapi, /grafana]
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
| `cluster` | AKS, node pools with the cluster autoscaler, add-ons | Local accounts off; Entra with Azure roles; workload identity; KEDA; Gateway API; automatic upgrades; API server access limited |
| `database` | PostgreSQL flexible server | Password sign-in off; private access; backups; `vector`, `pg_trgm` and `btree_gist` allowed |
| `storage` | Storage account | Shared keys off; no public blobs |
| `foundry` | Foundry and model deployments | Key sign-in off; only when AI is on |
| `identity` | Managed identities, federated credentials, role assignments | Least privilege, below |
| `directory` | Entra application, roles, service principal, assignments | Microsoft Graph extension; assignment required |
| `gitops` | Flux extension and configuration | Verifies the chart's signature |
| `budget` | Budget alert | Amount is a parameter |

Every resource carries the tags `app` and `breaking-b-deployment`. Outputs record endpoints, identifiers and what the deployment owns, including whether it created the resource group. A `what-if` preview [does not support the Graph resources](https://learn.microsoft.com/graph/templates/bicep/limitations), so `deploy.sh` lists those itself.

## Identities

No passwords or keys.

| Identity | Can |
| --- | --- |
| `api` | Read prices; write settings, jobs and search data; read the archive; call Foundry models; read Graph role assignments |
| `worker` | Read prices and settings; write jobs |
| `ingest` | Read settings; write releases, prices and documents; write the archive; call the embedding model |
| `migrate` | Change the schema |
| Grafana | Sign people in through the application registration |
| KEDA | Read the counts of jobs, catalog loads and Admin decisions waiting |
| GitHub, optional | Deploy from a protected environment, through OIDC |

Graph needs `Application.Read.All`, granted once by a tenant administrator. Without it the roles screen says so and the no-Admin warning is unavailable; nothing else is affected.

## Helm chart

| Object | Notes |
| --- | --- |
| Deployments `api`, `worker` | Non-root, read-only file system, restricted Pod Security |
| CronJob `ingest`; `ScaledJob` for catalog loads and Admin decisions | Forbids concurrent runs; the dataset lock covers the rest |
| Job `migrate` | Before install and upgrade |
| Horizontal Pod Autoscaler | `api`: processor 70 percent, or requests per second |
| `ScaledObject` | `worker`: queued jobs, and running jobs with an expired lease; minimum zero |
| PodDisruptionBudget | `api`: at least one |
| NetworkPolicies | Deny by default; [allowed paths](#network-paths) |
| HTTPRoutes | `/`, `/api`, `/mcp`, `/openapi`, `/grafana`, the MCP metadata address |
| Probes | Startup waits for the first snapshot or an empty database; readiness needs a snapshot once one exists; liveness is the process alone |
| Prometheus, Grafana | Dashboards and alerts as files |

Azure-only parts (Gateway class, workload identity annotations) are values, off by default, so the chart also runs in `kind`. Rolling back the chart keeps the newer schema, which migrations keep usable by the previous version (DB-05).

### Network paths

Besides cluster DNS and Entra sign-in:

| From | To |
| --- | --- |
| Gateway | `api`, Grafana |
| `api` | PostgreSQL, storage, Foundry, Microsoft Graph, Prometheus (current alerts), registered webhooks, public HTTPS for publisher pages (EP-11) and for its own public address (hourly certificate check); optionally Azure Cost Management |
| `api`, `worker`, `ingest`, `migrate` | Prometheus's OTLP receiver (metrics) |
| `worker`, `migrate` | PostgreSQL |
| `ingest` | PostgreSQL, storage, Foundry, registered webhooks, public HTTPS for CMS, contractor and GitHub downloads |
| KEDA | PostgreSQL |
| Grafana | Prometheus |
| Prometheus | The Kubernetes API server (to discover nodes and pods), each node's kubelet (container metrics), kube-state-metrics |
| `db-connect.sh` tunnel | PostgreSQL |

A network policy cannot name public sites, so the application's own allowlist and address checks (ING-02, SEC-06) do; the policy blocks private ranges except the rows above. CMS is the Centers for Medicare & Medicaid Services.

## Size presets

Starting points until P3 measures them.

|  | Small | Standard | Large |
| --- | --- | --- | --- |
| Control plane tier | Free | Standard | Standard |
| Nodes to start with | 2 of 2 vCPU, 8 GiB | 3 of 4 vCPU, 16 GiB | 5 of 4 vCPU, 16 GiB |
| `api` pods | 1 to 3 | 2 to 6 | 3 to 12 |
| `worker` pods | 0 to 2 | 0 to 5 | 0 to 10 |
| PostgreSQL | B2s, 32 GiB | D2ds_v5, 64 GiB | D4ds_v5, 128 GiB |
| AI tokens a minute, per text model (planned) | 30,000 | 60,000 | 100,000 |
| Zones | One | Open ([SCL-14](non-functional-requirements.md#design-values)) | Same |
| Estimated cost | [Costs](costs.md) |  |  |

AI (artificial intelligence) quotas stay within the [100,000 tokens a minute](phase-a-questions.md#artificial-intelligence) of a Tier 1 subscription; preflight checks the actual quota.

## Deployment paths

| Path | Uses | Document |
| --- | --- | --- |
| One command in Cloud Shell | `deploy.sh`, Bicep, Flux | `docs/deployment/azure.md` |
| Azure Developer CLI (`azd`) | The same Bicep, with hooks | `azd.md` |
| Helm into an existing cluster | The chart; your own PostgreSQL and identity | `helm.md` |
| Docker Compose | Local evaluation | `docker-compose.md` |

## Deploy and teardown scripts

```mermaid
flowchart TD
  a[Read flags, environment, file, prompts, defaults] --> b[Preflight: tools, quota, models, names, permissions]
  b -->|fails| x[Explain the fix; nothing created]
  b --> c[Show plan and estimated cost]
  c -->|declined| y[Stop]
  c -->|confirmed or --yes| d[Deploy Bicep]
  d --> e[Flux installs the chart]
  e --> f[Wait for HTTPS and health]
  f --> g[Print the summary]
```

Teardown lists what the deployment owns, from tags and outputs; confirms; deletes it; removes the group only if it created it and nothing else is inside; removes directory objects; and checks again. Both, with `ai-setup.sh`, share one bash library, tested against a fake `az`.

## Local stack

`compose.yaml`: application, worker, ingestion, PostgreSQL with pgvector, Prometheus, Grafana and a one-time credential service. Ports bind to `127.0.0.1`. Sign-in is the development mode, which refuses to start in Production. Credentials are generated into volumes, never into the repository.

## CI/CD

```mermaid
flowchart LR
  push[Push or pull request] --> guards[guards.yml: secrets, CPT, personal data]
  push --> docs[docs.yml: links, diagrams]
  push --> ci[ci.yml: build, test, lint, drift, browser, licenses]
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
| Certificate issuer and renewal, for the required custom domain ([ADR 0014](../adr/0014-aks-hosting.md)) | Before B12 |
| Zone redundancy ([ADR 0019](../adr/0019-zone-redundancy.md)) | Before B12, maintainer's availability target |

## Related

- [Architecture](architecture.md)
- [Costs](costs.md)
- [Operations](operations.md)
