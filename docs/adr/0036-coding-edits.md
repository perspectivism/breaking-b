# 0036: Coding edits in memory, applied before the rules across lines

- **Status:** Accepted
- **Date:** 2026-12-12
- **Affected scope:** CODE-07, ENG-08, ENG-09, ENG-10, ENG-11, EXP-08, ING-20, EDI-14, DB-03; C3

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

The National Correct Coding Initiative (NCCI) publishes three kinds of edit each quarter: procedure-to-procedure (PTP) pairs, medically unlikely edits (MUEs) and add-on code edits. The PTP tables are large: the practitioner table for January 2027 has 2,641,856 rows in four files, the outpatient hospital table 1,871,935 (counted in the licensed tier). ENG-08 prices from memory with no query per request, and Phase A left open whether the edits fit (question 6). ENG-10 asks for findings that change an amount only where CMS documents the effect.

## Considered options

1. Keep the PTP edits in PostgreSQL and query them per request.
2. Load every row of every release into memory.
3. Load into memory only the rows in effect on some date the release prices, in a compact form, and only the settings a payment system uses.

## Decision outcome

Option 3.

- **What is loaded.** For each release, the rows in effect on some date it prices: 1,727,946 practitioner rows of the January 2027 table. _Amended 2026-12-26:_ the outpatient hospital tables are held too, 1,401,233 rows, now that hospital claims are tested against them.
- **Form.** Codes become numbers within the release; a pair is one key in a sorted array, with its row number in an array beside it. A lookup is a binary search. _Amended 2026-12-26:_ the key is 32 bits, and the dates, indicator and rationale, which few combinations of repeat over a whole table, are held once each: 12 bytes an edit, where it was 22.
- **Measured.** 1,727,946 PTP edits over 20,000 codes hold 21.1 mebibytes (MiB) once built (37.2 before 2026-12-26), and 1,401,233 hold 16.7, measured with `GC.GetTotalMemory` by `EditMemoryTests` on made-up edits in the same numbers. Loading reads a release's rows one at a time and sorts them, so the peak while a snapshot loads is higher; it was not measured. Bundles that name the same release share its edits, so the next bundle and the older ones kept for replay (up to four, ADR 0008) read and hold them once. _Amended 2026-12-31:_ the quarters share them too, since nearly every pair is in both ([ADR 0086](0086-coding-edit-pairs-stored-once.md)).
- **Parts.** CMS splits each table into files; each loads as a release that names the whole, and the parts serve only together (ING-20).
- **Order.** The edits run before the reductions and other rules across lines, as claims processing does: a denied line takes no part in ranking.
- **Effects.** CMS documents these ([NCCI Policy Manual for Medicare, 2027](https://www.cms.gov/files/document/medicare-ncci-2027-policy-manual-ch1.pdf), chapter I, sections E, V and W; [introduction](https://www.cms.gov/files/document/medicare-ncci-2027-policy-manual-introduction.pdf)): the column two code of a PTP pair is denied unless a modifier bypasses an edit that allows it; units above a claim line MUE deny the line; units above a date of service MUE deny every unit of the code that day. None may be billed to the patient. An add-on code without a primary code is a finding that changes no amount: CMS says it is "rarely eligible" for payment, not never (section W). _Amended 2026-12-18:_ a type 1 add-on code whose primary codes on the claim are all denied is denied too (section R), and XE, XP, XS and XU bypass a PTP edit from either line from July 1, 2019 ([Transmittal 2259](https://www.cms.gov/regulations-and-guidance/guidance/transmittals/2019downloads/r2259otn.pdf)).
- **A code's own edits.** The worksheet line lists the code's MUE and add-on code edit from the same tables before pricing, as reference information, and no PTP pairs (CODE-07, maintainer's decision of 2026-12-12).
- **Hospital claims.** _Added 2026-12-26:_ the lines the edits deny are worked out for the claim before its lines are rated, since packaging and the multiple procedure discount leave them out ([coding edits](../payment-systems/coding-edits.md#how-breaking-b-applies-them)).
- **What is not seen.** Units on other claims for the same day (`requires_claim_history`), except in a bulk file where claims link (EDI-14); a CPT modifier's effect on a PTP edit until an Admin confirms it (ADR 0021).

### Consequences

- Good: pricing stays free of database queries.
- Good: a denied line does not change the ranking of the others.
- Bad: memory grows with each quarter loaded, since 2026-12-31 only by the pairs CMS adds.
- Bad: the CPT content setting and the releases waiting for a license are read with the bundle, as held releases are; a change to either shows when the next bundle is published.
- Bad: rows deleted before a release's first date are not in memory, so a date outside its dates needs the release that prices it.

## Related

- [Coding edits](../payment-systems/coding-edits.md)
- [ADR 0008: Pricing from memory](0008-pricing-from-memory.md)
- [ADR 0021: CPT payment modifiers](0021-payment-modifiers.md)
- [ADR 0086: Each coding edit pair is stored once](0086-coding-edit-pairs-stored-once.md)
