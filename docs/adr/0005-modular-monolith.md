# 0005: Modular monolith in one image

- **Status:** Accepted
- **Date:** 2026-12-08
- **Affected scope:** ARC-01 to ARC-05, MCP-01; B1, B6, B12

## Context and problem statement

One deterministic engine serves the web app, the application programming interface (API), bulk files and the Model Context Protocol (MCP) server. Spec 2 requires a modular monolith and leaves two choices: where MCP runs, and which library enforces module boundaries.

## Considered options

- **MCP:** inside the `api` process, or its own Deployment
- **Boundary tests:** ArchUnitNET or NetArchTest

## Decision outcome

- One image runs as `api`, `worker`, `ingest` or `migrate`, with the modules and references in [Architecture](../specification/architecture.md#dependency-rules).
- **MCP runs inside `api`.** It calls the same services over the same in-memory data; a second Deployment would hold a second copy.
- **ArchUnitNET** (Apache-2.0). Version 0.13.5 shipped in October 2026; NetArchTest.Rules last shipped in 2021. It targets .NET Standard 2.0, so it should load on .NET 10; B1 confirms that with the first boundary test.
- `api` cannot create Kubernetes Jobs. It queues catalog loads and Admin decisions in PostgreSQL, and Kubernetes Event-driven Autoscaling (KEDA) starts an `ingest` Job.

### Consequences

- Good: one build, one version, and every channel gives the same amounts.
- Good: no web-facing process can write price tables or create Jobs directly. A compromised `api` could still forge a request or an approval ([threat D-1](../security/threat-model.md#database-and-licensed-data)).
- Bad: heavy MCP traffic and the web app share pods; they scale together.

## Related

- [Architecture](../specification/architecture.md)
- [0008: Pricing from memory](0008-pricing-from-memory.md)
