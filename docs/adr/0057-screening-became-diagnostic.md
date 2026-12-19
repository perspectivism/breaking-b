# 0057: The lower coinsurance when a colorectal screening became diagnostic

- **Status:** Accepted
- **Date:** 2026-12-19
- **Affected scope:** ADJ-06, MOD-03, EXP-08; F1

## Context and problem statement

When a colorectal cancer screening becomes diagnostic or therapeutic, the patient owes no deductible and a lower coinsurance: 15 percent through 2026, 10 percent from 2027 through 2029 and none from 2030 (42 CFR 410.152(l)(5)(i)). Modifier PT marks it. Breaking B gave this to the line with PT when it was a procedure, left the coinsurance of anesthesia and sedation unknown ([decision 0052](0052-preventive-services.md)), and did not read PT on hospital outpatient claims.

An independent review (2026-12-19) found that the Centers for Medicare & Medicaid Services (CMS) applies it more widely:

- [Transmittal R11772OTN](https://www.cms.gov/files/document/r11772otn.pdf) (2022-12-29) has contractors apply it to every listed procedure code performed that day and billed on the claim, when PT is on at least one of them. Its list is the surgery section of Current Procedural Terminology (CPT), the sedation code G0500, one anesthesia code and one other sedation code.
- The Integrated Outpatient Code Editor (IOCE) specification, 5.11, flags every line of the date with final status indicator J1 or T on a claim with PT, and CMS's Outpatient Prospective Payment System (OPPS) Pricer then caps the coinsurance at the year's percentage.
- Chapter 18 of the Claims Processing Manual, 60.1.1, repeats the transmittal's rule, and says of sedation reported with PT that "only the deductible is waived".

## Considered options

1. **Keep the line with PT alone.**
2. **Follow the transmittal and the code editor:** PT on one line covers the claim's listed services of the day.
3. **The same, with sedation's coinsurance left unknown,** because of the manual's sentence.

## Decision outcome

Chosen: option 2. The transmittal names the sedation codes among those that get the lower coinsurance, and the law covers any service furnished in connection with the screening in the same encounter. The manual's sentence is read as saying that the coinsurance is not waived in full, which is so until 2030.

- **Practitioners and ambulatory surgical centers:** PT on a line of the same practitioner's, or the same center's, claim covers that day's CPT codes that start with 1 to 6 and G0500. A line with PT of its own also gets it when it is another surgical procedure, anesthesia, or a CPT code in the section that holds sedation.
- **Hospital outpatient:** PT on any line of the date covers every service of the date paid under status indicator J1 or T. The line takes the lower of that percentage and its own copayment's share, and the inpatient deductible still caps it.
- **Lines held out of pricing** count when they have PT and the date.

### Consequences

- Good: the patient's share matches how CMS processes the claim.
- Bad: the list's anesthesia and second sedation code cannot be named in public software, so a line with either and no PT of its own gets the usual coinsurance. The manual has both reported with PT.
- Bad: PT on a service CMS does not list, such as a drug, still leaves who pays unknown.
- Bad: Breaking B does not check that the claim has a colorectal procedure that day, without which the IOCE returns a hospital's claim (edit 120).

## Related

- [Decision 0052: preventive services without cost sharing](0052-preventive-services.md)
- [Ambulatory surgical centers](../payment-systems/asc.md#cost-sharing)
- [Hospital outpatient](../payment-systems/opps.md#cost-sharing)
- [Physician fee schedule](../payment-systems/physician-fee-schedule.md#preventive-services)
