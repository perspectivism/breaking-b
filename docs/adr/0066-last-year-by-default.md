# 0066: Last year's prices load by default, after this year's

- **Status:** Accepted
- **Date:** 2026-12-23
- **Affected scope:** ADM-03, ADM-10, ING-08, ING-22

## Context and problem statement

A new instance loaded this calendar year's and the next one's files. An Admin could add earlier years, and pricing an older date offered to load what it needed. A claim can be filed up to one calendar year after the date of service ([42 CFR 424.44(a)(1)](https://www.ecfr.gov/current/title-42/section-424.44)), so a biller regularly prices last year's services, most of all in January. The maintainer asked whether last year should be loaded without asking.

A dataset loaded all its years at once, so adding a year made every dataset after it wait: the first price of a new instance would come later.

## Considered options

1. **Keep this year only,** and load an older date when someone prices it.
2. **Load last year too, dataset by dataset.** Simple, but today's prices wait for files that no price for today needs.
3. **Load last year too, after every dataset has this year's.**

## Decision outcome

Option 3.

- **Default.** `yearsBack` is 1. A saved setting stays as it is.
- **Order.** A check first brings each dataset up to date for this year and later ones. Then it loads the earlier years of the window, the datasets that price most claims first and each one's newest release first, so a release is compared with the one right after it ([ADR 0060](0060-change-checks-report.md)). A license accepted meanwhile is still answered between two files.
- **Setup and the bar** follow this year first: prices open as they did. While this year loads, the bar's heading names the earlier years as next. Then the bar starts again for them, with its own heading and percentage, and says that this year is ready and why they load.
- **A wider window takes effect at the next hourly check,** not only when each dataset's next check is due.
- **The screens offer 2025 and later only,** up to three years back. A load of 2023 to 2025 from cms.gov (2026-12-24) found no Healthcare Common Procedure Coding System (HCPCS) code list for 2023, so nothing had a price that year. It held six equipment files from before October 2024, whose layout or link the definition does not read. The REST API, a settings import and a load on demand still take older years.
- **Setup names the years** ("2025", not "1 year"), and says where to change its choices later.

### Consequences

- Good: a claim from last year prices without anyone asking for its data.
- Bad: a new instance downloads more. One measured load from cms.gov (2026-12-23) brought in this year's and next year's files in 19 minutes, and 2025's 35 files in 4 more, before the newest-first order. An Admin who does not need them sets **Earlier years to load** to **None**.
- Bad: most source definitions read releases from 2026 only, the first year whose layouts were checked, so in 2026 last year brings prices for ambulance, equipment and supplies, and Part B drugs only. Setup and Settings say so. From January 2027 last year is complete. The maintainer decided on 2026-12-24 not to add the other 2025 files: after 2026 a claim for a 2025 service can be filed only under an exception.

## Related

- [ADR 0045: One-click data and grounded gaps](0045-one-click-data-and-grounded-gaps.md)
- [ADR 0065: Pricing while the first files load](0065-first-load.md)
- [Data pipeline](../data-pipeline.md)
- [First-run setup](../deployment/first-run.md)
