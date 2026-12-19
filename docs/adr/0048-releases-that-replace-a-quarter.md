# 0048: Releases that replace a quarter

- **Status:** Accepted
- **Date:** 2026-12-17
- **Affected scope:** ING-22, PS-PFS, PS-CLFS; F1

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

[ING-22] loads a year's releases "and any corrections". The Centers for Medicare & Medicaid Services (CMS) has published quarterly corrections under new names (pages read 2026-12-17):

- On the physician fee schedule relative value unit (RVU) files page, RVU24AR is listed after RVU24A and RVU24B. Its page says "Medicare Physician Fee Schedule rates effective March 9, 2024"; RVU24A's now says "effective January 1, 2024, through March 8, 2024". Older years have second replacements, such as RVU18AR then RVU18AR1, and list some replacements above the release they replace, such as RVU12AR above RVU12A.
- On the clinical laboratory fee schedule files page, 25CLABQ3V2 took the place of the third quarter 2025 row, at the same address.

The physician source read only names such as RVU27A, so it skipped them, and of two releases for the same dates, the one listed lower on a page was taken as the older. H.R. 1520, an enrolled bill of December 2026, changes physician fee schedule payment and the floor of the work geographic practice cost index (GPCI) for January 1 through March 31, 2027, after CMS published RVU27A on 2026-12-08. CMS may publish the change as a replacing release.

## Considered options

- **Which release wins:** page order; a `replaces` group in the link pattern, ranked by the number in it, so a replacing release is listed after those it replaces.
- **Its dates:** the whole quarter; the day its page states, from a `startsOn` pattern, through the quarter's end.
- **A replacing release whose day cannot be read:** the whole quarter; held.
- **Applying H.R. 1520's percentages before CMS publishes:** never; Breaking B prices only from CMS's files.

## Decision outcome

- **A `replaces` group ranks replacing releases.** A release whose link matches it is listed after the releases for the same period that rank lower, and outranks them where they overlap, whatever the page order and whichever check found it first: none ranks 0, RVU27AR 1, RVU27AR1 2. The clinical laboratory source ranks a version such as V2 the same way. The rank is kept with the release (`replaces`) and compared only between releases for the same year and month, so a replacement never outranks another period's release.
- **A replacing release starts on the day its page states.** The physician source reads "effective" and a date on a replacing release's own page; the release covers its quarter from that day, and the one it replaces keeps the days before. The day is kept with the release (`starts_on`); a revision takes the day its page states then, and a page that states another day for the same file makes a revision too. A day outside the quarter, or no day Breaking B can read, holds the release with that reason: the days it replaces would be unknown.
- **A revision that starts later than the revision in use is held for validation.** A revision takes back no dates, so the earlier revision would keep the days between; a person says whether that is meant. Likewise, a correction of RVU27A posted after RVU27AR is published is held, as any correction to a release since replaced is.
- **H.R. 1520 is not applied by Breaking B.** Until CMS publishes files that apply it, estimates for January 1 through March 31, 2027 come from files published before it. On 2026-12-17 CMS published them, not as RVU27AR but as a new version of RVU27A, which loads as a revision ([physician fee schedule](../payment-systems/physician-fee-schedule.md#conversion-factors)).
- Good: a correction CMS publishes under a new name loads at once, with the dates its page states.
- Bad: the day comes from the page's wording. If CMS words it differently, the release is held until a source definition, which a mapping pack can deliver, reads the new wording.

## Related

- [Data pipeline](../data-pipeline.md#source-definitions)
- [Physician fee schedule](../payment-systems/physician-fee-schedule.md)
- [Clinical laboratory fee schedule](../payment-systems/clinical-lab.md)
- [Open items](../open-items.md)

[ING-22]: ../../specs/02-application/spec.md#71-handling-cms-changes-layered
