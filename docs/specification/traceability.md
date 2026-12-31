# Traceability

Where each of the 336 requirements will be built, tested and documented. **Verified so far:** ADJ-01 to ADJ-10, ADM-01 to ADM-11, AI-01 to AI-16, API-01 to API-05, ARC-01, ARC-03 to ARC-05, BULK-01 to BULK-11, CHG-01 to CHG-03, CI-01, CI-07 to CI-09, CI-11, CODE-01 to CODE-07, CPT-01 to CPT-12, DB-01 to DB-04, DB-06 to DB-10, DEP-02 to DEP-08, DESC-01 to DESC-05, DOC-01, DOC-02, DOCS-02, DOCS-04 to DOCS-07, DSN-01 to DSN-09, EDI-01 to EDI-14, ENG-01 to ENG-14, EXP-01 to EXP-10, GEO-01 to GEO-04, GLOS-01 to GLOS-03, IAM-01 to IAM-07, INF-01 to INF-05, ING-01 to ING-09, ING-11 to ING-23, LIC-03 to LIC-06, LOC-02, MCP-01 to MCP-06, MOD-01 to MOD-03, OBJ-01 to OBJ-07, OBS-01, OBS-03, OBS-05, OBS-07, PS-01 to PS-11, QUAL-01, RCN-01 to RCN-05, RES-01 to RES-06, RESP-01 to RESP-05, SCL-01 to SCL-10, SCL-12 to SCL-14, SEC-01 to SEC-04, SEC-06, SEC-07, SEC-09 to SEC-12, SEC-14, SEC-15, SRCH-01 to SRCH-06, TDN-01 to TDN-03, TST-01 to TST-10, UI-00, WS-01 to WS-10; every other row waits, for the reason given here. A11Y-01 waits for the maintainer's manual review against each Web Content Accessibility Guidelines (WCAG) 2.2 AA success criterion (open item 30, [manual steps](../open-items.md#manual-steps)), and LIC-02 for the maintainer's contributor agreement Gist ([manual steps](../open-items.md#manual-steps)). ARC-02, CI-10, DB-05, IAM-08 (for its Compose credentials), ING-10, K8S-01 to K8S-04, LIC-01 (its image labels), LIC-07, LOC-01, LOC-03, OBJ-08, OBS-02, OBS-04, OBS-06, SCL-11 and SEC-08 wait for the host test at milestone F1, and OBJ-08, OBS-06 and SCL-11 also for Phase P; CI-02 to CI-06, DEP-01 (a release asset), DOCS-01 (`CHANGELOG.md`, which release-please writes), DOCS-03, LIC-08 (the base image in the release SBOM), SEC-05 and SEC-13 wait for their first runs on GitHub ([open item 49](../open-items.md)). A row becomes verified at the gate of its last milestone, when its code, tests and document exist and pass; evidence from Azure is added later, in Phase P.

## Contents

- [How to read this](#how-to-read-this)
- [Product objectives](#product-objectives)
- [Payment systems](#payment-systems)
- [Adjustments and charge review](#adjustments-and-charge-review)
- [Code sets and reference data](#code-sets-and-reference-data)
- [Ingestion](#ingestion)
- [Pricing engine](#pricing-engine)
- [Explanations](#explanations)
- [User interface](#user-interface)
- [Administration](#administration)
- [Bulk pricing and EDI](#bulk-pricing-and-edi)
- [API and MCP](#api-and-mcp)
- [AI](#ai)
- [Identity and access](#identity-and-access)
- [Design, responsiveness and accessibility](#design-responsiveness-and-accessibility)
- [Security](#security)
- [Licensing](#licensing)
- [Architecture and code quality](#architecture-and-code-quality)
- [Database](#database)
- [Scalability](#scalability)
- [Observability](#observability)
- [Infrastructure and deployment](#infrastructure-and-deployment)
- [Continuous integration and delivery](#continuous-integration-and-delivery)
- [Testing](#testing)
- [Documentation](#documentation)
- [Related](#related)

## How to read this

- **Milestone:** where the work lands ([Spec 2, section 27](../../specs/02-application/spec.md#27-milestones)); several mean it arrives in parts. After a semicolon is the Phase P milestone that adds Azure evidence; like a _deployment_ test, it does not hold the row back at F1.
- **Code:** a module in [Architecture](architecture.md#modules), or the repository area.
- **Tests:** suites in [Testing strategy](testing.md#suites). A .NET test carries its requirement ID as a trait (for example `Req=ENG-04`), and a web or script test in its title (`[ENG-04]`), so CI (`scripts/build/trace-tests.mjs`) lists the tests behind a row and fails on an ID that does not exist. _Gate review_ marks what only a person or reviewer can check.

Abbreviations: application programming interface (API), artificial intelligence (AI), continuous integration (CI), electronic data interchange (EDI), Model Context Protocol (MCP).

## Product objectives

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| OBJ-01 | B2, B3, B4, B5 | Ingestion | ingestion, integration | `docs/data-pipeline.md` |
| OBJ-02 | B4 | Engine | engine | `docs/pricing-explanations.md` |
| OBJ-03 | B4, B7 | Engine | engine, browser | `docs/pricing-explanations.md` |
| OBJ-04 | B4, C3 | Engine | engine | `docs/payment-systems/README.md` |
| OBJ-05 | B4 | Engine | engine | `docs/pricing-explanations.md` |
| OBJ-06 | B10 | Ai | AI (fakes), architecture | `docs/ai-features.md` |
| OBJ-07 | B9, B10, C1, G1 | Api, Mcp, Web | browser, API, MCP | `README.md` |
| OBJ-08 | F1 | deploy | host test, deployment (Phase P) | `docs/deployment/README.md` |

## Payment systems

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| PS-01 | A3, F1 | docs; Engine, Ingestion for vaccine administration | gate review; engine, ingestion | `docs/payment-systems/README.md`, `docs/payment-systems/critical-access.md`, `docs/adr/0016-payment-scope.md`, `docs/adr/0055-vaccine-administration.md`, `docs/adr/0076-critical-access-hospitals.md` |
| PS-02 | B4, B7 | Engine | engine, browser | `docs/pricing-explanations.md` |
| PS-03 | B4, C2, C4, E1 | Engine | engine, accuracy | `docs/payment-systems/README.md` |
| PS-04 | B4, C1, E1, E2 | Engine | engine, browser | `docs/payment-systems/physician-fee-schedule.md` |
| PS-05 | B4, C2, E1 | Engine | engine | `docs/known-limitations.md` |
| PS-06 | E2, F1 | Engine, Pricing, Api, Web, Ingestion | engine, API, browser | `docs/payment-systems/opps.md`, `docs/adr/0039-opps-pricing.md`, `docs/adr/0041-zip-code-areas.md`, `docs/adr/0044-hospitals-outside-the-impact-file.md`, `docs/adr/0053-opps-2027.md`; the accuracy reference is open ([open items](../open-items.md)) |
| PS-07 | E2 | tests | accuracy, gate review | `docs/specification/testing.md` (CMS pricer programs); the OPPS Pricer's outputs are not compared yet ([open item 77](../open-items.md)) |
| PS-08 | B4, C1, E1, E2 | Engine | engine, accuracy | `docs/payment-systems/README.md` |
| PS-09 | C4 | Ingestion, Engine | ingestion, engine, licensed tier | `docs/payment-systems/contractor-fees.md` |
| PS-10 | B4, B7, C1 | Engine | engine, API, browser | `docs/pricing-explanations.md` |
| PS-11 | B7, B10 | Ai | AI (fakes), browser | `docs/ai-features.md` |

## Adjustments and charge review

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| ADJ-01 | C1 | Engine | engine, accuracy | `docs/payment-systems/physician-fee-schedule.md` |
| ADJ-02 | C1 | Engine | engine | `docs/payment-systems/physician-fee-schedule.md` |
| ADJ-03 | C1 | Engine | engine | `docs/payment-systems/physician-fee-schedule.md` |
| ADJ-04 | C1 | Engine | engine | `docs/payment-systems/physician-fee-schedule.md` |
| ADJ-05 | B4 | Engine | engine | `docs/pricing-explanations.md` |
| ADJ-06 | B4, C2, E1, E2, F1 | Engine, Ingestion, Admin | engine, ingestion, accuracy | `docs/pricing-explanations.md`, `docs/adr/0052-preventive-services.md` |
| ADJ-07 | B4, B6 | Engine | engine, API | `docs/pricing-explanations.md` |
| ADJ-08 | B4, B5, C1, C2, E1, E2 | Engine | engine | `docs/pricing-explanations.md` |
| ADJ-09 | B4, B5, C1, C2, E1 | Engine | engine | `docs/pricing-explanations.md` |
| ADJ-10 | C1, G1 | Engine, Ingestion | engine, ingestion, accuracy | `docs/payment-systems/physician-fee-schedule.md` |
| CHG-01 | B4, B5, B7, C1 | Engine | engine, browser | `docs/pricing-explanations.md` |
| CHG-02 | B4, B9 | Engine | engine, bulk | `docs/pricing-explanations.md` |
| CHG-03 | B6, B9, C1 | Api, Mcp, Bulk | API, MCP, bulk | `docs/api.md` |

## Code sets and reference data

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| CODE-01 | B3 | Ingestion, Catalog | ingestion | `docs/data-pipeline.md` |
| CODE-02 | B3 | Ingestion | ingestion | `docs/data-licensing.md` |
| CODE-03 | B3 | Ingestion | ingestion | `docs/data-pipeline.md` |
| CODE-04 | B3, B4 | Engine, Catalog | engine | `docs/pricing-explanations.md` |
| CODE-05 | B3, B7, B10, C3 | Catalog, Ingestion | catalog, integration | `docs/search.md` |
| CODE-06 | B3, B7 | Catalog, Engine | engine, browser | `docs/pricing-explanations.md` |
| CODE-07 | C3 | Engine, Pricing, Web | engine, API, browser | `docs/payment-systems/coding-edits.md` |
| CPT-01 | B2, B8 | Catalog, Admin | integration, API | `docs/data-licensing.md` |
| CPT-02 | B8, C1 | Ingestion, Admin, Catalog | ingestion, integration, licensed tier | `docs/data-licensing.md`, `docs/search.md` |
| CPT-03 | B8, C1, C3 | Admin, Catalog, Ingestion, Pricing, Web | admin, ingestion, integration, browser | `docs/data-licensing.md`, `docs/search.md` |
| CPT-04 | B8 | Admin | admin, browser | `docs/deployment/first-run.md` |
| CPT-05 | B8, B10 | Admin, Ai | AI (fakes), admin | `docs/ai-features.md` |
| CPT-06 | B8, B9, B10 | Admin | integration | `docs/data-licensing.md` |
| CPT-07 | B2, B11 | all modules | integration, CI check | `docs/data-licensing.md` |
| CPT-08 | B2 | Ingestion | gate review | `docs/data-licensing.md` |
| CPT-09 | B2, B3, B8, C3, C4, E1, E2 | Ingestion, Admin | ingestion, API | `docs/data-licensing.md` |
| CPT-10 | B8, B9, B10 | Admin, Bulk, Catalog | integration, API, bulk | `docs/data-licensing.md` |
| CPT-11 | F1 | Admin, Ingestion, Engine, Catalog, AI | unit, ingestion, API, web, licensed | `docs/data-licensing.md` |
| CPT-12 | F1 | Admin, Engine, Ingestion, Pricing | unit, ingestion, database, API, licensed | `docs/data-licensing.md`, `docs/payment-systems/contractor-fees.md`, `docs/adr/0050-contractor-terms-before-use.md` |
| MOD-01 | B3 | Catalog | catalog | `docs/reference/dataset-inventory.md` |
| MOD-02 | B7 | Web | browser | `docs/pricing-explanations.md` |
| MOD-03 | B4, B9, C3, E2 | Engine, Bulk | engine, bulk | `docs/bulk-and-edi.md` |
| GEO-01 | B3 | Ingestion, Catalog | ingestion | `docs/data-pipeline.md` |
| GEO-02 | B3 | Ingestion, Catalog | ingestion | `docs/data-pipeline.md` |
| GEO-03 | E1, E2 | Ingestion, Pricing, Engine | ingestion, engine | `docs/payment-systems/opps.md`, `docs/adr/0041-zip-code-areas.md` |
| GEO-04 | B7, C1 | Catalog, Web | catalog, browser | `docs/pricing-explanations.md` |
| GLOS-01 | B3 | Catalog | catalog, CI check | `docs/glossary.md` |
| GLOS-02 | B6, B7 | Catalog | API, MCP, browser | `docs/glossary.md` |
| GLOS-03 | B7 | Web | browser, accessibility | `docs/glossary.md` |
| DOC-01 | B3, B10, C1 | Ingestion, Ai | ingestion | `docs/ai-features.md` |
| DOC-02 | B3, B10 | Ingestion, Ai | ingestion, AI (fakes) | `docs/ai-features.md` |

## Ingestion

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| ING-01 | B2 | Ingestion | ingestion | `docs/data-pipeline.md` |
| ING-02 | B2, B12, C2, C4 | Ingestion | ingestion | `docs/data-pipeline.md` |
| ING-03 | B2, B3 | Ingestion | ingestion | `docs/data-pipeline.md` |
| ING-04 | B2 | Ingestion | ingestion, integration | `docs/data-pipeline.md` |
| ING-05 | B2, E2 | Ingestion | ingestion | `docs/data-pipeline.md` |
| ING-06 | B2 | Ingestion | ingestion, integration | `docs/data-pipeline.md` |
| ING-07 | B2, B8 | Ingestion, Admin | ingestion, admin | `docs/data-pipeline.md` |
| ING-08 | B3, B4, B5, B8 | Ingestion | ingestion, integration | `docs/deployment/first-run.md` |
| ING-09 | B2 | Ingestion | ingestion | `docs/data-pipeline.md` |
| ING-10 | B2, B12 | Ingestion | ingestion, integration, host test | `docs/data-pipeline.md` |
| ING-11 | B2, E2 | Ingestion | ingestion | `docs/data-pipeline.md` |
| ING-12 | B2 | Ingestion | ingestion | `docs/data-pipeline.md` |
| ING-13 | B2 | Ingestion | ingestion | `docs/data-pipeline.md` |
| ING-14 | B2, B8 | Ingestion, Admin | ingestion, browser | `docs/data-pipeline.md` |
| ING-15 | B2, B8 | Ingestion | ingestion, deployment (Phase P) | `docs/data-pipeline.md` |
| ING-16 | B10 | Ai, Ingestion | AI (fakes) | `docs/data-pipeline.md` |
| ING-17 | B2, B8, E1 | Admin, Ingestion | ingestion, admin | `docs/data-pipeline.md` |
| ING-18 | B2 | Ingestion | ingestion | `docs/data-pipeline.md` |
| ING-19 | B2, B4, B6, G1 | Engine, Ingestion | engine, ingestion, API | `docs/data-pipeline.md` |
| ING-20 | B2, C3, C4 | Ingestion | ingestion | `docs/data-licensing.md` |
| ING-21 | B2, B8, C2 | Ingestion | ingestion, admin | `docs/data-pipeline.md` |
| ING-22 | B2 | Ingestion | ingestion | `docs/data-pipeline.md` |
| ING-23 | B2, B6, B7 | Ingestion, Api, Mcp, Web | ingestion, API, MCP, browser | `docs/data-pipeline.md` |

## Pricing engine

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| ENG-01 | B4 | Engine | architecture | `docs/architecture/overview.md` |
| ENG-02 | B4 | Engine | engine | `docs/architecture/overview.md` |
| ENG-03 | B4, C1, C3, E1 | Engine | engine | `docs/payment-systems/README.md` |
| ENG-04 | B4 | Engine | engine, architecture | `docs/pricing-explanations.md` |
| ENG-05 | B4, C1 | Engine | engine | `docs/pricing-explanations.md` |
| ENG-06 | B4, B6, E1, E2 | Engine | engine, API, MCP | `docs/api.md` |
| ENG-07 | B4, E1 | Engine | engine | `docs/pricing-explanations.md` |
| ENG-08 | B4, B6, B12 | Pricing | integration, load | `docs/architecture/overview.md` |
| ENG-09 | B4, B7, C3, E1, E2, F1 | Engine, Ingestion, Web | engine, ingestion, API, browser, licensed tier | `docs/pricing-explanations.md`, `docs/payment-systems/opps.md`, `docs/adr/0049-outpatient-code-editor.md` |
| ENG-10 | C3, E1 | Engine | engine, licensed tier | `docs/payment-systems/coding-edits.md` |
| ENG-11 | B4, B6, B7, C3, E1, E2 | Engine, Pricing | engine, API, browser | `docs/pricing-explanations.md` |
| ENG-12 | B4, B6, B7, B9, E2 | Engine, Pricing | engine, API, MCP, browser | `docs/pricing-explanations.md` |
| ENG-13 | B4, B6, B7, B10, E1 | Engine, Pricing, Web | engine, API, MCP, browser | `docs/pricing-explanations.md` |
| ENG-14 | F1 | Engine, Pricing, Ingestion, Web | engine, ingestion, API, browser | `docs/deployment/first-run.md` |

## Explanations

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| EXP-01 | B4, B7 | Engine, Web | engine, browser | `docs/pricing-explanations.md` |
| EXP-02 | B4 | Engine | engine | `docs/pricing-explanations.md` |
| EXP-03 | B2, B4, B6, B7, B8, C1 | Engine, Ingestion, Web | engine, ingestion, browser | `docs/pricing-explanations.md` |
| EXP-04 | B7 | Web | browser | `docs/pricing-explanations.md` |
| EXP-05 | B6, B7, B8, B9 | Api, Mcp, Web | API, MCP, browser | `docs/pricing-explanations.md` |
| EXP-06 | B4 | Engine | engine | `docs/pricing-explanations.md` |
| EXP-07 | B7 | Engine, Pricing, Web | API, MCP, browser | `docs/pricing-explanations.md` |
| EXP-08 | B4, C3, E1, E2 | Engine | engine, API | `docs/pricing-explanations.md` |
| EXP-09 | B4, B6, B7, B9, B10, C4 | Engine, Web | engine, API, browser | `docs/pricing-explanations.md` |
| EXP-10 | B7 | Web | browser, accessibility | `docs/pricing-explanations.md` |

## User interface

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| UI-00 | A2 | docs | gate review | `docs/specification/user-interface.md` |
| SRCH-01 | B7, B10, B12 | Catalog, Database, Web | catalog, browser, load | `docs/search.md` |
| SRCH-02 | B7, B10 | Catalog, Api, Web | API, browser | `docs/search.md` |
| SRCH-03 | B7, B10 | Catalog | catalog, integration | `docs/search.md` |
| SRCH-04 | B7 | Catalog | catalog | `docs/search.md` |
| SRCH-05 | B7, B10 | Catalog | catalog, AI (fakes) | `docs/search.md` |
| SRCH-06 | B7 | Web | browser | `docs/search.md` |
| DESC-01 | B7, B8, C1, C3 | Catalog, Web | catalog, browser | `docs/search.md` |
| DESC-02 | B7 | Catalog | catalog | `docs/search.md` |
| DESC-03 | B7 | Web | browser | `docs/search.md` |
| DESC-04 | B7 | Web | browser | `docs/search.md` |
| DESC-05 | B7 | Api, Mcp, Web | API, MCP, accessibility | `docs/api.md` |
| WS-01 | B4, B6, B7, C1, E1, E2, F1 | Engine, Pricing, Api, Web | engine, API, browser | `docs/pricing-explanations.md` (the county search, F1), `docs/api.md` |
| WS-02 | B7 | Web | browser | `docs/pricing-explanations.md` |
| WS-03 | B7, C1, E1, E2 | Web, Engine | browser, engine | `docs/pricing-explanations.md` |
| WS-04 | B7 | Web | browser | `docs/pricing-explanations.md` |
| WS-05 | B7, B9 | Web | browser | `docs/bulk-and-edi.md`, `docs/pricing-explanations.md` |
| WS-06 | B7 | Web | browser, accessibility | `docs/accessibility.md` |
| WS-07 | B7, B10 | Web | browser | `docs/pricing-explanations.md` |
| WS-08 | B7 | Web, API | unit, browser | `docs/pricing-explanations.md` |
| WS-09 | B7 | Web | browser, accessibility | `docs/accessibility.md` |
| WS-10 | B7 | Web | browser, accessibility | `docs/accessibility.md` |
| RES-01 | B7, C1, E2 | Web | browser | `docs/pricing-explanations.md` |
| RES-02 | B7 | Web | browser | `docs/pricing-explanations.md` |
| RES-03 | B10 | Web, Ai | browser, AI (fakes) | `docs/ai-features.md` |
| RES-04 | B4, B6, B7, B9, B10 | Engine, Api, Mcp, Web | engine, API, MCP, browser | `docs/reference/reason-codes.md` |
| RES-05 | B4, B7 | Engine, Web | API, browser | `docs/pricing-explanations.md` |
| RES-06 | B4, B6, B7 | Engine, Web | API, MCP, browser | `docs/pricing-explanations.md` |

## Administration

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| ADM-01 | B8 | Admin | admin, integration | `docs/reference/settings.md` |
| ADM-02 | B8 | Admin, Web | browser | `docs/data-licensing.md` |
| ADM-03 | B8 | Admin, Ingestion | admin | `docs/reference/settings.md` |
| ADM-04 | B8 | Admin | admin, browser | `docs/data-pipeline.md` |
| ADM-05 | B8, B10 | Admin | admin, browser | `docs/data-pipeline.md` |
| ADM-06 | B8, B9 | Admin, Web | browser | `docs/deployment/first-run.md` |
| ADM-07 | B8 | Admin, Identity | admin | `docs/security/access-control.md` |
| ADM-08 | B8 | Admin | admin, integration | `docs/security/access-control.md` |
| ADM-09 | B8, B9 | Admin, Bulk | bulk, integration | `docs/reference/settings.md` |
| ADM-10 | B8, B10 | Admin, Web | browser | `docs/deployment/first-run.md` |
| ADM-11 | B10 | Admin, Ai | AI (fakes), admin | `docs/ai-features.md` |

## Bulk pricing and EDI

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| BULK-01 | B9 | Bulk | bulk, integration | `docs/bulk-and-edi.md` |
| BULK-02 | B9 | Bulk | bulk | `docs/bulk-and-edi.md` |
| BULK-03 | B9 | Bulk, Api | bulk, API | `docs/bulk-and-edi.md` |
| BULK-04 | B9, B12 | Bulk | bulk, deployment (Phase P) | `docs/architecture/scaling.md` |
| BULK-05 | B9, G1 | Bulk | bulk, integration | `docs/bulk-and-edi.md` |
| BULK-06 | B9 | Bulk | API | `docs/bulk-and-edi.md` |
| BULK-07 | B9 | Bulk | bulk | `docs/bulk-and-edi.md` |
| BULK-08 | B9, B10 | Bulk, Ai, Web | browser, AI (fakes) | `docs/ai-features.md` |
| BULK-09 | B9 | Bulk, Identity | API, MCP | `docs/bulk-and-edi.md` |
| BULK-10 | B9 | Bulk | bulk, integration | `docs/bulk-and-edi.md` |
| BULK-11 | B9 | Bulk, Web | bulk, browser | `docs/bulk-and-edi.md` |
| EDI-01 | B9, C1, F1 | Bulk, Ingestion, Pricing, Web | bulk, API, ingestion, browser | `docs/bulk-and-edi.md` (the rendering provider's taxonomy, F1), `docs/adr/0027-claim-locations.md`, `docs/adr/0043-catalog-discovery.md` |
| EDI-02 | E2 | Bulk, Pricing | bulk, API | `docs/bulk-and-edi.md` (837I files), `docs/adr/0039-opps-pricing.md` |
| EDI-03 | B9 | Bulk | bulk | `docs/bulk-and-edi.md` |
| EDI-04 | B9, E2, G1 | Bulk | gate review | `docs/bulk-and-edi.md` |
| EDI-05 | B9 | tests | gate review, CI check | `docs/development.md` |
| EDI-06 | B9, C1, E2 | Bulk | bulk, architecture | `docs/bulk-and-edi.md`, `docs/open-items.md` (item 33: taxonomy) |
| EDI-07 | B9, E2, G1 | Bulk | bulk | `docs/bulk-and-edi.md` |
| EDI-08 | B9 | docs | gate review | `docs/bulk-and-edi.md` |
| EDI-09 | B9 | docs | gate review | `docs/bulk-and-edi.md` |
| EDI-10 | B9, G1 | Bulk | bulk | `docs/bulk-and-edi.md` |
| EDI-11 | B9, G1 | tests | bulk | `docs/development.md` |
| EDI-12 | B9, C1, E2 | Bulk | bulk, integration | `docs/bulk-and-edi.md`, `docs/adr/0027-claim-locations.md` (C1: a home service without a service facility address priced on the state only where every ZIP code has the same amount, and nine-digit ZIP codes that span localities) |
| EDI-13 | B9, E2, G1 | Bulk | gate review | `docs/bulk-and-edi.md` |
| EDI-14 | C3 | Bulk, Engine | bulk, engine | `docs/bulk-and-edi.md`, `docs/payment-systems/coding-edits.md`, `docs/adr/0009-upload-privacy.md` |
| RCN-01 | G1 | Bulk | bulk, browser | `docs/bulk-and-edi.md` |
| RCN-02 | G1 | Bulk | bulk | `docs/bulk-and-edi.md` |
| RCN-03 | G1 | Bulk | bulk, gate review | `docs/bulk-and-edi.md` |
| RCN-04 | G1 | Bulk | bulk | `docs/bulk-and-edi.md` |
| RCN-05 | G1 | Bulk | bulk, MCP | `docs/bulk-and-edi.md` |

## API and MCP

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| API-01 | B6, B7, B9, B10, G1 | Api | API | `docs/api.md` |
| API-02 | B6 | Api | API, CI check | `docs/reference/api.md` |
| API-03 | B6, B9 | Api | API, integration | `docs/api.md` |
| API-04 | B9 | Api, Bulk | API | `docs/api.md` |
| API-05 | B6 | Api, Mcp | CI check | `docs/api.md` |
| MCP-01 | B6, B9, B10 | Mcp | MCP | `docs/mcp.md` |
| MCP-02 | B6, B10 | Mcp | MCP, AI (fakes) | `docs/mcp.md` |
| MCP-03 | B6, B8 | Mcp, Identity | MCP, deployment (Phase P) | `docs/mcp.md` |
| MCP-04 | B6, F1 | docs | CI check | `docs/mcp.md` |
| MCP-05 | B6, B8 | docs | CI check, gate review | `docs/mcp.md` |
| MCP-06 | after F1 | Api, web app | API, browser | `docs/mcp.md` |

## AI

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| AI-01 | B10 | Ai | AI (fakes), browser | `docs/ai-features.md` |
| AI-02 | B10 | Ai, Catalog | AI (fakes), integration | `docs/search.md` |
| AI-03 | B10 | Ai | AI (fakes) | `docs/ai-features.md` |
| AI-04 | B10, E1 | Ai | AI (fakes), API, MCP, browser | `docs/ai-features.md` |
| AI-05 | B10 | Ai, Ingestion | AI (fakes), ingestion | `docs/data-pipeline.md` |
| AI-06 | B10 | Ai | AI (fakes) | `docs/ai-features.md` |
| AI-07 | B10 | Ai | AI (fakes) | `docs/ai-features.md` |
| AI-08 | B10 | Ai | AI (fakes), integration | `docs/ai-features.md` |
| AI-09 | B10 | Ai | AI (fakes) | `docs/development.md` |
| AI-10 | B10 | deploy | script, deployment (Phase P) | `docs/ai-features.md` |
| AI-11 | B10 | Ai, deploy | AI (fakes), script | `docs/ai-features.md` |
| AI-12 | B10 | Ai | AI (fakes) | `docs/ai-features.md` |
| AI-13 | B10 | Ai, Catalog | AI (fakes), integration | `docs/search.md` |
| AI-14 | B10 | Ai | AI (fakes), browser | `docs/ai-features.md` |
| AI-15 | B10 | Ai, Ingestion | AI (fakes), ingestion | `docs/data-pipeline.md` |
| AI-16 | B10 | Ai | AI (fakes), integration | `docs/ai-features.md` |

## Identity and access

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| IAM-01 | B8 | Identity | API | `docs/security/access-control.md` |
| IAM-02 | B8, B12 | Identity | API, MCP | `docs/security/access-control.md` |
| IAM-03 | B8, B12 | Identity, deploy | API, deployment (Phase P), CI check | `docs/security/access-control.md` |
| IAM-04 | B12 | deploy | script, deployment (Phase P) | `docs/deployment/azure.md` |
| IAM-05 | B12 | deploy | script, deployment (Phase P) | `docs/deployment/azure.md` |
| IAM-06 | B8, B11 | Identity, Admin | admin, deployment (Phase P) | `docs/runbooks/README.md` |
| IAM-07 | B6 | Identity | API | `docs/development.md` |
| IAM-08 | B12 | deploy | CI check, host test, deployment (Phase P) | `docs/security/access-control.md` |

## Design, responsiveness and accessibility

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| DSN-01 | B7 | Web | browser, accessibility, CI check | `docs/development.md` |
| DSN-02 | B7 | Web | gate review | `docs/specification/user-interface.md` |
| DSN-03 | B7 | Web | browser | `docs/specification/user-interface.md` |
| DSN-04 | B7 | Web | CI check | `docs/development.md` |
| DSN-05 | A2, A3, B7 | Web | gate review | `docs/specification/user-interface.md` |
| DSN-06 | B7 | Web | accessibility, browser | `docs/specification/user-interface.md` |
| DSN-07 | B7 | Web | browser | `docs/specification/user-interface.md` |
| DSN-08 | B7, B9, G1 | Web | browser, accessibility | `docs/pricing-explanations.md` |
| DSN-09 | B6, B7, C1, E2 | Web, Catalog | browser, API, MCP, licensed tier | `docs/pricing-explanations.md` |
| RESP-01 | B7 | Web | browser | `docs/accessibility.md` |
| RESP-02 | B7, B8, B10 | Web | browser | `docs/specification/user-interface.md` |
| RESP-03 | B7, B10 | Web | browser, accessibility | `docs/accessibility.md` |
| RESP-04 | B7 | Web | browser, accessibility, CI check | `docs/development.md` |
| RESP-05 | B7 | Web | CI check | `docs/pricing-explanations.md` |
| A11Y-01 | B7, F1 | Web | accessibility, browser, gate review | `docs/accessibility.md` |

## Security

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| SEC-01 | A3, B7, G1, F1 | docs | gate review | `docs/security/threat-model.md` |
| SEC-02 | B10 | Ai | AI (fakes) | `docs/security/threat-model.md` |
| SEC-03 | B3, B7 | Catalog | catalog, architecture | `docs/security/threat-model.md` |
| SEC-04 | B9 | Bulk | bulk | `docs/bulk-and-edi.md` |
| SEC-05 | B2, B13 | deploy, Ingestion, workflows | CI check, ingestion, script | `docs/development.md` |
| SEC-06 | B10 | Ai | AI (fakes) | `docs/security/threat-model.md` |
| SEC-07 | B6, B7 | Api, Web | API, browser | `docs/security/threat-model.md` |
| SEC-08 | B12 | deploy | host test, CI check | `docs/deployment/helm.md` |
| SEC-09 | B9, F1 | docs | gate review | `docs/known-limitations.md` |
| SEC-10 | F1 | docs | gate review | `SECURITY.md` |
| SEC-11 | B12 | deploy | CI check, deployment (Phase P) | `docs/security/access-control.md` |
| SEC-12 | B12 | deploy | CI check, deployment (Phase P) | `docs/deployment/azure.md` |
| SEC-13 | B13; P1 | deploy, workflows | CI check, script, deployment (Phase P) | `docs/development.md` |
| SEC-14 | B12 | deploy | integration, deployment (Phase P) | `docs/deployment/database-access.md` |
| SEC-15 | B12 | deploy | script, CI check | `docs/deployment/azure.md` |

## Licensing

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| LIC-01 | A3, B1, B13 | docs | gate review, CI check | `docs/adr/README.md` |
| LIC-02 | A3, F1 | docs | gate review | `CONTRIBUTING.md` |
| LIC-03 | F1 | docs | gate review | `README.md` |
| LIC-04 | F1 | docs | gate review | `README.md` |
| LIC-05 | B8 | docs | gate review | `docs/data-licensing.md` |
| LIC-06 | B7 | Web | gate review | `README.md` |
| LIC-07 | B6, B7, B13 | Api, Web, scripts | API, browser, script, host test | `docs/deployment/README.md`, `docs/specification/user-interface.md` |
| LIC-08 | B1, B13 | all modules | CI check | `docs/development.md` |

## Architecture and code quality

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| ARC-01 | B1 | all modules | architecture | `docs/architecture/overview.md` |
| ARC-02 | B1, B12 | Api, Worker | host test | `docs/architecture/overview.md` |
| ARC-03 | B12 | deploy | gate review | `docs/architecture/overview.md` |
| ARC-04 | A3, B1 | docs | CI check, gate review | `docs/adr/README.md` |
| ARC-05 | B1 | all modules | gate review | `docs/architecture/overview.md` |
| QUAL-01 | B1 | all modules | CI check | `docs/development.md` |

## Database

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| DB-01 | B2, B3, B9, B10, C3, E2 | Database | integration | `docs/architecture/database.md` |
| DB-02 | B2 | Database | integration | `docs/architecture/database.md` |
| DB-03 | B2, B7, C3 | Database | integration | `docs/architecture/database.md` |
| DB-04 | B2 | Ingestion, Database | integration | `docs/architecture/database.md` |
| DB-05 | B2, B12 | Database | integration, host test | `docs/architecture/database.md` |
| DB-06 | B2, B12 | Database | integration | `docs/architecture/database.md` |
| DB-07 | B2, B4 | Database | integration, engine | `docs/architecture/database.md` |
| DB-08 | B2 | docs | CI check | `docs/reference/database-schema.md` |
| DB-09 | B12 | deploy | script, deployment (Phase P) | `docs/deployment/database-access.md` |
| DB-10 | B2, B4 | Database | architecture, integration | `docs/architecture/database.md` |

## Scalability

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| SCL-01 | B12; P3 | deploy | CI check, deployment (Phase P) | `docs/architecture/scaling.md` |
| SCL-02 | B12; P3 | deploy | CI check, integration, deployment (Phase P) | `docs/architecture/scaling.md` |
| SCL-03 | B12; P3 | deploy | CI check, deployment (Phase P) | `docs/architecture/scaling.md` |
| SCL-04 | B12 | deploy | CI check | `docs/architecture/scaling.md` |
| SCL-05 | B12 | Pricing | load | `docs/architecture/scaling.md` |
| SCL-06 | B12; P3 | docs | load, gate review | `docs/architecture/scaling.md` |
| SCL-07 | B12; P3 | deploy | CI check, deployment (Phase P) | `docs/architecture/scaling.md` |
| SCL-08 | B12 | docs | gate review | `docs/architecture/scaling.md` |
| SCL-09 | B12 | docs | gate review | `docs/architecture/scaling.md` |
| SCL-10 | A2, B12; P3 | tests | load, deployment (Phase P) | `docs/architecture/scaling.md` |
| SCL-11 | B12; P3 | Api | script, host test, deployment (Phase P) | `docs/architecture/scaling.md` |
| SCL-12 | B12; P3 | deploy | CI check, deployment (Phase P) | `docs/architecture/scaling.md` |
| SCL-13 | B10, B12 | Ai, deploy | AI (fakes), CI check | `docs/architecture/scaling.md` |
| SCL-14 | A3, B12 | deploy | gate review | `docs/adr/README.md` |

## Observability

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| OBS-01 | B11 | all modules | integration | `docs/specification/operations.md` |
| OBS-02 | B11, B12 | deploy | host test | `docs/deployment/helm.md` |
| OBS-03 | B11 | deploy, Api, Ai | CI check, integration | `docs/specification/operations.md#dashboards` |
| OBS-04 | B11, B12 | deploy | host test, deployment (Phase P) | `docs/security/access-control.md` |
| OBS-05 | B11 | deploy, Api | CI check, API | `docs/runbooks/README.md` |
| OBS-06 | B11, B12, F1; P2 | docs | AI (fakes), ingestion, integration, host test, deployment (Phase P) | `docs/runbooks/README.md` |
| OBS-07 | B9, B11 | all modules | integration | `docs/security/threat-model.md` |

## Infrastructure and deployment

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| INF-01 | B12 | deploy | CI check, deployment (Phase P) | `docs/deployment/azure.md` |
| INF-02 | B12 | deploy | CI check, deployment (Phase P) | `docs/deployment/teardown.md` |
| INF-03 | B12 | deploy | CI check, deployment (Phase P) | `docs/deployment/azure.md` |
| INF-04 | B12 | deploy | CI check, script, deployment (Phase P) | `docs/deployment/azure.md` |
| INF-05 | B12 | deploy | CI check | `docs/deployment/azure.md` |
| DEP-01 | B12, B13 | deploy | script | `docs/deployment/azure.md` |
| DEP-02 | B12 | deploy | script, deployment (Phase P) | `docs/deployment/azure.md` |
| DEP-03 | B12 | deploy | script, deployment (Phase P) | `docs/deployment/azure.md` |
| DEP-04 | B12 | deploy | script, deployment (Phase P) | `docs/deployment/azure.md` |
| DEP-05 | B12 | deploy | script, deployment (Phase P) | `docs/deployment/azure.md` |
| DEP-06 | B12 | deploy | script, deployment (Phase P) | `docs/deployment/azure.md` |
| DEP-07 | B12 | deploy | script, deployment (Phase P) | `docs/deployment/azure.md` |
| DEP-08 | B12 | docs | CI check | `docs/reference/deploy-flags.md` |
| TDN-01 | B12 | deploy | script, deployment (Phase P) | `docs/deployment/teardown.md` |
| TDN-02 | B12 | deploy | script, deployment (Phase P) | `docs/deployment/teardown.md` |
| TDN-03 | B12 | deploy | script, deployment (Phase P) | `docs/deployment/teardown.md` |
| K8S-01 | B6, B12 | Api, deploy | API, CI check, host test | `docs/deployment/helm.md` |
| K8S-02 | B12 | deploy | host test | `docs/deployment/helm.md` |
| K8S-03 | B12, F1 | scripts | host test | `docs/deployment/helm.md` |
| K8S-04 | B13 | Dockerfile, workflows | host test, CI check | `docs/development.md` |
| LOC-01 | B1, B12 | deploy | host test | `docs/deployment/docker-compose.md` |
| LOC-02 | F1 | docs | gate review | `README.md` |
| LOC-03 | B12 | deploy | host test, API | `docs/deployment/docker-compose.md` |

## Continuous integration and delivery

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| CI-01 | B1, B2, B7, B12 | workflows | CI check | `docs/development.md` |
| CI-02 | B13 | workflows | CI check, accuracy | `docs/accuracy.md` |
| CI-03 | B13 | workflows | CI check | `docs/development.md` |
| CI-04 | B13 | workflows, scripts | CI check, script, ingestion | `docs/development.md` |
| CI-05 | B13 | workflows | CI check | `docs/deployment/azure.md` |
| CI-06 | B13 | workflows | CI check | `docs/development.md` |
| CI-07 | B13 | workflows | CI check | `docs/development.md` |
| CI-08 | B13 | workflows | gate review | `docs/development.md` |
| CI-09 | F1 | docs | gate review | `README.md` |
| CI-10 | B13 | workflows, scripts | CI check, script, host test | `docs/development.md` |
| CI-11 | F1 | workflows, scripts, specs | CI check, script | `docs/development.md` |

## Testing

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| TST-01 | B1, F1 | tests | gate review | `docs/specification/testing.md` |
| TST-02 | B4 | tests | accuracy, gate review | `docs/accuracy.md` |
| TST-03 | B4, B6, B8 | tests | API, gate review | `docs/development.md` |
| TST-04 | C1, C2, C3, C4, E1, E2 | tests | licensed tier | `docs/development.md` |
| TST-05 | B1, F1 | tests | gate review | `docs/specification/testing.md` |
| TST-06 | B7 | Web | gate review | `docs/development.md` |
| TST-07 | B4, F1 | tests | CI check, accuracy | `docs/accuracy.md` |
| TST-08 | B4, F1 | docs | gate review | `docs/known-limitations.md` |
| TST-09 | B2 | scripts | integration | `docs/development.md` |
| TST-10 | B4, B6 | Engine, Api | CI check, API | `docs/reference/rule-coverage.md` |

## Documentation

| ID | Milestone | Planned code | Planned tests | Planned document |
| --- | --- | --- | --- | --- |
| DOCS-01 | F1 | docs | gate review, CI check | `README.md` |
| DOCS-02 | F1 | docs | gate review | `README.md` |
| DOCS-03 | B1, B13 | workflows | CI check | `docs/development.md` |
| DOCS-04 | A2, B2, F1 | docs | CI check | `docs/development.md` |
| DOCS-05 | F1 | docs | CI check | `docs/data-pipeline.md` |
| DOCS-06 | B7 | Web | CI check | `docs/development.md` |
| DOCS-07 | A2, B2, F1 | docs | gate review, CI check | `docs/development.md` |

## Related

- [Functional requirements](requirements.md)
- [Non-functional requirements](non-functional-requirements.md)
- [Testing strategy](testing.md)
