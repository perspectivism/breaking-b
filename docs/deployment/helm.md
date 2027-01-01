# Helm into an existing cluster

Installing Breaking B's Helm chart into a Kubernetes cluster you already run, with your own PostgreSQL and identities (K8S-01, K8S-02). `deploy.sh` uses the same chart through Flux; this page is for installing it yourself, and describes the host test that checks the chart before each release.

Abbreviations: artificial intelligence (AI).

## Contents

- [What the chart installs](#what-the-chart-installs)
- [Prerequisites](#prerequisites)
- [Steps](#steps)
- [Values](#values)
- [What you get](#what-you-get)
- [Remove it](#remove-it)
- [Host test](#host-test)
- [Troubleshooting](#troubleshooting)
- [Related](#related)

## What the chart installs

| Part | Kind |
| --- | --- |
| `api`: web app, Representational State Transfer (REST) application programming interface (API) and Model Context Protocol (MCP) server | Deployment, Service, PodDisruptionBudget; a HorizontalPodAutoscaler on central processing unit (CPU) use, or a KEDA (Kubernetes Event-driven Autoscaling) ScaledObject on requests |
| `worker`: bulk jobs | Deployment; with KEDA, scaled from zero on waiting jobs |
| `ingest`: data checks, data requests and, with Foundry, search by meaning | CronJobs; with KEDA, a ScaledJob each for data requests and search by meaning |
| `migrate`: schema and logins | Job, a Helm hook before every install and upgrade |
| `restore`: preparation after a database restore | Job before an upgrade, only with `restore.prepare` ([restore runbook](../runbooks/restore.md)) |
| Archive of downloaded files | PersistentVolumeClaim, or an Azure Blob container |
| Prometheus, kube-state-metrics, Grafana with Breaking B's dashboards | Deployments with their storage and access rules |
| Gateway API routes (`/`, `/api`, `/mcp`, `/openapi`, the MCP metadata address; Grafana at a host name of its own, `grafana.hostname`) | Gateway and HTTPRoutes, with `gateway.enabled` |
| A network policy per part | NetworkPolicies: each pod may make and take only the connections in the [deployment design](../specification/deployment.md#network-paths); the `migrate` and `restore` policies are hooks, so they exist before those Jobs run |

Every pod meets the Restricted Pod Security Standard: no root, no privilege escalation, all capabilities dropped, the runtime's default seccomp profile and a read-only root file system.

## Prerequisites

- Kubernetes 1.30 or later, Helm 3.8 or later (for Open Container Initiative (OCI) charts), and a StorageClass for the archive and Prometheus.
- A namespace that enforces Restricted Pod Security.
- **PostgreSQL 18 with pgvector**, reachable from the cluster. In Production the chart signs in to it only with Microsoft Entra ID tokens through workload identity, so the server must be Azure Database for PostgreSQL flexible server with Entra authentication, and the cluster must have a public OpenID Connect (OIDC) issuer for workload identity federation. Password files are refused in Production (LOC-03) and are for test clusters only.
- **Microsoft Entra ID**: an app registration for sign-in with the Admin, User and client app roles, and a managed identity or app registration per unit (api, worker, ingest, migrate) with a federated credential for its service account; and, unless `grafana.enabled` is false, an app registration for Grafana ([Grafana](#grafana)). The [Bicep templates](../../deploy/bicep/) create all of this; read `modules/directory.bicep` and `modules/identity.bicep` to do it by hand.
- Optional: KEDA, a Gateway API implementation, and a Microsoft Foundry resource for AI features.

## Steps

1. Write a values file with at least your address, sign-in, database, identities and [Grafana's address](#grafana):

   ```yaml
   publicUrl: https://breaking-b.example.com
   signIn:
     tenantId: 00000000-0000-0000-0000-000000000000
     clientId: 00000000-0000-0000-0000-000000000000
   database:
     host: my-server.postgres.database.azure.com
     logins:
       migrate: { name: breakingb-migrate }
       api:
         { name: breakingb-api, objectId: 00000000-0000-0000-0000-000000000000 }
       worker:
         {
           name: breakingb-worker,
           objectId: 00000000-0000-0000-0000-000000000000,
         }
       ingest:
         {
           name: breakingb-ingest,
           objectId: 00000000-0000-0000-0000-000000000000,
         }
   workloadIdentity:
     enabled: true
     clientIds:
       api: 00000000-0000-0000-0000-000000000000
       worker: 00000000-0000-0000-0000-000000000000
       ingest: 00000000-0000-0000-0000-000000000000
       migrate: 00000000-0000-0000-0000-000000000000
   grafana:
     # Grafana's own address and app registration; or enabled: false to leave it out.
     hostname: breaking-b-grafana.example.com
     clientId: 00000000-0000-0000-0000-000000000000
   networkPolicy:
     databaseCidrs: [10.1.0.0/24]
     # With an ingress controller of your own (gateway.enabled false):
     # its namespace, the only one that may reach api and Grafana. api
     # may reach every pod and port in it, so give the controller its own.
     gatewayNamespace: ingress-nginx
   ```

2. Install, with a size preset from the chart:

   ```bash
   helm install breaking-b oci://ghcr.io/perspectivism/charts/breaking-b --version <version> \
     -n breaking-b -f values-small.yaml -f my-values.yaml --wait --timeout 30m
   ```

   To use a preset, take `values-small.yaml`, `values-standard.yaml` or `values-large.yaml` from the chart (`helm pull --untar`), and pass the same preset to every later `helm upgrade`: without it, an upgrade falls back to the chart's defaults. The chart refuses at render time a combination it cannot run safely, such as development sign-in in Production.

   The network policies let traffic reach `api` and Grafana only from the Gateway's namespace, or from `networkPolicy.gatewayNamespace`; with `gateway.enabled: false` and no `gatewayNamespace`, nothing reaches them. With `networkPolicy.gatewayNamespace`, `api` may also connect to every pod in that namespace on any port, to check the certificate at its own public address: give the ingress controller a namespace of its own. The archive claim is `ReadWriteOnce`, so `api` and `ingest` share one node; on several nodes, set `archive.storageClass` to a class that offers `ReadWriteMany` and `archive.accessMode: ReadWriteMany`.

3. Finish [first-run setup](first-run.md).

## Values

`values.yaml` in the chart documents every value; `values.schema.json` checks types, enumerations, identifiers and address ranges. The groups:

| Values | What they set |
| --- | --- |
| `image` | Repository, tag, or a digest to deploy by digest |
| `environment`, `publicUrl`, `sourceUrl` | Production or Development; the public address; the source link for a modified build ([README](README.md#license-obligations-for-operators)) |
| `signIn` | Entra tenant and client, or Development sign-in outside Production |
| `database` | Server, Transport Layer Security (TLS) mode, authentication, each unit's login, readers, connection pools |
| `workloadIdentity` | Each unit's identity |
| `foundry` | Endpoint, model deployments and first-install usage limits for AI features |
| `api`, `worker`, `ingest`, `migrate` | Replicas, autoscaling, schedules and resources; `ingest.suspend` stops every ingest schedule |
| `keda`, `archive`, `gateway` | Autoscaling, the archive's storage and access mode, and the Gateway API listener with its certificate |
| `networkPolicy` | Where the database, Domain Name System (DNS), API server, kubelets and an ingress controller of your own are |
| `prometheus`, `kubeStateMetrics`, `grafana` | Monitoring; Grafana's sign-in through Entra, with its host name and client ID ([below](#grafana)) |

The size presets keep each preset's database connections within the budget in the [database design](../specification/database.md#connections) (SCL-12); `make lint` checks them.

## What you get

The addresses under `publicUrl` that [Deploy to Azure](azure.md#what-you-get) lists, once your gateway or ingress sends them to the `breaking-b-api` Service, and Grafana's host name to `breaking-b-grafana`.

### Grafana

With `grafana.signIn: Entra`, the default whatever `signIn.mode` is, Grafana needs an address and an Entra app registration of its own, apart from Breaking B's ([ADR 0087](../adr/0087-less-trust-on-azure.md)). Set `grafana.hostname` and `grafana.clientId`. The registration needs:

- the redirect address `https://<grafana.hostname>/login/azuread`, of the **Web** kind;
- one app role for users with the value `Viewer`, given to the people who may look;
- a federated credential for the service account `<release name>-grafana` in the release's namespace, in place of a client secret;
- **Assignment required** on its enterprise application, and consent to `openid`, `profile` and `email`.

The gateway's certificate must be for this name too. `grafana.enabled: false` leaves it out.

## Remove it

```bash
helm uninstall breaking-b -n breaking-b
```

The archive's storage is kept (`helm.sh/resource-policy: keep`), so a reinstall finds the downloaded files; delete it with `kubectl delete pvc -n breaking-b -l app.kubernetes.io/instance=breaking-b` when you no longer need it. The database is yours and stays.

## Host test

`scripts/dev/host-test.sh` checks the Compose stack and the chart together on a machine with Docker, before each release and in continuous integration (CI) (K8S-03). It changes nothing of yours: it works from a temporary `git worktree` of the commit under test, under its own Compose project name with throwaway volumes and no published ports, and in a `kind` cluster with a temporary kubeconfig, passed to `kind`, `helm` and `kubectl` explicitly. The project, cluster and image names carry the commit and a random suffix, so two runs never share one. Everything it creates is removed afterwards, also after a failure, and only what it created; a removal that fails fails the run.

Before it starts, it lists the host-run files (the dev container configuration, Dockerfiles, Compose files, `scripts/dev/` and the scripts it runs on the host) changed since the commit of the last run in `.tmp/host-test-result.json`, or all of them the first time, and in a terminal asks whether you reviewed them.

```bash
scripts/dev/host-test.sh                      # HEAD, first-release path
scripts/dev/host-test.sh --previous 1.0.0     # also upgrade from 1.0.0 and roll back
```

In CI, once a release exists, it runs with `--previous` set to the newest release in the commit's history (`scripts/build/previous-release.sh`), and the release workflow publishes only if that run passed.

It needs Docker with Compose 2.24 or later, and `kind`, `kubectl`, `helm` and `yq` at the versions `scripts/dev/install-host-tools.sh` pins, plus jq and git.

**Steps.**

1. Render everything it will apply: the effective Compose configuration (never printed; it must publish no ports; the Compose files' `env_file` paths are checked first, since rendering reads those files), the `kind` configuration, its own manifests, the packaged chart for install and for upgrade, and with `--previous` the previous release's chart, pulled once and installed from that same file. `scripts/guards/check-host-config.sh` must pass on all of them.
2. Compose: build the image from the worktree, tagged `host-test-<commit>-<suffix>`, start the stack, and run the smoke client as a container on the project's network. The image must report a local build: no commit in its build metadata or labels (LIC-07).
3. Image: rebuild it from an exported snapshot of the commit with `scripts/build/image.sh`; its build metadata and its revision label must name the commit, with the license and version labels set (LIC-07, K8S-04).
4. `kind`: create the cluster, load that image, create a namespace that enforces Restricted Pod Security (hook pods included), start a disposable PostgreSQL, install the packaged chart (its hook runs the migrations), run the smoke test, and check that `GET /api/about` names the commit.
5. Rate limit across pods (SCL-11): within one minute, 60 requests from one identity over two api pods, all accepted; the api scales to three; 130 more over the three, of which exactly 60 are accepted. Every pod adds to one counter in PostgreSQL, so the tolerance is zero. A run that does not fit inside one minute is repeated, at most three times.
6. With `--previous`: install that release first, upgrade to the candidate, wait until the old api pods are gone when that release stops them without a pause (0.1.0 does; [Upgrade](upgrade.md)), smoke test, roll back with the migrated database kept, and smoke test again, which shows the previous release works on the newer schema (DB-05).

It writes `.tmp/host-test-result.json`: the commit, tool versions, and pass or fail with timings for each step. When a step fails, it first prints what that step left behind: the Compose containers with their last log lines, or the pods, jobs, recent events and logs in the test namespace; then it cleans up. All of this is also in `.tmp/host-test.log`, until the next run.

**Synthetic configuration.** No Centers for Medicare & Medicaid Services (CMS) data: in Compose the `ingest` service is not started, and in `kind` every ingest schedule is suspended (`ingest.suspend`). Development sign-in, password files generated for the run, AI off, and first-run setup with Current Procedural Terminology (CPT) content set to None. The smoke test (`scripts/dev/smoke.sh`) checks readiness, the OpenAPI document, the dataset list, a pricing request for a Healthcare Common Procedure Coding System (HCPCS) Level II code (answered `422` with every amount empty and the reason `still_loading`, or `no_data_for_date` from release 0.1.0, since nothing is loaded), and a request of the wrong shape (`400`). The files are in `scripts/dev/host-test/`.

The same rate-limit check runs without Docker in `make test`, with processes in place of pods: `scripts/test-rate-limit.sh` (TST-09).

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| A pod is refused with a Pod Security message | A value was overridden in a way the Restricted standard forbids; remove the override. |
| `migrate` cannot sign in | The login names or object IDs do not match the identities, or the server lacks Entra authentication. |
| `api` is not ready | It waits for the database; see its log and the `migrate` Job's. |
| The chart refuses to render | The message names the value; [Values](#values) and the chart's `values.yaml` explain it. |

## Related

- [Deploy to Azure](azure.md)
- [Deployment design](../specification/deployment.md)
- [Scaling](../architecture/scaling.md)
- [Testing](../specification/testing.md)
- [Upgrade](upgrade.md)
