# 0016: Payment systems and the first contractor

- **Status:** Accepted; partly superseded by [ADR 0055](0055-vaccine-administration.md)
- **Date:** 2026-12-08
- **Affected scope:** PS-01, PS-09, ING-20; R1 to R3, C4

## Context and problem statement

PS-01 asks whether an important Part B payment system is missing from the spec. PS-09 needs a first Medicare contractor.

## Considered options

| System | Considered |
| --- | --- |
| [Dialysis](https://www.cms.gov/medicare/payment/prospective-payment-systems/end-stage-renal-disease-esrd) | Not now |
| [Federally qualified health centers](https://www.cms.gov/medicare/payment/prospective-payment-systems/fqhc_pps), and rural health clinics | Not now |
| [Home infusion therapy](https://www.cms.gov/medicare/payment/fee-for-service-providers/home-infusion-therapy) | Not now |
| [Opioid treatment programs](https://www.cms.gov/medicare/payment/opioid-treatment-program) | Not now |
| [Part B vaccines](https://www.cms.gov/medicare/payment/part-b-drugs/vaccine-pricing) | Not now; the likeliest first addition |

## Decision outcome

Add none (vaccine administration was added later, [decision 0055](0055-vaccine-administration.md)). Each has its own rules, not yet researched, and proving the planned systems comes first. A code that only such a system pays is shown as unsupported, never as $0.

**First contractor:** First Coast (Florida), chosen by the maintainer on 2026-12-08. It publishes contractor-priced fees. Other contractors' services stay unpriced, with the reason.

### Consequences

- Good: effort stays on accuracy.
- Bad: some Part B services stay out of reach.

## Related

- [Phase A questions](../specification/phase-a-questions.md#data-and-payment-rules)
- [Roadmap](../specification/roadmap.md)
