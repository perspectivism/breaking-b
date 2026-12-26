# 0075: Each side of a facility's patient is priced for what it bills

- **Status:** Accepted
- **Date:** 2026-12-26
- **Affected scope:** ADJ-07, ADJ-10, ENG-09, PS-04, PS-08

## Context and problem statement

[Decision 0074](0074-claim-total.md) gives the hospital, the surgical center and the clinician each a claim and a total. The physician fee schedule pays both sides: the clinician, and the hospital for services the Outpatient Prospective Payment System (OPPS) leaves to it (status indicator A). It priced a line once and gave the amount to one of them, which was wrong in three ways: the hospital's amount took the facility rate and the clinician's reductions; a test with a technical and a professional component was paid whole to one side; and a surgical center's implanted device was priced again as a supplier's.

The Medicare Claims Processing Manual says:

- Contractors pay the non-facility rate "on institutional claims for services performed in the provider's facility" ([chapter 5](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c05.pdf), 10).
- Global billing "is not permitted for services furnished in provider outpatient departments" for mammography, and the hospital is paid the technical component ([chapter 18](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c18.pdf), 20.3). The technical component for any hospital patient is the hospital's ([chapter 13](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c13.pdf), 20.2.1).
- For a service on a surgical center's lists, contractors deny the technical component and the service billed whole from anyone but the center, and separately billed implantable devices ([chapter 14](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c14.pdf), 10.4 and 60.2).

All retrieved 2026-12-26.

## Considered options

1. **A payment system splits a line into the parts it pays, and the engine prices each part.**
2. **A second physician fee schedule system for hospitals.** Two systems would share one ID, which the catalog, supplied rates and results use to tell systems apart.
3. **Ask the reader to enter a component modifier.** Correct once entered, wrong until then, and the reader enters one line for what two claims bill.

## Decision outcome

Option 1.

- **The hospital's part** is priced at the non-facility rate, without the practitioner type, participation, Merit-based Incentive Payment System (MIPS) adjustment and Alternative Payment Model (APM) status entered, and follows the hospital's coding edits. Its rules across lines, such as the therapy reduction, see only the hospital's lines.
- **A test with both components** entered without a modifier is two parts: technical to the facility, professional to the clinician. The label on each says so.
- **An implanted device** the surgical center is paid for, on its own or within the procedure, has no equipment estimate.
- **One deductible.** The patient has one for the year, whoever bills: what the facility's claim takes is not left to the others. Which claim Medicare processes first is not known, so the facility's whole claim comes first, and a label says so. No answer about the clinician then changes what the facility's claim comes to.
- **Without CPT content**, the professional component's row is not loaded, so the clinician's part has no amount rather than the whole test's.
- **The conversion factor** for a hospital is the standard one. The higher one is only for what a qualifying APM participant furnishes ([42 U.S.C. 1395w-4(d)(1)(A)](https://www.law.cornell.edu/uscode/text/42/1395w-4)), always a clinician or a group of them ([42 U.S.C. 1395l(z)](https://www.law.cornell.edu/uscode/text/42/1395l)). A hospital cannot be one.

### Consequences

- Good: each claim's total is what that side is paid.
- Good: payment reconciliation of a hospital's claim compares with the hospital's part.
- Bad: a rate typed for a test that both sides bill is refused, since it does not say whose part it is.

## Related

- [Decision 0074: One total for each claim](0074-claim-total.md)
- [Hospital patients](../payment-systems/physician-fee-schedule.md#hospital-patients)
