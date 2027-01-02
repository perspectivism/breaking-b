# Architecture

Breaking B's context, runtime units, modules and repository layout. Technology choices are in the [architecture decision records](../adr/README.md) (ADRs).

Abbreviations: application programming interface (API), artificial intelligence (AI), Azure Kubernetes Service (AKS), Centers for Medicare & Medicaid Services (CMS), comma-separated values (CSV), electronic data interchange (EDI), Model Context Protocol (MCP), Representational State Transfer (REST), Structured Query Language (SQL).

## Contents

- [System context](#system-context)
- [Runtime units](#runtime-units)
- [A pricing request](#a-pricing-request)
- [Modules](#modules)
- [Dependency rules](#dependency-rules)
- [Repository layout](#repository-layout)
- [Related](#related)

## System context

All 17 [canonical entry points](../../specs/02-application/spec.md#3-canonical-entry-points) appear as `EP-nn`.

```mermaid
flowchart LR
  user([User]):::person
  admin([Admin]):::person
  op([Operator]):::person
  client([API or Batch client]):::person
  agent([AI agent]):::person

  subgraph bb[Breaking B]
    web[Web app]
    api[REST API]
    mcp[MCP server]
    ing[Ingestion]
    worker[Bulk workers]
    graf[Grafana]
    db[(PostgreSQL)]
    blob[(Archive of CMS files)]
  end

  cms[CMS and contractor sites]
  gh[Project releases]
  foundry[Microsoft Foundry]
  pub[Publisher pages]
  entra[Microsoft Entra ID]
  azure[Azure]

  user -->|EP-01 search, EP-02 worksheet, EP-03 CSV, EP-04 EDI, EP-05 ask, EP-17 catalog| web
  admin -->|EP-06 admin| web
  admin -->|EP-13| graf
  client -->|EP-07| api
  user -->|EP-07| api
  agent -->|EP-08| mcp
  op -->|EP-12 scripts, Helm, azd| azure
  op -->|EP-14 db-connect.sh, read-only| db
  op -->|EP-16 ai-setup.sh| foundry
  azure -. hosts .-> bb

  web --> api
  api --> db
  mcp --> db
  worker --> db
  ing -->|EP-09 schedule and loads| db
  ing --> blob
  cms -->|EP-10 files| ing
  gh -->|EP-15 mapping packs| ing
  api <-->|explanations, embeddings, proposals| foundry
  foundry -->|EP-11 search results| api
  pub -->|EP-11 pages fetched to verify| api
  entra -. sign-in .- web
  entra -. tokens .- api
  entra -. tokens .- mcp

  classDef person fill:none,stroke-dasharray:3 3
```

Uploaded claims (EP-03, EP-04) never reach Foundry or the archive.

## Runtime units

One container image, started with different commands (ARC-02):

| Unit | Kubernetes kind | Does | Scales |
| --- | --- | --- | --- |
| `api` | Deployment | Serves the web app, REST and MCP; prices in memory | On processor use and request rate |
| `worker` | Deployment | Runs bulk and reconciliation jobs | From zero, on queued jobs and expired leases |
| `ingest` | CronJob; Jobs for catalog loads and reprocessing | Discovers, loads and publishes releases | One writer per dataset |
| `migrate` | Job before each rollout | Applies database migrations | One at a time |

MCP runs inside `api` ([ADR 0005](../adr/0005-modular-monolith.md)). Catalog loads are queued in PostgreSQL, as are Admin decisions about data, and a Kubernetes Event-driven Autoscaling (KEDA) `ScaledJob` starts an `ingest` Job for either, as another does when search by meaning is due ([ADR 0079](../adr/0079-search-by-meaning-prepares-itself.md)), so `api` needs no permission to create Jobs.

## A pricing request

```mermaid
sequenceDiagram
  participant C as Web, REST or MCP
  participant A as Api or Mcp module
  participant P as Pricing
  participant S as Snapshot in memory
  participant E as Engine
  C->>A: Lines, date, location
  A->>A: Sign-in, rate limit, validation
  A->>P: Price
  P->>S: Current bundle, or a bundle for a cutoff
  P->>E: Request and immutable snapshot
  E->>E: Applicable systems, inputs, rules, totals
  E-->>P: Result and trace
  P-->>A: Amounts, facts, attention, references, trace, checks
  A-->>C: Result, or problem details with next steps
```

A bulk job (EP-03, EP-04) follows the same path from `Pricing` on, called by a worker for each claim. Asking about a price (EP-05) is in [Artificial intelligence](ai.md#asking-about-a-price).

Pricing from the active bundle reads no prices from the database (ENG-08). [ADR 0008](../adr/0008-pricing-from-memory.md) allows five exceptions: one ZIP code's location before the first bundle is in memory; the shared rate-limit counter, checked before pricing (SCL-11); the check that licensed content may still be served (CPT-10, for Current Procedural Terminology); a cutoff or replay whose releases are not in memory, which loads that snapshot first; and a rate chosen from a web lookup (ENG-13).

## Modules

| Module | Owns | Does not |
| --- | --- | --- |
| `Engine` | Rules, calculation, trace, required inputs, reason codes | Read files, databases or clocks |
| `Catalog` | Codes, descriptions, modifiers, glossary, geography, text search | Decide amounts |
| `Ingestion` | Discovery, downloads, mappings, validation, publication, data catalog | Price |
| `Pricing` | Snapshots, bundles, calling the engine | Contain payment rules |
| `Bulk` | Jobs, CSV, EDI parsing, reconciliation | Keep raw uploads |
| `Ai` | Foundry client, retrieval, citations, web lookup, usage ledger | Write prices, data or settings |
| `Admin` | Settings, audit, approvals, license attestations, status | Change Entra |
| `Identity` | Sign-in, roles, policies, development sign-in | Store passwords |
| `Api` | REST endpoints, hosting | Contain logic beyond translation |
| `Mcp` | MCP tools over the same services | Offer admin or batch tools |
| `Web` | The Angular application | Calculate amounts |
| `Database` | Migrations, connection setup, SQL conventions | Know the domain |

`Database` is an addition to the list in ARC-01: a small shared library, so each module keeps its own SQL without repeating connection code.

## Dependency rules

An arrow means "may reference". Architecture tests fail on any other reference.

```mermaid
flowchart TD
  Api --> Mcp
  Api --> Admin
  Api --> Bulk
  Api --> Ai
  Api --> Ingestion
  Api --> Pricing
  Api --> Catalog
  Api --> Identity
  Api --> Database
  Mcp --> Pricing
  Mcp --> Catalog
  Mcp --> Ingestion
  Mcp --> Ai
  Mcp --> Identity
  Worker[Worker host] --> Bulk
  Worker --> Ingestion
  Worker --> Admin
  Worker --> Ai
  Worker --> Catalog
  Worker --> Database
  Worker --> Pricing
  Bulk --> Pricing
  Bulk --> Catalog
  Bulk --> Admin
  Ai --> Pricing
  Ai --> Catalog
  Ai --> Admin
  Ingestion --> Catalog
  Ingestion --> Admin
  Pricing --> Engine
  Pricing --> Catalog
  Catalog --> Engine
  Admin --> Database
  Bulk --> Database
  Ai --> Database
  Catalog --> Database
  Ingestion --> Database
  Pricing --> Database
```

- `Engine` references only the .NET base libraries.
- `Bulk` cannot reference `Ai`, so upload data has no path to a model (BULK-08).
- `Ingestion` does not reference `Ai`: it stores a held release, and `Ai` reads it and stores a proposal (AI-05). Ingestion therefore works without Foundry.
- The worker host references `Ai` only for the `ingest` unit's embedding step, after documents and descriptions load. The `worker` unit's identity has no access to Foundry.
- The worker host references `Database` to set up every command's connection, for the `migrate` command's migrations and sign-ins, for the query `ingest watch` uses to wait for queued loads, and for the `db tunnel` relay; and `Pricing` to load the data the `jobs run` command prices with.
- The API host references `Database` only to set up its connection, which signs in the same way in every unit ([ADR 0032](../adr/0032-database-sign-in.md)); its SQL stays in the modules. An architecture test fails if it uses any other `Database` type.
- `Bulk` references `Catalog` only for the load rights a pricing call takes; a job never asks for a load.
- `Catalog` references `Engine` only for shared types, such as code shapes.
- Other modules above `Engine` may use its types, such as inputs and results, without an arrow. Every other reference is direct: `Api` cannot use `Database` through `Admin`.

## Repository layout

```text
src/
  BreakingB.Engine/        BreakingB.Catalog/     BreakingB.Ingestion/
  BreakingB.Pricing/       BreakingB.Bulk/        BreakingB.Ai/
  BreakingB.Admin/         BreakingB.Identity/    BreakingB.Database/
  BreakingB.Mcp/           BreakingB.Api/         web app host, REST
  BreakingB.Worker/        worker, ingest and migrate commands
  web/                     Angular workspace, with its unit tests
tests/
  BreakingB.Accuracy.Tests/       prices against CMS's; the licensed tier too
  BreakingB.Api.Tests/            REST, MCP, jobs and AI, with a database
  BreakingB.Architecture.Tests/   dependency rules
  BreakingB.Database.Tests/       migrations, query plans and roles
  BreakingB.Engine.Tests/         pricing rules
  BreakingB.Ingestion.Tests/      reading CMS's files
  BreakingB.Web.Tests/            the web app in a browser: Playwright and axe
  load/                           k6
data/
  ai/                      general answers, publishers and what AI is told
  documents/               CMS documents to search
  glossary/                glossary file
  mapping-pack/            the version and contents of the mapping pack
  rules/                   policy parameters, reason codes and rules
  sources/                 source definitions and mappings
  licensed/                local licensed files; blocked from commits
deploy/
  azd/  bicep/             Azure infrastructure
  compose/                 the script that makes the local database credentials
  flux/  helm/             the chart, and how Flux installs it
  scripts/                 deploy.sh, teardown.sh, db-connect.sh
scripts/                   development scripts, guards and ai-setup.sh
docs/                      documentation
compose.yaml  Dockerfile  Makefile
```

## Related

- [Database](database.md)
- [Deployment design](deployment.md)
- [Pricing engine](pricing-engine.md)
