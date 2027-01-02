# 0089: A license acceptance continues when only the copyright year changes

- **Status:** Accepted
- **Date:** 2027-01-01
- **Affected scope:** CPT-04, CPT-10, ADM-06, ING-21; adds to [ADR 0026](0026-administration.md)

## Context and problem statement

The Centers for Medicare & Medicaid Services (CMS) shows the American Medical Association's (AMA) license for Current Procedural Terminology (CPT) before some of its files. An Admin accepts that text once. Breaking B compared the accepted text with the one CMS shows by checksum, so any change withdrew the permission: CPT codes, their prices and their descriptions stopped for everyone until an Admin accepted again.

On 2027-01-01 CMS changed the years of the text's copyright notice from "1995 - 2025" to "1995 - 2026", and nothing else. Every instance that checked for files that day turned CPT codes off, on the day the new year's prices took effect. The same can happen every January.

## Considered options

1. Ask again after every change.
2. **Ask again after every change except one to the years of the copyright notice.**
3. Show the change, and keep the permission for some days whatever changed.

## Decision outcome

Option 2, decided by the maintainer.

- **The same terms.** Two texts state the same terms when they are equal once the years that directly follow "copyright" or "©" are taken out, with or without a "(c)" between. A "(c)" alone can label a clause, so a year after it is a term. Any other difference, a date elsewhere in the text included, is a new text.
- **Both texts are kept.** The comparison reads the accepted text and the one CMS shows from the database. If either is missing, they count as different.
- **One rule.** The function `release.same_terms` decides it for serving, downloads, the license pages and contractors' terms.
- **The record.** The acceptance keeps the checksum of the text that was read and accepted. When a text with only a new year is first read, the audit log records both checksums.

Option 1 turns off a working instance for a change that alters no right or duty. Option 3 serves CPT content under terms nobody accepted.

The Status page also names one cause once: files that only wait for the license are counted in the license's message.

### Consequences

- Good: CPT codes keep working over the new year.
- Good: an acceptance withdrawn by the 2026 change holds again after the upgrade, since both texts are kept.
- Bad: a copyright notice written in another form, such as the year after the owner's name, still asks again.
