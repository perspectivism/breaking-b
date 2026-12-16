# 0037: A Medicare contractor's fees price its status C codes

- **Status:** Accepted
- **Date:** 2026-12-12
- **Affected scope:** PS-03, PS-09, EXP-09, ING-02, ING-20, CPT-09, TST-04; C4

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

Payment status C in the relative value file leaves the price of a physician fee schedule service to the Medicare Administrative Contractor (MAC). PS-09 asks for one A/B MAC's published schedule, ingested with its terms, Level I filtering, jurisdiction, locality and dates; PS-03 prices status C codes from it and leaves services the contractor prices individually unpriced. The maintainer chose First Coast Service Options, the A/B MAC for Florida ([decision 0016](0016-payment-scope.md); open item 22 records the accepted terms).

First Coast's [contractor priced fees page](https://medicare.fcso.com/fees) lists, for 2026, one archive per Florida locality (03, 04 and 99). Each holds a tab-separated text file without column names, a workbook with them and a Portable Document Format (PDF) copy: a note, the code, the modifier, and the amounts for a participating provider, a non-participating one and the limiting charge. First Coast's physician fee schedule PDF gives the notes: "#" for "amounts [that] apply when service is performed in a facility setting", and "C" for a technical component "capped at the OPPS amount". The relative value file publishes the indicators (multiple procedure, bilateral, assistant and so on) for status C codes as for any other.

## Considered options

1. Price status C codes from the contractor's participating amount, and let the physician fee schedule's rules derive the rest.
2. Take all three published amounts as they are, by participation.
3. Leave status C codes unpriced, with a supplied rate as the only way to price them.

## Decision outcome

Option 1.

- **Amount.** A status C line with a ZIP code is priced from the row for its contractor and locality, code and modifier (picked as for the relative values), on a date the release covers. In a facility the "#" row is used where there is one, else the other row. A code with a "#" row gets an estimate for each setting, and the setting is asked for where the amounts differ or only the facility amount is listed; a code listed only for a facility is individual consideration elsewhere. The participation rule then gives 95 percent, and the limiting charge 115 percent of that, each rounded to the cent. The licensed tier compares this with every HCPCS Level II row of the three 2026 files for all three amounts, and all 168 comparisons match (`ContractorLicensedTests`).
- **Source.** The rate source is `contractorDataset`, naming the dataset and the locality's release (EXP-09); the trace step cites the file row. The amount counts in totals like any calculated amount.
- **No fee.** The ZIP code is asked for but not required, so bulk jobs report such a line as set by the contractor rather than flag it. Without a ZIP code, or for a place no loaded release covers, the line stays "set by the Medicare contractor". A covered place on a date no release covers says the data is missing, so an earlier year can be offered as a reference date. A code the contractor lists no fee for is unpriced as individual consideration, the contractor's pricing from the medical record.
- **Rules across lines.** Bilateral, split care and returns, co-surgeons, multiple surgery, assistant, practitioner's share and participation change a contractor's amount as they change any fee schedule amount, by the code's indicators. The diagnostic imaging, cardiovascular, ophthalmology and therapy reductions and an endoscopy base take apart relative values the contractor's amount does not have, so such a group leaves the allowed amount unestimated, with the reason. The OPPS imaging cap is not applied: the contractor's "C" rows say it is already capped, and the estimate says so.
- **Level I rows.** First Coast links its archives directly, with no license page Breaking B can show an Admin, so Level I rows are dropped as from any file without an accepted license (CPT-09; open item 63).
- **Official sites.** `medicare.fcso.com` joins the official hosts (ING-02). A dataset's landing pages stay on the site it is published on: an Admin's edit or a proposed new location for a CMS dataset cannot move it to a contractor's site, nor the reverse. A dataset's files and release pages must be on that site too, or the release is held, and a redirect never leaves the host first asked. An edit cannot add or change a field's constant, its part of the file name, or a position in a file without column names; only a mapping pack can, so an edit cannot give one contractor's fees to another.

### Consequences

- Good: published amounts become estimates for the contractor's own localities, with their source.
- Good: the participation amounts follow the same rule as every other fee schedule amount, and the licensed tier shows they agree with the contractor's.
- Bad: the rules across lines on a contractor's amount rest on the indicators, not on a statement from First Coast (open item 64).
- Bad: one contractor, one year and Level II rows only in a download (open items 63 and 65). [Decision 0047](0047-license-checklist.md) lets an Admin accept the contractor's terms as the license for its Level I rows.

## Related

- [Contractor fees](../payment-systems/contractor-fees.md)
- [Data licensing](../data-licensing.md)
- [Physician fee schedule](../payment-systems/physician-fee-schedule.md)
