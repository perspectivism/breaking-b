# Technical specification

The design of Breaking B, written before any code. [Spec 2](../../specs/02-application/spec.md) says what must be built and governs where they differ; these documents say how.

## Contents

- [Summary](#summary)
- [Documents](#documents)
- [Related](#related)

## Summary

Medicare Part B prices are public but scattered: each payment system has its own files, formats, geography and rules, revised through the year. Breaking B gathers data from the Centers for Medicare & Medicaid Services (CMS), prices a service for its date and place, and shows every step.

- **One engine, every channel.** A pure library calculates. The web app, application programming interface (API), bulk files and Model Context Protocol (MCP) server all call it, so they agree.
- **Every number has a source.** A result links each value to a CMS file and row, and can be reproduced later from the same releases.
- **Honest about gaps.** What cannot be calculated is blank with a reason, never guessed or zero.
- **Current, safely.** New CMS files load automatically when checks pass; anything unexpected waits while the last good data serves.
- **Artificial intelligence explains, never prices.** Pricing works without it.
- **Licensed content is off** until an administrator accepts the terms.

It is one application with clear internal modules, on PostgreSQL and Kubernetes, with no stored secrets in Azure. It is built in four releases, beginning with the payment systems that need no licensed codes.

The largest risks are misread payment rules, file terms not yet verified, and the sources for remittance data ([Risks](risks.md)).

## Documents

| Area | Document |
| --- | --- |
| Product | [Scope and exclusions](scope.md), [user stories](user-stories.md), [user interface](user-interface.md) |
| Requirements | [Functional](requirements.md), [non-functional](non-functional-requirements.md), [traceability](traceability.md), [definition of done](releases.md) |
| Structure | [Architecture](architecture.md), [database](database.md) |
| Behavior | [Ingestion](ingestion.md), [pricing engine](pricing-engine.md), [API and MCP](api.md), [artificial intelligence](ai.md) |
| Delivery | [Deployment](deployment.md), [operations](operations.md), [testing](testing.md), [costs](costs.md) |
| Research | [Dataset inventory](dataset-inventory.md), [Phase A questions](phase-a-questions.md), [payment systems](../payment-systems/dmepos.md) |
| Security | [Security and licensing](security.md), [threat model](../security/threat-model.md) |
| Decisions | [Architecture decision records](../adr/README.md) |
| Plan and uncertainty | [Roadmap](roadmap.md), [risks and open questions](risks.md) |

## Related

- [Spec 2: application](../../specs/02-application/spec.md)
- [Open items](../open-items.md)
