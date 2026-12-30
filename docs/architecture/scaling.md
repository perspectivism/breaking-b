# Scaling

How Breaking B grows with load, what each size preset provides, what has been measured, and the known limits (SCL-01 to SCL-14).

Abbreviations: application programming interface (API), architecture decision record (ADR), artificial intelligence (AI), central processing unit (CPU), Kubernetes Event-driven Autoscaling (KEDA), Model Context Protocol (MCP), Representational State Transfer (REST).

## Contents

- [Scaling paths](#scaling-paths)
- [Size presets](#size-presets)
- [Rate limits across replicas](#rate-limits-across-replicas)
- [Load test results](#load-test-results)
- [Known limits](#known-limits)
- [Related](#related)

## Scaling paths

```mermaid
flowchart LR
  req[Requests: web app, REST API, MCP] --> hpa{api pods}
  hpa -->|CPU 70 percent, or requests a second with KEDA| api[api: 1 to 12 pods by preset]
  jobs[Queued bulk jobs and expired leases] --> keda{KEDA}
  keda -->|from zero| worker[worker: 0 to 10 pods by preset]
  api --> nodes{Cluster autoscaler}
  worker --> nodes
  nodes --> pool[User node pool grows and shrinks; a system pool of two to three nodes always runs]
  api --> pg[(PostgreSQL: scales up, not out)]
  worker --> pg
  ingest[ingest: one writer per dataset] --> pg
  api -->|AI features| foundry[Foundry: tokens a minute per deployment]
```

- **API (SCL-01, SCL-05).** Pricing runs from the datasets held in each pod's memory ([ADR 0008](../adr/0008-pricing-from-memory.md), an architecture decision record), so it is bound by the processor and more pods add capacity. Without KEDA a Horizontal Pod Autoscaler follows CPU; with it, a ScaledObject also follows requests a second.
- **Workers (SCL-02).** KEDA counts queued jobs and reconciliations, and running ones whose lease has expired, and scales `worker` from zero.
- **Nodes (SCL-03).** The Azure Kubernetes Service (AKS) cluster autoscaler ([ADR 0014](../adr/0014-aks-hosting.md)); node auto-provisioning is not used, because such a cluster cannot be stopped.
- **Database (SCL-04).** Scales up to a larger server; read replicas only if measurements show the need. Each preset's connections stay within a [budget](../specification/database.md#connections) (SCL-12), checked by `make lint` against the chart.
- **AI (SCL-13).** Each model deployment has a tokens-a-minute quota; when Foundry throttles, AI answers "AI is busy, try again shortly", and pricing and search go on. Preparing search by meaning waits and continues ([ADR 0079](../adr/0079-search-by-meaning-prepares-itself.md)); its deployment has a higher quota of its own.

## Size presets

Starting points until Phase P measures them on Azure (SCL-07). Estimated costs are in [Costs](../specification/costs.md); measured throughput and cost per preset come from P3.

|  | Small | Standard | Large |
| --- | --- | --- | --- |
| System nodes, for AKS's own pods | 2 to 3 of 4 vCPU, 16 GiB | Same | Same |
| App nodes to start with | 1 of 2 vCPU, 8 GiB | 2 of 4 vCPU, 16 GiB | 4 of 4 vCPU, 16 GiB |
| `api` pods | 1 to 3 | 2 to 6 | 3 to 12 |
| `worker` pods | 0 to 2 | 0 to 5 | 0 to 10 |
| PostgreSQL | B2s | D2ds_v5 | D4ds_v5 |
| Database connections at most, of the server's limit | 82 of 414 | 142 of 844 | 257 of 1,703 |
| Estimated monthly cost | [Costs](../specification/costs.md) |  |  |
| Measured throughput | Phase P (P3) | Phase P (P3) | Phase P (P3) |

vCPU is a virtual central processing unit; GiB is a gibibyte.

## Rate limits across replicas

Per-identity limits (API-03, BULK-03) are counted in one PostgreSQL row per identity, limit kind and minute, increased atomically by every pod, so the limit holds across replicas exactly within a window; a caller can spend two windows' allowance around a minute boundary ([ADR 0008](../adr/0008-pricing-from-memory.md)). The AKS application routing gateway has no rate limiting of its own.

Two tests check this, with a tolerance of zero inside one window (SCL-11):

- `scripts/test-rate-limit.sh`, in `make test`: a disposable database and two API processes; 15 requests from one identity over both, all accepted; a third process starts (scale-out); 40 more over all three, of which exactly 15 are accepted and 25 refused with `429`, each process answering some.
- The [host test](../deployment/helm.md#host-test): the same in `kind` with api pods, scaling from two to three, at the default limit of 120 a minute.

## Load test results

The [reference workload](../specification/testing.md#load-tests) (SCL-10), run with `scripts/load-test.sh` ([development](../development.md#load-test)). These are results for one machine, not for Azure or for any size preset; AKS results come from Phase P (P3).

|  |  |
| --- | --- |
| Date | 2026-12-11 |
| Code | Commit `9b52989` with the B12 changes, before they were committed |
| Seed | 20261211 |
| Machine | One developer workstation, in the dev container |
| Running together | One API process (Release build, development sign-in), one worker, PostgreSQL and k6 |
| Data | Public Centers for Medicare & Medicaid Services (CMS) releases in use: ambulance calendar year (CY) 2026 and CY 2027; DMEPOS (durable medical equipment, prosthetics, orthotics and supplies) DME26-A to D; Healthcare Common Procedure Coding System (HCPCS) January 2026 to January 2027; Part B drug payment limits January to October 2026; ZIP code to locality (bundle 19). Downloaded and loaded in 233 s |

Measured phase, 10 minutes, 25 users. The server's own time, from its `Server-Timing` header:

| Request | Target, 95th percentile | 95th percentile | Median | Requests |
| --- | --- | --- | --- | --- |
| One-line pricing | under 200 ms | 6.2 ms | 3.1 ms | 1,830 |
| Ten-line pricing | recorded, not judged | 9.0 ms | 4.3 ms | 466 |
| Search | under 300 ms | 126.5 ms | 35.7 ms | 704 |

No answer differed from what its request expected. Across all 3,000 requests, k6's own timing had a 95th percentile of 80.5 ms.

**Bulk.** The 10,000-line job finished 29 s after it was queued, against a target of 5 minutes, with the worker started after queuing and k6 still running. Run again afterwards with the worker held to one processor, it took 24 s from start to finish: about 416 lines a second for one worker processor, with PostgreSQL not held. That the single processor was not slower fits bulk work being bound by database writes ([Known limits](#known-limits)).

**Search before its indexes.** The first run on the same machine, from an earlier working copy whose result was not kept, failed the search target: each search read and stemmed every code of the release. Migration `0024_code_search.sql` added the indexes described in [Queries and indexes](database.md#queries-and-indexes).

## Known limits

- **AI features** are bounded by each Foundry deployment's tokens-a-minute quota; preflight checks the quota for the chosen models (SCL-08, SCL-13).
- **Ingestion** is a single writer per dataset, guarded by a lock; loads of different datasets may run side by side.
- **Bulk throughput** is bounded by database writes: every priced line is written to the job's results.
- **One region, one database server.** There is no multi-region deployment; zone redundancy is [proposed](../adr/0019-zone-redundancy.md), off by default.
- **Rate limits** use fixed one-minute windows, so a caller can send up to twice the limit across a window boundary.

## Related

- [ADR 0008: Pricing from memory, with shared rate limits in PostgreSQL](../adr/0008-pricing-from-memory.md)
- [Costs](../specification/costs.md)
- [Deployment design](../specification/deployment.md)
- [Design values](../specification/non-functional-requirements.md#design-values)
- [Testing](../specification/testing.md#load-tests)
