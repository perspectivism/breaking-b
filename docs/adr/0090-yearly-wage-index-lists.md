# 0090: CMS's yearly wage index lists, until a hospital's record for the year is out

- **Status:** Accepted
- **Date:** 2027-01-02
- **Affected scope:** PS-06, PS-OPPS, ING-01, ING-17; F1

## Context and problem statement

A hospital that the outpatient prospective payment system (OPPS) impact file leaves out is priced from its Provider Specific File (PSF) record, as the OPPS Pricer of the Centers for Medicare & Medicaid Services (CMS) prices it ([decision 0044](0044-hospitals-outside-the-impact-file.md)). Two values must come from a record of the year of service: last year's wage index, from which a decrease is capped at 5 percent, and the special wage index of a hospital the transitional exception covers, whose index fell by more than 14.2625 percent since 2024 and which is paid as if it were 85.7375 percent of 2024's (91 FR 70284, section II.C).

CMS posts the PSF about quarterly. In the first months of a year most records are still last year's, so every such hospital's wage-adjusted lines had no estimate, and a hospital new to the exception was priced too low. CMS's [annual policy files](https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/annual-policy-files/2027) list both values for the year, by hospital, from the day the rule is out.

## Considered options

1. **Wait for the PSF.**
2. **The lists always win over the record.** A contractor can correct a hospital's record during the year; the lists are published once.
3. **A record dated in the year of service decides; until there is one, the lists do.**

## Decision outcome

Option 3.

- **Source.** `opps-wage-index` reads both lists of each year's file: the prior year's wage index, and the special wage index of the excepted hospitals.
- **Special wage index.** With a record from an earlier year, the year's list gives it, and it is used as it is. A hospital whose old record has special payment indicator 1 or 2, and which the year's list leaves out, stays unpriced: contractors use the indicator for other reasons too, and last year's index is not this year's.
- **The 5 percent cap.** With a record from an earlier year, the year's list gives the prior year's index. A hospital the list leaves out has no cap: CMS's notes with the file say that contractors leave the field blank for it.
- **Impact file.** It still wins for every hospital it lists. In 2027 it has the special index of 50 of the 55 excepted hospitals already; the other five are in Puerto Rico.

**Why the lists can stand in:** on 2027-01-02, of the 696 hospitals on 2026's prior-year list that the 2026 impact file leaves out and that have a PSF record from 2026, 650 had the list's index in the record, and all 61 special wage indexes matched.

### Consequences

- Good: these hospitals are priced from January 1, and the trace names the list and row used.
- Good: nothing changes once a hospital's record for the year is loaded.
- Bad: for about 1 in 15 hospitals the contractor's record later gives another prior-year index, so an early estimate can differ where the cap applies.
- Bad: hospitals reclassified to another area (indicators Y and D) still have no wage-adjusted estimate.

## Related

- [Decision 0044: hospitals outside the impact file](0044-hospitals-outside-the-impact-file.md)
- [OPPS](../payment-systems/opps.md#how-breaking-b-prices-it)
- [Known limitations](../known-limitations.md)
