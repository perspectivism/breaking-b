# Architecture overview

Breaking B is a modular monolith: one solution, one container image, several modules with enforced boundaries. This page covers what is built; the [architecture specification](../specification/architecture.md) has the full design, including every entry point.

## Modules

Each module is a project, `src/BreakingB.<Module>`; the Angular web app is `src/web`. The [module table](../specification/architecture.md#modules) says what each owns, and the [dependency rules](../specification/architecture.md#dependency-rules) which may reference which.

`tests/BreakingB.Architecture.Tests` fails the build's tests when:

- a project references a module the rules do not allow, directly or through a type
- a project has no rule
- the engine references a package or anything but the .NET base libraries

To change a boundary, change the rules in the specification and in that test project together.

## Runtime units

`BreakingB.Api` serves the web app and the application programming interface (API). `BreakingB.Worker migrate` applies database migrations; `BreakingB.Worker ingest` loads data ([commands](../data-pipeline.md#commands)). Both programs are in the one image.

Today ingestion loads the code set, equipment, ambulance, drug, shortage area and ZIP code files, and the web app is an empty shell. The API serves pricing, search and the data catalog over Representational State Transfer (REST) at `/api/v1` and over the Model Context Protocol (MCP) at `/mcp`; both call the same services ([REST API](../api.md), [MCP server](../mcp.md)).

```mermaid
flowchart LR
  client([REST client, EP-07]) --> rest["/api/v1"]
  agent([Agent, EP-08]) --> mcp["/mcp"]
  rest --> services[Pricing, catalog and search services]
  mcp --> services
  services --> snapshot[(Snapshot in memory)]
  services --> pg[(PostgreSQL)]
  refresh[Snapshot refresh] --> pg
  refresh --> snapshot
```

The diagram shows the two built entry points (EP) that call the API. Scheduled loads and CMS files (EP-09, EP-10) reach PostgreSQL through `ingest`, described in the [data pipeline](../data-pipeline.md); the other entry points are not built yet and are in the [architecture specification](../specification/architecture.md).

Pricing reads a snapshot of the current data held in memory; every 30 seconds a background task checks for a new bundle, which publishing or rolling back a release adds, and swaps it in whole, so a request never sees half a change. Search, the catalog, loads, rate limits and idempotency keys read the database, which every instance shares. Readiness (`/health/ready`) waits for the first snapshot, or for a database with nothing published yet, so data can be loaded; liveness (`/health/live`) is the process alone.

## Keeping it simple

An abstraction, package or service is added when a requirement needs it, not before. In particular, no interface exists only so a test can replace it. Reasons for the larger choices are in the [architecture decision records (ADRs)](../adr/README.md).

## Related

- [Architecture specification](../specification/architecture.md)
- [Data pipeline](../data-pipeline.md)
- [Database](database.md)
- [ADR 0005: modular monolith in one image](../adr/0005-modular-monolith.md)
- [Development](../development.md)
