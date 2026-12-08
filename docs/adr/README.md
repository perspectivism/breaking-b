# Architecture decision records

Why Breaking B is built as it is. Each architecture decision record (ADR) gives its status and what it affects; a changed decision is a new record that supersedes the old one. From milestone B1 this index is generated and checked in continuous integration.

| Record | Status | Affected scope |
| --- | --- | --- |
| [0001: Shared guard scripts for hooks and continuous integration](0001-shared-guard-scripts.md) | Accepted | Spec 1 D1, D4, D6 (guard lock); Spec 2 milestones that run or change the guards, the host test (Spec 2 K8S-03) and its use of `check-host-config.sh` |
| [0002: Dev container topology](0002-dev-container-topology.md) | Accepted | Spec 1 D2, D5; Spec 2 A0, LOC-01, LOC-03, TST-09, K8S-03 |
| [0003: No Bash sandbox inside the dev container](0003-container-without-bash-sandbox.md) | Accepted | Spec 1 D2; Spec 2 A0 |
| [0004: AGPL-3.0-only, with dual licensing](0004-license.md) | Accepted | LIC-01, LIC-02, LIC-07, LIC-08; B1, B13, F1 |
| [0005: Modular monolith in one image](0005-modular-monolith.md) | Accepted | ARC-01 to ARC-05, MCP-01; B1, B6, B12 |
| [0006: PostgreSQL as the only data service](0006-postgresql.md) | Accepted | DB-01 to DB-10, BULK-04, ARC-03, SCL-04, SCL-12; B2, B9, B12 |
| [0007: DbUp with an advisory lock for migrations](0007-migrations.md) | Accepted | DB-05; B2, B12, F1 |
| [0008: Pricing from memory, with shared rate limits in PostgreSQL](0008-pricing-from-memory.md) | Accepted | ENG-08, SCL-05, SCL-11, API-03, BULK-03, CPT-10; B4, B6, B12, C3 |
| [0009: What is kept from uploads](0009-upload-privacy.md) | Accepted | BULK-01, BULK-05, BULK-08, EDI-14, RCN-04, API-03, OBS-07, SEC-04; B7, B9, C3, E2, G1 |
| [0010: In-house EDI reader](0010-edi-parser.md) | Accepted | EDI-04, EDI-06 to EDI-14, RCN-04; B9, E2, G1 |
| [0011: Entra sign-in for people, programs and MCP clients](0011-sign-in.md) | Accepted | IAM-01 to IAM-08, ADM-07, MCP-01, MCP-03, K8S-01; B6, B8, B12, P1 |
| [0012: Foundry through the OpenAI .NET library](0012-foundry.md) | Accepted | AI-01 to AI-16, ADM-11, SEC-02; B10, P4 |
| [0013: Interface styling and charts without libraries](0013-user-interface.md) | Accepted | DSN-01 to DSN-09, RESP-01 to RESP-05, A11Y-01, SEC-07; B1, B7, B9, G1 |
| [0014: Hosting on AKS](0014-aks-hosting.md) | Accepted | INF-01, K8S-01, K8S-02, SCL-01 to SCL-03, SEC-12, DB-09, CI-05; B12, P1, P3 |
| [0015: Trusting mapping packs, images and secrets](0015-supply-chain.md) | Accepted | ING-15, SEC-05, SEC-13, INF-01, CI-04; B2, B12, B13 |
| [0016: Payment systems and the first contractor](0016-payment-scope.md) | Accepted | PS-01, PS-09, ING-20; R1 to R3, C4 |
| [0017: In-app notices and webhooks; no email](0017-notifications.md) | Accepted | ING-07, ING-13, ADM-10, OBS-05; B2, B8 |
| [0018: Prometheus and Grafana in the cluster](0018-observability.md) | Accepted | OBS-01 to OBS-07, K8S-01, INF-01; B11, B12 |
| [0019: Zone redundancy](0019-zone-redundancy.md) | Proposed | SCL-14; B12 |
| [0020: No table partitioning yet](0020-partitioning.md) | Accepted | SCL-14, DB-03; B2, B9, B12 |

## Related

- [Technical specification](../specification/README.md)
- [Spec 2, architecture](../../specs/02-application/spec.md#18-architecture)
