# 0077: Nutrition fees serve the rest of their year

- **Status:** Accepted
- **Date:** 2026-12-27
- **Affected scope:** PS-DME, ING-04, ENG-11, EXP-03

## Context and problem statement

The Centers for Medicare & Medicaid Services (CMS) publishes the fees for parenteral and enteral nutrition in a file of its own, inside some of a year's equipment archives: January's, and one that corrects it. The other archives have none. A release is otherwise a complete replacement of the one before, so a feeding pump would have a price in January and none in April.

## Considered options

1. **A release without the file takes the fees of the newest earlier release of the same calendar year.**
2. **A dataset of its own.** The file has no page or archive of its own to find, and two datasets would read one archive.
3. **Copy the fees into each later release when it loads.** The stored rows would name an archive that does not hold them.

## Decision outcome

Option 1. The fees are updated once a year ([42 Code of Federal Regulations (CFR) 414.102](https://www.ecfr.gov/current/title-42/section-414.102), retrieved 2026-12-27), so they never cross into another year. The trace names the release whose file the amount is in. Where no release of the year with the file is loaded, the line says that the fees are not loaded, not that the code has no price.

### Consequences

- Good: every amount leads to the row it came from.
- Bad: rolling back January's release also takes the fees from the releases after it.

## Related

- [Equipment and supplies](../payment-systems/dmepos.md#parenteral-and-enteral-nutrition)
- [Decision 0076: A place of service for critical access hospitals](0076-critical-access-hospitals.md)
