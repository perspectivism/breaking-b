# Medicare contractor fees (PS-09)

How Breaking B prices a physician fee schedule service whose price the Medicare Administrative Contractor (MAC) sets, from that contractor's published fees. **Status: implemented in Spec 2 C4 for First Coast Service Options, Florida**, as [How Breaking B prices it](#how-breaking-b-prices-it) describes; [decision 0037](../adr/0037-contractor-fees.md) records why.

## Contents

- [Sources](#sources)
- [Release files](#release-files)
- [How Breaking B prices it](#how-breaking-b-prices-it)
- [Limits](#limits)
- [Entry points](#entry-points)
- [Open questions](#open-questions)
- [Related](#related)

## Sources

Retrieved 2026-12-12.

| Ref | Source |
| --- | --- |
| S1 | [First Coast, contractor priced fees](https://medicare.fcso.com/fees) |
| S2 | [First Coast, Medicare physician fee schedule, locality 03, January 2027](https://medicare.fcso.com/data/fees/2027/mpfsdb-fl03-jan-2027.pdf) (its legend) |
| S3 | [First Coast, terms of use](https://medicare.fcso.com/help-and-references/terms-use) |
| S4 | Relative value file layout, attachment A: status C ([physician fee schedule](physician-fee-schedule.md#sources)) |

## Release files

S1 lists contractor-priced fees by year. For 2026 it links one archive per Florida locality: 03, 04 and 99 (99 covers localities 01 and 02). Earlier years have one Florida archive without a locality, and Puerto Rico and the U.S. Virgin Islands have their own; neither is read. Each archive holds a tab-separated text file, a workbook and a PDF of the same rows. Breaking B reads the text file, which has no column names; the workbook's names are used for them ([source definition](../../data/sources/contractor-fees-first-coast.yaml)).

| Column | Meaning (S2) |
| --- | --- |
| Note | Blank; "#", the amount in a facility setting; or "C", a technical component capped at the outpatient prospective payment system (OPPS) amount |
| Procedure code, modifier | The service |
| Par amount | For a participating provider |
| Non-par amount | For a provider who does not participate |
| Limiting charge | On a claim that is not assigned |

Each locality's archive is one part of the year's release, for dates of service in the year its address names. Florida is contractor 09102 in CMS's ZIP code file, so the rows carry that contractor and the locality from the file's name. Rows with Level I codes or modifiers are dropped (CPT-09), since no license page gates the files ([data licensing](../data-licensing.md#terms-of-each-source)).

## How Breaking B prices it

- **Which lines.** Those whose relative value row has status C (S4), with a ZIP code whose contractor and locality a loaded release covers on the date of service.
- **Amount.** The par amount for the code and modifier, the modifier picked as for the relative values. In a facility, the "#" row where there is one; otherwise the other row. Both settings are shown only where they differ.
- **After the amount.** The same rules as any fee schedule amount, in the same order: bilateral, split care or a return, co-surgeons, multiple surgery, the assistant, the practitioner's share, participation, and the lesser of the charge. Participation gives 95 percent and the limiting charge 115 percent of that, each rounded to the cent, which matches every Level II row's own non-par amount and limiting charge in the [licensed tier](../specification/testing.md#accuracy).
- **Not applied.** The OPPS imaging cap: a "C" row is already capped, and the estimate is labeled so.
- **No estimate,** each with its reason: no ZIP code, or a place no loaded release covers (set by the Medicare contractor); a covered place on a date no release covers (no data for the date); a code or modifier the contractor lists no fee for (individual consideration: the contractor prices each claim from the medical record); a diagnostic or therapy reduction, or an endoscopy family, that needs relative values the contractor's amount does not have (not implemented in this release).
- **Source.** The rate source is the contractor's dataset and the locality's release, and the trace cites the file and row (EXP-09). The amount counts in totals.

## Limits

- First Coast's 2026 Florida files only; other contractors' status C codes stay unpriced, as do services in other years.
- Level II rows only, until an Admin can accept the terms that cover Level I rows (open item 63).
- The rules across lines follow the relative value file's indicators; First Coast's statement on them has not been found (open item 64).

## Entry points

Against the canonical list in [Spec 2 section 3](../../specs/02-application/spec.md#3-canonical-entry-points):

- **Priced:** the worksheet (EP-02), CSV and 837P uploads (EP-03, EP-04), the REST API (EP-07) and the MCP server (EP-08), all through one engine, with the same rate source fields. _Ask about this price_ (EP-05) explains the priced result.
- **Loaded:** scheduled and requested ingestion (EP-09) from First Coast's site (EP-10), shown in the catalog (EP-17), under terms recorded in the source definition.
- **Not affected:** search (EP-01), which finds codes and prices nothing; the CPT content page (EP-06), web lookups (EP-11), deployment, Grafana, database access, mapping packs and AI setup (EP-12 to EP-16).

## Open questions

1. Whether First Coast applies the multiple surgery, bilateral and assistant rules to its own amounts as CMS's indicators say (open item 64).
2. How often First Coast replaces a year's files: S1 says the zipped text is updated each quarter as necessary; a changed file at the same address is read as a correction.

## Related

- [Decision 0037: A Medicare contractor's fees price its status C codes](../adr/0037-contractor-fees.md)
- [Payment systems](README.md)
- [Physician fee schedule](physician-fee-schedule.md)
- [Pricing explanations](../pricing-explanations.md)
