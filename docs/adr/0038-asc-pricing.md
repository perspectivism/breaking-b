# 0038: An ambulatory surgical center is a setting, located by its CBSA

- **Status:** Accepted
- **Date:** 2026-12-12
- **Affected scope:** AI-04, PS-03, PS-04, PS-05, PS-08, WS-01, WS-03, ENG-03, ENG-06, ENG-09, ENG-10, ENG-13, ADJ-06, ADJ-09, EXP-08, ING-17, CPT-09, TST-04; E1

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

E1 prices ambulatory surgical center (ASC) facility payments with the wage index by core-based statistical area (CBSA) and the multiple procedure discount. An ASC's payment is separate from the physician's professional payment for the same procedure, which the physician fee schedule pays at its facility rate. PS-04 shows such payments side by side, never summed; WS-01 never shows a national base rate as an amount where location is part of the calculation, and names ASC wage indexes as such a case. Requests had a setting only for the physician fee schedule's two rates, and a ZIP code or state as location. CMS publishes the ASC wage index by CBSA and county-to-CBSA crosswalks, but no ZIP code to CBSA mapping. Which National Correct Coding Initiative (NCCI) tables apply to an ASC's claim is not stated on CMS's NCCI pages.

## Considered options

1. Show an ASC estimate for every code the addenda list, whatever the setting.
2. Add an ASC setting: in it, the ASC system applies and the physician fee schedule takes its facility rate.
3. Price ASC lines only from a separate request type.

For location: (a) a CBSA typed in; (b) a ZIP code mapped through a county crosswalk; (c) the national rate, labeled.

## Decision outcome

Option 2, with location (a).

- **Setting.** `asc` (place of service 24) joins `facility` and `nonFacility` in the Representational State Transfer (REST) application programming interface (API), the Model Context Protocol (MCP) server and the worksheet. The ASC system applies only in it, to codes the addenda list on the date; the physician fee schedule prices it at the facility rate, and offers it as a choice only for those codes. With no setting, nothing changes. Each system has its own estimate and totals. Only the physician fee schedule's rates have a setting: a supplied rate or web lookup for it in an ASC is for the facility rate, and for any other payment system has none, so it fits a line in any setting. In the ASC setting, a drug the addenda list is the ASC's alone: the Part B drug system does not price it too (chapter 14, 40).
- **Location.** `location.cbsa` takes the CBSA, or a state's two-digit rural code, as the wage index lists them. Without it, a wage-adjusted line is unavailable with `missing_input` and a required input; indicators paid at the national rate need none. Since E2, a ZIP code places the line in a CBSA when no CBSA is entered ([decision 0041](0041-zip-code-areas.md)).
- **Indicators.** Each payment indicator in addendum DD1 is wage adjusted, paid at the national rate, contractor priced, packaged, unpaid, or not priced, per [the payment system page](../payment-systems/asc.md#payment-indicators). An indicator not on that list is not priced, so a new one is never guessed.
- **Rules.** Half the rate is wage adjusted, then units, the lesser of the charge, and the multiple procedure discount last, ranked by the running amount, which is the lower of the charge and the amount, as the manual says (chapter 14, 40.5); 42 CFR 416.172(e) ranks by the national rate instead. An ancillary service without a surgical procedure that day in the request is checked as skipped, since one may be on another claim.
- **Reported, not applied.** Quality reporting (rates assume it was met), payment rules for other Level II modifiers. Non-opioid alternatives and indicator L6 leave the line unpriced. Modifiers FB and FC [take the device's part off the rate](../payment-systems/asc.md#device-credits). NCCI edits and modifier PT were added by [decision 0054](0054-asc-2027.md).
- **Data.** Two datasets: `asc` (addenda AA and BB, quarterly, Level I rows dropped without a license) and `asc-wage-index` (yearly, from the final rule pages). Reading them needed two ingestion features: a member inside a nested ZIP archive, read once where identical copies repeat, and `after`, which places a column without a name beside a named one.
- **Bulk.** Not priced in bulk jobs: a comma-separated values (CSV) file has no setting column, and an 837P line's place of service is not mapped to the ASC setting (open item 66).

### Consequences

- Good: the ASC payment and the physician's payment for the same procedure appear together, never summed, with the facility rate chosen for the physician by the setting.
- Good: the licensed tier matches all 416 rows without a modifier of First Coast's October 2026 Florida ASC schedule.
- Bad: a user must know the ASC's CBSA; bulk jobs cannot price ASC lines.

## Related

- [ASC payment system](../payment-systems/asc.md)
- [Physician fee schedule](../payment-systems/physician-fee-schedule.md)
- [Decision 0021: payment modifiers](0021-payment-modifiers.md)
- [Decision 0036: coding edits](0036-coding-edits.md)
- [Decision 0054: ASC payment in 2027](0054-asc-2027.md)
