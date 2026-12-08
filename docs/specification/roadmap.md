# Roadmap

The order of work and why. Milestone criteria are in [Spec 2, section 27](../../specs/02-application/spec.md#27-milestones).

Abbreviations: application programming interface (API), Centers for Medicare & Medicaid Services (CMS), comma-separated values (CSV), Current Procedural Terminology (CPT), electronic data interchange (EDI), Model Context Protocol (MCP).

## Contents

- [Priorities](#priorities)
- [Order](#order)
- [Decisions needed](#decisions-needed)
- [Later](#later)
- [Related](#related)

## Priorities

For business users:

1. **Proven accuracy.** Each payment system ships with tests against official amounts, and the results are published prominently.
2. **API, bulk and EDI pricing.** Businesses price many lines inside their own systems.
3. **Hospital outpatient pricing (OPPS).** The Outpatient Prospective Payment System has the most complex rules, so it builds on the rest.

If time runs short, a lower priority gives way to a higher one, and a payment system without proof is labeled unverified, never presented as proven.

## Order

```mermaid
flowchart LR
  subgraph R1[R1: platform]
    B1 --> B2 --> B3 --> B4 --> B5 --> B6 --> B7 --> B8 --> B9 --> B10 --> B11 --> B12 --> B13
  end
  subgraph R2[R2: professional services]
    C1 --> C2 --> C3 --> C4
  end
  subgraph R3[R3: facilities]
    E1 --> E2
  end
  subgraph R4[R4: reconciliation]
    G1
  end
  B13 --> C1
  C4 --> E1
  E2 --> G1
  G1 --> F1[F1: release readiness] --> host{{Maintainer: host test}} --> pub{{Maintainer: publish and deploy}} --> P[Phase P: tests on Azure]
```

| Release | Milestones | Serves priority | Delivers | Main risk |
| --- | --- | --- | --- | --- |
| R1 | B1 to B5 | 1 | Data, engine, equipment, ambulance and drug prices, proven | File terms (ING-20) not yet recorded |
| R1 | B6 to B9 | 2 | API, MCP, web app, sign-in, CSV and 837P | Upload privacy |
| R1 | B10 to B13 | Supports both | Explanations, monitoring, packaging, releases | Azure details seen only in documentation |
| R2 | C1 to C4 | 1 | Physician, anesthesia, laboratory, edits, one contractor | Order of adjustments; CPT license |
| R3 | E1, E2 | 3 | Surgical centers, hospital outpatient, 837I | Complexity; hospital-specific data |
| R4 | G1 | 2 | 835 reconciliation | Sources for amounts not settled |

Within R1, pricing (B4, B5) comes before any screen so that accuracy is settled first. Most of R1's amounts need no license, so the whole platform is proven before R2 depends on one.

## Decisions needed

| By | Decision | Who |
| --- | --- | --- |
| B10 | Web search display terms; local Foundry sign-in | Agent, from sources |
| B12 | [Custom domain and certificate](../open-items.md#decisions) | Maintainer |
| B12 | [Availability target](../open-items.md#decisions) | Maintainer |
| G1, best before | [Sources for 835 amounts](../open-items.md#decisions) | Maintainer |

## Later

Not built in this run, and each needs a decision record first: [other Part B systems](../adr/0016-payment-scope.md), starting with vaccines; price statistics from hospital files or a licensed charge dataset; links to coverage policies; email notices; GitHub Codespaces.

## Related

- [Definition of done](releases.md)
- [Risks](risks.md)
- [Scope](scope.md)
