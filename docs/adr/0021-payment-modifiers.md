# 0021: CPT payment modifiers from CMS's manual, confirmed by an Admin

- **Status:** Accepted
- **Date:** 2026-12-09
- **Affected scope:** MOD-01, MOD-03, CPT-01, CPT-06, CPT-07, CPT-10, ING-07, ING-20, ADM-10, EXP-09; B8, C1, C3, E1, E2

## Context and problem statement

Some Current Procedural Terminology (CPT) modifiers change what Medicare pays. The engine must know which modifier triggers which payment rule, and the repository holds no CPT content, modifiers included.

## Considered options

1. Put the modifiers in the source code: nothing to download or confirm. Whether modifiers alone are protected is disputed, the license that covers CPT on CMS's site restricts redistribution, and a public repository cannot take them back.
2. Have each operator write a mapping file
3. Read them from the Centers for Medicare & Medicaid Services (CMS) manual, for an Admin to confirm

## Decision outcome

Option 3, chosen by the maintainer on 2026-12-09.

- **Source code** names each payment rule and holds its percentages, dates and CMS source, but no CPT modifier.
- **Source:** the Medicare Claims Processing Manual, public on CMS's site: [chapter 23](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c23.pdf) labels fee schedule fields with their modifiers, and [chapter 12](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c12.pdf) has others. Breaking B reads them only once CPT content is enabled, and keeps the result in the operator's database. Removing CPT content removes it, and while the permission is withdrawn (CPT-10) its rules are unpriced.
- **Confirmation:** one administration screen lists every rule with the modifier found, the manual's words and a link to the page. The Admin can change or fill in any modifier and confirms all at once. It rejects what is not a valid modifier and warns when two rules share one. Until confirmed, or left blank, a rule's lines are unpriced.
- **Changed by an Admin:** kept beside CMS's value, with who and when, and labeled on results. A later manual never overwrites it; if CMS's value changes, the Admin chooses. Percentages cannot be changed.
- **Each new version of the manual** is compared with the confirmed list. A missing or changed modifier, or an unexpected one shared by two rules, holds the update; the confirmed list keeps pricing. A new payment modifier is reported.
- **A CPT modifier without a confirmed rule** is never ignored: its line is unpriced, with the reason. Modifiers that CMS says change no amount are such rules too.

### Consequences

- Good: no exception to the CPT rules or their guard.
- Good: every modifier traces to CMS or to a named Admin.
- Bad: reading a document can fail when CMS rewords it. It then holds the update.
- Bad: the first reading has no earlier one to compare with. The Admin's confirmation, and the fee files where they have the same modifier, stand in for it.
- Bad: the manual can lag behind a final rule, so each year's rule still needs a review. Two rules need another source: terminated procedures in surgical centers (chapter 14) and the 2027 same-day reduction (the final rule).

## Related

- [Data licensing](../data-licensing.md)
- [Physician fee schedule](../payment-systems/physician-fee-schedule.md)
