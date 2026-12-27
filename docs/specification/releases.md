# Definition of done for each release

When each release is finished. Milestones and their own criteria are in [Spec 2, section 27](../../specs/02-application/spec.md#27-milestones).

Abbreviations: Centers for Medicare & Medicaid Services (CMS), continuous integration (CI), Current Procedural Terminology (CPT), Healthcare Common Procedure Coding System (HCPCS).

## Contents

- [Every release](#every-release)
- [R1: platform](#r1-platform-b1-to-b13)
- [R2: professional services](#r2-professional-services-c1-to-c4)
- [R3: facilities](#r3-facilities-e1-e2)
- [R4: reconciliation](#r4-reconciliation-g1)
- [Related](#related)

## Every release

- Each of its milestones passed its gate, including an independent review.
- Its [traceability](traceability.md) rows are verified.
- Its accuracy tests pass, each expected value with an official source and date; what has no independent reference is labeled unverified.
- Known limitations, the accuracy report and the rule coverage matrix are current.
- No CPT content, secret or personal detail is in the repository or images.
- Nothing is published until the maintainer pushes and merges the release.

All four releases are built in this run, so F1's host test and Phase P's deployment tests run once, after R4.

## R1: platform (B1 to B13)

- A fresh local start loads the public datasets and prices equipment, ambulance and drug lines for a covered date.
- The worksheet, REST application programming interface, Model Context Protocol server and CSV jobs return the same amounts and reasons for the same request.
- A malformed or changed CMS file is held while the last release serves.
- With artificial intelligence off, search and pricing work fully.
- The Helm chart, Bicep and scripts validate without deploying.

## R2: professional services (C1 to C4)

- Physician, anesthesia and laboratory lines price, with HCPCS Level II golden masters in public CI and the licensed tier run locally.
- Every coding-edit licensing path gives its own check status.
- One contractor's schedule prices only its own jurisdiction and dates.
- Open rules in the [physician](../payment-systems/physician-fee-schedule.md#open-questions) and [anesthesia](../payment-systems/anesthesia.md#open-questions) documents are settled from a CMS source, or reported by the engine as not implemented.

## R3: facilities (E1, E2)

- Surgical center and hospital outpatient claims price with wage indexes, packaging and copayments.
- Outpatient 837I claims of bill types 13x and 85x import; others are refused.
- Rules that need a hospital's charges are flagged, not calculated.

## R4: reconciliation (G1)

- **Precondition:** a public CMS document defines the 835 amount fields. Met in G1: the 835 flat file, chapter 22 of the Claims Processing Manual and two transmittals define them ([835 field rules](../bulk-and-edi.md#835-field-rules)).
- Each comparison status is reachable in tests, and no report says a payment was wrong.

## Related

- [Scope and exclusions](scope.md)
- [Testing strategy](testing.md)
- [Traceability](traceability.md)
