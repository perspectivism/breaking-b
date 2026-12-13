# 0041: A ZIP code is placed in a CBSA through the Census Bureau's ZCTAs

- **Status:** Accepted
- **Date:** 2026-12-12
- **Affected scope:** PS-06, PS-ASC, GEO-03, WS-01, ING-02, ING-04, ING-20; E2

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

PS-06 asks for a ZIP-based area wage index as the labeled fallback when the hospital is not known, and GEO-03 for county-to-CBSA crosswalks and, where needed, a public ZIP-to-county crosswalk whose source and license are verified. The area wage index is by core-based statistical area (CBSA). Centers for Medicare & Medicaid Services (CMS) publishes no ZIP code to CBSA mapping, but each year's ambulatory surgical center (ASC) wage index archive holds a county to CBSA crosswalk: every county by its Federal Information Processing Standards (FIPS) code, with the CBSA it is in for that year. The Census Bureau publishes the counties of each ZIP Code Tabulation Area (ZCTA), a "generalized areal representation" of a ZIP code built from the 2020 census blocks ([ZCTAs](https://www.census.gov/programs-surveys/geography/guidance/geo-areas/zctas.html)), as a plain text file separated by `|` on `www2.census.gov`. The maintainer chose this route on 2026-12-12 (open items 66 and 71).

## Considered options

1. **Census ZCTAs to counties, then CMS's county crosswalk.** Both public; the ZCTA approximates the ZIP code.
2. **A commercial or third-party ZIP code database.** Not an official source (ING-02), and its terms would need a license decision.
3. **Keep the CBSA typed in.** No new source, but PS-06's ZIP fallback stays unmet.

## Decision outcome

Option 1.

- **Data.** Two tables. `asc_county_cbsa` is read from the existing `asc-wage-index` archive (version 2), each county's final CBSA for the year, with CMS's mark (capped, transition or no rural area); a transition CBSA is listed in the wage index itself, so the separate transition list is not read. `zcta_county` is the new `zcta-county` dataset: each ZCTA's counties, for dates from 2020 on until a newer relationship file. A part of a county in no ZCTA has no ZCTA and places nothing.
- **Placing a ZIP code.** Its first five digits name a ZCTA. When every county of that ZCTA is in the year's crosswalk and all are in one CBSA, the line takes that CBSA's wage index, labeled `cbsa_from_zip` with the ZIP code and CBSA, and the trace shows the ZCTA and each county with the rows they come from (EXP-03). Otherwise the line asks for the hospital's CMS Certification Number (CCN) or the CBSA (`missing_input`), saying why: no ZCTA of the same digits; a county the crosswalk does not list; counties in more than one CBSA; or the Census data not loaded.
- **Precedence.** A CCN, then an entered CBSA, then the ZIP code. The ASC uses the same lookup when no CBSA is entered. An 837I line still waits for its hospital's CCN in review (EDI-02), and a bulk job never prices it by its ZIP code's area. An estimate by area, entered or from the ZIP code, reports the hospital's own checks (quality reporting, the 340B remedy offset, the rural adjustment) as skipped wherever the status indicator could have them; a status indicator paid without a wage adjustment gets the national rate, labeled `hospital_not_known`.
- **Connecticut.** The 2020 relationship file uses Connecticut's former counties; CMS's crosswalk lists its planning regions. No ZIP code in Connecticut is placed; the line asks for the CBSA. The Census Bureau's later relationship pages publish no newer ZCTA-to-county file.
- **Ingestion.** A source definition can now name a plain text download (`download.format: text`), read as an archive of that one file by the name in its address, or as the ZIP file an Admin supplies; `|` joins comma and tab as separators found by the header; and `terms.part` names the part of a terms page to read where the page has no `main` element, as the Census Bureau's pages do not. The Census Bureau's two hosts join the official hosts. Its terms page states that its data is "freely available for use and re-use by the public"; works of the United States government have no copyright (17 U.S.C. 105).

### Consequences

- Good: PS-06's ZIP fallback and GEO-03's crosswalks come from official public files, with every step cited in the trace.
- Good: an ASC line prices with a ZIP code alone.
- Bad: a ZCTA is an approximation and was drawn in 2020, so a ZIP code's area can differ from its CBSA's; the label says so and the CBSA can be entered.
- Bad: two more hosts and one more file format reach the ingestion pipeline ([threat model](../security/threat-model.md)).

## Related

- [Decision 0038: ASC pricing](0038-asc-pricing.md)
- [Decision 0039: OPPS pricing](0039-opps-pricing.md)
- [Data licensing](../data-licensing.md)
- [Data pipeline](../data-pipeline.md)
- [OPPS](../payment-systems/opps.md)
