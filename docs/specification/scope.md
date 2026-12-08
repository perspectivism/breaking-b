# Scope and exclusions

What Breaking B covers, what it leaves out, and in which release. The governing text is [Spec 2, section 2](../../specs/02-application/spec.md#2-scope-exclusions-and-releases).

## Contents

- [In scope](#in-scope)
- [Excluded](#excluded)
- [Releases](#releases)
- [Evaluated later](#evaluated-later)
- [Related](#related)

## In scope

Estimates of what Original Medicare Part B pays, from Centers for Medicare & Medicaid Services (CMS) data in effect on the date of service, with every step shown.

| Area | Content |
| --- | --- |
| Payment systems | Equipment and supplies, ambulance and Part B drugs; physician services, anesthesia and laboratory; surgical centers and hospital outpatient; one Medicare contractor's schedule |
| Around a price | Charge review, historical pricing, web lookup with its cache, CMS and provider price references, the Medicare data catalog |
| Ways in | The 17 [canonical entry points](../../specs/02-application/spec.md#3-canonical-entry-points); [User stories](user-stories.md) covers each |
| Claims | Comma-separated values (CSV), and electronic data interchange (EDI) files: 837P, outpatient 837I, and 835 remittances |
| Artificial intelligence (AI) | Explains, searches and proposes. It never calculates, decides or publishes |
| Operation | Azure, or Docker Compose on one machine |

## Excluded

| Not done | Because |
| --- | --- |
| Submitting, adjudicating or appealing claims | Breaking B estimates; it is not a billing system |
| Calling a claim underpaid or overpaid | Reviews flag differences for a person to investigate |
| Coverage, medical necessity and signature authenticity | They depend on the patient and the record |
| Part A, Medicare Advantage, Part D, Medigap and Medicaid | Different payers and rules |
| Storing people's pricing requests | Privacy; the one exception is a draft in the browser tab (WS-07) |
| Full EDI conformance checks and acknowledgment files | Breaking B is not a clearinghouse (EDI-08) |
| Other Part B systems, such as dialysis | Proposed in [Phase A questions](phase-a-questions.md#data-and-payment-rules); decided in an architecture decision record (ADR) at A3 |
| GitHub Codespaces | Not in this version (LOC-01) |

## Releases

| Release | Adds | Why in this order |
| --- | --- | --- |
| R1 | The whole platform, with equipment, ambulance and drugs | Needs no Current Procedural Terminology (CPT) license to prove everything end to end |
| R2 | Physician, anesthesia and laboratory; coding edits and reductions; the first contractor schedule | Needs licensed content |
| R3 | Surgical centers, hospital outpatient, 837I | The hardest rules, built on R2's |
| R4 | 835 reconciliation | Most useful once the others exist |

When each is finished: [Definition of done](releases.md).

## Evaluated later

Not built in this run, and each needs an ADR first: vaccines, rural and federally qualified health centers, and dialysis; price statistics from hospital transparency files or a licensed charge dataset; links to coverage policies that may apply.

## Related

- [Functional requirements](requirements.md)
- [Definition of done](releases.md)
- [Risks and open questions](risks.md)
