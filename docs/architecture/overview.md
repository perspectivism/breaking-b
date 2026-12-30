# Architecture overview

Breaking B is a modular monolith: one solution, one container image, several modules with enforced boundaries. This page covers what is built; the [architecture specification](../specification/architecture.md) has the full design, including every entry point.

Abbreviations: application programming interface (API), artificial intelligence (AI), Centers for Medicare & Medicaid Services (CMS), command-line interface (CLI).

## Modules

Each module is a project, `src/BreakingB.<Module>`; the Angular web app is `src/web`. The [module table](../specification/architecture.md#modules) says what each owns, and the [dependency rules](../specification/architecture.md#dependency-rules) which may reference which.

`tests/BreakingB.Architecture.Tests` fails the build's tests when:

- a project references a module the rules do not allow, directly or through a type
- a project has no rule
- the engine references a package or anything but the .NET base libraries

To change a boundary, change the rules in the specification and in that test project together.

## Runtime units

One image holds two programs, `BreakingB.Api` and `BreakingB.Worker`; each unit starts one of them with its own command ([ARC-02 units](../specification/architecture.md#runtime-units), [worker commands](../data-pipeline.md#commands)).

| Unit | Started as | Kubernetes kind | Local (Compose) |
| --- | --- | --- | --- |
| `api` | `BreakingB.Api` | Deployment | `app` service |
| `worker` | `jobs run` | Deployment, scaled from zero by Kubernetes Event-driven Autoscaling (KEDA) | `jobs` service |
| `ingest` | `ingest` | CronJob on the update schedule; a KEDA `ScaledJob` for catalog loads and Admin decisions, and one for search by meaning | `ingest` service, running `ingest watch` |
| `migrate` | `migrate`; then `ai limits`, when the chart sets first-install AI limits | Helm hook Job before each install and upgrade | `migrate` service, once before the others |
| `restore` | `restore prepare` | Job, only after a database restore (`restore.prepare`) | not used |
| `db-tunnel` | `db tunnel` | Pod that `db-connect.sh` starts and removes | not used |

The web app is Angular, built into `api` and served from it. The API serves pricing, search, the data catalog, bulk jobs, administration and AI features over Representational State Transfer (REST) at `/api/v1` and over the Model Context Protocol (MCP) at `/mcp`; both call the same services ([REST API](../api.md), [MCP server](../mcp.md)).

```mermaid
flowchart LR
  web([Web app, EP-01 to EP-06, EP-17]) --> rest["/api/v1"]
  client([REST client, EP-07]) --> rest
  agent([Agent, EP-08]) --> mcp["/mcp"]
  rest --> services[Services in api]
  mcp --> services
  services --> snapshot[(Snapshot in memory)]
  services --> pg[(PostgreSQL)]
  refresh[Snapshot refresh] --> pg
  refresh --> snapshot
  services -->|queues jobs and loads| pg
  pg --> worker[worker]
  pg --> ingest[ingest]
  files([CMS files EP-10, mapping packs EP-15]) --> ingest
  op([Operator, EP-14]) --> tunnel[db-tunnel] --> pg
```

Every entry point (EP) in the [canonical list](../../specs/02-application/spec.md#3-canonical-entry-points) reaches one of these units:

| Entry points | Unit |
| --- | --- |
| EP-01 to EP-06, EP-17: web app | `api`; uploads become jobs that `worker` runs |
| EP-07 REST API, EP-08 MCP | `api` |
| EP-09 schedule and loads, EP-10 CMS files, EP-15 mapping packs | `ingest` ([data pipeline](../data-pipeline.md)) |
| EP-11 web lookup | `api`, which fetches the publisher pages itself ([AI features](../ai-features.md)) |
| EP-12 deployment scripts, Helm, Azure Developer CLI (azd) | the operator's machine; creates every unit ([deployment](../deployment/README.md)) |
| EP-13 Grafana | Grafana, beside the units ([dashboards](../specification/operations.md#dashboards)) |
| EP-14 `db-connect.sh` | `db-tunnel` ([database access](../deployment/database-access.md)) |
| EP-16 `ai-setup.sh` | the operator's machine; no unit |

EP-04 accepts 837P and 837I claims, and 835 remittance files attached to an 837 job for payment reconciliation ([bulk and EDI](../bulk-and-edi.md#payment-reconciliation)).

Pricing reads a snapshot of the current data held in memory; every 30 seconds a background task checks for a new bundle, which publishing or rolling back a release adds, and swaps it in whole, so a request never sees half a change. At a start, releases are read four at a time so the first answer comes sooner, and requests for prices meanwhile get `503` with `reason: starting`; later ones are read one at a time, beside the snapshot in use, to keep memory down. Search, the catalog, loads, rate limits and idempotency keys read the database, which every instance shares. Readiness (`/health/ready`) waits for the first snapshot, or for a database with nothing published yet, so data can be loaded; liveness (`/health/live`) is the process alone.

## Keeping it simple

An abstraction, package or service is added when a requirement needs it, not before (ARC-03): there is no message broker, cache server, search engine, service mesh or second service, and PostgreSQL holds the queues, rate-limit counters and search indexes. In particular, no interface exists only so a test can replace it. Reasons for the larger choices are in the [architecture decision records (ADRs)](../adr/README.md).

## Related

- [Architecture specification](../specification/architecture.md)
- [Data pipeline](../data-pipeline.md)
- [Database](database.md)
- [ADR 0005: modular monolith in one image](../adr/0005-modular-monolith.md)
- [Development](../development.md)
